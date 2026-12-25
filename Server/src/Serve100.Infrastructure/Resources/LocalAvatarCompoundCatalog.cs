using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalAvatarCompoundCatalog:ILocalAvatarCompoundCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private readonly Dictionary<uint,LocalItemTemplate> _sources=[];
    private readonly Dictionary<uint,LocalAvatarCompoundInput> _inputs=[];
    private readonly Dictionary<(byte,ushort),LocalAvatarCompoundPool> _pools=[];
    private readonly Dictionary<(byte,ushort),LocalAvatarCompoundPool> _memoryPools=[];
    private readonly HashSet<byte> _prepared=[];
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _abilities;
    private static readonly (string Section,ushort Part)[] Parts=[("hat",0),("hair",1),("face",2),("coat",3),("pants",4),("shoes",5),("neck",6),("belt",7)];
    public LocalAvatarCompoundCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalAvatarCompoundCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalAvatarCompoundCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
        =>new(new CommerceResourceTexts(texts,indices));
    public LocalItemTemplate? Source(uint id){lock(_gate)return _sources.GetValueOrDefault(id);}
    public LocalAvatarCompoundInput? Input(uint id){lock(_gate)return _inputs.GetValueOrDefault(id);}
    public LocalAvatarCompoundPool? Pool(byte job,ushort part){lock(_gate)return _pools.GetValueOrDefault((job,part));}
    public LocalAvatarCompoundPool? Pool(byte job,ushort part,uint source){lock(_gate)return (source==2683630?_memoryPools:_pools).GetValueOrDefault((job,part));}
    public void PrepareMemory(byte job)
    {
        Prepare(job,[]);
        lock(_gate)
        {
            if(_memoryPools.ContainsKey((job,0)))return;
            const uint source=2683630;
            string sourcePath=_resources.Resolve("stackable",source),sourceText=_resources.Text(sourcePath);
            if(new GiftResourceScript(sourceText).Section("stackable type")!="`[etc]` 0")throw new InvalidDataException("Memory cube source type differs");
            string root=_resources.Text("etc/chn_compound/compoundavatar.etc");
            var paths=Regex.Matches(root,@"(\d+)\s+`([^`]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var row=paths.Cast<Match>().SingleOrDefault(x=>uint.Parse(x.Groups[1].Value,CultureInfo.InvariantCulture)==job+1)
                ??throw new InvalidDataException("Memory cube job is absent");
            string definition=_resources.Text("etc/chn_compound/"+row.Groups[2].Value.ToLowerInvariant());
            if(!GiftResourceScript.Integers(CommerceResourceTexts.Block(definition,"material").Trim()).SequenceEqual(new uint[]{1,source,1}))
                throw new InvalidDataException("Memory cube source material table differs");
            var pools=new Dictionary<(byte,ushort),LocalAvatarCompoundPool>();
            foreach(var part in Parts)
            {
                uint[] values=GiftResourceScript.Integers(CommerceResourceTexts.Block(definition,part.Section+" avatar").Trim());
                if(values.Length<5||(values.Length-1)%2!=0||values[0] is <1 or >16||values[0]>=(values.Length-1)/2)
                    throw new InvalidDataException("Memory cube candidate pairs are invalid");
                var rare=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();var ordinary=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();
                var weights=ImmutableArray.CreateBuilder<uint>();var ids=new HashSet<uint>();
                for(int i=1;i<values.Length;i+=2)
                {
                    uint id=values[i];if(!ids.Add(id)||values[i+1]==0)throw new InvalidDataException("Memory cube repeats or has zero candidate weight");
                    string path=_resources.Resolve("equipment",id);
                    var product=LocalPvfGiftSpecialResources.Parse(id,_resources.Text(path),_resources.Hash(path),3,cases:_abilities);
                    if(product.Template.Kind!=LocalSpecialItemKind.Avatar||product.Template.WornSlot!=part.Part||!LocalItemRules.PermitsJob(product.Template.UsableJobs,job)
                        ||product.ResourcePeriod!=0||product.Template.ResourceExpiration is not null)
                        throw new InvalidDataException("Memory cube output part, job or lifetime differs");
                    var box=new LocalAvatarBoxProduct(product.Template,product.Abilities){Model=3,AttachType=product.AttachType};
                    if(i<=values[0]*2){rare.Add(box);weights.Add(values[i+1]);}
                    else {if(values[i+1]!=1000)throw new InvalidDataException("Memory cube ordinary style weights differ");ordinary.Add(box);}
                }
                uint Rate(string section)
                {
                    var rate=Regex.Match(CommerceResourceTexts.Block(definition,section),"`"+part.Section+@"`\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                    if(!rate.Success)throw new InvalidDataException("Memory cube part probability is absent");
                    return uint.Parse(rate.Groups[1].Value,CultureInfo.InvariantCulture);
                }
                var pool=new LocalAvatarCompoundPool(Rate("rare rate"),Rate("upper rare rate"),rare.ToImmutable(),weights.ToImmutable(),ordinary.ToImmutable()){Memory=true};
                _=LocalAvatarCompoundRules.Rates(pool,0,0);pools.Add((job,part.Part),pool);
            }
            _sources[source]=LocalPvfGiftItemTemplates.Parse(source,false,sourceText,_resources.Hash(sourcePath));
            foreach(var pool in pools)_memoryPools.Add(pool.Key,pool.Value);
        }
    }
    // Preparation is outside the owner and SQLite transaction. Publish a complete job's definitions together.
    public void Prepare(byte job,IEnumerable<uint> inputs)
    {
        lock(_gate)
        {
            if(job>16)throw new InvalidDataException("Compound job is invalid");
            foreach(uint id in inputs.Distinct())PrepareInput(id);
            if(_prepared.Contains(job))return;
            _abilities??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
            foreach(uint id in new uint[]{21,899,490704046,490709241,10007495})
            {
                string? path=_resources.TryResolve("stackable",id);
                if(path is null){if(id is 490709241 or 10007495)continue;throw new InvalidDataException("Compound material is not indexed");}
                string text=_resources.Text(path);
                var script=new GiftResourceScript(text);
                if(script.Section("stackable type")!="`[etc]` 0"||(id is 490704046 or 490709241 or 10007495)&&script.Section("action type")!="`[bind cube]` 5")
                    throw new InvalidDataException("Compound source differs from the matched native family");
                _sources[id]=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
            }
            string root=_resources.Text("etc/compoundavatar.etc");
            var paths=Regex.Matches(root,@"(\d+)\s+`([^`]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var pathRow=paths.Cast<Match>().SingleOrDefault(x=>uint.Parse(x.Groups[1].Value,CultureInfo.InvariantCulture)==job+1)
                ??throw new InvalidDataException("Compound job resource is absent");
            string definition=_resources.Text("etc/"+pathRow.Groups[2].Value.ToLowerInvariant());
            var result=new Dictionary<(byte,ushort),LocalAvatarCompoundPool>();
            foreach(var part in Parts)
            {
                uint[] values=GiftResourceScript.Integers(CommerceResourceTexts.Block(definition,part.Section+" avatar").Trim());
                if(values.Length<9||values.Length>2049||values[0]!=3||(values.Length-1)%2!=0)
                    throw new InvalidDataException("Compound output table requires three rare categories and complete bounded pairs");
                var rare=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();var ordinary=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();
                var weights=ImmutableArray.CreateBuilder<uint>();var ids=new HashSet<uint>();
                for(int i=1;i<values.Length;i+=2)
                {
                    uint id=values[i];if(!ids.Add(id)||values[i+1]==0)throw new InvalidDataException("Compound output table repeats an identity or has zero weight");
                    string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
                    var product=LocalPvfGiftSpecialResources.Parse(id,text,_resources.Hash(path),3,cases:_abilities);
                    if(product.Template.Kind!=LocalSpecialItemKind.Avatar||product.Template.WornSlot!=part.Part
                        ||!LocalItemRules.PermitsJob(product.Template.UsableJobs,job)||product.ResourcePeriod!=0||product.Template.ResourceExpiration is not null)
                        throw new InvalidDataException("Compound output has unsupported part, job or lifetime");
                    var box=new LocalAvatarBoxProduct(product.Template,product.Abilities){Model=3,AttachType=product.AttachType};
                    if(i<=6){rare.Add(box);weights.Add(values[i+1]);}else
                    {
                        if(values[i+1]!=1000)throw new InvalidDataException("Compound random style weights differ from the verified equal-choice table");
                        ordinary.Add(box);
                    }
                }
                uint Rate(string section)
                {
                    string block=CommerceResourceTexts.Block(definition,section);
                    var row=Regex.Match(block,"`"+part.Section+@"`\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                    if(!row.Success)throw new InvalidDataException("Compound part probability is absent");
                    return uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                }
                var pool=new LocalAvatarCompoundPool(Rate("rare rate"),Rate("upper rare rate"),rare.ToImmutable(),weights.ToImmutable(),ordinary.ToImmutable());
                _=LocalAvatarCompoundRules.Rates(pool,0,0);result.Add((job,part.Part),pool);
            }
            foreach(var row in result)_pools.Add(row.Key,row.Value);
            _prepared.Add(job);
        }
    }
    private void PrepareInput(uint id)
    {
        if(_inputs.ContainsKey(id))return;
        if(_inputs.Count>=32768)throw new InvalidDataException("Compound input preparation exceeds its bounded catalog");
        string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
        var script=new GiftResourceScript(text);
        var template=LocalPvfSpecialTemplates.ParseGift(id,text,_resources.Hash(path),out long resourcePeriod);
        bool permanentLifetime=resourcePeriod==0&&template.ResourceExpiration is null&&!template.DailyDeletion&&template.WeeklyDeletionDay is null;
        // When DisableFixedExpirations converts gift-opened fixed-[expiration date] avatars into permanent items,
        // permit them as compound/upgrade inputs while keeping relative [usable period], periodic deletion,
        // and explicit non-compound tags rejected.
        bool allowed=permanentLifetime
            &&script.Section("attach type") is "`[trade]`" or "`[avatar trade]`"
            &&!script.Fields.Any(x=>!(LocalFixedExpirationPolicy.DisableFixedExpirations&&string.Equals(x.Name,"expiration date",StringComparison.OrdinalIgnoreCase))
                &&Regex.IsMatch(x.Name,"compound|combin|synth|impossible|expiration|delete item|usable period",RegexOptions.IgnoreCase));
        byte grade=byte.Parse(script.Section("grade"),CultureInfo.InvariantCulture);
        _inputs[id]=new(template,grade,allowed);
    }
}
