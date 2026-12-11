using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    // GM acquisition is independent of whether an item's later use action is implemented.
    // Ordinary gameplay still uses its own qualified catalogs. Get never reads resources.
    private ImmutableDictionary<uint,LocalItemTemplate> _gmItems=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private long _gmItemBytes;
    public LocalItemTemplate? GetGm(uint id)=>_gmItems.GetValueOrDefault(id)??Get(id);
    public void PrepareGm(uint id)
    {
        if(_gmItems.ContainsKey(id))return;
        lock(_gate)
        {
            if(_gmItems.ContainsKey(id))return;
            string? path=_resources.TryResolve("equipment",id);bool equipment=path is not null;
            path??=_resources.Resolve("stackable",id);
            string definition=_resources.Text(path),hash=_resources.Hash(path);
            var tokens=HasQualificationField(definition)?_resources.WeaponRequirementTokens(path):null;
            var parsed=ParseGm(id,equipment,definition,hash,tokens);
            if(parsed is null)return; // Special equipment has its independent core/detail factory.
            var template=WithOzmaFilmVariants(parsed);
            int bytes=JsonSerializer.SerializeToUtf8Bytes(template).Length;
            if(_gmItems.Count>=32768||_gmItemBytes+bytes>16*1024*1024)throw new InvalidDataException("GM acquisition catalog exceeds its prepared item budget");
            if(Get(id) is null)RegisterGiftTemplates([template]);
            Teleports.Prepare(template,definition);
            _gmItems=_gmItems.SetItem(id,template);_gmItemBytes+=bytes;
        }
    }

    public static LocalItemTemplate? ParseGm(uint id,bool equipment,string definition,string hash,
        IReadOnlyList<LocalItemRequirementToken>? tokens=null)
    {
        definition=NormalizeGmFields(definition);
        var script=new GiftResourceScript(definition);
        if(equipment&&(Regex.IsMatch(script.Section("equipment type"),@"^`\[(?:[^\]]+ avatar|creature|artifact (?:red|blue|green)|odd)\]`(?:\s+\d+)?$")
            ||script.Section("equipment type")=="`[talisman]` 16"))return null;
        if(!equipment&&(script.Section("stackable type")=="`[rune]` 0"
            ||Regex.IsMatch(script.Section("stackable type"),@"^`\[compass\]`(?:\s+\d+)?$",RegexOptions.IgnoreCase)))return null;
        try
        {
            var giftParsed=LocalPvfGiftItemTemplates.Parse(id,equipment,definition,hash,tokens);
            if(!equipment&&script.Section("stackable type").StartsWith("`[usable cera package]`",StringComparison.OrdinalIgnoreCase))
                giftParsed=giftParsed with {PvfGiftItem=false,CashPackage=true};
            return giftParsed;
        }
        catch(InvalidDataException){/* Use-action fields cannot disqualify an intact source instance. */}
        if(!equipment&&id is 0 or 1 or 2)
            throw new InvalidDataException("Virtual balances require their wallet owner");
        if(script.Fields.Any(f=>f.Name=="usable period after unsealing"))
            throw new InvalidDataException("GM acquisition needs the deferred unsealing lifetime owner");
        string titleExpiry=script.Section("title expiry date");
        if(titleExpiry.Length!=0&&!Regex.IsMatch(titleExpiry,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$"))
            throw new InvalidDataException("GM title expiration grammar is unsupported");
        if(titleExpiry.Length!=0||script.Fields.Any(f=>f.Name is "expiration date" or "fatiguetime monthly delete" or "monthly delete"))
            LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        string type=script.Section(equipment?"equipment type":"stackable type");
        var match=Regex.Match(type,@"^`\[([^\]]+)\]`(?:\s+\d+)*$");
        if(!match.Success)throw new InvalidDataException("GM item has no valid resource classification");
        string label=match.Groups[1].Value;
        string storage=label switch
        {
            "material" or "material instant item"=>"material",
            "material expert job"=>"material expert job",
            "quest"=>"quest",
            _=>"waste"
        };
        var plain=new StringBuilder();
        void Field(string name,string value)=>plain.Append('[').Append(name).Append("]\n").Append(value).Append('\n');
        Field("minimum level",script.Section("minimum level") is "" or "0"?"1":script.Section("minimum level"));
        string jobs=script.Section("usable job") is ""?"`[all]`":script.Section("usable job");
        if(!equipment)
        {
            try{_ = Parse(3,false,"[stackable type]\n`[material]` 0\n[usable job]\n"+jobs+"\n",hash);}
            catch(InvalidDataException){jobs="`[all]`";} // Malformed use-only job labels do not block administrative storage.
        }
        Field("usable job",jobs);
        Field("/usable job","");
        Field(equipment?"equipment type":"stackable type",equipment?type:$"`[{storage}]` 0");
        if(titleExpiry.Length!=0)Field("expiration date",titleExpiry);
        // These are creation facts. Effect payloads, package contents and UI previews
        // remain in the original PVF and do not become newly authorized use effects.
        foreach(string name in new[]{"durability","stack limit","attach type","trade limit","trade limit max",
            "expiration date","usable period","daily delete item","weekly delete item","fatiguetime monthly delete"})
            foreach(var field in script.Fields.Where(f=>f.Name==name))
            {
                if(name=="trade limit"&&script.Section("attach type")=="`[account]`")continue;
                if(name=="usable period"&&Regex.IsMatch(field.Value,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$"))Field("expiration date",field.Value);
                else Field(name,field.Value=="`[trade limit] 1`"?"`[trade limit]`":field.Value);
            }
        if(equipment&&HasQualificationField(definition))
        {
            Field("required job skill",script.Section("required job skill"));Field("/required job skill","");
        }
        var result=LocalPvfGiftItemTemplates.Parse(id,equipment,plain.ToString(),hash,tokens) with
        {
            PvfGiftItem=equipment||label!="usable cera package",
            CashPackage=!equipment&&label=="usable cera package"
        };
        if(!equipment&&label=="avatar emblem")result=result with {FirstBagSlot=289,LastBagSlot=360};
        if(!equipment&&label is "feed" or "creature" or "creature expitem")
            result=result with {PetConsumable=true,FirstBagSlot=216,LastBagSlot=271};
        if(script.Fields.Any(f=>f.Name=="stack in account common item inventory"))
            result=result with {AccountCommonInventory=true};
        result=LocalPvfGiftItemTemplates.AccountMaterialInventory(result,script);
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("GM acquisition template is invalid");
        return result;
    }
    internal static string NormalizeGmFields(string definition)
    {
        definition=definition.Replace("\r","");var script=new GiftResourceScript(definition);
        var scalars=new HashSet<string>{"equipment type","stackable type","minimum level","usable job","durability","stack limit",
            "attach type","trade limit","trade limit max","usable period","expiration date","daily delete item","weekly delete item","value"};
        var redundant=script.Fields.Where(f=>scalars.Contains(f.Name)).GroupBy(f=>f.Name)
            .Where(g=>g.Count()>1&&g.Select(f=>f.Value).Distinct(StringComparer.Ordinal).Count()==1)
            .SelectMany(g=>g.SkipLast(1)).OrderByDescending(f=>f.Start);
        foreach(var field in redundant)definition=definition.Remove(field.Start,field.End-field.Start);
        return definition;
    }
}
