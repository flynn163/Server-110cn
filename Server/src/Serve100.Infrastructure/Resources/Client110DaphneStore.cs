using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Live/Event/Chn/2023/1026_DaphneNpcWeeklyStore. The client prices in N2466 are
// authoritative for display only. C21 contains no price or week identifier.
public sealed class Client110DaphneStore
{
    public const ushort EventId = 2701;
    public const uint Npc = 30;
    public const string Path = "live/event/chn/2023/1026_daphnenpcweeklystore/daphnenpcweeklystore.evt";
    public const int Count = 8;
    public static readonly LocalNpcPurchaseLimit Limit =
        new(true, LocalCashPurchasePeriod.Weekly, 1) { WeeklyReset = DayOfWeek.Thursday };
    public static long Week(DateTimeOffset now) => LocalCashPurchaseLimits.WeekStart(now, DayOfWeek.Thursday);
    // Keep weekly account counters separate from other shops selling these emblems.
    private const uint QuotaBase = 1_100_000_000;
    public static uint Quota(uint item) => checked(QuotaBase + item);
    internal bool IsQuota(uint product) => product > QuotaBase && _templates.ContainsKey(product - QuotaBase);

    internal sealed record Product(uint Item, uint BasePrice, int Weight, bool AccountBox);
    internal sealed record Pool(int Draw, ImmutableArray<Product> Items);
    private readonly ImmutableArray<Pool> _pools;
    private readonly ImmutableArray<(int Percent, int Weight)> _rates;
    private readonly ImmutableDictionary<uint, LocalItemTemplate> _templates;
    public IEnumerable<LocalItemTemplate> Templates => _templates.Values;

    private Client110DaphneStore(ImmutableArray<Pool> pools, ImmutableArray<(int, int)> rates,
        ImmutableDictionary<uint, LocalItemTemplate> templates)
        => (_pools, _rates, _templates) = (pools, rates, templates);

    internal static Client110DaphneStore Parse(string text, Func<uint, LocalItemTemplate> resolve,
        Func<uint, bool>? isAccountBox = null)
    {
        ImmutableArray<int> Field(string tag) => LocalGameplayResourceText.Integers(CommerceResourceTexts.Section(text, tag));
        int Scalar(string tag) => Field(tag) is [var value] && value > 0 ? value
            : throw new InvalidDataException("Invalid Daphne field: " + tag);
        var layout = Field("item show count list");
        if (Scalar("npc index") != Npc || Scalar("weekly item count") != Count
            || layout is not [0, 5, 2, 1, _] || layout[4] != Scalar("item show count total prob"))
            throw new InvalidDataException("Unsupported weekly Daphne shelf or NPC");

        var templates = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        var pools = ImmutableArray.CreateBuilder<Pool>();
        for (int group = 1; group <= 3; group++)
        {
            string key = $"shop item list {group}";
            var values = Field(key + " table");
            if (values.Length % 6 != 0 || values.Length < layout[group] * 6 || values.Length > 6000)
                throw new InvalidDataException("Incomplete Daphne product table");
            var products = ImmutableArray.CreateBuilder<Product>();
            for (int offset = 0; offset < values.Length; offset += 6)
            {
                if (values[offset] is < 1 or > 1_000_000_000 || values[offset + 1] != 1 || values[offset + 2] != 1
                    || values[offset + 3] != 0 || values[offset + 4] is < 100 or > 1_000_000_000 || values[offset + 5] <= 0)
                    throw new InvalidDataException("Invalid weekly gold product");
                uint id = (uint)values[offset];
                var template = resolve(id);
                if (template.TemplateId != id || template.Kind != LocalItemKind.Stackable
                    || !LocalItemRules.ValidTemplate(template) || templates.ContainsKey(id))
                    throw new InvalidDataException($"Invalid or duplicate Daphne template {id}");
                templates.Add(id, template);
                products.Add(new(id, (uint)values[offset + 4], values[offset + 5],
                    group == 3 && id is >= 490713887 and <= 490713904 && isAccountBox?.Invoke(id) == true));
            }
            if (products.Sum(p => (long)p.Weight) != Scalar(key + " total prob"))
                throw new InvalidDataException("Invalid Daphne pool probability total");
            pools.Add(new(layout[group], products.ToImmutable()));
        }

        var discounts = Field("price discount prob table");
        var rates = ImmutableArray.CreateBuilder<(int Percent, int Weight)>();
        if (discounts.Length is 0 or > 300 || discounts.Length % 3 != 0)
            throw new InvalidDataException("Incomplete Daphne price table");
        for (int offset = 0; offset < discounts.Length; offset += 3)
        {
            int sign = discounts[offset], percent = discounts[offset + 1], weight = discounts[offset + 2];
            if (sign is not (0 or 1) || percent is < 0 or > 10 || weight <= 0)
                throw new InvalidDataException("Invalid weekly Daphne price rate");
            rates.Add((100 + (sign == 0 ? -percent : percent), weight));
        }
        if (rates.Sum(row => (long)row.Weight) != Scalar("price discount total prob"))
            throw new InvalidDataException("Invalid Daphne discount probability total");
        return new(pools.ToImmutable(), rates.ToImmutable(), templates.ToImmutable());
    }

    // A deterministic per-week draw keeps the same goods and prices across channels,
    // reconnects and server restarts. No PVF access or random rerolls during purchase.
    public ImmutableArray<LocalNpcOffer> Offers(DateTimeOffset now)
    {
        long start = Week(now);
        int ordinal = 0;
        int Draw(int total)
        {
            Span<byte> input = stackalloc byte[16];
            BinaryPrimitives.WriteInt64LittleEndian(input, start);
            BinaryPrimitives.WriteInt32LittleEndian(input[8..], EventId);
            // Rejection sampling avoids modulo bias for non-power-of-two weights.
            ulong ceiling = (1UL << 32) / (uint)total * (uint)total;
            uint value;
            do
            {
                BinaryPrimitives.WriteInt32LittleEndian(input[12..], ordinal++);
                value = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(input));
            }
            while (value >= ceiling);
            return (int)(value % (uint)total);
        }

        var shelf = ImmutableArray.CreateBuilder<LocalNpcOffer>(Count);
        int priceTotal = _rates.Sum(x => x.Weight);
        foreach (var pool in _pools)
        {
            var choices = pool.Items.ToList();
            int total = choices.Sum(x => x.Weight);
            for (int j = 0; j < pool.Draw; j++)
            {
                int ticket = Draw(total);
                int index = choices.FindIndex(x => (ticket -= x.Weight) < 0);
                Product product = choices[index];
                choices.RemoveAt(index);
                total -= product.Weight;
                int rate = Draw(priceTotal);
                int percent = _rates.First(x => (rate -= x.Weight) < 0).Percent;
                uint price = checked((uint)((long)product.BasePrice * percent / 100));
                shelf.Add(new(product.Item, price, false)
                {
                    Purchase = new(_templates[product.Item], [], Limit, 0)
                    {
                        AccountLimitProduct = Quota(product.Item),
                        AccountGiftBox = product.AccountBox,
                        ShelfWeek = start
                    }
                });
            }
        }
        return shelf.MoveToImmutable();
    }

    public LocalNpcOffer Resolve(uint item, DateTimeOffset now) => Offers(now).FirstOrDefault(x => x.TemplateId == item)
        ?? throw new InvalidDataException("Product is not on Daphne's current weekly shelf");
}

public sealed partial class LocalCommerceCatalog
{
    public bool DaphneEnabled { get; init; }
    public Client110DaphneStore? Daphne { get; private set; }
    public bool IsDaphneQuota(uint product) => Daphne?.IsQuota(product) == true;

    internal void PrepareDaphne()
    {
        if (!_resources.BudgetPolicy.IsClient110 || !DaphneEnabled) return;
        try
        {
            string text = _resources.Text(Client110DaphneStore.Path);
            Daphne = Client110DaphneStore.Parse(text, item =>
            {
                string path = _resources.Resolve("stackable", item);
                string script = _resources.Text(path);
                return LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(
                    item, false, script, _resources.Hash(path), isClient110: true);
            }, item =>
            {
                // The last slot sells intact job-specific platinum boxes to the account.
                // The eligibility for opening them belongs to the recipient, not the buyer.
                var script = new GiftResourceScript(_resources.Text(_resources.Resolve("stackable", item)));
                return script.Section("attach type") == "`[account]`" && script.Section("stackable type") == "`[booster]` 0";
            });
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or OverflowException)
        {
            _npcProductGaps.Add(new(Client110DaphneStore.Npc, 0, 0, Client110DaphneStore.Path, ex.Message));
        }
    }

    private LocalNpcOffer ResolveDaphne(LocalCharacter buyer, uint item)
    {
        if (Daphne is null || !DaphneEnabled)
            throw new InvalidDataException("Daphne weekly store is unavailable");
        RequireNpc(buyer, Client110DaphneStore.Npc);
        return Daphne.Resolve(item, DateTimeOffset.UtcNow);
    }
}
