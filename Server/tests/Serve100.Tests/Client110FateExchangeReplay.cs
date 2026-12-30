using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class FateRulesTests
{
    private static async Task Client110ExchangeReplay()
    {
        using var provider=OpenRestored110Pvf();
        var catalog=new LocalFateExchangeCatalog(provider,null);
        var boxes=new LocalFateRewardBoxCatalog(provider);
        var fate=Restored110Definition();
        Check.Equal(1,catalog.Prepare(fate));
        var exchange=catalog.Definition!;
        Check.Equal(1,boxes.Prepare(exchange));
        var definition=boxes.Definition!;
        var material=fate.StageBoxes[490023499].Reward;
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create(material);
        await f.Save(f.Assets,f.Account.Selected! with {Level=110});
        uint remaining=1000;
        int ordinal=0;
        foreach(var (product,rule) in definition.Boxes.OrderBy(p=>p.Key))
        {
            var shop=exchange.Shops[ordinal++%2];
            await f.MoveShop(shop.Town==135);
            LocalAssetsSnapshot Purchase()=>LocalFateExchangeRules.Plan(f.Account,f.Assets,exchange,
                new(1,product,1,shop.Npc,shop.Shop),FirstDay);
            uint Count(LocalItemTemplate template)=>checked((uint)f.Assets.Items.Where(x=>x.Template==template).Sum(x=>(long)x.Count));
            uint before=Count(rule.Reward);
            Check.Equal(0u,Count(rule.Source));
            await f.Save(Purchase());
            remaining-=exchange.Offers[product].Cost;
            Check.Equal(remaining,Count(material));
            Check.Throws<InvalidDataException>(()=>Purchase());
            var gift=f.Assets.Items.Single(x=>x.Template==rule.Source);
            Check.Equal(1u,gift.Count);
            var slot=gift.Slot;
            var command=new LocalFateBoxCommand(1,slot,1,[(byte)slot,(byte)(slot>>8),1,0,0,0]);
            LocalAssetsSnapshot WithHash(string hash)=>f.Assets with {Items=f.Assets.Items.Replace(gift,
                gift with {Template=gift.Template with {ResourceHash=hash}})};
            Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(f.Account,WithHash(new string('A',64)),definition,command));
            if(definition.Client110 && product==490023504)
            {
                var old=WithHash("A0C080EDC1F9A5FCDA73DF3F6BC5DBE26DCA8C9EF3B695D4813D51AE2D17A0EF");
                var compatible=LocalFateRewardBoxRules.Plan(f.Account,old,definition,command);
                Check.Equal(10u,compatible.Granted);
                Check.Equal(10336286u,compatible.Rule.Reward.TemplateId);
            }
            var plan=LocalFateRewardBoxRules.Plan(f.Account,f.Assets,definition,command);
            await f.Save(plan.Next);
            f.Assets=await f.ReopenStore().ReadAssetsAsync(f.Account,default);
            Check.Equal(remaining,Count(material));
            Check.Equal(0u,Count(rule.Source));
            Check.Equal(before+rule.RewardCount,Count(rule.Reward));
            Check.Equal(1,LocalFateExchangeRules.Purchased(f.Assets.Exchange,product,FirstDay));
            Check.Throws<InvalidDataException>(()=>Purchase());
        }
        if(definition.Client110)
        {
            Check.Equal(7,ordinal);
            Check.Equal(175u,remaining);
        }
    }
}
