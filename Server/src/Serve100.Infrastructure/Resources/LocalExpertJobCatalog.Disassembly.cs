using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalExpertJobCatalog
{
    private ImmutableDictionary<uint,LocalExpertJobDisassemblyEquipment> _disassemblyEquipment=ImmutableDictionary<uint,LocalExpertJobDisassemblyEquipment>.Empty;
    public ImmutableDictionary<uint,string> UnsupportedDisassemblyEquipment {get;private set;}=ImmutableDictionary<uint,string>.Empty;
    private sealed record CachedDisassemblyBatch(LocalExpertJobDisassemblyEquipment[] Items,Dictionary<uint,string> Rejected);
    public int PrepareDisassembly(IEnumerable<uint> ids)
    {
        lock(_gate)
        {
            Prepare();var index=_equipmentIndex();var equipment=_disassemblyEquipment.ToBuilder();var rejected=UnsupportedDisassemblyEquipment.ToBuilder();
            var pending=new List<(uint Id,string Path)>();
            var pendingIds=new HashSet<uint>();
            foreach(uint id in ids)
            {
                if(!index.TryGetValue(id,out string? path)||equipment.ContainsKey(id)||rejected.ContainsKey(id)||!pendingIds.Add(id))continue;
                pending.Add((id,path));
            }
            if(pending.Count==0)return equipment.Count;
            // The verified PVF index already bounds the catalog and its negative cache.
            Require((long)equipment.Count+rejected.Count+pending.Count<=index.Count,"disassembly equipment capacity");
            CachedDisassemblyBatch ParsePending()
            {
                var parsed=new List<LocalExpertJobDisassemblyEquipment>(pending.Count);
                var errors=new Dictionary<uint,string>();
                (uint Id,LocalExpertJobDisassemblyEquipment? Item,string? Error) ParseOne((uint Id,string Path) row)
                {
                    try{return (row.Id,ParseDisassemblyEquipment(row.Id,_read(row.Path)),null);}
                    catch(InvalidDataException error){return (row.Id,null,error.Message);}
                }
                void Merge((uint Id,LocalExpertJobDisassemblyEquipment? Item,string? Error) res)
                {
                    if(res.Item is not null)parsed.Add(res.Item);
                    else if(res.Error is not null)errors.Add(res.Id,res.Error);
                }
                if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
                else foreach(var row in pending)Merge(ParseOne(row));
                return new(parsed.ToArray(),errors);
            }
            var batch=_provider is not null&&pending.Count>1
                ?_provider.Cached("expert-job-disassembly-v2",PvfResourceProvider.KeyHash(pending.Select(row=>row.Id)),ParsePending,replaceCategory:pending.Count>=4096)
                :ParsePending();
            foreach(var item in batch.Items)equipment.Add(item.TemplateId,item);
            foreach(var (id,reason) in batch.Rejected)rejected.Add(id,reason);
            UnsupportedDisassemblyEquipment=rejected.ToImmutable();Volatile.Write(ref _disassemblyEquipment,equipment.ToImmutable());return equipment.Count;
        }
    }
    public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machineLevel,uint saleGold,byte equipmentState,Random random,bool selfService=true)
    {
        var rules=FindJob(3)?.Disassembly;
        if(rules is null||!Volatile.Read(ref _disassemblyEquipment).TryGetValue(template,out var equipment))return null;
        return RollDisassembly(rules,equipment,machineLevel,saleGold,equipmentState,random,selfService);
    }
    public LocalExpertJobDisassemblyEquipment? FindDisassemblyEquipment(uint template)
        =>Volatile.Read(ref _disassemblyEquipment).GetValueOrDefault(template);
    public static LocalExpertJobDisassemblyEquipment ParseDisassemblyEquipment(uint id,string text)
    {
        Require(id>0,"disassembly equipment identity");
        var fields=Fields(text);
        Require(Section(text,fields,"disjoint") is "" or "1"&&Section(text,fields,"cannot disjoint") is "" or "0"
            &&!Section(text,fields,"impossible contents").Contains("disjoint",StringComparison.OrdinalIgnoreCase)
            &&!Section(text,fields,"impossible content").Contains("disjoint",StringComparison.OrdinalIgnoreCase)
            &&!Section(text,fields,"attach type").Contains("trade delete",StringComparison.OrdinalIgnoreCase),"equipment prohibits disassembly");
        // Special output owners must not silently fall through to ordinary equipment quantities.
        Require(Section(text,fields,"disjoint item").Length==0&&Section(text,fields,"independent disjoint").Length==0,"special disassembly output");
        uint rarity=Scalar(text,fields,"rarity"),minimum=Scalar(text,fields,"minimum level",false),grade=Scalar(text,fields,"grade",false);
        Require(rarity<=7&&minimum<=255&&grade<=255,"equipment disassembly grade");
        bool bossDrop=false;
        for(int i=0;i<fields.Length;i++)
            if(fields[i].Name=="item category"&&text[fields[i].Body..fields[i].End].Trim()=="`boss drop`")
            {bossDrop=true;break;}
        return new(id,(byte)rarity,(byte)Math.Max(1,grade==0?minimum:grade),Section(text,fields,"custom ability type")=="`warriors dungeon`")
            {MinimumLevel=(byte)minimum,ResourceGrade=(byte)grade,BossDrop=bossDrop};
    }
    public static LocalExpertJobDisassemblyRules ParseDisassembly(string text,string root="")
    {
        uint basis=Scalar(text,"base const"),additional=Scalar(text,"additional const");Require(basis>0,"disassembly base constant");
        var loss=Numbers(Section(text,"endurance reduce"),2);var experience=Numbers(Section(text,"gain exp"),2);var self=Numbers(Section(text,"disjoint self service"),3);
        Require(loss.Length==2&&loss[0]>0&&loss[1]>=loss[0]&&loss[1]<=ushort.MaxValue&&experience.Length==2&&experience[0]>=0&&experience[1]>=experience[0]
            &&experience[1]<int.MaxValue&&self.Length==3&&self[0] is >=0 and <=100&&self[1]>0&&self[2]>0,"disassembly scalar ranges");
        var values=Decimals(Section(text,"disjoint result"),8);Require(values.Length is >0 and <=32768,"disassembly result capacity");
        var rows=ImmutableArray.CreateBuilder<LocalExpertJobDisassemblyRow>();
        for(int i=0;i<values.Length;i+=8)
        {
            Require(values[i] is >=0 and <255&&values[i+1] is >=0 and <=7&&values[i+2] is >=0 and <=2&&values[i+3]>0&&values[i+4]>0
                &&values[i+7] is >=0 and <=100,"disassembly result row");
            rows.Add(new((byte)Integer(values[i]),(byte)Integer(values[i+1]),(byte)Integer(values[i+2]),Integer(values[i+3]),values[i+4],
                Integer(values[i+5]),Integer(values[i+6]),(byte)Integer(values[i+7])));
        }
        Require(rows.Select(r=>(r.MachineIndex,r.Rarity,r.State)).Distinct().Count()==rows.Count,"duplicate disassembly result");
        var ownRates=Numbers(Section(root,"disjointer big win rate"),2);
        Require(ownRates.Length<=22,"self machine big-win capacity");
        var bonuses=ImmutableDictionary.CreateBuilder<byte,byte>();
        foreach(var pair in ownRates.Chunk(2))
        {
            Require(pair[0] is >=1 and <=11&&pair[1] is >=0 and <=100
                &&rows.Any(row=>row.MachineIndex==pair[0]-1),"self machine big-win grade or rate");
            Require(bonuses.TryAdd((byte)pair[0],(byte)pair[1]),"duplicate self machine big-win grade");
        }
        return new(basis,additional,(ushort)loss[0],(ushort)loss[1],U(experience[0]),U(experience[1]),(byte)self[0],U(self[1]),U(self[2]),
            rows.ToImmutable(),DisassemblyPool(Section(text,"additional result")),DisassemblyPool(Section(text,"big win result")))
            {SelfMachineBigWinRates=bonuses.ToImmutable()};
    }
    private static ImmutableArray<LocalExpertJobDisassemblyPool> DisassemblyPool(string text)
    {
        var values=Decimals(text,6);Require(values.Length<=24576,"disassembly pool capacity");var rows=ImmutableArray.CreateBuilder<LocalExpertJobDisassemblyPool>();
        for(int i=0;i<values.Length;i+=6)
        {
            Require(values[i+1]>=0&&values[i+2]>=values[i+1]&&values[i+2]<=255&&values[i+3]>0&&values[i+4] is >0 and <=10000&&values[i+5]>0,"disassembly pool row");
            rows.Add(new(Integer(values[i]),(byte)Integer(values[i+1]),(byte)Integer(values[i+2]),Integer(values[i+3]),Integer(values[i+4]),values[i+5]));
        }
        foreach(var group in rows.GroupBy(r=>(r.Group,r.MinimumGrade,r.MaximumGrade)))Require(group.Sum(r=>(long)r.Weight)==10000,"disassembly selection weights");
        return rows.ToImmutable();
    }
    private static decimal[] Decimals(string text,int width)
    {
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);Require(tokens.Length%width==0,"incomplete decimal row");
        return tokens.Select(t=>decimal.TryParse(t,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n)?n:throw Invalid("non-decimal field")).ToArray();
    }
    private static uint Integer(decimal n){Require(n>=0&&n<=uint.MaxValue&&decimal.Truncate(n)==n,"unsigned decimal integer");return (uint)n;}
    // Mathematical compatibility baseline: Cec1c/ServerS5A3 expertjob/disjointer.go (DNF90).
    // Uses this archive's coefficients and the existing commerce sale quote. The 10% adjustment is
    // cross-version evidence, not a claim of a recovered DNF100 official-server formula. No private tier bonus.
    public static LocalExpertJobDisassemblyQuote RollDisassembly(LocalExpertJobDisassemblyRules rules,LocalExpertJobDisassemblyEquipment equipment,
        byte machineLevel,uint saleGold,byte equipmentState,Random random,bool selfService=true)
    {
        ArgumentNullException.ThrowIfNull(random);Require(machineLevel>0&&saleGold>0,"disassembly quote inputs");
        var row=rules.Rows.SingleOrDefault(r=>r.MachineIndex==machineLevel-1&&r.Rarity==equipment.Rarity&&r.State==equipmentState)
            ??throw Invalid("machine does not support this equipment state");
        var materials=new Dictionary<uint,uint>();
        void Add(uint id,uint count){Require(id>0&&count>0,"disassembly output quantity");materials[id]=checked(materials.GetValueOrDefault(id)+count);}
        uint Count(decimal n){Require(n<=uint.MaxValue,"disassembly quantity overflow");return checked((uint)Math.Max(1,decimal.Floor(n)));}
        Add(row.ItemId,Count(decimal.Floor(saleGold*1.1m)*row.Multiplier/rules.BaseConstant));
        int bigWinPercent=Math.Min(100,row.BigWinPercent+(selfService?rules.SelfMachineBigWinRates.GetValueOrDefault(machineLevel):0));
        bool bigWin=!equipment.WarriorsDungeon&&random.Next(10000)<bigWinPercent*100;
        var pool=(bigWin?rules.BigWin:rules.Additional).Where(r=>r.Group==(bigWin?row.BigWinGroup:row.AdditionalGroup)
            &&equipment.Grade>=r.MinimumGrade&&equipment.Grade<=r.MaximumGrade).ToArray();
        if(pool.Length>0)
        {
            int total=checked((int)pool.Sum(r=>(long)r.Weight)),pick=random.Next(total);LocalExpertJobDisassemblyPool? chosen=null;
            foreach(var candidate in pool){if(pick<candidate.Weight){chosen=candidate;break;}pick-=checked((int)candidate.Weight);}
            Require(chosen is not null,"disassembly selection");Add(chosen!.ItemId,Count(equipment.Grade/chosen.Divisor));
        }
        if(selfService&&equipment.Rarity>1&&random.Next(100)<rules.SelfServicePercent)Add(rules.SelfServiceItem,rules.SelfServiceCount);
        ushort loss=checked((ushort)(rules.MinimumDurabilityLoss+random.Next(rules.MaximumDurabilityLoss-rules.MinimumDurabilityLoss+1)));
        uint exp=checked(rules.MinimumExperience+(uint)random.Next(checked((int)(rules.MaximumExperience-rules.MinimumExperience+1))));
        return new(materials.Select(p=>new LocalExpertJobMaterial(p.Key,p.Value)).ToImmutableArray(),loss,exp);
    }
}
