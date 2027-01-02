using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Bounded, read-only preparation of every declared Pandemonium War mode.</summary>
public sealed class LocalEvildomWarCatalog : ILocalEvildomWarCatalog
{
    private const int Budget=1024*1024;
    private const string RulesPath="etc/semiraid/evildomwar/evildomwar.etc";
    private static readonly ushort[] Supported=[0,1,2,4,6];
    private static readonly ushort[] SupportedClient110=[0,1,2,6];
    private readonly PvfResourceProvider? _resources;
    private readonly bool _unlimitedChallenges;
    private readonly object _gate=new();
    private ImmutableArray<LocalEvildomWarModeDefinition> _modes;
    private LocalEvildomWarRules? _rules;
    public LocalEvildomWarCatalog(PvfResourceProvider resources,bool unlimitedChallenges=false)
    {_resources=resources??throw new ArgumentNullException(nameof(resources));_unlimitedChallenges=unlimitedChallenges;}
    private LocalEvildomWarCatalog(){}
    public int Prepare()
    {
        lock(_gate)
        {
            if(!_modes.IsDefault)return _modes.Length;
            var resources=_resources!;string rulesText=resources.ReadText(RulesPath,Budget);
            bool skipLegacyChallenge=resources.BudgetPolicy.IsClient110;
            ushort[] activeModes=skipLegacyChallenge?SupportedClient110:Supported;
            var sections=ParseSections(rulesText);
            var dungeonIds=Rows(One(sections,"dungeon list").Values,3)
                .Where(row=>!skipLegacyChallenge||activeModes.Contains(U16(row[0]))).Select(row=>Id(row[2]))
                .Concat(Rows(One(sections,"hidden dungeon").Values,3)
                    .Where(row=>!skipLegacyChallenge||activeModes.Contains(U16(row[0]))).Select(row=>Id(row[1]))).Distinct().ToArray();
            if(dungeonIds.Length>30)throw new InvalidDataException("Evildom dungeon count exceeds preparation capacity");
            var dungeons=resources.ReadIndex("dungeon",resources.BudgetPolicy.MaxListBytes);var maps=resources.ReadIndex("map",resources.BudgetPolicy.MaxListBytes);
            var monsters=resources.ReadIndex("monster",resources.BudgetPolicy.MaxListBytes);var aics=resources.ReadIndex("aicharacter",resources.BudgetPolicy.MaxListBytes);
            var texts=new Dictionary<uint,string>();var mapTexts=new Dictionary<uint,string>();
            foreach(uint id in dungeonIds)
            {
                if(!dungeons.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Evildom dungeon is missing from its resource index");
                texts.Add(id,resources.ReadText(path,Budget));
            }
            string ReadMap(uint id)
            {
                if(mapTexts.TryGetValue(id,out string? text))return text;
                if(mapTexts.Count>=30*256)throw new InvalidDataException("Evildom maps exceed preparation capacity");
                if(!maps.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Evildom map is absent from the resource index: "+id.ToString(CultureInfo.InvariantCulture));
                text=resources.ReadDungeonMapText(path,Budget);mapTexts.Add(id,text);return text;
            }
            var built=Build(rulesText,texts,ReadMap,id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id),skipLegacyChallenge);
            _rules=built.Rules with {UnlimitedChallenges=_unlimitedChallenges};
            _modes=built.Modes.Select(mode=>mode with {Rules=_rules}).ToImmutableArray();return _modes.Length;
        }
    }
    public ImmutableArray<LocalEvildomWarModeDefinition> Modes
    {get{lock(_gate){if(_modes.IsDefault)throw new InvalidOperationException("Evildom catalog must be prepared before use");return _modes;}}}
    public LocalEvildomWarRules Rules {get{_=Modes;return _rules!;}}
    public LocalEvildomWarModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(value=>value.Mode==mode);
    internal static LocalEvildomWarCatalog Parse(string rules,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null)
    {
        var built=Build(rules,dungeons,readMap,knownMonster,knownAic);
        return new(){_modes=built.Modes,_rules=built.Rules};
    }

    private static (LocalEvildomWarRules Rules,ImmutableArray<LocalEvildomWarModeDefinition> Modes) Build(
        string text,IReadOnlyDictionary<uint,string> dungeons,Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic,bool skipLegacyChallenge=false)
    {
        ushort[] activeModes=skipLegacyChallenge?SupportedClient110:Supported;
        var sections=ParseSections(text);
        var groups=One(sections,"reward group data info").Sections.Select(section=>
        {
            if(section.Name!="reward group items"||section.Values.IsEmpty)throw new InvalidDataException("Evildom reward group grammar is unsupported");
            return new LocalEvildomWarRewardGroup(Nonnegative(section.Values[0]),Rows(section.Values.RemoveAt(0),5));
        }).ToImmutableArray();
        if(groups.IsEmpty||groups.Select(value=>value.Id).Distinct().Count()!=groups.Length)throw new InvalidDataException("Evildom reward groups are empty or repeated");
        var rules=new LocalEvildomWarRules
        {
            LimitTimeSeconds=Positive(Scalar(sections,"limit time")),NeedFatigue=U16(Positive(Scalar(sections,"need fatigue"))),
            DailyEntryLimit=Positive(Scalar(sections,"limit daily enter count")),WeeklyEntryLimit=Positive(Scalar(sections,"limit weekly enter count")),
            MovieTime=Positive(Scalar(sections,"movie time")),DisconnectWaitTime=Positive(Scalar(sections,"disconnect wait time")),
            DisconnectRetryItemId=Id(Scalar(sections,"disconnect retry item")),IncountDungeonId=Id(Scalar(sections,"incount dungeon index")),
            RecruitingArea=Area(One(sections,"recruiting area")),WaitingArea=Area(One(sections,"waiting area")),
            SwordDungeonBuffRate=Nonnegative(Scalar(sections,"sword dungeon buff rate")),ShieldDungeonBuffRate=Nonnegative(Scalar(sections,"shield dungeon buff rate")),
            ChallengeSwordDungeonBuffRate=Nonnegative(Scalar(sections,"challenge sword dungeon buff rate")),ChallengeShieldDungeonBuffRate=Nonnegative(Scalar(sections,"challenge shield dungeon buff rate")),
            RewardGroups=groups,RawSections=sections,SourceText=text,SourceHash=Hash(text)
        };
        var rows=Rows(One(sections,"dungeon list").Values,3);var hidden=ModeRows(Rows(One(sections,"hidden dungeon").Values,3));
        var members=ModeRows(Rows(One(sections,"party member count").Values,2));var levels=ModeRows(Rows(One(sections,"limit level").Values,2));
        var rewards=ModeRows(One(sections,"reward datas").Sections.Select(value=>value.Name=="reward data list"?value.Values:throw new InvalidDataException("Evildom reward data grammar is unsupported")).ToImmutableArray());
        var previews=ModeRows(One(sections,"reward preview info").Sections.Select(value=>value.Name=="item info"?value.Values:throw new InvalidDataException("Evildom preview grammar is unsupported")).ToImmutableArray());
        if(rows.Length!=25||rows.Any(row=>!Supported.Contains(U16(row[0])))||rows.Select(row=>row[2]).Distinct().Count()!=25)
            throw new InvalidDataException("Evildom regular dungeon list must contain five distinct dungeons per mode");
        var allIds=rows.Select(row=>Id(row[2])).Concat(hidden.Values.Select(row=>Id(row[1]))).ToArray();
        if(allIds.Distinct().Count()!=30)throw new InvalidDataException("Evildom hidden and regular dungeon identities overlap");
        var modes=ImmutableArray.CreateBuilder<LocalEvildomWarModeDefinition>(activeModes.Length);
        foreach(ushort mode in activeModes)
        {
            var modeRows=rows.Where(row=>row[0]==mode).ToArray();
            if(modeRows.Length!=5)throw new InvalidDataException("Evildom mode does not declare five regular dungeons");
            byte member=U8(Positive(members[mode][1]));if(member>4)throw new InvalidDataException("Evildom member count exceeds native party capacity");
            var definitions=modeRows.Select(row=>BuildDungeon(Id(row[2]),row[1],null,dungeons,readMap,knownMonster,knownAic)).ToImmutableArray();
            var secret=BuildDungeon(Id(hidden[mode][1]),0,Nonnegative(hidden[mode][2]),dungeons,readMap,knownMonster,knownAic);
            var rewardIds=rewards[mode].RemoveAt(0);if(rewardIds.IsEmpty||rewardIds.Any(id=>!groups.Any(group=>group.Id==id)))throw new InvalidDataException("Evildom mode references an absent reward group");
            var previewIds=previews[mode].RemoveAt(0).Select(Id).ToImmutableArray();if(previewIds.IsEmpty)throw new InvalidDataException("Evildom reward preview is empty");
            string sourceHash=Hash("EvildomWar/v1\n"+mode.ToString(CultureInfo.InvariantCulture)+"\n"+rules.SourceHash+"\n"+string.Join('\n',definitions.Append(secret).Select(value=>value.SourceHash)));
            modes.Add(new(mode,U8(Positive(levels[mode][1])),member,definitions,secret,rules,sourceHash){RewardGroupIds=rewardIds,RewardPreviewItemIds=previewIds});
        }
        return(rules,modes.MoveToImmutable());
    }

    private static LocalEvildomWarDungeonDefinition BuildDungeon(uint id,int rawFlag,int? hiddenRaw,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic)
    {
        if(!dungeons.TryGetValue(id,out string? text))throw new InvalidDataException("Evildom declared dungeon is missing");Bounded(text);
        int mazeCount=Regex.Matches(text,@"(?im)^\[maze info\]\s*$").Count;
        if(mazeCount>1)throw new InvalidDataException("Evildom dungeon has unsupported multiple mazes");
        bool rootMaze=mazeCount==0;string parseText=text;
        if(rootMaze)
        {
            // The published hard Academy (5424) places its sole maze at the DGN root.
            // Adapt the shared parser's required delimiter in memory, retaining the source.
            foreach(string section in new[]{"size","greed","map specification","start map","boss map"})
                if(Regex.Matches(text,@"(?im)^\["+Regex.Escape(section)+@"\]\s*$").Count!=1)
                    throw new InvalidDataException("Evildom root maze must contain exactly one complete declaration");
            int start=Regex.Match(text,@"(?im)^\[size\]\s*$").Index;
            parseText=text.Insert(start,"[maze info]\n");
        }
        var matches=Regex.Matches(text,@"(?ims)^\[map specification\]\s*(.*?)^\[/map specification\]\s*$");
        if(matches.Count!=1)throw new InvalidDataException("Evildom map specification is missing or repeated");
        string body=matches[0].Groups[1].Value;
        var placements=ImmutableArray.CreateBuilder<LocalEvildomWarMapPlacement>();
        int end=0;
        foreach(Match match in Regex.Matches(body,@"\G\s*`(map|boss|layered)`\s+(\d+)\s+(\d+)\s+(\d+(?:\s+\d+)*)\s*"))
        {
            var ids=Numbers(match.Groups[4].Value).Select(Id).ToImmutableArray();
            if(ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Evildom placement repeats a map candidate");
            placements.Add(new(match.Groups[1].Value,U8(Integer(match.Groups[2].Value)),U8(Integer(match.Groups[3].Value)),ids));end=match.Index+match.Length;
        }
        if(placements.Count is 0 or >256||!string.IsNullOrWhiteSpace(body[end..]))throw new InvalidDataException("Evildom map specification contains unsupported syntax");
        var mapTexts=new Dictionary<uint,string>();
        string Read(uint map){if(!mapTexts.TryGetValue(map,out string? value)){value=readMap(map);Bounded(value);mapTexts.Add(map,value);}return value;}
        var definition=LocalDungeonCatalog.ParseDefinition(id,parseText,Read,knownMonster,mainline:true,knownAic:knownAic)
            ??throw new InvalidDataException("Evildom dungeon maze is absent");
        if(!definition.QuestConnections.IsEmpty)throw new InvalidDataException("Evildom dungeon cannot require a quest branch");
        var variants=ImmutableArray.CreateBuilder<LocalEvildomWarMapVariant>();
        foreach(var placement in placements)
        foreach(uint map in placement.MapIds)
        {
            LocalDungeonRoom? existing=definition.Rooms.SingleOrDefault(value=>value.X==placement.X&&value.Y==placement.Y&&value.MapId==map);
            var room=existing;
            if(room is null)
            {
                string isolated=$"[minimum required level]\n{definition.MinimumLevel}\n[basis level]\n{definition.BasisLevel}\n[maze info]\n[size]\n1 1\n[greed]\n`A`\n[map specification]\n`map` 0 0 {map}\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n0 0\n[/boss map]\n";
                var baseRoom=definition.Rooms.Single(value=>value.X==placement.X&&value.Y==placement.Y);
                room=LocalDungeonCatalog.ParseDefinition(id,isolated,Read,knownMonster,mainline:true,knownAic:knownAic)!.Start with {X=placement.X,Y=placement.Y,Gates=baseRoom.Gates};
            }
            variants.Add(new(placement.Kind,placement.X,placement.Y,room,Hash(Read(map))){SourceText=Read(map)});
        }
        var warps=Warps(text,definition);
        string sourceHash=Hash(text+"\n"+string.Join('\n',mapTexts.OrderBy(value=>value.Key).Select(value=>value.Key.ToString(CultureInfo.InvariantCulture)+":"+Hash(value.Value))));
        // Admission owns the shared fatigue debit; ordinary clear/drop owners must not award this run.
        definition=definition with {EntryFatigueCost=0,RoomFatigueCost=0,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,Warps=warps,ResourceHash=sourceHash};
        var clearMatches=Regex.Matches(text,@"(?ims)^\[clear condition\]\s*.*?^\[/clear condition\][ \t]*\r?$");
        if(clearMatches.Count!=Regex.Matches(text,@"(?im)^\[clear condition\]\s*$").Count)
            throw new InvalidDataException("Evildom clear condition is incomplete");
        var clear=clearMatches.SelectMany(match=>ParseSections(match.Value)).ToImmutableArray();
        if(!clear.IsEmpty)
        {
            if(clear.Length!=1||clear[0].Name!="clear condition"||!clear[0].Values.IsEmpty||clear[0].Sections.Length!=1)
                throw new InvalidDataException("Evildom clear objective requires one complete typed source");
            var objective=clear[0].Sections[0];
            if(objective.Name!="destroy object"||objective.Values.Length!=2||!objective.Sections.IsEmpty)
                throw new InvalidDataException("Unsupported Evildom clear objective grammar");
            uint target=Id(objective.Values[0]);ushort count=U16(Positive(objective.Values[1]));
            if(count!=1||definition.Rooms.Sum(room=>room.PassiveObjectCodes.Count(code=>code==target))!=1)
                throw new InvalidDataException("Evildom destroy objective does not uniquely bind its frozen passive placement");
            definition=definition with {EvildomClearCondition=new(true,target,count)};
        }
        return new(id,rawFlag,definition){HiddenRawValue=hiddenRaw,UsesRootMazeGrammar=rootMaze,
            DungeonSubtypeRaw=OptionalScalar(text,"evildom war dungeon subtype"),SourceCoinLimit=OptionalScalar(text,"coin limit"),
            ClearConditionsRaw=clear,MapPlacements=placements.ToImmutable(),MapVariants=variants.ToImmutable(),SourceText=text,SourceHash=sourceHash};
    }

    private static ImmutableArray<LocalDungeonWarp> Warps(string text,LocalDungeonDefinition dungeon)
    {
        var edges=ReadMazeWarps(text);
        foreach(var edge in edges)
            if(!dungeon.Rooms.Any(room=>room.X==edge.SourceX&&room.Y==edge.SourceY)||!dungeon.Rooms.Any(room=>room.X==edge.DestinationX&&room.Y==edge.DestinationY))
                throw new InvalidDataException("Evildom warp leaves the declared maze");
        return edges;
    }

    internal static ImmutableArray<LocalDungeonWarp> ReadMazeWarps(string text)
    {
        var sections=Regex.Matches(text,@"(?ims)^\[warp map condition\]\s*(.*?)^\[/warp map condition\]\s*$");
        int declarations=Regex.Matches(text,@"(?im)^\[warp map condition\]\s*$").Count;
        if(sections.Count!=declarations)throw new InvalidDataException("Evildom warp section is incomplete");
        if(sections.Count==0)return [];
        if(sections.Count!=1)throw new InvalidDataException("Evildom warp section is repeated");
        string body=sections[0].Groups[1].Value;int end=0;var result=ImmutableArray.CreateBuilder<LocalDungeonWarp>();
        foreach(Match row in Regex.Matches(body,@"\G\s*\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)\s*",RegexOptions.IgnoreCase))
        {
            var edge=new LocalDungeonWarp(U8(Integer(row.Groups[1].Value)),U8(Integer(row.Groups[2].Value)),U8(Integer(row.Groups[3].Value)),U8(Integer(row.Groups[4].Value)));
            result.Add(edge);end=row.Index+row.Length;
        }
        if(result.Count is 0 or >256||!string.IsNullOrWhiteSpace(body[end..])||result.Distinct().Count()!=result.Count)throw new InvalidDataException("Evildom warp declaration is malformed or repeated");
        return result.ToImmutable();
    }

    private sealed class SectionNode(string name)
    {public readonly string Name=name;public readonly List<int> Values=[];public readonly List<SectionNode> Children=[];public LocalEvildomWarRawSection Freeze()=>new(Name,Values.ToImmutableArray(),Children.Select(value=>value.Freeze()).ToImmutableArray());}
    private static ImmutableArray<LocalEvildomWarRawSection> ParseSections(string text)
    {
        Bounded(text);var tags=Regex.Matches(text,@"(?im)^\[(/?)([^\]\r\n]+)\][ \t]*\r?$ ",RegexOptions.IgnorePatternWhitespace);
        var containers=tags.Where(tag=>tag.Groups[1].Value=="/").Select(tag=>tag.Groups[2].Value.ToLowerInvariant()).ToHashSet();
        var root=new SectionNode("");var stack=new Stack<SectionNode>();stack.Push(root);
        for(int index=0;index<tags.Count;index++)
        {
            var tag=tags[index];string name=tag.Groups[2].Value.ToLowerInvariant();
            string content=text[(tag.Index+tag.Length)..(index+1<tags.Count?tags[index+1].Index:text.Length)];
            if(tag.Groups[1].Value=="/")
            {
                if(stack.Count==1||stack.Pop().Name!=name||!string.IsNullOrWhiteSpace(content))throw new InvalidDataException("Evildom rules contain an unmatched closing section");
                continue;
            }
            var node=new SectionNode(name);node.Values.AddRange(Numbers(content));stack.Peek().Children.Add(node);
            if(containers.Contains(name))stack.Push(node);
        }
        if(tags.Count==0||!string.IsNullOrWhiteSpace(text[..tags[0].Index])||stack.Count!=1)throw new InvalidDataException("Evildom rules sections are incomplete");
        return root.Children.Select(value=>value.Freeze()).ToImmutableArray();
    }
    private static Dictionary<ushort,ImmutableArray<int>> ModeRows(ImmutableArray<ImmutableArray<int>> rows)
    {
        var result=new Dictionary<ushort,ImmutableArray<int>>();
        foreach(var row in rows)if(row.Length<2||!Supported.Contains(U16(row[0]))||!result.TryAdd(U16(row[0]),row))throw new InvalidDataException("Evildom rule mode is missing unsupported or repeated");
        if(result.Count!=Supported.Length)throw new InvalidDataException("Evildom rules do not declare every mode");return result;
    }
    private static LocalEvildomWarRawSection One(ImmutableArray<LocalEvildomWarRawSection> sections,string name)
    {var found=sections.Where(value=>value.Name==name).ToArray();if(found.Length!=1)throw new InvalidDataException("Evildom rule is absent or repeated: "+name);return found[0];}
    private static int Scalar(ImmutableArray<LocalEvildomWarRawSection> sections,string name)
    {var value=One(sections,name);if(value.Values.Length!=1||!value.Sections.IsEmpty)throw new InvalidDataException("Evildom scalar requires exactly one source value");return value.Values[0];}
    private static int? OptionalScalar(string text,string name)
    {
        var found=Regex.Matches(text,@"(?ims)^\["+Regex.Escape(name)+@"\]\s*(.*?)(?=^\[|\z)");
        if(found.Count==0)return null;
        if(found.Count!=1)throw new InvalidDataException("Evildom dungeon scalar is repeated");
        var values=Numbers(found[0].Groups[1].Value);if(values.Length!=1)throw new InvalidDataException("Evildom dungeon scalar requires one value");return values[0];
    }
    private static LocalEvildomWarAreaPosition Area(LocalEvildomWarRawSection section)
    {var values=section.Values;if(values.Length!=4)throw new InvalidDataException("Evildom area requires four source values");return new(U8(values[0]),U8(values[1]),U16(values[2]),U16(values[3]));}
    private static ImmutableArray<ImmutableArray<int>> Rows(ImmutableArray<int> values,int width)
    {if(values.IsEmpty||values.Length%width!=0)throw new InvalidDataException("Evildom source row width is invalid");return values.Chunk(width).Select(value=>value.ToImmutableArray()).ToImmutableArray();}
    private static ImmutableArray<int> Numbers(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(Integer).ToImmutableArray();
    private static int Integer(string text)=>int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value)?value:throw new InvalidDataException("Evildom source integer is invalid");
    private static int Positive(int value)=>value>0?value:throw new InvalidDataException("Evildom source value must be positive");
    private static int Nonnegative(int value)=>value>=0?value:throw new InvalidDataException("Evildom source value must be nonnegative");
    private static byte U8(int value)=>value is >=0 and <=byte.MaxValue?(byte)value:throw new InvalidDataException("Evildom source value exceeds byte width");
    private static ushort U16(int value)=>value is >=0 and <=ushort.MaxValue?(ushort)value:throw new InvalidDataException("Evildom source value exceeds ushort width");
    private static uint Id(int value)=>(uint)Positive(value);
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static void Bounded(string text){if(string.IsNullOrWhiteSpace(text)||Encoding.UTF8.GetByteCount(text)>Budget)throw new InvalidDataException("Evildom resource is empty or exceeds preparation capacity");}
}
