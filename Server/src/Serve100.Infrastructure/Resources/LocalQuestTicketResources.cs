using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Parses only the ticket resource already reached by bounded commerce preparation.</summary>
public static class LocalQuestTicketResources
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private static readonly ImmutableDictionary<string,(LocalQuestTicketKind Kind,uint Action)> Actions=
        new Dictionary<string,(LocalQuestTicketKind,uint)>
        {
            ["first awaken clear"]=(LocalQuestTicketKind.FirstAwakening,119),
            ["second awaken clear"]=(LocalQuestTicketKind.SecondAwakening,122),
            ["third awaken clear"]=(LocalQuestTicketKind.ThirdAwakening,241),
            ["any quest clear"]=(LocalQuestTicketKind.AnyQuest,130),
            ["quest clear"]=(LocalQuestTicketKind.Quest,77),
            ["achievement quest clear"]=(LocalQuestTicketKind.Achievement,99),
            ["all quest clear"]=(LocalQuestTicketKind.All,101),
            ["assist quest clear"]=(LocalQuestTicketKind.Assist,137),
            ["epic quest clear"]=(LocalQuestTicketKind.Epic,181),
            ["side quest clear"]=(LocalQuestTicketKind.Side,183),
            ["gm quest clear"]=(LocalQuestTicketKind.Gm,171)
        }.ToImmutableDictionary(StringComparer.Ordinal);

    public static bool IsTicket(string definition)
    {
        var script=new GiftResourceScript(definition);
        var action=Regex.Match(script.Section("action type"),@"\A`\[([^\]]+)\]`(?:\s|\z)");
        return action.Success&&Actions.ContainsKey(action.Groups[1].Value);
    }

    public static LocalQuestTicketDefinition Parse(uint id,string definition,string resourceHash,bool isClient110=false)
    {
        var script=new GiftResourceScript(definition);
        if(script.Section("stackable type") is not ("`[etc]` 0" or "`[etc]` 1"))
            throw new InvalidDataException("Quest ticket requires its native etc stackable core");
        var action=Regex.Match(script.Section("action type"),@"\A`\[([^\]]+)\]`(?<arguments>(?:\s+\d+)*)\z");
        if(!action.Success||!Actions.TryGetValue(action.Groups[1].Value,out var policy))
            throw new InvalidDataException("Quest ticket action is unknown");
        var arguments=GiftResourceScript.Integers(action.Groups["arguments"].Value.Trim(),allowEmpty:true).ToImmutableArray();
        bool shape=policy.Kind switch
        {
            LocalQuestTicketKind.FirstAwakening=>arguments.SequenceEqual(new uint[]{1})||arguments.SequenceEqual(new uint[]{1,1})||(isClient110&&arguments.IsEmpty),
            LocalQuestTicketKind.SecondAwakening=>arguments.SequenceEqual(new uint[]{0})||arguments.SequenceEqual(new uint[]{0,1})||(isClient110&&arguments.IsEmpty),
            LocalQuestTicketKind.ThirdAwakening=>arguments.SequenceEqual(new uint[]{0})||(isClient110&&(arguments.SequenceEqual(new uint[]{0,1})||arguments.SequenceEqual(new uint[]{1})||arguments.IsEmpty)),
            LocalQuestTicketKind.AnyQuest=>arguments.Length is >0 and <=511&&arguments.All(n=>n is >0 and <30000)&&arguments.Distinct().Count()==arguments.Length,
            LocalQuestTicketKind.Epic=>arguments.Length==1&&arguments[0] is >0 and <=255,
            _=>arguments.IsEmpty
        };
        if(!shape)throw new InvalidDataException("Quest ticket action arguments are unsupported");
        uint Number(string name,uint fallback)=>script.Section(name).Length==0?fallback:
            uint.TryParse(script.Section(name),NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?value:
                throw new InvalidDataException("Quest ticket scalar is malformed: "+name);
        uint minimum=Number("minimum level",1),maximum=Number("maximum level",255),packet=Number("use action packet",0);
        if(minimum>255||maximum is 0 or >255||maximum<minimum||packet>1)
            throw new InvalidDataException("Quest ticket level or action-packet policy is invalid");
        var places=Tags(script.Section("action usable place"),bracketed:true);
        if(!isClient110&&places.Any(p=>p is not ("village" or "seria room" or "dont use assult")))
            throw new InvalidDataException("Quest ticket usable place is unsupported");
        var contents=Tags(script.Section("impossible contents"),bracketed:false);
        if(!isClient110&&contents.Any(p=>p is not ("hardcore mode" or "ban redeemitem" or "gift")))
            throw new InvalidDataException("Quest ticket content restriction is unsupported");
        ushort JobMask(string value,bool optional=false)
        {
            if(value.Length==0&&optional)return 0;
            var tags=Tags(value,bracketed:!optional);ushort mask=0;
            foreach(string tag in tags)
            {
                if(tag=="all"&&!optional){mask=ushort.MaxValue;continue;}
                if(isClient110&&tag=="archer"){if(!optional&&mask==0)mask=ushort.MaxValue;continue;}
                int job=Array.IndexOf(Jobs,tag);if(job<0)throw new InvalidDataException("Quest ticket job is unknown");
                mask|=(ushort)(1<<job);
            }
            if(mask==0&&!optional)throw new InvalidDataException("Quest ticket usable jobs are empty");
            return mask;
        }
        var deniedGrow=GiftResourceScript.Integers(script.Section("unable use grow type"),allowEmpty:true);
        if(deniedGrow.Length%2!=0||deniedGrow.Chunk(2).Any(row=>row[0]>(isClient110?16u:15u)||row[1]>(isClient110?8u:5u)))
            throw new InvalidDataException("Quest ticket denied character branch is unsupported");
        var materials=GiftResourceScript.Integers(script.Section("need material"),allowEmpty:true);
        if(materials.Length%2!=0||materials.Any(n=>n==0))throw new InvalidDataException("Quest ticket purchase material shape is invalid");
        string[] known=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level","maximum level",
            "cool time","icon","icon mark","stackable type","move wav","expiration date","action type","stack limit","use action packet",
            "impossible contents","action usable place","item category","price","usable period","impossible jobs","unable use grow type",
            "need material","purchase limit","daily purchase limit","value"];
        // 允许调整商店定价，仍按版本、券号、动作和最低等级限定整券清理范围。
        bool perfectAll110=isClient110&&id==10319239&&policy.Kind==LocalQuestTicketKind.All
            &&minimum==110;
        string? reason=policy.Action==0?"Quest ticket native GM action has not been verified":null;
        if((policy.Kind==LocalQuestTicketKind.All&&id==490017395)||(id==10319239&&!perfectAll110))
            reason="This all-quest ticket has no proven exact target scope in the matched resources";
        if(!isClient110)
        {
            var unknown=script.Fields.Where(f=>!f.Name.StartsWith('/')&&!known.Contains(f.Name,StringComparer.Ordinal)).Select(f=>f.Name).Distinct().ToArray();
            if(unknown.Length!=0)reason="Quest ticket contains unsupported metadata: "+string.Join(", ",unknown);
        }
        return new(id,policy.Kind,resourceHash,(byte)minimum,(byte)maximum,JobMask(script.Section("usable job")),places,
            Number("cool time",0),arguments,packet==1,policy.Action)
        {
            ImpossibleJobs=JobMask(script.Section("impossible jobs"),optional:true),ImpossibleContents=contents,
            UnableUseGrowTypes=deniedGrow.Chunk(2).Select(row=>((byte)row[0],(byte)row[1])).ToImmutableArray(),
            PurchaseMaterials=materials.Chunk(2).Select(row=>new LocalQuestItemRequirement(row[0],row[1])).ToImmutableArray(),
            UnsupportedReason=reason,VerifiedPerfectAll110=perfectAll110
        };
    }

    private static ImmutableArray<string> Tags(string value,bool bracketed)
    {
        if(value.Length==0)return [];
        string pattern=bracketed?@"\G\s*`\[([^\]]+)\]`\s*":@"\G\s*`([^`]+)`\s*";
        var matches=Regex.Matches(value,pattern);
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=value.Length)
            throw new InvalidDataException("Quest ticket tag-list grammar is unsupported");
        var tags=matches.Select(m=>m.Groups[1].Value).ToImmutableArray();
        if(tags.Distinct(StringComparer.Ordinal).Count()!=tags.Length)throw new InvalidDataException("Quest ticket repeats a restriction");
        return tags;
    }
}
