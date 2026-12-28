using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen direct EXP definitions reached by the existing item preparation roots.</summary>
public sealed class LocalExperienceItemResources : ILocalExperienceItemCatalog
{
    private ImmutableDictionary<uint,LocalExperienceItemDefinition> _definitions=ImmutableDictionary<uint,LocalExperienceItemDefinition>.Empty;
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];
    private static readonly HashSet<string> Allowed=new(StringComparer.Ordinal)
    {
        "name","name2","explain","basic explain","flavor text","grade","rarity","usable job","attach type","minimum level",
        "maximum level","icon","icon mark","field image","weight","price","value","stackable type","item group name","move wav",
        "use wav","stack limit","increase status type","impossible jobs","item category","impossible contents","expiration date",
        "usable period","daily delete item","weekly delete item","cool time","cooltime group","action usable place","display exp up info",
        "need material","purchase limit"
    };
    public LocalExperienceItemDefinition? GetExperienceItem(uint template)=>_definitions.GetValueOrDefault(template);
    public bool Prepare(LocalItemTemplate template,string text,bool isClient110=false)
    {
        bool nativeExpBook=LocalExperienceBookResources.IsBook(template.TemplateId);
        bool nativeSkillBook=isClient110&&LocalExperienceBookResources.IsSkillBook(template.TemplateId);
        if(!nativeExpBook&&!nativeSkillBook&&!text.Contains("[increase status type]",StringComparison.Ordinal))return false;
        LocalExperienceItemDefinition parsed;
        try
        {
            parsed=nativeExpBook?LocalExperienceBookResources.Parse(template,text,isClient110)
                :nativeSkillBook?LocalExperienceBookResources.ParseSkillBook(template,text)
                :isClient110&&LocalExperienceBookResources.IsMasteryCapsule(text)
                    ?LocalExperienceBookResources.ParseMasteryCapsule(template,text):Parse(template,text,isClient110);
        }
        catch(InvalidDataException){return false;}
        _definitions=_definitions.SetItem(template.TemplateId,parsed);return true;
    }
    public static LocalExperienceItemDefinition Parse(LocalItemTemplate template,string text,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        foreach(var field in script.Fields)
            if(!Allowed.Contains(field.Name.TrimStart('/'))
                &&!(isClient110&&field.Name is "icon marks" or "/icon marks" or "fatiguetime monthly delete" or "usable expired item"))
                throw new InvalidDataException("Experience item has unsupported effects or qualifications: "+field.Name);
        foreach(string field in new[]{"increase status type","usable job","impossible jobs","impossible contents","item category","action usable place","need material","purchase limit"})
        {
            if(isClient110&&field=="impossible contents")continue;
            int opens=script.Fields.Count(f=>f.Name==field),closes=script.Fields.Count(f=>f.Name=="/"+field);
            if(opens!=closes||opens>1||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Experience item block is incomplete or repeated: "+field);
        }
        // Recognize the resource flag without changing the runtime deadline policy.
        if(isClient110&&script.Section("usable expired item").Length!=0)
            throw new InvalidDataException("Experience item expiry flag must be empty");
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("item group name") is not ("" or "`potion`"))
            throw new InvalidDataException("Experience item requires the verified ordinary etc core");
        var acquired=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(template.TemplateId,false,text,template.ResourceHash,isClient110:isClient110);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Experience item differs from its complete acquisition template");
        var match=Regex.Match(script.Section("increase status type"),@"^`\[(expUp|expUpByPercent|expUpByTable)\]`\s+(\d+(?:\s+\d+)*)$");
        if(!match.Success)throw new InvalidDataException("Experience item has no verified direct EXP effect");
        uint[] values=GiftResourceScript.Integers(match.Groups[2].Value);
        if(values.Any(n=>n==0||n>int.MaxValue))throw new InvalidDataException("Experience effect requires positive native I32 parameters");
        LocalExperienceItemKind kind=match.Groups[1].Value switch
        {"expUp"=>LocalExperienceItemKind.Fixed,"expUpByPercent"=>LocalExperienceItemKind.Percent,_=>LocalExperienceItemKind.Table};
        uint maxLevelCap=isClient110?110u:100u;
        var bands=ImmutableArray<LocalExperienceBand>.Empty;
        if(kind==LocalExperienceItemKind.Table)
        {
            if(values.Length%3!=0||values.Length>330)throw new InvalidDataException("Experience level table is incomplete or too large");
            var rows=ImmutableArray.CreateBuilder<LocalExperienceBand>();uint last=0;
            for(int i=0;i<values.Length;i+=3)
            {
                if(values[i]<=last||values[i]>values[i+1]||values[i+1]>maxLevelCap)
                    throw new InvalidDataException("Experience level table is invalid or overlapping");
                rows.Add(new((byte)values[i],(byte)values[i+1],values[i+2]));last=values[i+1];
            }
            bands=rows.ToImmutable();
        }
        else if(values.Length!=1)throw new InvalidDataException("Experience scalar effect has extra arguments");
        uint Number(string name,uint fallback,uint maximum=uint.MaxValue)
        {
            string value=script.Section(name);
            if(!script.Fields.Any(f=>f.Name==name))return fallback;
            return uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=maximum
                ?n:throw new InvalidDataException("Invalid experience item scalar: "+name);
        }
        uint minimum=Number("minimum level",1,maxLevelCap),maximum=Number("maximum level",isClient110?109u:99u,maxLevelCap);
        if(minimum!=template.MinimumLevel||minimum==0||maximum<minimum)
            throw new InvalidDataException("Experience item level qualification is inconsistent");
        if(Number("display exp up info",0,1)>1)throw new InvalidDataException("Invalid EXP display flag");
        var places=Tags(script.Section("action usable place"),true);
        if(places.Any(p=>p is not ("village" or "seria room" or "dungeon")))
            throw new InvalidDataException("Experience item has an unsupported scene restriction");
        // This server creates ordinary characters only; hardcore is not an enabled mode.
        var contents=isClient110?Client110ImpossibleContents(script):Tags(script.Section("impossible contents"),false);
        if(contents.Any(p=>p is not ("hardcore mode" or "gift" or "ban redeemitem" or "charac cargo")))
            throw new InvalidDataException("Experience item has an unsupported content restriction");
        if(Tags(script.Section("item category"),false).Any(p=>p!="event"))
            throw new InvalidDataException("Experience item has an unsupported category restriction");
        // Native resource +78 is read by the purchase price calculation, not C44 consumption.
        // Validate its shape without charging that purchase cost again on use.
        if(script.Fields.Any(f=>f.Name=="need material"))
        {
            uint[] cost=GiftResourceScript.Integers(script.Section("need material"));
            if(cost.Length==0||cost.Length%2!=0||cost.Any(n=>n is 0 or >int.MaxValue))
                throw new InvalidDataException("Experience item purchase material metadata is malformed");
        }
        string purchase=script.Section("purchase limit");
        if(script.Fields.Any(f=>f.Name=="purchase limit")&&!Regex.IsMatch(purchase,@"^`account` `weekly` [1-9]\d*$")
            &&!(isClient110&&Regex.IsMatch(purchase,@"^`character` `monthly` [1-9]\d*$")))
            throw new InvalidDataException("Experience item purchase limit metadata is unsupported");
        ushort denied=0;
        foreach(string job in Tags(script.Section("impossible jobs"),false))
        {
            int index=Array.IndexOf(Jobs,job);if(index<0){if(isClient110)continue;throw new InvalidDataException("Unknown prohibited experience item profession");}
            denied|=(ushort)(1<<index);
        }
        return new(template,kind,kind==LocalExperienceItemKind.Table?0:values[0],bands,(byte)maximum,
            Number("cool time",0,int.MaxValue),script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null,places)
        {ImpossibleJobs=denied};
    }
    private static IEnumerable<string> Client110ImpossibleContents(GiftResourceScript script)
    {
        const string opening="impossible contents",closing="/impossible contents";
        for(int index=0;index<script.Fields.Count;index++)
        {
            var field=script.Fields[index];
            if(field.Name is not (opening or closing))continue;
            if(field.Name!=opening||++index==script.Fields.Count||script.Fields[index].Name!=closing
                ||script.Fields[index].Value.Length!=0)
                throw new InvalidDataException("Experience item content restriction block is incomplete or nested");
            foreach(string tag in Tags(field.Value,false))yield return tag;
        }
    }

    private static ImmutableArray<string> Tags(string text,bool bracketed)
    {
        if(text.Length==0)return [];
        var matches=Regex.Matches(text,bracketed?@"\G\s*`\[([^\]]+)\]`\s*":@"\G\s*`([^`]+)`\s*");
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=text.Length)
            throw new InvalidDataException("Experience item tag list is malformed");
        var values=matches.Select(m=>m.Groups[1].Value).ToImmutableArray();
        if(values.Distinct().Count()!=values.Length)throw new InvalidDataException("Experience item repeats a restriction");
        return values;
    }
}
