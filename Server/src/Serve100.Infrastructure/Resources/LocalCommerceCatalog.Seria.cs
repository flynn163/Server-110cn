using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private bool _client110RegionalSeriaShop;
    public LocalSeriaExchangeOffer? SeriaExchange {get;private set;}
    private string SeriaShop(uint npc,uint shop,string original)
    {
        if(npc!=2||shop!=15)return original;
        // The matched client selects this regional resource over EquipmentShop7.
        const string regional="itemshop/(r)equipmentshop7.shp";
        return _resources.OptionalText(regional) is null?original:regional;
    }
    private void PrepareSeriaExchange(string shop,HashSet<uint> supported)
    {
        var script=new GiftResourceScript(shop);
        if(script.Section("NPC")!="2"||script.Section("type")!="`[etc shop]`")
            throw new InvalidDataException("Seria regional shop binding differs");
        const string currency="show account common inventory item on itemshop";
        // The 110CN regional list is an ordinary shop when neither the exchange
        // product nor its currency panel is present. Still validate the list.
        if(_resources.BudgetPolicy.IsClient110&&!script.Fields.Any(field=>field.Name.Equals(currency,StringComparison.OrdinalIgnoreCase))
            &&!LocalPvfNpcShopCatalog.ParseProducts(shop,0,isClient110:true).Contains(LocalSeriaExchangeRules.Product))
            return;
        if(script.Section(currency)!="490709560")
            throw new InvalidDataException("Seria regional shop common currency differs");
        // Parse the full closed shop grammar before admitting the reviewed product.
        string ordinary=Regex.Replace(shop,@"(?ims)^\[show account common inventory item on itemshop\].*?^\[/show account common inventory item on itemshop\]\s*","");
        if(!LocalPvfNpcShopCatalog.ParseProducts(ordinary,0).Contains(LocalSeriaExchangeRules.Product))return;
        string productPath=_resources.Resolve("stackable",LocalSeriaExchangeRules.Product);
        string materialPath=_resources.Resolve("stackable",LocalSeriaExchangeRules.Material);
        string productText=_resources.Text(productPath),materialText=_resources.Text(materialPath);
        var product=new GiftResourceScript(productText);
        string[] known=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level",
            "icon","icon mark","stackable type","move wav","expiration date","stack limit","booster info","etc",
            "hide booster info","purchase limit","need material"];
        if(product.Fields.Any(f=>!known.Contains(f.Name.TrimStart('/'))))
            throw new InvalidDataException("Seria gift has unknown acquisition metadata");
        if(product.Section("purchase limit")!="`account` `daily` 1"||product.Section("need material")!="490709560 32"
            ||product.Section("stackable type")!="`[booster]` 0"||product.Section("attach type")!="`[account]`"
            ||(product.Section("expiration date") is not ("" or "`2030-10-14 06:00:00`"))
            ||product.Fields.Any(f=>Regex.IsMatch(f.Name,@"(?i)price|currency|exchange|buy|sell limit|daily purchase|reset daily")))
            throw new InvalidDataException("Seria gift price, quota or acquisition rules differ");
        var fullProduct=LocalPvfGiftItemTemplates.Parse(LocalSeriaExchangeRules.Product,false,productText,_resources.Hash(productPath));
        var fullMaterial=LocalPvfGiftItemTemplates.Parse(LocalSeriaExchangeRules.Material,false,materialText,_resources.Hash(materialPath));
        if(!fullMaterial.AccountCommonInventory)
            throw new InvalidDataException("Seria coin requires its account-common source");
        SeriaExchange=new(fullProduct,fullMaterial,32,1);
        supported.Add(fullProduct.TemplateId);supported.Add(fullMaterial.TemplateId);
    }
}
