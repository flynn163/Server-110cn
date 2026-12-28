using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalGuildDungeonCatalog(PvfResourceProvider resources):ILocalGuildDungeonCatalog
{
    private const int Budget=1024*1024;
    private const string Directory="etc/guild/guilddungeon/";
    private readonly object _gate=new();
    private sealed record Snapshot(LocalGuildDungeonResources Rules,ImmutableArray<LocalDungeonDefinition> Dungeons);
    private Snapshot? _snapshot;
    private ImmutableArray<LocalDungeonDefinition> _freeEntryDefinitions=[];
    private int _client110Availability;
    private int _client110FreeEntry;
    public bool SupportsConquest=>!resources.BudgetPolicy.IsClient110||Volatile.Read(ref _client110Availability)>0;
    public bool SupportsFreeEntry=>SupportsConquest||Volatile.Read(ref _client110FreeEntry)>0;
    public LocalGuildDungeonResources Resources=>SupportsConquest?Current().Rules:
        throw new InvalidDataException(LocalGuildDungeonRules.UnavailableConquest);
    public ImmutableArray<LocalDungeonDefinition> Definitions=>SupportsConquest?Current().Dungeons:_freeEntryDefinitions;

    public bool PrepareConquestAvailability()
    {
        if(!resources.BudgetPolicy.IsClient110)return true;
        lock(_gate)
        {
            if(_client110Availability!=0)return _client110Availability>0;
            string list=resources.ReadText(Directory+"guilddungeonstyle.lst",Budget);
            string path=StylePath(list);
            string style=resources.ReadText(path,Budget);
            if(IsKnownClient110StyleWithoutConquestRewards(list,style))
            {
                string styleHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",list,style))));
                var ids=Blocks(style,"dungeon").Select(block=>Scalar(block,"dungeon index")).ToImmutableArray();
                _freeEntryDefinitions=LoadDungeonDefinitions(ids,styleHash);
                Volatile.Write(ref _client110FreeEntry,1);
                Volatile.Write(ref _client110Availability,-1);
                return false;
            }
            // Only publish admission after the compatible style and its full definitions have been prepared.
            _=Current(list,style);
            Volatile.Write(ref _client110Availability,1);
            return true;
        }
    }
    public ImmutableArray<uint> Available(LocalCharacter character)=>!character.Gameplay.Initialized||character.Gameplay.Guild is null?[]:
        Definitions.Where(d=>character.Level>=d.MinimumLevel).Select(d=>d.Id).Distinct().Order().ToImmutableArray();
    public byte? MinimumEntryLevel(uint id,LocalCharacter character)=>character.Gameplay.Guild is null?null:
        Definitions.FirstOrDefault(d=>d.Id==id)?.MinimumLevel;
    public LocalDungeonDefinition? Get(uint id,LocalCharacter character,byte difficulty,uint seed)
    {
        if(!character.Gameplay.Initialized||character.Gameplay.Guild is null||(difficulty!=2&&(!SupportsFreeEntry||SupportsConquest||difficulty!=0)))return null;
        var variants=Definitions.Where(d=>d.Id==id&&character.Level>=d.MinimumLevel).OrderBy(d=>d.MazeIndex).ToArray();
        if(variants.Length==0)return null;
        var source=variants[seed%(uint)variants.Length];
        var rooms=source.Rooms.Select(room=>Scale(room,character.Level)).ToImmutableArray();
        return source with {BasisLevel=character.Level,Start=rooms.Single(room=>room.X==source.Start.X&&room.Y==source.Start.Y),Rooms=rooms};
    }
    private static LocalDungeonRoom Scale(LocalDungeonRoom room,byte level)=>room with
        {Monsters=room.Monsters.Select(monster=>monster with {Level=level}).ToImmutableArray()};
    private Snapshot Current(string? list=null,string? style=null)
    {
        lock(_gate)
        {
            if(_snapshot is not null)return _snapshot;
            list??=resources.ReadText(Directory+"guilddungeonstyle.lst",Budget);
            style??=resources.ReadText(StylePath(list),Budget);
            var worlds=resources.ReadIndex("worldmap",Budget);
            if(!worlds.Entries.TryGetValue(LocalGuildDungeonRules.Gate,out string? worldPath))throw new InvalidDataException("Guild worldmap37 is absent");
            string world=resources.ReadText(worldPath,Budget);var rules=Parse(list,style,world);
            var definitions=LoadDungeonDefinitions(rules.Dungeons.Select(r=>r.Id),rules.Hash);
            _snapshot=new(rules,definitions);return _snapshot;
        }
    }
    private ImmutableArray<LocalDungeonDefinition> LoadDungeonDefinitions(IEnumerable<uint> dungeonIds,string styleHash)
    {
        var dungeons=resources.ReadIndex("dungeon",Budget);var maps=resources.ReadIndex("map",Budget);var monsters=resources.ReadIndex("monster",Budget);
        var types=new LocalMonsterObjectTypes(resources,monsters.Entries);
        var definitions=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
        foreach(uint id in dungeonIds)
        {
            if(!dungeons.Entries.TryGetValue(id,out string? dungeonPath))throw new InvalidDataException("Guild dungeon index entry is absent");
            string text=resources.ReadText(dungeonPath,Budget);
            if(Scalar(text,"guild dungeon")!=1||Scalar(text,"enter without fatigue")!=1||Scalar(text,"mob level charac level replace flag")!=1
                ||Scalar(text,"designate dungeon difficulty")!=2||!Regex.IsMatch(text,@"(?im)^\s*\[no fatigue\]\s*$"))
                throw new InvalidDataException("Guild dungeon lacks its native qualification, fixed difficulty or fatigue policy");
            int count=Regex.Matches(text,@"(?im)^\s*\[maze info\]\s*$").Count;
            if(count is <1 or >byte.MaxValue)throw new InvalidDataException("Guild dungeon maze count is invalid");
            for(int maze=0;maze<count;maze++)
            {
                var parsed=LocalDungeonCatalog.ParseDefinition(id,text,map=>maps.Entries.TryGetValue(map,out string? mapPath)
                    ?resources.ReadText(mapPath,Budget):throw new InvalidDataException("Guild dungeon room is absent"),
                    code=>monsters.Entries.ContainsKey(code),maze,mainline:true,objectTypes:types.Lookup)
                    ??throw new InvalidDataException("Guild dungeon ordinary maze is absent");
                if(!parsed.QuestConnections.IsEmpty||parsed.MinimumLevel!=50||parsed.Difficulty!=2)
                    throw new InvalidDataException("Guild dungeon minimum level or ordinary maze qualification differs");
                definitions.Add(parsed with {SelectableDifficulties=[2],EntryFatigueCost=0,RoomFatigueCost=0,
                    ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(styleHash+parsed.ResourceHash)))});
            }
        }
        return definitions.ToImmutable();
    }
    internal static bool IsKnownClient110StyleWithoutConquestRewards(string list,string style)
    {
        if(!StylePath(list).Equals(Directory+"0_2Way6Dungeon.etc",StringComparison.OrdinalIgnoreCase)
            ||Blocks(style,"repeat clear bonus reward").Length!=0||Blocks(style,"dungeon reset info").Length!=0
            ||Blocks(style,"reward").Length!=0||Blocks(style,"gauge ratio").Length!=0||Blocks(style,"item").Length!=0
            ||Scalar(style,"final dungeon")!=8508)
            return false;
        var dungeons=Blocks(style,"dungeon").Select(block=>Scalar(block,"dungeon index")).ToArray();
        return dungeons.Length==6&&dungeons.Distinct().Count()==6&&dungeons.All(LocalGuildDungeonRules.Supported);
    }

    private static string StylePath(string list)
    {
        var rows=Regex.Matches(list,@"(?m)^\s*(\d+)\s+`([^`]+)`\s*$");
        var matches=rows.Where(row=>row.Groups[1].Value=="0").ToArray();
        if(matches.Length!=1)throw new InvalidDataException("Guild dungeon native style0 is absent or duplicated");
        string name=matches[0].Groups[2].Value.Replace('\\','/');
        if(name.Contains('/')||name.Contains(':')||name is "" or "." or ".."||!name.EndsWith(".etc",StringComparison.OrdinalIgnoreCase)||name.Any(char.IsControl))
            throw new InvalidDataException("Guild dungeon style leaves its resource namespace");
        return Directory+name;
    }
    private static string[] Blocks(string text,string tag)
    {
        var starts=Regex.Matches(text,@"(?im)^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\r?$");
        return starts.Select(start=>
        {
            string tail=text[(start.Index+start.Length)..];
            var close=Regex.Match(tail,@"(?im)^[ \t]*\[/"+Regex.Escape(tag)+@"\][ \t]*\r?$");
            var next=Regex.Match(tail,@"(?m)^[ \t]*\[/?[^\]\r\n]+\]");
            return tail[..(close.Success?close.Index:next.Success?next.Index:tail.Length)].Trim();
        }).ToArray();
    }
    private static uint[] Numbers(string value)=>Regex.Split(value.Trim(),@"\s+").Where(s=>s.Length!=0)
        .Select(s=>uint.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)?number:throw new InvalidDataException("Guild dungeon expected an unsigned resource integer")).ToArray();
    private static uint[] Field(string text,string tag)
    {
        var blocks=Blocks(text,tag);if(blocks.Length!=1)throw new InvalidDataException("Guild dungeon requires exactly one "+tag);
        return Numbers(blocks[0]);
    }
    private static uint Scalar(string text,string tag)
    {var values=Field(text,tag);return values.Length==1?values[0]:throw new InvalidDataException("Guild dungeon scalar width differs: "+tag);}
    public static LocalGuildDungeonResources Parse(string list,string style,string world)
    {
        _=StylePath(list);
        var dungeonBlocks=Blocks(style,"dungeon");
        if(dungeonBlocks.Length!=Regex.Matches(style,@"(?im)^\s*\[/dungeon\]\s*$").Count)
            throw new InvalidDataException("Guild dungeon block is not closed");
        var rules=dungeonBlocks.Select(block=>
        {
            var requires=Blocks(block,"required dungeon conquest");
            if(requires.Length>1)throw new InvalidDataException("Guild dungeon prerequisites repeat");
            var rewards=Blocks(block,"gauge ratio");
            if(rewards.Length!=Regex.Matches(block,@"(?im)^\s*\[/gauge ratio\]\s*$").Count)
                throw new InvalidDataException("Guild dungeon reward block is not closed");
            return new LocalGuildDungeonRule(Scalar(block,"dungeon index"),Scalar(block,"gauge limit"),Scalar(block,"gauge on clear"),
                checked((byte)Scalar(block,"conquest gauge ratio")),requires.Length==0?[]:Numbers(requires[0]).ToImmutableArray(),rewards.Select(reward=>
                {
                    // The ratio is the leading scalar before the reward's child tags.
                    var head=Regex.Match(reward,@"^\s*(\d+)\s*(?:\r?\n|$)");var item=Field(reward,"item");
                    if(!head.Success||item.Length!=2)throw new InvalidDataException("Guild dungeon reward width differs");
                    return new LocalGuildDungeonReward(checked((byte)uint.Parse(head.Groups[1].Value,CultureInfo.InvariantCulture)),item[0],item[1],Scalar(reward,"contribute"));
                }).ToImmutableArray());
        }).ToImmutableArray();
        var repeat=Field(style,"repeat clear bonus reward");var reset=Field(style,"dungeon reset info");var party=Field(style,"party buff list");
        if(repeat.Length!=2||reset.Length!=2||party.Length%2!=0)throw new InvalidDataException("Guild dungeon repeat, reset or party row width differs");
        var buffs=ImmutableDictionary.CreateBuilder<byte,ushort>();
        foreach(var row in party.Chunk(2))if(!buffs.TryAdd(checked((byte)row[0]),checked((ushort)row[1])))throw new InvalidDataException("Guild dungeon party buff repeats");
        var result=new LocalGuildDungeonResources(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",list,style,world)))),
            Scalar(style,"final dungeon"),rules,repeat[0],repeat[1],reset[0],checked((byte)reset[1]),checked((byte)Scalar(style,"level difference")),
            Scalar(style,"delete item"),buffs.ToImmutable());
        LocalGuildDungeonRules.Validate(result);
        string[] selectors=Blocks(world,"dungeon");
        if(selectors.Length!=1)throw new InvalidDataException("Guild worldmap requires one ordinary dungeon selector");
        var rows=Regex.Matches(selectors[0],@"(-?\d+)").Select(m=>long.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
        if(rows.Length!=rules.Length*2||rows.Chunk(2).Any(row=>row.Length!=2||row[1]!=-1)||!rows.Chunk(2).Select(row=>row[0]).Order().SequenceEqual(rules.Select(r=>(long)r.Id).Order()))
            throw new InvalidDataException("Guild worldmap ordinary selectors differ from its native style");
        return result;
    }
}
