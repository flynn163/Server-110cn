using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MagicSealResourceTests
{
    private static readonly string Hash=new('A',64);
    private const string Equipment="[random option]\n1\n[rarity]\n2\n[minimum level]\n20\n[item group name]\n`katana`\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Magic seal resource tables preserve fee, tier, pool and ratio parameters",Parameters);
        yield return ("Magic seal resource preparation rejects missing and ambiguous generation parameters",InvalidParameters);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    { yield return ("Magic seal actual PVF katana and screenshot armor retain definitions through gift registration",ActualResources); }
    private static Dictionary<string,string> Texts()=>new(StringComparer.OrdinalIgnoreCase)
    {
        ["etc/randomoption/RandomizedOptionOverall1.etc"]="[option type]\n2 -1 20 7000 7000 3000\n",
        ["etc/randomoption/RandomizedOptionOverall2.etc"]="[break seal cost]\n2 20 1 150\n[option modification]\n10 80 120 20 100 160 30 140 200\n[different weight]\n2 1 0 25 2 2 10 30 2 3 30 55\n",
        ["etc/randomoption/OptionQuantity.etc"]="[quantity ratio]\n[common]\n1 10000 2 600 3 0\n[/common]\n[unique]\n1 10000 2 3000 3 200\n[/unique]\n[/quantity ratio]\n[option quantity]\n2 -1 1 20 1 2 2 -1 2 20 1 2 2 -1 3 20 1 1\n",
        ["etc/randomoption/RandomOption.lst"]="15 `Options/attack.etc` 16 `Options/magic.etc` 21 `Options/stuck.etc`",
        ["etc/randomoption/OptionGrouping.etc"]="[option group]\n1000 15 908 16 908 21 1\n[/option group]\n",
        ["etc/randomoption/OptionGroupSelection.etc"]="[choose option group]\n2 -1 `katana` 1 3 1000 1000 1000 0 0 1000 2 -1 `katana` 2 3 1000 1000 1000 0 0 1000 2 -1 `katana` 3 3 1000 1000 1000 0 0 1000\n",
        ["etc/randomoption/OptionNumbering.etc"]="[option value ratio]\n0.1 0.3 25 0.4 0.5 140 0.6 0.7 25000 0.8 1 50000\n"
    };
    private static Task Parameters()
    {
        var texts=Texts();var catalog=new LocalPvfMagicSealCatalog(texts);
        Check.True(catalog.GetMagicSeal(101010374) is null);Check.True(catalog.Prepare(101010374,Equipment,Hash));
        var definition=catalog.GetMagicSeal(101010374)??throw new InvalidDataException();
        Check.Equal(150U,definition.GoldCost);Check.Equal(100U,definition.ModificationGoldCost);
        Check.Equal(Hash,definition.ResourceHash);Check.Equal(3,definition.Tiers.Length);
        Check.Equal(7000,definition.Tiers[0].Weight);Check.Equal(2,definition.Tiers[0].MaximumCount);
        Check.Equal(1,definition.Tiers[2].MaximumCount);Check.Equal(30,definition.Tiers[2].MinimumQuality);Check.Equal(55,definition.Tiers[2].MaximumQuality);
        Check.True(definition.Counts.Select(x=>x.Weight).SequenceEqual(new[]{10000,600,0}));
        Check.True(definition.Tiers[0].Groups.Select(x=>x.Weight).SequenceEqual(new[]{0,0,1000}));
        Check.True(definition.Tiers[0].Groups[2].Options.Select(x=>x.Value).SequenceEqual(new[]{15,16,21}));
        Check.Equal(0.8,definition.QualityBands[3].Minimum);Check.Equal(1.0,definition.QualityBands[3].Maximum);Check.Equal(50000,definition.QualityBands[3].Weight);
        texts.Clear();Check.True(catalog.Prepare(101010374,Equipment,Hash));Check.True(ReferenceEquals(definition,catalog.GetMagicSeal(101010374)));
        Check.True(catalog.GetMagicSeal(99) is null);return Task.CompletedTask;
    }
    private static Task InvalidParameters()
    {
        foreach(string equipment in new[]{Equipment.Replace("[random option]\n1","[random option]\n2"),Equipment.Replace("katana","unknown"),Equipment.Replace("\n20\n","\n21\n"),Equipment.Replace("[rarity]\n2","[rarity]\n4")})
        {
            var catalog=new LocalPvfMagicSealCatalog(Texts());Check.True(!catalog.Prepare(1,equipment,Hash));Check.True(catalog.GetMagicSeal(1) is null);
        }
        foreach(var (path,before,after) in new[]{
            ("RandomizedOptionOverall1.etc","7000 7000 3000","7000 -1 3000"),
            ("RandomizedOptionOverall2.etc","2 20 1 150","2 20 1 150 2 20 1 999"),
            ("RandomizedOptionOverall2.etc","20 100 160","20 100"),
            ("RandomizedOptionOverall2.etc","20 100 160","20 100 160 20 120 180"),
            ("OptionQuantity.etc","1 2 2 -1 2","1 4 2 -1 2"),
            ("OptionGrouping.etc","15 908 16 908","15 908 15 908"),
            ("OptionGroupSelection.etc","1000 1000 1000","999 1000 1000"),
            ("OptionNumbering.etc","0.8 1 50000","0.8 1.1 50000"),
            ("RandomOption.lst","21 `Options/stuck.etc`","256 `Options/stuck.etc`")})
        {
            var texts=Texts();string key="etc/randomoption/"+path;texts[key]=texts[key].Replace(before,after,StringComparison.Ordinal);
            var catalog=new LocalPvfMagicSealCatalog(texts);Check.Throws<InvalidDataException>(()=>catalog.Prepare(1,Equipment,Hash));Check.True(catalog.GetMagicSeal(1) is null);
        }
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([101010374U,100120178U]);
        templates.RegisterGiftTemplates(gifts.Templates.Values);
        // Startup visits owned equipment through gift roots before ordinary preparation.
        // Both weapons and armor must already carry their unseal catalog at registration.
        var armor=templates.GetMagicSeal(100120178)??throw new InvalidDataException("Screenshot magic-sealed armor did not prepare through gift registration");
        Check.Equal(150U,armor.GoldCost);Check.Equal(templates.Get(100120178)!.ResourceHash,armor.ResourceHash);
        Check.Equal(Serve100.Game.LocalItemKind.Equipment,templates.Get(100120178)!.Kind);
        Check.Equal(3,armor.Tiers.Length);
        var rolled=Serve100.Game.LocalMagicSealRules.Roll(armor,_=>0);
        Check.Equal(150U,rolled.GoldCost);Check.True(rolled.Options.Any());
        templates.Prepare([101010374U,100120178U]);
        templates.RegisterGiftTemplates(gifts.Templates.Values);
        Check.True(ReferenceEquals(armor,templates.GetMagicSeal(100120178)));
        var definition=templates.GetMagicSeal(101010374)??throw new InvalidDataException("Screenshot magic-sealed katana did not prepare");
        Check.Equal(150U,definition.GoldCost);Check.Equal(templates.Get(101010374)!.ResourceHash,definition.ResourceHash);
        Check.Equal(3,definition.Tiers.Length);Check.True(definition.Tiers[0].Groups[2].Options.Any(x=>x.Value==15 && x.Weight==908));
        Check.True(definition.Tiers[0].Groups[2].Options.Any(x=>x.Value==244 && x.Weight==3));
        Check.True(ReferenceEquals(definition,templates.GetMagicSeal(101010374)));return Task.CompletedTask;
    }
}
