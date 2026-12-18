using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<(uint Npc,uint Shop,uint Item),(byte Job,byte Level)> _expertOffers=[];
    private bool ExpertOfferAllowed(LocalCharacter character,uint npc,uint shop,uint item)
        =>!_expertOffers.TryGetValue((npc,shop,item),out var requirement)
            ||character.Gameplay.ExpertJob is {} expert&&expert.Job==requirement.Job&&expert.Level>=requirement.Level;

    private void PrepareExpertShop(uint npc,uint shop,string text,HashSet<uint> supported,
        Dictionary<uint,LocalItemTemplate> templates)
    {
        // Seon's 110CN shop has its own wire identity and its own PVF product list.
        if((npc,shop)!=(144u,64u)&&!(_resources.BudgetPolicy.IsClient110&&(npc,shop)==(100001878u,100000802u)))
            throw new InvalidDataException("Expert shop has no matching NPC role");
        var stock=new Dictionary<byte,HashSet<uint>>();
        foreach(var row in ExpertShopProducts(text,npc))
        {
            string source=_resources.Text(_resources.Resolve("stackable",row.Key));
            string skillText=CommerceResourceTexts.Section(source,"need skill");
            byte level=row.Value.Level;
            if(skillText.Trim().Length==0)
            {
                if(!stock.TryGetValue(row.Value.Job,out var materials))
                {
                    string name=row.Value.Job switch {2=>"alchemist",4=>"doll_controller",_=>"enchanter"};
                    var ids=GiftResourceScript.Integers(CommerceResourceTexts.Section(_resources.Text("character/expertjob/"+name+".exj"),"only sell items").Trim(),allowEmpty:true);
                    if(ids.Length%2!=0)throw new InvalidDataException("Incomplete expert material stock");
                    materials=ids.Where((_,index)=>index%2==1).ToHashSet();stock.Add(row.Value.Job,materials);
                }
                if(!materials.Contains(row.Key))throw new InvalidDataException("Expert shop item has no recipe or material stock qualification");
            }
            else
            {
                var skill=GiftResourceScript.Integers(skillText.Trim());
                uint expectedSkill=row.Value.Job switch {1=>191,2=>193,4=>192,_=>0};
                if(skill.Length!=2||skill[0]!=expectedSkill||skill[1] is <1 or >11)
                    throw new InvalidDataException("Expert shop recipe does not match its profession page");
                level=checked((byte)Math.Max(level,skill[1]));
            }
            var product=ReadNpcPurchase(row.Key,templates);
            _expertOffers.Add((npc,shop,row.Key),(row.Value.Job,level));
            for(byte combatJob=0;combatJob<17;combatJob++)_npc[(npc,shop,combatJob,row.Key)]=product;
            supported.Add(row.Key);
            foreach(var payment in product.Purchase!.Payments)supported.Add(payment.Template.TemplateId);
        }
    }

    // Both matched shops order the pages alchemist, enchanter, doll controller.
    // This is a separate closed grammar; ordinary shop categories stay unchanged.
    public static ImmutableDictionary<uint,(byte Job,byte Level)> ExpertShopProducts(string text)
        =>ExpertShopProducts(text,144);

    private static ImmutableDictionary<uint,(byte Job,byte Level)> ExpertShopProducts(string text,uint expectedNpc)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=["NPC","type","sell info","/sell info","use category","tab","/tab","use toggle","/use toggle",
            "expert job level","category entry","/category entry","id","item list","/item list","message"];
        if(script.Fields.Any(field=>!allowed.Contains(field.Name,StringComparer.OrdinalIgnoreCase))
            ||CommerceResourceTexts.Section(text,"type").Trim()!="`[expert shop]`"
            ||!GiftResourceScript.Integers(CommerceResourceTexts.Section(text,"NPC").Trim()).SequenceEqual(new[]{expectedNpc}))
            throw new InvalidDataException("Unsupported expert shop identity or conditions");
        string normalized=text.Replace("\r","");
        foreach(string tag in new[]{"sell info","tab","use toggle"})
            if(Regex.Matches(normalized,@"(?im)^\["+tag+@"\]\s*$").Count!=1
                ||Regex.Matches(normalized,@"(?im)^\[/"+tag+@"\]\s*$").Count!=1)
                throw new InvalidDataException("Expert shop scopes are incomplete or repeated");
        if(script.Fields.Where(field=>field.Name=="use category").Any(field=>field.Value.Trim()!="`expert job`"))
            throw new InvalidDataException("Expert shop selector is not a profession selector");
        var levels=GiftResourceScript.Integers(CommerceResourceTexts.Section(text,"expert job level").Trim());
        if(levels.Length!=1||levels[0] is <1 or >11)throw new InvalidDataException("Invalid expert shop minimum level");
        var entries=Regex.Matches(normalized,@"(?ims)^\[category entry\]\s*(.*?)^\[/category entry\]");
        if(entries.Count!=3||script.Fields.Count(field=>field.Name=="category entry")!=3
            ||script.Fields.Count(field=>field.Name=="/category entry")!=3
            ||script.Fields.Count(field=>field.Name=="item list")!=3||script.Fields.Count(field=>field.Name=="/item list")!=3)
            throw new InvalidDataException("Expert shop requires three complete profession pages");
        var result=ImmutableDictionary.CreateBuilder<uint,(byte Job,byte Level)>();var categories=new HashSet<uint>();
        foreach(Match entry in entries)
        {
            var ids=GiftResourceScript.Integers(CommerceResourceTexts.Section(entry.Groups[1].Value,"id").Trim());
            if(ids.Length!=1||ids[0]>2||!categories.Add(ids[0]))throw new InvalidDataException("Invalid expert shop category");
            byte job=ids[0] switch {0=>2,1=>1,_=>4};
            foreach(uint item in GiftResourceScript.Integers(CommerceResourceTexts.Block(entry.Groups[1].Value,"item list").Trim()))
                if(item==0||!result.TryAdd(item,(job,(byte)levels[0])))throw new InvalidDataException("Invalid or duplicate expert shop product");
        }
        return result.ToImmutable();
    }
}
