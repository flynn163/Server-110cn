using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalSkillCatalog(PvfResourceProvider resources) : ILocalSkillCatalog
{
    private readonly object _gate=new();
    private ImmutableDictionary<int,string>? _jobs;
    private readonly Dictionary<byte,ImmutableDictionary<int,string>> _lists=[];
    private readonly Dictionary<byte,ImmutableDictionary<ushort,byte>> _grants=[];
    private readonly Dictionary<byte,ImmutableDictionary<byte,ImmutableArray<LocalAdvancementSkillGrant>>> _advancement=[];
    private readonly Dictionary<byte,ImmutableHashSet<byte>> _namedBranches=[];
    private readonly Dictionary<byte,string> _characterPaths=[];
    private readonly Dictionary<byte,ImmutableArray<LocalLearnedSkill>> _initial=[];
    private readonly Dictionary<byte,LocalComboPreset?> _combos=[];
    private readonly Dictionary<(byte,ushort),LocalSkillDefinition> _definitions=[];
    private readonly Dictionary<(byte,ushort),string> _unsupported=[];
    private readonly HashSet<byte> _prepared=[];
    private readonly Dictionary<byte,ImmutableArray<LocalSkillDefinition>> _automaticAwakenings=[];
    private sealed record PreparedSkill(LocalSkillDefinition? Definition,string? Rejection);
    public IReadOnlyDictionary<(byte Job,ushort Id),string> Unsupported=>_unsupported;
    byte ILocalSkillCatalog.MaxJob=>resources.BudgetPolicy.MaxJobId;
    public int Prepare(IEnumerable<byte> jobs)
    {
        lock(_gate)
        {
            foreach(byte job in jobs.Distinct())
            {
                if(_prepared.Contains(job))continue;
                int scriptBudget=resources.BudgetPolicy.MaxScriptBytes;
                _jobs??=LocalGameplayResourceText.List(resources.ReadText("skill/skilllist.lst",scriptBudget),"skill");
                if(job>resources.BudgetPolicy.MaxJobId || !_jobs.TryGetValue(job,out string? listPath))throw new InvalidDataException($"Skill job is absent: job={job}, index=skill/skilllist.lst");
                var list=LocalGameplayResourceText.List(resources.ReadText(listPath,scriptBudget),"skill");_lists[job]=list;
                var grants=Grants(job);
                var advancementIds=_advancement[job].Values.SelectMany(v=>v).Select(v=>v.Id).ToHashSet();
                bool isClient110=resources.BudgetPolicy.IsClient110;
                foreach(var row in list)
                {
                    if(row.Key is <=0 or >ushort.MaxValue)continue;ushort id=(ushort)row.Key;
                    byte freeLevel=grants.GetValueOrDefault(id);bool advancement=advancementIds.Contains(id);
                    string path=row.Value;
                    string key=string.Create(System.Globalization.CultureInfo.InvariantCulture,$"{job}|{id}|{freeLevel}|{advancement}|{isClient110}|{path}");
                    var parsed=resources.Cached("skill-definition-v4",key,()=>
                    {
                        try
                        {
                            byte commandOrder=resources.ReadSkillCommandRegistrationOrder(path,scriptBudget);
                            return new PreparedSkill(Parse(id,resources.ReadText(path,scriptBudget),freeLevel,resources.Probe(path).Sha256,advancement,commandOrder,isClient110),null);
                        }
                        catch(InvalidDataException ex){return new PreparedSkill(null,ex.Message);}
                    });
                    if(parsed.Definition is {} definition)_definitions[(job,id)]=definition;
                    else _unsupported[(job,id)]=$"job={job}, id={id}, path={path}: {parsed.Rejection}";
                }
                _automaticAwakenings[job]=_definitions.Where(p=>p.Key.Item1==job).Select(p=>p.Value)
                    .Where(d=>d.Active&&resources.BudgetPolicy.IsClient110&&d.FixedLevel&&d.SecondFitness.Contains(1)
                        ||d.OrdinarySp&&d.SecondFitness.Contains(2)&&d.QuestDiscount is not null)
                    .OrderBy(d=>d.Id).ToImmutableArray();
                _prepared.Add(job);
                try{_ = Initial(job);}
                catch{_prepared.Remove(job);throw;}
            }
            return _definitions.Count;
        }
    }
    public LocalSkillDefinition? Get(byte job,ushort id)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill job must be prepared outside the session owner");
            return _definitions.GetValueOrDefault((job,id));
        }
    }
    public byte CommandRegistrationOrder(byte job,ushort id)
    {
        lock(_gate)
        {
            return _prepared.Contains(job)&&_definitions.TryGetValue((job,id),out var def)?def.CommandRegistrationOrder:(byte)2;
        }
    }
    public ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill job must be prepared outside the session owner");
            return _automaticAwakenings[job];
        }
    }
    private ImmutableDictionary<ushort,byte> Grants(byte job)
    {
        if(_grants.TryGetValue(job,out var saved))return saved;
        var characters=resources.ReadIndex("character",resources.BudgetPolicy.MaxListBytes);
        if(!characters.Entries.TryGetValue(job,out string? path))throw new InvalidDataException($"Character job is absent from PVF: job={job}, index={characters.SourcePath}");
        _characterPaths[job]=path;
        try
        {
            string text=resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes);
            var initial=ParseGrants(text);var advancement=ParseAdvancementGrants(text);
            var names=Regex.Matches(LocalGameplayResourceText.Section(text,"growtype name"),@"`([^`]*)`").Select(m=>m.Groups[1].Value.Trim()).ToArray();
            // A growtype block alone may be an unfinished resource placeholder.
            // This is a resource-integrity policy, not a claim about UI filtering.
            _namedBranches[job]=Enumerable.Range(1,Math.Min(5,Math.Max(0,names.Length-1)))
                .Where(i=>names[i].Length>0 && !names[i].StartsWith("//",StringComparison.Ordinal) && names[i]!=names[0])
                .Select(i=>(byte)i).ToImmutableHashSet();
            _advancement[job]=advancement;_grants[job]=saved=initial;return saved;
        }
        catch(InvalidDataException ex){throw new InvalidDataException($"Invalid initial skill grants: job={job}, character={path}: {ex.Message}",ex);}
    }
    public bool SupportsBranch(byte job,byte grow)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill grants must be prepared outside the session owner");
            return grow is >=1 and <=5 && _namedBranches[job].Contains(grow)
                && _advancement[job].TryGetValue(grow,out var grants) && grants.All(g=>_definitions.ContainsKey((job,g.Id)));
        }
    }
    public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill grants must be prepared outside the session owner");
            int stage=growType>>4;byte branch=(byte)(growType&15);
            if(stage>3 || branch>5)throw new InvalidDataException("Invalid character advancement identity");
            if(branch>0 && !SupportsBranch(job,branch))throw new InvalidDataException("Character branch has no complete named PVF definition");
            if(!_advancement[job].TryGetValue(branch,out var grants))throw new InvalidDataException("Character branch is absent from PVF");
            var result=ImmutableArray.CreateBuilder<LocalSkillRequirement>();
            foreach(var group in grants.Where(g=>g.RequiredLevel<=level && g.Awakening<=stage).GroupBy(g=>g.Id))
            {
                byte rank=group.Max(g=>g.Level);
                if(Get(job,group.Key) is null)throw new InvalidDataException($"Advancement skill cannot be prepared: job={job}, branch={branch}, stage={stage}, id={group.Key}");
                result.Add(new(group.Key,rank));
            }
            return result.OrderBy(g=>g.Id).ToImmutableArray();
        }
    }
    public static ImmutableDictionary<byte,ImmutableArray<LocalAdvancementSkillGrant>> ParseAdvancementGrants(string text)
    {
        var starts=Regex.Matches(text,@"(?im)^[ \t]*\[growtype\s+(\d+)\][ \t]*\r?$");
        var result=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalAdvancementSkillGrant>>();
        for(int index=0;index<starts.Count;index++)
        {
            int number=int.Parse(starts[index].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            if(number is <1 or >6)throw new InvalidDataException("Unsupported character branch");
            int at=starts[index].Index+starts[index].Length;
            string block=text.Substring(at,(index+1<starts.Count?starts[index+1].Index:text.Length)-at);
            var stages=Regex.Matches(block,@"(?im)^[ \t]*\[awakening\s+(\d+)\][ \t]*\r?$");
            string ordinary=stages.Count==0?block:block[..stages[0].Index];
            var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(ordinary,"skill"));
            if(values.Length%3!=0)throw new InvalidDataException("Branch skill grants require complete triples");
            var rows=ImmutableArray.CreateBuilder<LocalAdvancementSkillGrant>();
            for(int i=0;i<values.Length;i+=3)Add(values[i],values[i+1],values[i+2],0);
            var seenStages=new HashSet<int>();
            for(int stageIndex=0;stageIndex<stages.Count;stageIndex++)
            {
                int stage=int.Parse(stages[stageIndex].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                if(stage is <1 or >3 || !seenStages.Add(stage))throw new InvalidDataException("Invalid or repeated character awakening stage");
                int from=stages[stageIndex].Index+stages[stageIndex].Length;
                string stageBlock=block.Substring(from,(stageIndex+1<stages.Count?stages[stageIndex+1].Index:block.Length)-from);
                var pairs=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(stageBlock,"awakening skill"));
                if(pairs.Length%2!=0)throw new InvalidDataException("Awakening skill grants require complete pairs");
                for(int i=0;i<pairs.Length;i+=2)Add(pairs[i],pairs[i+1],1,stage);
            }
            if(!result.TryAdd((byte)(number-1),rows.ToImmutable()))throw new InvalidDataException("Repeated character branch");
            void Add(int id,int rank,int requiredLevel,int awakening)
            {
                if(id is <=0 or >ushort.MaxValue || rank is <0 or >byte.MaxValue || requiredLevel is <=0 or >byte.MaxValue)
                    throw new InvalidDataException("Invalid character advancement skill grant");
                // Some branches explicitly declare zero (female slayer branch 5,
                // skill 1). Zero grants no rank and does not erase saved learning.
                if(rank==0)return;
                if(rows.Any(g=>g.Id==id && g.Awakening==awakening))throw new InvalidDataException("Duplicate character advancement skill grant");
                rows.Add(new((ushort)id,(byte)rank,(byte)requiredLevel,(byte)awakening));
            }
        }
        if(result.Count==0)throw new InvalidDataException("Character growtype blocks are absent");
        return result.ToImmutable();
    }
    /// <summary>
    /// Dark knight (job 9) combination defaults from the matching PVF character
    /// template: [preset combo skill] declares six groups whose roots 118..123
    /// bind to skill/demonicswordman/comboset0..5.skl, and every chain is the
    /// same list each of those .skl files carries in [combo set]. Other
    /// professions have no [preset combo skill] and return null.
    /// </summary>
    public LocalComboPreset? ComboPreset(byte job)
    {
        lock(_gate)
        {
            if(_combos.TryGetValue(job,out var cached))return cached;
            if(job!=LocalSkillCombinations.Job){_combos[job]=null;return null;}
            if(!_characterPaths.TryGetValue(job,out string? path))
            {
                var characters=resources.ReadIndex("character",resources.BudgetPolicy.MaxListBytes);
                if(!characters.Entries.TryGetValue(job,out string? indexed)||string.IsNullOrEmpty(indexed))
                    throw new InvalidDataException($"Character job is absent from PVF: job={job}");
                path=indexed;_characterPaths[job]=path;
            }
            var parsed=ParseComboPreset(resources.ReadText(path!,resources.BudgetPolicy.MaxScriptBytes));
            _combos[job]=parsed;
            return parsed;
        }
    }
    private static LocalComboPreset? ParseComboPreset(string text)
    {
        string combo=LocalGameplayResourceText.Section(text,"preset combo skill");
        if(combo.Length==0)return null;
        var groups=ImmutableArray.CreateBuilder<LocalComboGroup>();
        foreach(string part in Regex.Split(combo,@"(?i)`combo`"))
        {
            if(string.IsNullOrWhiteSpace(part))continue;
            var values=LocalGameplayResourceText.Integers(part);
            if(values.Length<2 || values[0] is <=0 or >ushort.MaxValue
                || values.Length-1>LocalSkillCombinations.MaximumChildren
                || values.Skip(1).Any(v=>v is <=0 or >ushort.MaxValue))
                throw new InvalidDataException("Invalid PVF preset combo skill declaration");
            groups.Add(new((ushort)values[0],values.Skip(1).Select(v=>(ushort)v).ToImmutableArray()));
        }
        var preset=new LocalComboPreset(groups.ToImmutable());
        LocalSkillCombinations.Validate(preset.Groups);
        return preset;
    }
    public ImmutableArray<LocalLearnedSkill> Initial(byte job)
    {
        lock(_gate)
        {
            if(_initial.TryGetValue(job,out var saved))return saved;
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill grants must be prepared outside the session owner");
            // Native100 reserves the first six shortcuts (the A S D F G H row that
            // the client's combination editor edits) for the combination bar. On
            // load the client evicts every non-combination skill it finds there
            // (observed: it relocated 5/8/46/108/169/190 from 0..6 to 14..19) and
            // never promotes a combination root into the row, so a root assigned
            // anywhere else renders no bar at all. The six [preset combo skill]
            // roots therefore take slots 0..5 in declaration order and every other
            // active skill keeps the native shortcut order.
            var combos=job==LocalSkillCombinations.Job?ComboPreset(job):null;
            var roots=combos?.Groups.Select((group,index)=>(group.RootSkillId,Slot:checked((ushort)index)))
                .ToDictionary(pair=>pair.RootSkillId,pair=>pair.Slot);
            var used=new HashSet<ushort>(roots?.Values??Enumerable.Empty<ushort>());
            int active=0,unbound=102;ushort[] shortcuts=[0,1,2,6,7,8,9,10,11,3,4,5];
            var rows=ImmutableArray.CreateBuilder<LocalLearnedSkill>();
            foreach(var grant in Grants(job).OrderBy(p=>p.Key))
            {
                var definition=Get(job,grant.Key);
                if(definition is null)
                {
                    string path=_lists[job].GetValueOrDefault(grant.Key)??"<absent>";
                    string reason=_unsupported.GetValueOrDefault((job,grant.Key))??"Skill is absent from its job list";
                    throw new InvalidDataException($"Initial skill cannot be prepared: job={job}, id={grant.Key}, rank={grant.Value}, character={_characterPaths[job]}, list={_jobs![job]}, path={path}: {reason}");
                }
                ushort slot;
                if(roots is not null && roots.TryGetValue(grant.Key,out ushort reserved))slot=reserved;
                else if(definition.Active)
                {
                    while(active<shortcuts.Length
                        && (used.Contains(shortcuts[active]) || LocalSkillsRules.ReservedShortcut(job,shortcuts[active])))active++;
                    if(active<shortcuts.Length)slot=shortcuts[active++];
                    else
                    {
                        ushort next=14;
                        while(next<102 && used.Contains(next))next++;
                        slot=next<102?next:checked((ushort)unbound++);
                    }
                }
                else slot=checked((ushort)unbound++);
                used.Add(slot);
                rows.Add(new(grant.Key,grant.Value,slot));
            }
            saved=rows.ToImmutable();LocalSkillsRules.Validate(saved);_initial[job]=saved;return saved;
        }
    }
    public static ImmutableDictionary<ushort,byte> ParseGrants(string text)
    {
        var begin=Regex.Match(text,@"(?im)^[ \t]*\[initial value\][ \t]*\r?$");
        if(!begin.Success)throw new InvalidDataException("Character initial value block is absent");
        int at=begin.Index+begin.Length;
        var end=Regex.Match(text[at..],@"(?im)^[ \t]*\[growtype\s+\d+\]");
        if(!end.Success)throw new InvalidDataException("Character initial value block has no growtype boundary");
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text.Substring(at,end.Index),"skill"));
        if(values.Length%3!=0)throw new InvalidDataException("Native100 initial skill grants require complete triples");
        var result=ImmutableDictionary.CreateBuilder<ushort,byte>();
        for(int i=0;i<values.Length;i+=3)
        {
            if(values[i] is <=0 or >ushort.MaxValue || values[i+1] is <=0 or >byte.MaxValue || values[i+2]!=1)
                throw new InvalidDataException("Unsupported initial skill triple");
            ushort id=(ushort)values[i];byte rank=(byte)values[i+1];
            if(result.TryGetValue(id,out byte prior) && prior!=rank)throw new InvalidDataException("Conflicting initial skill rank");
            result[id]=rank;
        }
        return result.ToImmutable();
    }
    public static LocalSkillDefinition Parse(ushort id,string text,byte freeLevel=0,string? sourceHash=null,bool characterGrant=false,byte? commandRegistrationOrder=null,bool isClient110=false)
    {
        string first=ParseSkillTypeTag(text,"type");
        string second=ParseSkillTypeTag(text,"skill type");
        // DoomCrush and ATMage/ViolentStorm omit both type tags but declare executable
        // states and a command. Support that explicit active-resource shape; an empty
        // type declaration or an unclassified resource still fails closed.
        if(first.Length==0&&second.Length==0
            &&LocalGameplayResourceText.Blocks(text,"executable states").Length==1&&LocalGameplayResourceText.Blocks(text,"command").Length==1
            &&!Regex.IsMatch(text,@"(?im)^[ \t]*\[(?:skill )?type\]")
            &&Regex.IsMatch(text,@"(?ims)^[ \t]*\[executable states\]\s*(?:`\[(?:stand|attack|dash|jump)\]`\s*)+\[/executable states\]")
            &&Regex.IsMatch(text,@"(?ims)^[ \t]*\[command\][^\[\]]*\S[^\[\]]*\[/command\]"))first="active";
        if(first is not ("" or "active" or "passive") || second is not ("" or "active" or "passive")
            || first.Length>0 && second.Length>0 && first!=second || first.Length==0 && second.Length==0)
            throw new InvalidDataException("Unknown or conflicting native skill type");
        bool fixedLevel=Regex.IsMatch(text,@"(?im)^[ \t]*\[fixed level skill\]");
        var specialCosts=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"special purchase cost"));
        var features=LocalGameplayResourceText.Blocks(text,"feature skill type").Select(LocalGameplayResourceText.Integers).ToArray();
        var feature=features.FirstOrDefault([]);
        // Some native TP skills repeat the same scalar (Gunner/SilverBulletEx).
        // Accept that redundancy without accepting conflicting declarations.
        if(features.Length>1 && (feature.Length!=1 || features.Any(value=>!value.SequenceEqual(feature))))
            throw new InvalidDataException("Conflicting or invalid repeated feature skill type");
        bool ordinary=!fixedLevel && specialCosts.All(n=>n==0)
            && feature.IsEmpty;
        bool tp=!fixedLevel && feature.SequenceEqual(new[]{1}) && !specialCosts.IsEmpty;
        var costs=ParsePurchaseCosts(text,isClient110);
        var max=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"maximum level"));
        var interval=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"required level range"));
        if(interval.Length>1)throw new InvalidDataException("Unsupported skill interval or prerequisite shape");
        var prerequisites=ParsePrerequisites(text);
        // Native character scripts can explicitly grant a level-one passive whose
        // skill file omits its purchase-level declaration (job 9, skill 33).
        // Only that character-script grant authorizes the missing level; ordinary
        // purchasable entries without a grant still fail strict validation.
        bool grantedDefaultLevel=(freeLevel>0 || characterGrant) && !Regex.IsMatch(text,@"(?im)^[ \t]*\[required level\]");
        var result=new LocalSkillDefinition(id,(first.Length>0?first:second)=="active",
            LocalGameplayResourceText.Scalar(text,"required level",(ordinary || tp) && !grantedDefaultLevel?0:1),interval.IsEmpty?0:interval[0],
            ordinary || tp?max:max.IsEmpty?[0]:max,LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"growtype maximum level")),
            LocalGameplayResourceText.Blocks(text,"skill fitness growtype").SelectMany(block=>LocalGameplayResourceText.Integers(block)).ToImmutableArray(),
            LocalGameplayResourceText.Blocks(text,"skill fitness second growtype").SelectMany(block=>LocalGameplayResourceText.Integers(block)).ToImmutableArray(),
            ParseAwakeningMaximum(text),
            ordinary?costs:costs.IsEmpty?[0]:costs,prerequisites,freeLevel,
            sourceHash??Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),ordinary)
            {FixedLevel=fixedLevel,TpCosts=tp?specialCosts:[],GuildSkill=Regex.IsMatch(text,@"(?im)^[ \t]*\[guild skill\]"),
                ExpertSkill=Regex.IsMatch(text,@"(?im)^[ \t]*\[expert skill\]"),
                QuestDiscount=ParseQuestDiscount(text),ThirdAwakeningRequirements=ParseThirdAwakeningRequirements(text),
                CommandRegistrationOrder=commandRegistrationOrder??PvfResourceProvider.ClassifySkillCommandText(text)};
        LocalSkillsRules.ValidateDefinition(result);return result;
    }
    private static ImmutableArray<LocalSkillRequirement> ParsePrerequisites(string text)
    {
        // SacrificialPact.skl keeps an empty placeholder before its real block.
        // Every declared pair remains required; repeated identities must agree.
        var result=ImmutableArray.CreateBuilder<LocalSkillRequirement>();var ranks=new Dictionary<ushort,byte>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"pre required skill"))
        {
            var values=LocalGameplayResourceText.Integers(block);
            if(values.Length%2!=0)throw new InvalidDataException("Unsupported skill prerequisite shape");
            for(int i=0;i<values.Length;i+=2)
            {
                if(values[i] is <=0 or >ushort.MaxValue || values[i+1] is <=0 or >byte.MaxValue)
                    throw new InvalidDataException("Invalid prerequisite skill");
                ushort id=(ushort)values[i];byte level=(byte)values[i+1];
                if(ranks.TryGetValue(id,out byte prior))
                {if(prior!=level)throw new InvalidDataException("Conflicting repeated skill prerequisite");}
                else {ranks.Add(id,level);result.Add(new(id,level));}
            }
        }
        return result.ToImmutable();
    }
    private static LocalSkillQuestDiscount? ParseQuestDiscount(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"sp discount quest").Select(LocalGameplayResourceText.Integers).ToArray();
        var values=blocks.FirstOrDefault([]);
        if(blocks.Any(block=>!block.SequenceEqual(values)))throw new InvalidDataException("Conflicting repeated skill quest discount");
        if(values.IsEmpty)return null;
        if(values.Length<2 || values[0] is <=0 or >=30000 || values.Skip(1).Any(n=>n<0))throw new InvalidDataException("Invalid skill quest discount");
        return new((ushort)values[0],values.RemoveAt(0));
    }
    private static string ParseSkillTypeTag(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        if(blocks.Length==0)return "";
        string first=LocalGameplayResourceText.Tag(blocks[0]);
        if(blocks.Length>1 && blocks.Any(block=>LocalGameplayResourceText.Tag(block)!=first))
            throw new InvalidDataException("Unknown or conflicting native skill type");
        return first;
    }
    private static ImmutableArray<int> ParsePurchaseCosts(string text,bool isClient110)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"purchase cost").Select(LocalGameplayResourceText.Integers).ToArray();
        if(blocks.Length==0)return [];
        var first=blocks[0];
        if(blocks.Length==1 || blocks.All(block=>block.SequenceEqual(first)))return first;
        if(isClient110 && blocks.All(block=>!block.IsEmpty && block.All(n=>n>=0)))return blocks[^1];
        throw new InvalidDataException("Repeated PVF declaration: purchase cost");
    }
    private static ImmutableDictionary<int,bool> ParseThirdAwakeningRequirements(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"enable by third awakening quest").Select(LocalGameplayResourceText.Integers).ToArray();
        if(blocks.Length==0)return ImmutableDictionary<int,bool>.Empty;
        var values=blocks[0];
        if(blocks.Length>1 && blocks.Any(block=>!block.SequenceEqual(values)))
            throw new InvalidDataException("Conflicting repeated third awakening skill requirement");
        if(values.Length%2!=0)throw new InvalidDataException("Incomplete third awakening skill requirement");
        var result=ImmutableDictionary.CreateBuilder<int,bool>();
        for(int i=0;i<values.Length;i+=2)
            if(values[i] is <1 or >2 || values[i+1] is <0 or >1 || !result.TryAdd(values[i],values[i+1]==1))
                throw new InvalidDataException("Invalid or repeated third awakening skill requirement");
        return result.ToImmutable();
    }
    private static ImmutableArray<int> ParseAwakeningMaximum(string text)
    {
        var current=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"awakening maximum level"));
        var legacy=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"second growtype maximum level"));
        if(current.IsEmpty && legacy.IsEmpty)return [];
        if(!current.IsEmpty && current.Length!=18 || !legacy.IsEmpty && legacy.Length!=12)
            throw new InvalidDataException("Unsupported or conflicting awakening maximum declaration");
        // Both tags write the same first two physical fields. BladeSoul.skl
        // repeats those values using the legacy form before adding stage 3.
        if(!current.IsEmpty && !legacy.IsEmpty && Enumerable.Range(0,6).Any(branch=>
            current[branch]!=legacy[branch*2] || current[6+branch]!=legacy[branch*2+1]))
            throw new InvalidDataException("Conflicting legacy and current awakening maxima");
        var normalized=ImmutableArray.CreateBuilder<int>(18);
        for(int branch=0;branch<6;branch++)for(int stage=0;stage<3;stage++)
            normalized.Add(!current.IsEmpty?current[stage*6+branch]:stage<2?legacy[branch*2+stage]:0);
        return normalized.ToImmutable();
    }
}
