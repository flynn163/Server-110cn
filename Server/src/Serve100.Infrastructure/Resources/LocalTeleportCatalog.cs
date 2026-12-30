using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalTeleportCatalog : ILocalTeleportCatalog
{
    private ImmutableDictionary<uint,LocalTeleportDefinition> _definitions=ImmutableDictionary<uint,LocalTeleportDefinition>.Empty;
    private readonly ImmutableArray<LocalTownPoint> _destinations=[];
    private readonly string _destinationHash="";
    public string? UnavailableReason {get;}
    public LocalPrivilegeTeleportDefinition? Privilege {get;}
    public string? PrivilegeUnavailableReason {get;}
    public LocalTeleportCatalog(PvfResourceProvider provider)
    {
        try
        {
            var texts=new CommerceResourceTexts(provider);
            const string destinations="etc/seriaroom/seriaroomwarpinfo.etc";
            _destinations=ParseDestinations(texts.Text(destinations));
            _destinationHash=texts.Hash(destinations);
        }
        catch(Exception e) when(e is InvalidDataException or IOException or KeyNotFoundException or OverflowException or FormatException)
        {UnavailableReason=e.Message;}
        if(!_destinations.IsDefaultOrEmpty)PrepareAuraResources(provider);
        if(provider.BudgetPolicy.IsClient110&&!_destinations.IsDefaultOrEmpty)
        {
            try
            {
                var script=new GiftResourceScript(provider.ReadText("etc/chn_privilegeservice.etc",65536));
                if(script.Fields.Count(f=>f.Name=="teleport cooltime")!=1
                    ||!uint.TryParse(script.Section("teleport cooltime"),NumberStyles.None,CultureInfo.InvariantCulture,out uint seconds)
                    ||seconds is 0 or >int.MaxValue/1000)
                    throw new InvalidDataException("Invalid privilege teleport cooldown");
                Privilege=new(seconds*1000,_destinations);
            }
            catch(Exception e) when(e is InvalidDataException or IOException or KeyNotFoundException or OverflowException or FormatException)
            {PrivilegeUnavailableReason=e.Message;}
        }
    }
    public LocalTeleportCatalog(string destinations,string hash)
    {_destinations=ParseDestinations(destinations);_destinationHash=hash;}
    public LocalTeleportDefinition? Get(uint id)=>_definitions.GetValueOrDefault(id);
    // Called by the existing resource preparation path, never by Get or the transaction owner.
    public void Prepare(LocalItemTemplate template,string text)
    {
        if(_destinations.IsDefaultOrEmpty||!text.Contains("[teleport potion]",StringComparison.Ordinal))return;
        try{_definitions=_definitions.SetItem(template.TemplateId,Parse(template,text,_destinations,_destinationHash));}
        catch(InvalidDataException){/* Acquiring an item does not authorize an unsupported use action. */}
    }
    public static LocalTeleportDefinition Parse(LocalItemTemplate template,string text,ImmutableArray<LocalTownPoint> destinations,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level","weight","cool time",
            "icon","icon mark","icon marks","field image","stackable type","item group name","move wav","string data","int data","expert type","stack limit",
            "expiration date","usable period","daily delete item","weekly delete item","price","action usable place","impossible contents","need material",
            "purchase limit","daily purchase limit","item category","reset daily purchase item"];
        if(script.Section("stackable type")!="`[teleport potion]` 0"
            ||script.Fields.Any(f=>!fields.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Section("price") is {Length:>0} price && (!uint.TryParse(price,NumberStyles.None,CultureInfo.InvariantCulture,out uint amount)||amount>int.MaxValue)
            ||!uint.TryParse(script.Section("cool time"),NumberStyles.None,CultureInfo.InvariantCulture,out uint cooldown)||cooldown>int.MaxValue)
            throw new InvalidDataException("Teleport type, attributes or cooldown are unsupported");
        // Use the strict ordinary parser for level/job eligibility; GM's permissive acquisition fallback is not a use permission.
        var eligibility=LocalPvfItemTemplates.Parse(template.TemplateId,false,
            "[stackable type]\n`[waste]` 0\n[minimum level]\n"+script.Section("minimum level")+"\n[usable job]\n"+script.Section("usable job")+"\n",template.ResourceHash);
        var acquired=LocalPvfItemTemplates.ParseGm(template.TemplateId,false,text,template.ResourceHash);
        if(acquired is null||!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired)
            ||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.MinimumLevel!=eligibility.MinimumLevel||template.UsableJobs!=eligibility.UsableJobs
            ||destinations.IsDefaultOrEmpty||hash.Length!=64||!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Teleport definition differs from its acquisition identity or destinations");
        return new(template,cooldown,destinations,hash);
    }
    public static ImmutableArray<LocalTownPoint> ParseDestinations(string text)
    {
        var script=new GiftResourceScript(text);var rows=script.Fields.Where(f=>f.Name=="warp town").ToArray();
        if(rows.Length is <1 or >256)throw new InvalidDataException("Teleport destinations are missing or exceed their bounded capacity");
        var points=rows.Select(row=>
        {
            uint[] n=GiftResourceScript.Integers(row.Value);
            if(n.Length!=4||n[0]>255||n[1]>255||n[2]>short.MaxValue||n[3]>short.MaxValue)
                throw new InvalidDataException("Teleport destination tuple is invalid");
            return new LocalTownPoint((ushort)n[0],(ushort)n[1],(ushort)n[2],(ushort)n[3],5);
        }).ToImmutableArray();
        if(points.DistinctBy(p=>(p.Town,p.Area)).Count()!=points.Length)throw new InvalidDataException("Teleport destination is ambiguous");
        return points;
    }
}
