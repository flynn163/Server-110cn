using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private const string LegacyUpperAwakeningHash="021CA57975AC6EF09EC801B313E1C453E95A3B045130A3263E1342267610AF98";
    private const string Client110LegacyUpperAwakeningHash="85C427DE5CFD6E5E3BA39385B12833F6523DA7CFC000D8DB652633EEE84E81F0";
    private static bool IsLegacyUpperAwakeningHash(string sourceHash,bool isClient110)
        =>sourceHash==LegacyUpperAwakeningHash||isClient110&&sourceHash==Client110LegacyUpperAwakeningHash;
    private static readonly ImmutableHashSet<string> TicketQuestFields=ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        "grade","difficulty","gold multiple","npc index","complete npc index","job","grow type","level","type","sub type","int data",
        "exception quest","reward type","reward int data","reward selection int data","name","depend message","condition message","solve message",
        "pre required quest","exception filter","ignore quest level 4 exp","job change quest","grow number","alternative npc index","collision quest",
        "target character","relation quest","dungeon info","enemy reward item","multi condition min clear","multi condition direct check","attribute",
        "reward item trade instance","creature kind","creature level","myname","mail time","mail title","mail contents","go guide","substitutive names",
        "sub reward","pvp private expose","visible npc","monster reward item","name depend on job","depend message depend on job",
        "condition message depend on job","solve message depend on job","account quest","imagine level","main quest","starting epic quest to new job",
        "quest item noti","display send item","display recv item","noti message","dialog","dialog depend on job","npc visibility","npc","condition",
        "visibility","go area guide","auto accept","get quest item noti","item index","change depend on grow job","character","male dialog",
        "add episode check quest","reset config value on change module","non target character","question info","pre required quest answer",
        "male depend message","male solve message","exposed by npc","isNotClear LevelUp System","condition quest hide","show quest on event",
        "depend give item","quest clear noti","image info","dialog show time","daily random set","next relation quest","episode town use",
        "quest title noti","accept ani path","accept ani fade option","solve video","clear ani path","clear ani fade option","casecade clear",
        "synchronization account quest","cant giveup","exp random set","need to reset quest","npc visivility not revert","check skill on clear",
        "check count","limit showing msg","condition data","limit dungeon index","string data","hardcore mode disable","send postal","item count",
        "sender","message","hardcore mode only","impossible achievement quest","event","schedule","change dungeon info message","not use guide tag",
        "first exposed by npc","appear map","searching information","favor quest open condition","npc favor","show click on complete npc",
        "clear reward item","mail enclose","quest point","disable quest clear","is account quest","account collision quest","event quest",
        "expertjob level","is event","is account","expert job type",
        // Display-only fame metadata. These tags only describe the fame notice
        // shown by the client; they add no clear condition, target list or reward,
        // so a ticket that clears the quest is still the same verified operation.
        "fame value","fame error message",
        // Accepted-choice bookkeeping used by the client's quest board. It names
        // no additional clear target and does not change which quest is cleared.
        "collision accept quest","is check suitable with level section");
    public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests=>_directory.Tickets;
    public ImmutableArray<LocalQuestTicketQuestDefinition> EquipmentSlotQuests=>_directory.EquipmentSlots;
    public IReadOnlyDictionary<ushort,LocalQuestTicketQuestDefinition> PreparedTicketsById=>_directory.TicketsById;
    public LocalQuestTicketPolicy TicketPolicy {get;private set;}=LocalQuestTicketPolicy.Empty;

    private ImmutableArray<LocalQuestTicketQuestDefinition> PrepareTicketTitles(ImmutableArray<LocalQuestTicketQuestDefinition> quests)
    {
        var ids=quests.Where(q=>q.UnsupportedReason is null).SelectMany(q=>q.RewardRows).Select(r=>r.Item.Template).Distinct().ToArray();
        if(ids.Length==0)return quests;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        var titles=new HashSet<uint>();
        foreach(uint id in ids)
        {
            if(!equipment.TryGetValue(id,out string? path))continue;
            var script=new GiftResourceScript(resources.ReadText(path,1024*1024));
            if(Regex.IsMatch(script.Section("equipment type"),@"\A`\[title name\]`(?:\s+\d+)?\z",RegexOptions.IgnoreCase))titles.Add(id);
        }
        return quests.Select(q=>q with {TitleRewards=q.RewardRows.Where(row=>titles.Contains(row.Item.Template)).Select(row=>row.Item.Template).Distinct().ToImmutableArray()}).ToImmutableArray();
    }

    public static LocalQuestTicketPolicy ParseTicketPolicy(string text,string resourceHash)
    {
        var script=new GiftResourceScript(text);
        var grades=GiftResourceScript.Integers(script.Section("available quest grade"),allowEmpty:true);
        var except=GiftResourceScript.Integers(script.Section("except quest index"),allowEmpty:true);
        var coupons=GiftResourceScript.Integers(script.Section("coupon item index"),allowEmpty:true);
        var rewards=GiftResourceScript.Integers(script.Section("level section reward"),allowEmpty:true);
        if(grades.Any(n=>n>int.MaxValue)||except.Any(n=>n is 0 or >=30000)||coupons.Any(n=>n==0)||rewards.Any(n=>n>int.MaxValue))
            throw new InvalidDataException("Quest ticket action110 table is outside native bounds");
        string[] known=["available quest grade","except quest index","coupon item index","level section reward"];
        var unknown=script.Fields.Where(f=>!f.Name.StartsWith('/')&&!known.Contains(f.Name,StringComparer.Ordinal)).Select(f=>f.Name).ToArray();
        return new(grades.Select(n=>(int)n).ToImmutableArray(),except.Select(n=>(ushort)n).ToImmutableArray(),coupons.ToImmutableArray(),
            rewards.Select(n=>(int)n).ToImmutableArray(),resourceHash)
            {UnsupportedReason=unknown.Length==0?null:"Unknown native action110 table field: "+string.Join(", ",unknown)};
    }

    public static LocalQuestTicketQuestDefinition ParseTicket(ushort id,string text)=>ParseTicket(id,text,isClient110:false);
    internal static LocalQuestTicketQuestDefinition ParseTicket(ushort id,string text,bool isClient110)
    {
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name,int fallback)=>LocalGameplayResourceText.Scalar(text,name,fallback);
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        ushort Id(int value)=>value is >0 and <30000?(ushort)value:throw new InvalidDataException("Ticket quest dependency is outside native bounds");
        Id(id);
        string grade=Tag("grade"),objective=Tag("type"),reward=isClient110?LocalGameplayResourceText.Tag(ConsistentSection(text,"reward type")):Tag("reward type");
        var script=new GiftResourceScript(text);
        var unknown=script.Fields.Where(f=>!f.Name.StartsWith('/')&&!TicketQuestFields.Contains(f.Name))
            .Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToImmutableArray();
        if(grade is not ("" or "normal" or "side" or "sub" or "epic" or "achievement" or "common unique" or "realization" or "system" or "episode"))
            throw new InvalidDataException("Repeated/daily or unknown ticket quest grade is unsupported");
        var levels=Data("level");
        if(levels.Length>2||levels.Any(n=>n<1))throw new InvalidDataException("Ticket quest level is invalid");
        int low=levels.IsEmpty?1:levels[0],high=levels.Length<2?255:Math.Min(255,levels[1]);
        if(low>255||high<low)throw new InvalidDataException("Ticket quest level exceeds native character bounds");
        var jobs=LocalGameplayResourceText.Blocks(text,"job").Select(block=>Job(block,isClient110)).Distinct().ToArray();
        if(jobs.Length>1)throw new InvalidDataException("Conflicting ticket quest job declarations");
        var parents=LocalGameplayResourceText.Blocks(text,"main quest").Select(LocalGameplayResourceText.Integers).ToArray();
        if(parents.Any(row=>row.Length!=1)||parents.Select(row=>row[0]).Distinct().Count()>1)
            throw new InvalidDataException("Conflicting ticket quest parent declarations");
        ushort parent=parents.Length==0?(ushort)0:Id(parents[0][0]);
        int job=jobs.Length==0?-1:jobs[0],grow=Scalar("grow type",-1),awakening=Scalar("grow number",-1),chain=Scalar("job change quest",0);
        if(grow is <-1 or >5||awakening is <-1 or >3||chain is <0 or >4)
            throw new InvalidDataException("Ticket quest character branch or advancement chain is invalid");
        var required=LocalGameplayResourceText.Blocks(text,"pre required quest")
            .Select(block=>LocalGameplayResourceText.Integers(block).Select(Id).ToImmutableArray()).ToImmutableArray();
        if(required.Any(group=>group.IsEmpty))
        {
            // The pinned first magic-stone qualification is explicitly targeted
            // by native any-quest tickets yet contains one empty prerequisite
            // block. This exact decoded source is a local ticket compatibility
            // policy; ordinary/Past acceptance keeps rejecting empty groups.
            const string magicStoneHash="B8728F958EF110C37B3D0E3E27DB32FD959CEE539A0FF78699A4DEF85E8799E6";
            if(id!=675||required.Length!=1||!required[0].IsEmpty||(!isClient110&&Hash(text)!=magicStoneHash))
                throw new InvalidDataException("Empty ticket quest prerequisite group");
            required=[];
        }
        var answers=ImmutableArray.CreateBuilder<(ushort,byte)>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"pre required quest answer"))
        {
            var row=LocalGameplayResourceText.Integers(block);
            if(row.IsEmpty||row.Length%2!=0)throw new InvalidDataException("Ticket quest answer pairs are invalid");
            for(int i=0;i<row.Length;i+=2)
            {if(row[i+1] is <0 or >=255)throw new InvalidDataException("Ticket quest answer is outside native bounds");answers.Add((Id(row[i]),(byte)row[i+1]));}
        }
        var children=ImmutableArray<ushort>.Empty;
        if(objective=="quest clear")
        {
            var data=Data("int data");
            if(Scalar("sub type",-1)!=2||data.IsEmpty||data.Length>511)throw new InvalidDataException("Ticket quest child tree shape is unsupported");
            children=data.Select(Id).ToImmutableArray();
            if(children.Distinct().Count()!=children.Length)throw new InvalidDataException("Ticket quest repeats a child");
        }
        var collisions=LocalGameplayResourceText.Blocks(text,"collision quest").SelectMany(block=>LocalGameplayResourceText.Integers(block)).Select(Id).ToImmutableArray();
        var targets=StoryContinuationTargets(id,text,isClient110);var nonTargets=Targets(text,"non target character",isClient110);
        if(isClient110&&job<0&&grow>=0&&!targets.IsEmpty&&targets.All(t=>t.Grow>=0&&t.Grow!=grow))grow=-1;
        var prohibited=ImmutableArray.CreateBuilder<string>();
        bool client110DuelTpTicket=isClient110&&id==2674&&reward=="tp";
        foreach(string tag in new[]{"disable quest clear","impossible achievement quest","isNotClear LevelUp System","account quest","is account quest",
            "account collision quest","event quest","depend give item","clear reward item","expertjob level","synchronization account quest",
            "hardcore mode only","favor quest open condition","npc favor","send postal","sub reward"})
            if(LocalGameplayResourceText.Blocks(text,tag).Length>0&&!(client110DuelTpTicket&&tag=="sub reward"))prohibited.Add(tag);
        var conditionQuestHide=Data("condition quest hide").Select(Id).ToImmutableArray();
        if(LocalGameplayResourceText.Blocks(text,"condition quest hide").Length>0)
        {
            // Native D58 stores one I32 at resource+B9C; its consumer has not
            // been established. These two already-supported starter quests
            // use3156. Treat only their exact decoded sources as a local ticket
            // compatibility policy, retaining the original field for callers.
            string? knownHideHash=id switch
            {
                4873=>"AEB2ED09305E19E245ABF88E533AFBC53F6D412FFDEDAAECE630385BBEB1AF03",
                4875=>"81EF0DBCCDD14CA4626F3C21F78E6ADC775F919D6AB342DCF26FEB461C57E1E7",
                _=>null
            };
            if(knownHideHash is null||conditionQuestHide.Length!=1||conditionQuestHide[0]!=3156||Hash(text)!=knownHideHash)
                prohibited.Add("condition quest hide");
        }
        foreach(string tag in new[]{"event","is event","is account"})if(Scalar(tag,0)!=0)prohibited.Add(tag);
        foreach(string tag in new[]{"creature kind","expert job type"})if(Scalar(tag,-1)>=0)prohibited.Add(tag);
        if(Scalar("exposed by npc",1)==0)prohibited.Add("exposed by npc");
        if(LocalGameplayResourceText.Section(text,"reward selection int data").Length!=0)prohibited.Add("reward selection int data");
        var rewards=ImmutableArray<LocalQuestItemRequirement>.Empty;var rewardRows=ImmutableArray<LocalQuestRewardRow>.Empty;
        var titleRewards=ImmutableArray<uint>.Empty;LocalQuestAwakening? award=null;uint gold=0;ushort tpAward=0;
        string rewardText=isClient110?ConsistentSection(text,"reward int data"):LocalGameplayResourceText.Section(text,"reward int data");
        var rewardArguments=ImmutableArray<int>.Empty;
        if(reward=="item"||isClient110&&reward.Length==0&&rewardText.Contains("`[job]`",StringComparison.OrdinalIgnoreCase)) (rewards,rewardRows,gold)=TicketItemRewards(rewardText,isClient110);
        else if(client110DuelTpTicket)
        {
            tpAward=2;
        }
        else if(reward=="awakening type")
        {
            rewardArguments=Data("reward int data");
            if(rewardArguments.Length!=1||rewardArguments[0] is <1 or >3||chain!=0&&chain!=rewardArguments[0]+1)
                throw new InvalidDataException("Ticket quest awakening reward shape is invalid");
            byte stage=(byte)rewardArguments[0];
            if(chain==0)
            {
                if(stage!=1||job!=-1||grow!=-1||targets.Length!=1||targets[0] is not {Job:9 or 10,Grow:0,Awakening:-1})
                    throw new InvalidDataException("Unchained ticket awakening reward has unknown qualification");
                award=new(targets[0].Job,0,stage);
            }
            else
            {
                if(job<0&&targets.IsEmpty||stage<3&&grow<0&&targets.IsEmpty&&job is not (9 or 10))
                    throw new InvalidDataException("Ticket awakening reward lacks character qualification");
                award=new(job,grow,stage);
            }
        }
        else if(reward=="slot expansion")
        {
            rewardArguments=Data("reward int data");
            if(rewardArguments.Length!=1||rewardArguments[0] is <0 or >2)throw new InvalidDataException("Unknown ticket slot expansion reward");
        }
        else if(reward.Length==0&&LocalGameplayResourceText.Integers(rewardText).SequenceEqual(new[]{0,0}))
        {
            // Matching awakening material steps (for example975) leave the
            // reward type empty with the ordinary zero-gold placeholder.
            rewardArguments=[0,0];
        }
        else if(reward.Length!=0||rewardText.Length!=0)prohibited.Add("reward type: "+reward);
        byte choices=0;
        if(objective=="question")
        {
            string question=LocalGameplayResourceText.Section(text,"question info");
            var strings=Regex.Matches(question,@"\G\s*`([^`]+)`\s*");
            if(strings.Count is <3 or >257||strings[^1].Index+strings[^1].Length!=question.Length)
                throw new InvalidDataException("Ticket quest question branches are malformed");
            choices=checked((byte)(strings.Count-2));
        }
        var sourceHash=Hash(text);
        return new(id,sourceHash,(byte)low,(byte)high,job,grow,awakening,grade,parent,children,required,answers.ToImmutable(),collisions,targets,nonTargets)
        {
            Name=TicketQuestName(script),ObjectiveType=objective,EquipmentSlotQuest=Tag("attribute") is "slot expansion" or "magic stone",
            LegacyUpperAwakening=id==6413&&IsLegacyUpperAwakeningHash(sourceHash,isClient110),
            RewardType=reward,RewardArguments=rewardArguments,Rewards=rewards,RewardRows=rewardRows,TitleRewards=titleRewards,
            GoldAward=gold,TpAward=tpAward,SkillEffects=SkillEffects(text,isClient110),CascadeClear=Data("casecade clear").Select(Id).Distinct().ToImmutableArray(),
            AdvancementChain=chain,AwakeningAward=award,QuestionChoices=choices,ConditionQuestHide=conditionQuestHide,ProhibitedFlags=prohibited.ToImmutable(),
            UnsupportedReason=unknown.IsEmpty?null:"Unknown ticket quest metadata: "+string.Join(", ",unknown)
        };
    }

    private static LocalQuestTicketQuestDefinition UnsupportedTicket(ushort id,string text,string reason)=>
        new(id,Hash(text),1,255,-1,-1,-1,"",0,[],[],[],[],[],[]){UnsupportedReason=reason};

    private static string TicketQuestName(GiftResourceScript script)
    {
        // Native grow/job variants can override display names. They remain in
        // the original script and cannot become another top-level declaration.
        bool variant=false;string? name=null;
        foreach(var field in script.Fields)
        {
            if(field.Name=="change depend on grow job")
            {
                if(variant)throw new InvalidDataException("Nested quest grow/job display variants are unsupported");
                variant=true;continue;
            }
            if(field.Name=="/change depend on grow job")
            {
                if(!variant)throw new InvalidDataException("Quest grow/job display variant has no opening section");
                variant=false;continue;
            }
            if(field.Name!="name"||variant)continue;
            if(name is not null)throw new InvalidDataException("Ambiguous top-level quest name");
            name=field.Value;
        }
        if(variant)throw new InvalidDataException("Quest grow/job display variant is not closed");
        return (name??"").Trim('`');
    }

    private static (ImmutableArray<LocalQuestItemRequirement>,ImmutableArray<LocalQuestRewardRow>,uint) TicketItemRewards(string text,bool isClient110=false)
    {
        var tokens=Regex.Matches(text,@"\G\s*(?<token>-?\d+|`\[job\]`)\s*");
        if(tokens.Count==0?text.Length!=0:tokens[^1].Index+tokens[^1].Length!=text.Length)
            throw new InvalidDataException("Ticket quest item reward contains unsupported syntax");
        var plain=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();var rows=ImmutableArray.CreateBuilder<LocalQuestRewardRow>();int at=0;ulong gold=0;
        int maxJob=isClient110?16:15;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
            ?value:throw new InvalidDataException("Ticket quest item reward requires complete integer rows");
        while(at<tokens.Count)
        {
            long template=Integer();int job=-1,grow=-1;
            if(at<tokens.Count&&tokens[at].Groups["token"].Value=="`[job]`")
            {
                at++;long jobValue=Integer(),growValue=Integer();
                if(jobValue<0||jobValue>maxJob||growValue is <-1 or >5)throw new InvalidDataException("Ticket reward job/grow condition is invalid");
                job=(int)jobValue;grow=(int)growValue;
            }
            long count=Integer();
            if(template==0&&job==-1&&count>=0&&count<=uint.MaxValue)
            {gold+=(uint)count;if(gold>uint.MaxValue)throw new InvalidDataException("Ticket quest gold reward overflows");continue;}
            if(template is <=0 or >uint.MaxValue||count is <=0 or >uint.MaxValue)
                throw new InvalidDataException("Ticket quest item reward is invalid");
            var item=new LocalQuestItemRequirement((uint)template,(uint)count);
            if(job==-1)plain.Add(item);rows.Add(new(item,job,grow));
        }
        return (plain.ToImmutable(),rows.ToImmutable(),(uint)gold);
    }
}
