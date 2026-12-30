using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110FateResourceTests
{
    private const string Ability110="69B8A3F5C44C8E3419ABBF92E480A744B75241B08B555C674881CE10584823CA";
    private const string SkillCards110="A89EB469BC2159380ACC071760C57954CA7732CAAD717A3DF91EA95D9F41F815";
    private const string RestoredCards110="A6199967E9604ADD9CA48A9713103B63D54CAA8E024396E47C28C2950780AF2A";
    private const string Carrier110="5D6472D20D042B7166EFC5787FC0A83CCA3CD0C0B0B0E770B32670F333F39B32";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Fate resources distinguish unregistered, partial and complete entrances",Registration);
        yield return ("110CN Fate resources bind ability and carrier identities to the correct client",Identity);
        yield return ("110CN Fate skill cards accept only reviewed versions and preserve saved runs",SkillCards);
        yield return ("110CN Fate resources reject ambiguous or malformed activity icon blocks",Icons);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        if(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is not {Length:>0} profile)yield break;
        string? restored=Environment.GetEnvironmentVariable("DNF110_FATE_PVF_PATH");
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is {Length:>0} pvf
            && !string.Equals(pvf,restored,StringComparison.OrdinalIgnoreCase))
            yield return ("110CN Fate actual PVF honors the installed activity registrations",()=>Actual(pvf,profile,false));
        if(restored is {Length:>0})
            yield return ("110CN Fate restored actual PVF freezes both routes, two quests, shop and reward chains",()=>Actual(restored,profile,true));
    }

    private static Task Registration()
    {
        var towns=new Dictionary<long,string>();
        var npcs=new Dictionary<long,string>();
        var quests=new Dictionary<long,string>();
        var events=new Dictionary<long,string>();
        bool Enabled()=>LocalFateCatalog.HasClient110Entrance(towns,npcs,quests,events);
        Check.True(!Enabled());
        towns.Add(135,"camp");
        Check.Throws<InvalidDataException>(()=>Enabled());
        foreach(int id in new[]{400001285,400001286,400001287,400001293})npcs.Add(id,"npc");
        quests.Add(8884,"first");quests.Add(8885,"second");
        Check.Throws<InvalidDataException>(()=>Enabled());
        events.Add(4171,"event");
        Check.True(Enabled());
        foreach(var index in new[]{towns,npcs,quests,events})
        foreach(long id in index.Keys.ToArray())
        {
            string path=index[id];index.Remove(id);
            Check.Throws<InvalidDataException>(()=>Enabled());
            index.Add(id,path);
        }
        return Task.CompletedTask;
    }

    private static Task SkillCards()
    {
        foreach(string hash in new[]{Ability110,SkillCards110,RestoredCards110})
        {
            Check.Equal(Ability110,LocalFateCatalog.ValidateAbilityHash(true,hash));
            string changed=hash[..^1]+(hash[^1]=='0'?"1":"0");
            Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ValidateAbilityHash(true,changed));
            Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ValidateAbilityHash(true,hash[..^1]));
        }
        return Task.CompletedTask;
    }

    private static Task Identity()
    {
        const string ability100="FECF68CFC317F8B55F60F17C45A539516D4A22B8BE1FF44FAC41D19577A39245";
        LocalFateCatalog.ValidateAbilityHash(true,Ability110);
        LocalFateCatalog.ValidateAbilityHash(false,ability100);
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ValidateAbilityHash(false,Ability110));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ValidateAbilityHash(true,ability100));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ValidateAbilityHash(true,new string('0',64)));
        const string legacy="[RANDOM GACHA]\n1 42 2 58\n[/RANDOM GACHA]\n";
        Check.Equal((42,58),LocalFateCatalog.ReadDropWeights(false,"",legacy));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ReadDropWeights(false,Carrier110,""));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ReadDropWeights(true,new string('0',64),""));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ReadDropWeights(true,Carrier110,legacy));
        return Task.CompletedTask;
    }

    private static Task Icons()
    {
        const string icon="[icon marks]\n`Item/IconMark.img` 34 \n[/icon marks]\n";
        LocalFateCatalog.ValidateClient110IconMarks(icon);
        foreach(string malformed in new[]{"",icon+icon,icon+"[/icon marks]\n",icon.Replace("34","35",StringComparison.Ordinal),
            icon.Replace("34","34 1",StringComparison.Ordinal),icon.Replace("Item/","../",StringComparison.Ordinal),
            icon.Replace("[/icon marks]","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ValidateClient110IconMarks(malformed));
        return Task.CompletedTask;
    }

    private static Task Actual(string pvf,string profile,bool requireRestored)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalFateCatalog(provider);
        var exchange=new LocalFateExchangeCatalog(provider,null);
        var boxes=new LocalFateRewardBoxCatalog(provider);
        if(!requireRestored && !provider.ReadCommerceIndex("town").Entries.ContainsKey(135))
        {
            Check.Equal(0,catalog.Prepare());Check.Equal(0,catalog.Prepare());
            Check.True(catalog.Definition is null && catalog.PreparedMaps.IsEmpty && catalog.ResourceProbes.IsEmpty);
            Check.Equal(0,exchange.Prepare(catalog.Definition));Check.Equal(0,boxes.Prepare(exchange.Definition));
            return Task.CompletedTask;
        }

        Check.Equal(1,catalog.Prepare());
        Check.Equal("live/event/chn/2021/0914_decisionsuntodestiny2/decisionsuntodestiny.evt",
            provider.ReadCommerceIndex("event").Entries[4171].Replace('\\','/').ToLowerInvariant());
        var fate=catalog.Definition!;
        Check.Equal(4171u,fate.EventId);Check.Equal(400001963u,fate.DungeonId);
        Check.Equal(new LocalTownPoint(38,1,561,234,5),fate.Town.Seria);
        Check.Equal(new LocalTownPoint(135,0,454,207,5),fate.Town.Camp);
        Check.Equal((ushort)8884,fate.Town.EntryQuest);
        Check.Equal(19,catalog.PreparedMaps.Count);Check.Equal(30,fate.NodeMaps.Count);
        Check.Equal(24,fate.Collection.Length);Check.Equal((7,3),(fate.DropWeight,fate.NoDropWeight));
        var ability=catalog.ResourceProbes.Single(p=>p.Path.EndsWith("/decisionsuntodestinyability.co",StringComparison.OrdinalIgnoreCase));
        Check.True(ability.Sha256 is Ability110 or SkillCards110 or RestoredCards110);
        bool revised=ability.Sha256!=Ability110;
        foreach(var (job,previous,current) in new (byte,int,int)[]{(0,101,348),(3,72,85),(4,128,301)})
        {
            Check.Equal(100,fate.ShopPrices[(job,1,revised?current:previous)]);
            Check.True(!fate.ShopPrices.ContainsKey((job,1,revised?previous:current)));
        }
        Check.True(catalog.ResourceProbes.Any(p=>p.Sha256==Carrier110));
        Check.True(catalog.ResourceProbes.Any(p=>p.Path=="map/common/(r)gate_seria.map"));
        Check.Equal(16,fate.ShopPrices.Keys.Select(key=>key.Job).Distinct().Count());
        Check.Equal(802,fate.ShopPrices.Count(p=>p.Key.Kind==1 && p.Value==100));
        Check.Equal(786,fate.ShopPrices.Count(p=>p.Key.Kind==2 && p.Value==300));
        Check.Equal(1588,fate.ShopPrices.Count);
        var quests=new LocalQuestCatalog(provider);
        Check.Equal(2,quests.Prepare([8884,8885]));
        foreach(ushort id in new ushort[]{8884,8885})
            Check.True(quests.Get(id) is {FateIntroduction:true,UnsupportedReason:null,GoldAward:100});
        Check.True(quests.Get(8885)!.Required.Single().SequenceEqual(new ushort[]{8884}));

        Check.Equal(1,exchange.Prepare(fate));
        var shop=exchange.Definition!;
        Check.Equal(2,shop.Shops.Length);Check.Equal(7,shop.Offers.Count);
        Check.True(shop.Shops.Contains(new(400001285,400000197,38,1)) && shop.Shops.Contains(new(400001286,400000199,135,0)));
        Check.True(fate.StageBoxes.OrderBy(p=>p.Key).Select(p=>p.Value.RewardCount).SequenceEqual(new uint[]{10,10,15,10,5}));
        var material=fate.StageBoxes[490023499].Reward;
        Check.True(material is {TemplateId:490023498,AccountCommonInventory:true});
        foreach(var (product,cost,period) in new (uint,uint,byte)[]{(490023504,300,0),(490023506,15,1),
            (490023507,60,2),(490023509,200,0),(490023510,20,2),(490023514,200,0),(490023515,30,0)})
        {
            var offer=shop.Offers[product];
            Check.Equal(material,offer.Material);Check.Equal((cost,period),(offer.Cost,offer.Period));
            Check.Equal("2030-11-11 06:00:00",offer.SourceExpiration);
        }
        Check.Equal(1,boxes.Prepare(shop));
        var rewards=boxes.Definition!.Boxes;
        (uint,uint,uint)[] expected=boxes.Definition.Client110?
            [(490023504,10336286,10),(490023506,10345004,36),(490023507,10336286,2),(490023509,10327281,500),
                (490023510,10334795,100),(490023514,10344910,200),(490023515,10327282,150)]:
            [(490023504,490023505,1),(490023506,10319615,50),(490023507,490023508,1)];
        Check.Equal(expected.Length,rewards.Count);
        foreach(var (source,reward,count) in expected)
        {
            var rule=rewards[source];
            Check.Equal(shop.Offers[source].Product,rule.Source);
            Check.Equal((reward,count),(rule.Reward.TemplateId,rule.RewardCount));
        }
        return Task.CompletedTask;
    }
}
