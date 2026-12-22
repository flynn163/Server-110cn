using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>The matched personal-cargo display products are immediate cash services, never acquired source items.</summary>
public static class LocalCashCargoCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"item etc");
        if(string.IsNullOrWhiteSpace(block))return [];
        bool isClient110=resources.BudgetPolicy.IsClient110;
        var definitions=new Dictionary<uint,string>();
        foreach(var stage in isClient110?LocalCashCargoRules.Client110Stages.Concat(LocalCashCargoRules.ExtendedStages):LocalCashCargoRules.Stages)
            if(Regex.IsMatch(block,@"\b"+stage.Commodity.ToString(CultureInfo.InvariantCulture)+@"\b"))
                definitions.Add(stage.TemplateId,resources.Text(resources.Resolve("stackable",stage.TemplateId)));
        return Parse(script,definitions,resources.Text("etc/chn_cerashop_multibonus.etc"),resources.Text("etc/chn_coupon.etc"),isClient110);
    }

    public static ImmutableArray<LocalCashOffer> Parse(string script,IReadOnlyDictionary<uint,string> definitions,
        string bonuses="",string coupons="",bool includeExtendedStages=false)
    {
        string block=CommerceResourceTexts.Block(script,"item etc");
        if(string.IsNullOrWhiteSpace(block))return [];
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[end..]))throw new InvalidDataException("Cash cargo row grammar is unsupported");
        double[] restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item")),
            discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list")),
            points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")),
            couponRows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(coupons,"coupon")),
            bonusNumbers=CommerceResourceTexts.Numbers(bonuses);
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || couponRows.Length%3!=0)
            throw new InvalidDataException("Cash cargo supplemental policy grammar is unsupported");
        var seen=new HashSet<uint>();var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(Match row in rows)
        {
            uint commodity=Number(row,1);if(!seen.Add(commodity))throw new InvalidDataException("Cash cargo commodity is duplicated");
            bool extended=false;
            var stage=(includeExtendedStages?LocalCashCargoRules.Client110Stages:LocalCashCargoRules.Stages).FirstOrDefault(stage=>stage.Commodity==commodity);
            if(stage is null&&includeExtendedStages)
            {
                stage=LocalCashCargoRules.ExtendedStages.FirstOrDefault(stage=>stage.Commodity==commodity);
                extended=stage is not null;
            }
            if(stage is null)continue;
            uint template=Number(row,2),count=Number(row,3),price=Number(row,6);
            if(template!=stage.TemplateId || count!=1 || Number(row,4)!=0 || Number(row,5)!=0 || price is 0 or >int.MaxValue
                || Number(row,7)!=0 || Number(row,8)!=0 || points.Contains(template) || bonusNumbers.Contains(commodity)
                || Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || Enumerable.Range(0,couponRows.Length/3).Any(i=>couponRows[i*3+2]==commodity))
                throw new InvalidDataException("Cash cargo service has unsupported identity price currency quantity flags or supplemental policy");
            if(!definitions.TryGetValue(template,out string? definition))throw new InvalidDataException("Cash cargo display template is absent");
            RequireTemplate(definition);
            result.Add(extended
                ?new(commodity,template,1,price){TargetExtendedPersonalCargoCapacity=stage.Capacity}
                :new(commodity,template,1,price){TargetPersonalCargoCapacity=stage.Capacity});
        }
        return result.ToImmutable();
    }

    private static void RequireTemplate(string definition)
    {
        var script=new GiftResourceScript(definition);
        if(script.Section("stackable type")!="`[etc]` 0" || script.Section("attach type")!="`[trade]`"
            || script.Section("usable job")!="`[all]`" || script.Section("minimum level")!="1"
            || script.Section("impossible contents")!="`gift`" || script.Section("grade")!="1" || script.Section("rarity")!="2")
            throw new InvalidDataException("Cash cargo display template eligibility is unsupported");
        string[] allowed=["name","explain","grade","rarity","usable job","attach type","minimum level","icon","stackable type","move wav","impossible contents"];
        if(script.Fields.Any(field=>!field.Name.StartsWith('/') && !allowed.Contains(field.Name,StringComparer.Ordinal)))
            throw new InvalidDataException("Cash cargo display template has unsupported additional metadata");
    }

    private static uint Number(Match row,int group)=>uint.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
        ?value:throw new InvalidDataException("Cash cargo integer exceeds its native range");
}
