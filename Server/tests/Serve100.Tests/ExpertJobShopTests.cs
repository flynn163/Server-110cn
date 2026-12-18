using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ExpertJobShopTests
{
    private const string Shop="[NPC]\n144\n[type]\n`[expert shop]`\n[sell info]\n[use category]\n`expert job`\n[tab]\n`recipes`\n[use category]\n`expert job`\n[use toggle]\n[expert job level]\n1\n[/use toggle]\n"
        +"[category entry]\n[id]\n0\n[item list]\n101\n[/item list]\n[/category entry]\n"
        +"[category entry]\n[id]\n1\n[item list]\n102\n[/item list]\n[/category entry]\n"
        +"[category entry]\n[id]\n2\n[item list]\n103\n[/item list]\n[/category entry]\n[/tab]\n[/sell info]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert recipe shop enforces profession instead of combat job and recipe level",()=>Qualification(144,64,7));
        yield return("110CN Seon expert shop binds its own NPC and preserves all three profession and level gates",
            ()=>Qualification(100001878,100000802,16,ResourceBudgetPolicy.Client110));
        yield return("Expert recipe shop rejects unknown activation and malformed profession pages",Grammar);
    }
    private static LocalCommerceCatalog Catalog(uint npc,uint shop,string definition,ResourceBudgetPolicy? policy=null)
        =>CommerceTests.FixtureCatalog(budgetPolicy:policy,change:(texts,indices)=>
        {
            texts["map/local.map"]+=$"[NPC]\n{npc} `[left]` 100 100 0\n[/NPC]\n";
            ((Dictionary<long,string>)indices["npc"])[npc]="npc/expert.npc";
            texts["npc/expert.npc"]=$"[role]\n`[item shop]` {shop}\n[/role]\n";
            ((Dictionary<long,string>)indices["itemshop"])[shop]="itemshop/expert.shp";texts["itemshop/expert.shp"]=definition;
            foreach(var (id,skill) in new[]{(101,193),(102,191),(103,192)})
            {
                string path=$"stackable/expert-{id}.stk";((Dictionary<long,string>)indices["stackable"])[id]=path;
                texts[path]="[name]\n`recipe`\n[price]\n100\n[value]\n10\n[stackable type]\n`[recipe]` 0\n[attach type]\n`[free]`\n[minimum level]\n20\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n100\n[need skill]\n"+skill+" 2\n";
            }
        });

    private static Task Qualification(uint npc,uint shop,byte combatJob,ResourceBudgetPolicy? policy=null)
    {
        var definition=Shop.Replace("144",npc.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var catalog=Catalog(npc,shop,definition,policy);
        Check.True(!catalog.MerchantGaps.Any(g=>g.Shop==shop),"Expert shop must prepare");
        var c=new LocalCharacter(1,0,"test",0,20,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,"");
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,npc,shop,101));
        foreach(var (job,item) in new (byte,uint)[]{(2,101),(1,102),(4,103)})
        {
            var qualified=c with {Job=combatJob,Gameplay=c.Gameplay with {ExpertJob=new(job,2,133,0,[])}};
            Check.Equal(item,catalog.ResolveNpc(qualified,npc,shop,item).TemplateId);
            Check.Equal(item,catalog.NpcPurchaseOffers(qualified,npc).Single().TemplateId);
            if(policy?.IsClient110==true)Check.Equal(100u,catalog.ResolveNpc(qualified,0,shop,item).UnitPrice);
            Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(qualified with {Gameplay=qualified.Gameplay with {ExpertJob=qualified.Gameplay.ExpertJob! with {Level=1}}},npc,shop,item));
            foreach(uint other in new uint[]{101,102,103}.Where(x=>x!=item))Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(qualified,npc,shop,other));
        }
        if(policy?.IsClient110==true)
        {
            Check.True(Catalog(npc,shop,definition).MerchantGaps.Any(g=>g.Shop==shop&&g.Stage=="ShopRules"));
            Check.True(Catalog(npc,64,definition,policy).MerchantGaps.Any(g=>g.Shop==64&&g.Stage=="ShopRules"));
            Check.True(Catalog(npc,shop,definition+"[event]\n1\n",policy).MerchantGaps.Any(g=>g.Shop==shop&&g.Stage=="ShopRules"));
        }
        Check.Equal(5u,catalog.ResolveNpc(c,1,2,10).UnitPrice);
        return Task.CompletedTask;
    }
    private static Task Grammar()
    {
        var products=LocalCommerceCatalog.ExpertShopProducts(Shop);Check.Equal(3,products.Count);
        Check.Equal(3,LocalCommerceCatalog.ExpertShopProducts(System.Text.RegularExpressions.Regex.Replace(Shop,@"(?m)^(\d+)$","$1 ")).Count);
        Check.Equal((byte)2,products[101].Job);Check.Equal((byte)1,products[102].Job);Check.Equal((byte)4,products[103].Job);
        foreach(string invalid in new[]{Shop+"[event]\n1\n",Shop.Replace("[/tab]",""),Shop.Replace("102","101"),Shop.Replace("[id]\n2","[id]\n1"),Shop.Replace("`expert job`","`basic job`"),Shop.Replace("[expert job level]\n1","[expert job level]\n0")})
            Check.Throws<InvalidDataException>(()=>LocalCommerceCatalog.ExpertShopProducts(invalid));
        Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.ParseProducts(Shop,0));
        return Task.CompletedTask;
    }
}
