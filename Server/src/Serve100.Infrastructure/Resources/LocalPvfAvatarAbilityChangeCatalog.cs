using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Explicit source/owned-avatar roots. C451 execution reads immutable resource snapshots only.</summary>
public sealed class LocalPvfAvatarAbilityChangeCatalog : ILocalAvatarAbilityChangeCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private HashSet<uint> _attempted=[];
    private ImmutableDictionary<uint,LocalAvatarAbilityChangeDefinition> _sources=ImmutableDictionary<uint,LocalAvatarAbilityChangeDefinition>.Empty;
    private ImmutableDictionary<uint,LocalAvatarAbilityChangeTarget> _targets=ImmutableDictionary<uint,LocalAvatarAbilityChangeTarget>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private sealed record Selection(ImmutableHashSet<byte> Abilities,ImmutableDictionary<byte,ushort> Skills);
    private sealed record AbilityCases(ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>> Jobs,
        ImmutableDictionary<uint,Selection?> Selections);
    private AbilityCases? _cases;
    private const string InvalidSkill="Avatar skill choice has an invalid option or skill identity";
    public LocalPvfAvatarAbilityChangeCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalPvfAvatarAbilityChangeCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalPvfAvatarAbilityChangeCatalog Parse(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)=>new(new CommerceResourceTexts(texts,indices));
    public LocalAvatarAbilityChangeDefinition? GetSource(uint id)=>_sources.GetValueOrDefault(id);
    public LocalAvatarAbilityChangeTarget? GetTarget(uint id)=>_targets.GetValueOrDefault(id);
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_sources.Values.Select(x=>x.Source);
    public IReadOnlyDictionary<uint,string> UnavailableReasons=>_unavailable;
    private sealed record CachedAvatarAbilityChangeBatch(Dictionary<uint,LocalAvatarAbilityChangeDefinition> Sources,
        Dictionary<uint,LocalAvatarAbilityChangeTarget> Targets,Dictionary<uint,string> Unavailable);
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var attempted=new HashSet<uint>(_attempted);
            var stackables=_resources.OptionalIndex("stackable");var equipment=_resources.OptionalIndex("equipment");
            var pending=new List<uint>();
            foreach(uint id in roots.Distinct())
            {
                if(id is 0 or uint.MaxValue)throw new InvalidDataException("Avatar ability preparation root is invalid");
                if(attempted.Contains(id))continue;
                // The frozen item indices bound retained attempts; unrelated or
                // absent IDs cannot grow this cache or block valid saved assets.
                if(!stackables.ContainsKey(id)&&!equipment.ContainsKey(id))continue;
                attempted.Add(id);
                pending.Add(id);
            }
            if(pending.Count==0)return _sources.Count+_targets.Count;
            CachedAvatarAbilityChangeBatch ParsePending()
            {
                var foundSources=new Dictionary<uint,LocalAvatarAbilityChangeDefinition>();
                var foundTargets=new Dictionary<uint,LocalAvatarAbilityChangeTarget>();
                var foundUnavailable=new Dictionary<uint,string>();
                var cases=_cases;
                if(cases is null&&pending.Any(id=>equipment.ContainsKey((long)id)))
                    cases=_cases=IndexCases(_resources.Text("skill/abilitydatas.dat"));
                (uint Id,LocalAvatarAbilityChangeDefinition? Source,LocalAvatarAbilityChangeTarget? Target,string? Unavailable) ParseOne(uint id)
                {
                    LocalAvatarAbilityChangeDefinition? src=null;
                    LocalAvatarAbilityChangeTarget? tgt=null;
                    string? err=null;
                    if(stackables.GetValueOrDefault((long)id) is {} source)
                    {
                        string text=_resources.Text(source);
                        if(text.Contains("[avatar select ability change]",StringComparison.OrdinalIgnoreCase)
                            &&new GiftResourceScript(text).Fields.Any(f=>f.Name=="avatar select ability change"))
                            try{src=ParseSource(id,text,_resources.Hash(source));}
                            catch(InvalidDataException ex){err="Avatar ability source: "+ex.Message;}
                    }
                    if(equipment.GetValueOrDefault((long)id) is {} target)
                    {
                        string text=_resources.Text(target);
                        if(text.Contains("avatar",StringComparison.OrdinalIgnoreCase)
                            &&CommerceResourceTexts.Section(text,"equipment type").Contains("avatar",StringComparison.Ordinal))
                            try{tgt=ParseTarget(id,text,_resources.Hash(target),cases!);}
                            catch(InvalidDataException ex){err="Avatar ability target: "+ex.Message;}
                    }
                    return (id,src,tgt,err);
                }
                void Merge((uint Id,LocalAvatarAbilityChangeDefinition? Source,LocalAvatarAbilityChangeTarget? Target,string? Unavailable) row)
                {
                    if(row.Source is not null)foundSources[row.Id]=row.Source;
                    if(row.Target is not null)foundTargets[row.Id]=row.Target;
                    if(row.Unavailable is not null)foundUnavailable[row.Id]=row.Unavailable;
                }
                if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
                else foreach(uint id in pending)Merge(ParseOne(id));
                return new(foundSources,foundTargets,foundUnavailable);
            }
            var batch=pending.Count>1
                ?_resources.Cached("avatar-ability-change-v1",CommerceResourceTexts.KeyHash(pending),ParsePending,replaceCategory:pending.Count>=4096)
                :ParsePending();
            if(batch.Sources.Count>0)
            {
                var sources=_sources.ToBuilder();
                foreach(var (id,row) in batch.Sources)sources[id]=row;
                _sources=sources.ToImmutable();
            }
            if(batch.Targets.Count>0)
            {
                var targets=_targets.ToBuilder();
                foreach(var (id,row) in batch.Targets)targets[id]=row;
                _targets=targets.ToImmutable();
            }
            if(batch.Unavailable.Count>0)
            {
                var unavailable=_unavailable.ToBuilder();
                foreach(var (id,reason) in batch.Unavailable)unavailable[id]=reason;
                _unavailable=unavailable.ToImmutable();
            }
            _attempted=attempted;
            return _sources.Count+_targets.Count;
        }
    }

    public static LocalAvatarAbilityChangeDefinition ParseSource(uint id,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        string[] allowed=["name","explain","grade","rarity","usable job","attach type","minimum level","icon","field image",
            "stackable type","move wav","avatar select ability change","impossible contents","stack limit","need material"];
        foreach(var field in script.Fields)
            if(!allowed.Contains(field.Name.TrimStart('/'),StringComparer.Ordinal)
                ||field.Name.StartsWith('/')&&field.Name is not ("/usable job" or "/impossible contents" or "/need material"))
                throw new InvalidDataException("Unverified ability source field: "+field.Name);
        foreach(string name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        foreach(string block in new[]{"usable job","impossible contents","need material"})
            if(script.Fields.Count(f=>f.Name==block)!=script.Fields.Count(f=>f.Name=="/"+block)||script.Section("/"+block).Length!=0)
                throw new InvalidDataException("Incomplete avatar ability source block");
        var tuple=Regex.Match(script.Section("avatar select ability change"),@"^`\[all\]`\s+`\[all\]`\s+([0-4])\s+([01])$",RegexOptions.CultureInvariant);
        if(!tuple.Success||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("attach type")!="`[account]`"
            ||script.Section("impossible contents") is not ("" or "`gift`"))
            throw new InvalidDataException("Avatar ability source has unverified selection or attachment qualifiers");
        // AF044:052F1149 parses need material at resource+78;03B07EB0 copies
        // it to instance+358 and NPC purchase04A9B2A0 reads its pairs. C451
        // changes one owned avatar using one box, not another NPC acquisition.
        // Keep the complete source hash and validate the block without charging
        // its exchange price a second time when using the already-owned box.
        _=LocalPvfAvatarSourceAcquisition.RequireMetadata(script);
        var source=LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
        if(!LocalItemRules.ValidTemplate(source)||source.FirstBagSlot!=65||source.LastBagSlot!=120||!source.PvfGiftItem
            ||source.ResourceExpiration is not null||source.RelativeLifetimeSeconds!=0||source.DailyDeletion
            ||source.WeeklyDeletionDay is not null||source.InitialSealed||source.AccountAfterFirstTrade)
            throw new InvalidDataException("Avatar ability source acquisition proof is incomplete");
        // Period-only and template-list sources still require their own complete
        // use qualifications; NPC purchase metadata does not replace those rules.
        return new(source,byte.Parse(tuple.Groups[1].Value,CultureInfo.InvariantCulture),tuple.Groups[2].Value=="1");
    }

    // One entry per declared case in this catalog's bounded abilitydatas snapshot.
    // Structural errors still abort the batch. A bad skill only rejects its own targets.
    private static AbilityCases IndexCases(string abilityDatas)
    {
        var selections=ImmutableDictionary.CreateBuilder<uint,Selection?>();
        var jobs=LocalCashAvatarCatalog.ParseAbilityCases(abilityDatas,
            (key,body,choices)=>selections.Add(key,ParseSelection(body,choices)));
        return new(jobs,selections.ToImmutable());
    }

    public static LocalAvatarAbilityChangeTarget ParseTarget(uint id,string definition,string hash,string abilityDatas)
        =>ParseTarget(id,definition,hash,IndexCases(abilityDatas));
    private static LocalAvatarAbilityChangeTarget ParseTarget(uint id,string definition,string hash,AbilityCases cases)
    {
        var script=new GiftResourceScript(definition);
        string[] slots=["hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar",
            "waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"];
        string type=script.Section("equipment type");
        if(!slots.Any(slot=>type=="`["+slot+"]`"||type=="`["+slot+"]` 0")||id is 0 or uint.MaxValue
            ||hash.Length!=64||!hash.All(Uri.IsHexDigit)
            ||!byte.TryParse(script.Section("grade"),NumberStyles.None,CultureInfo.InvariantCulture,out byte grade)||grade>4)
            throw new InvalidDataException("Avatar ability target type, grade or identity is invalid");
        bool declared=script.Fields.Any(f=>f.Name is "avatar select ability" or "ability case index");
        if(!declared)throw new InvalidDataException("Avatar has no selectable ability table");
        var choices=LocalCashAvatarCatalog.ParseSelectedAbilities(definition,script.Fields,cases.Jobs,out var key);
        var selection=key is uint shared ? cases.Selections[shared]
            : ParseSelection(script.Fields.Last(f=>f.Name=="avatar select ability").Value,choices);
        if(selection is null)throw new InvalidDataException(InvalidSkill);
        return new(id,hash,grade,selection.Abilities){Jobs=choices,Skills=selection.Skills};
    }
    private static Selection? ParseSelection(string selected,ImmutableDictionary<byte,ushort> choices)
    {
        // Native0387A6CF distinguishes type43 and0387A6E8 checks the local
        // player's skill through virtual+1B38. Preserve the exact option->skill
        // mapping; Game checks prepared class / advancement availability rather
        // than allocated points. This never trains or grants a skill rank.
        var skills=ImmutableDictionary.CreateBuilder<byte,ushort>();
        foreach(Match match in Regex.Matches(selected,@"(\d+)\s+`\[SKILL_LEVEL\]`\s+`\[[^\]]+\]`\s+(-?\d+(?:\.\d+)?)\s+\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            if(!byte.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte option)
                ||!ushort.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort skill)||skill is 0 or >=512
                ||!choices.ContainsKey(option)||!skills.TryAdd(option,skill))
                return null;
        }
        return new(choices.Keys.ToImmutableHashSet(),skills.ToImmutable());
    }
}
