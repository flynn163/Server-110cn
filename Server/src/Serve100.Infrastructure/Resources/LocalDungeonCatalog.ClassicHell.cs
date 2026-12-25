using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    public LocalClassicHellPlan? PrepareClassicHell(int gate, LocalDungeonDefinition definition, uint seed)
    {
        if (!IsClient110 || gate < 0 || !definition.HellDungeon || definition.DisableDrops
            || !definition.QuestConnections.IsEmpty || definition.MaterialEntryCost is not null)
            return null;

        var budget = resources.BudgetPolicy;
        var dungeons = resources.ReadIndex("dungeon", budget.MaxListBytes);
        if (!dungeons.Entries.TryGetValue(definition.Id, out var dungeonPath))
            return null;
        string dungeon = resources.ReadText(dungeonPath, budget.MaxScriptBytes);
        var worlds = resources.ReadIndex("worldmap", budget.MaxListBytes);
        string world = worlds.Entries.TryGetValue((uint)gate, out var worldPath)
            ? resources.ReadText(worldPath, budget.MaxScriptBytes) : "";
        var maps = resources.ReadIndex("map", budget.MaxListBytes);
        var monsters = resources.ReadIndex("monster", budget.MaxListBytes);
        var aics = resources.ReadIndex("aicharacter", budget.MaxListBytes);
        var stackables = resources.ReadIndex("stackable", budget.MaxListBytes);
        var objectTypes = new LocalMonsterObjectTypes(resources, monsters.Entries);

        string ReadMap(uint id) => maps.Entries.TryGetValue(id, out var path)
            ? resources.ReadDungeonMapText(path, budget.MaxScriptBytes) : "";
        string? TicketName(uint id) => stackables.Entries.TryGetValue(id, out var path)
            ? Section(resources.ReadText(path, budget.MaxScriptBytes), "name", optional:true).Trim().Trim('`')
            : null;
        string hellGroups=resources.ReadText("etc/hellparty.etc", budget.MaxScriptBytes);
        string rewardHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalClassicHellFinalReward.Policy+"\n"+hellGroups+"\n"
            +resources.Probe("etc/itemdropinfo_monster_hell.etc").Sha256)));
        var plan=ParseClassicHell(definition, seed, dungeon, world, ReadMap,
            hellGroups,
            id => monsters.Entries.ContainsKey(id), id => aics.Entries.ContainsKey(id), TicketName, objectTypes.Lookup);
        if(plan is null)return null;
        return plan with {HellType=2, FinalReward=plan.FinalReward is {} reward?reward with {PolicyHash=rewardHash}:null};
    }

    internal static LocalClassicHellPlan? ParseClassicHell(LocalDungeonDefinition definition, uint seed,
        string dungeon, string world, Func<uint, string> readMap, string hellGroups,
        Func<uint, bool> knownMonster, Func<uint, bool> knownApc, Func<uint, string?> ticketName,
        Func<uint, string?>? objectTypes = null)
    {
        // An Inferno has its own map and selector. A shared C16 marker and
        // a positive ticket count never grant the legacy room-replacement owner.
        if (Match(dungeon, @"^\[inferno dungeon\]").Success)
            return null;

        var mazes = Regex.Split(dungeon, @"(?im)^\[maze info\]\s*$");
        if (definition.MazeIndex + 1 >= mazes.Length)
            return null;
        var maze = mazes[definition.MazeIndex + 1];
        var header = mazes[0];
        string Bound(string tag)
        {
            string value = Section(maze, tag, optional:true);
            return value.Length > 0 ? value : Section(header, tag, optional:true);
        }

        if (Numbers(Bound("hell dungeon")) is not [1]
            || Numbers(Section(maze, "escape hell", optional:true)).Any(value => value != 0))
            return null;

        uint itemId, count;
        var additional = Numbers(Bound("hell party required item count add"));
        if (additional is [> 0 and <= uint.MaxValue, > 0 and <= uint.MaxValue])
        {
            itemId = (uint)additional[0];
            count = (uint)additional[1];
        }
        else
        {
            if (additional.Length != 0 || Numbers(Bound("hell party required item count")) is not [> 0 and <= uint.MaxValue] cost
                || Numbers(Section(world, "hell dungeon", optional:true)) is not [1]
                || Numbers(Section(world, "item condition", optional:true)) is not [> 0 and <= uint.MaxValue] worldItem)
                return null;
            itemId = (uint)worldItem[0];
            count = (uint)cost[0];
        }
        string? material = ticketName(itemId);
        if (string.IsNullOrWhiteSpace(material))
            return null;

        var positions = Numbers(Bound("seal door pos"));
        var mapIds = Numbers(Bound("seal door map index"));
        if (positions.Length != mapIds.Length * 2 || mapIds.Length == 0
            || positions.Any(x => x is < 0 or >= byte.MaxValue)
            || mapIds.Any(x => x is <= 0 or > uint.MaxValue))
            return null;

        // The client activates these rows through the map's native special passive
        // object. Tag 0 references monster.lst, tag 1 references aicharacter.lst.
        string difficulty=Block(hellGroups,"difficulty",optional:true);
        var countRows=Matches(difficulty,@"`([A-D])`\s+(\d+)\s+\d+\s+\d+\s+\d+\s+\d+").ToArray();
        if(countRows.Length!=4||countRows.Select(row=>row.Groups[1].Value).Distinct().Count()!=4
            ||Numbers(difficulty).FirstOrDefault()!=4)return null;
        var rollCounts=new Dictionary<char,byte>();
        foreach(var row in countRows)
        {
            if(!byte.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte rolls)
                ||rolls>LocalDungeonDropRules.MaximumDropsPerDeath)return null;
            rollCounts.Add(row.Groups[1].Value[0],rolls);
        }
        string rewardHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalClassicHellFinalReward.Policy+"\n"+hellGroups)));
        var groups = new Dictionary<int, (char Difficulty, ImmutableArray<(uint Code, bool Apc)> Actors)>();
        foreach (var group in Matches(hellGroups, @"^\[group index\]\s*(\d+)\s*^\[group\]\s*`([A-D])`\s*(.*?)^\[/group\]"))
        {
            if (!int.TryParse(group.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                continue;
            var entries = Numbers(group.Groups[3].Value);
            if (entries.Length == 0 || entries.Length % 2 != 0)
                continue;
            var actors = ImmutableArray.CreateBuilder<(uint, bool)>();
            foreach (var row in entries.Chunk(2))
            {
                if (row[0] is <= 0 or > uint.MaxValue || row[1] is not (0 or 1)
                    || !(row[1] == 1 ? knownApc((uint)row[0]) : knownMonster((uint)row[0])))
                    break;
                actors.Add(((uint)row[0], row[1] == 1));
            }
            if (actors.Count * 2 == entries.Length)
                groups.TryAdd(id, (group.Groups[2].Value[0],actors.ToImmutable()));
        }

        var plans = new List<LocalClassicHellPlan>();
        for (int i = 0; i < mapIds.Length; i++)
        {
            byte x = (byte)positions[i * 2], y = (byte)positions[i * 2 + 1];
            uint map = (uint)mapIds[i];
            var baseRoom = definition.Rooms.FirstOrDefault(r => (r.X, r.Y) == (x, y));
            if (baseRoom is null && (definition.Start.X, definition.Start.Y) == (x, y))
                baseRoom = definition.Start;
            if (baseRoom is null || (definition.BossX, definition.BossY) == (x, y) || baseRoom.CinematicLayer is not null)
                continue;
            string mapText = readMap(map);
            string special = Block(mapText, "special passive object", optional:true);
            // Native pillar is the first special row, which can be followed by
            // ordinary traps/items. Require exactly one hellparty marker and do
            // not mistake unrelated special rows for encounter actors.
            if(Matches(special,@"\x60\[hellparty\]\x60").Count()!=1)continue;
            var marker = Match(special, @"\A\s*\d+\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+\x60\[hellparty\]\x60([^\x60]+)\x60\[/hellparty\]\x60(?:\s|\z)");
            var triples = Numbers(marker.Groups[1].Value);
            if (!marker.Success || triples.Length == 0 || triples.Length % 3 != 0)
                continue;
            var phases = triples.Chunk(3).Where(row => row[0] is > 0 and <= int.MaxValue
                && row[1] is > 0 and <= uint.MaxValue && row[2] is > 0 and <= ushort.MaxValue)
                .GroupBy(row => (ushort)row[2]).OrderBy(group => group.Key).ToArray();
            if (phases.Length == 0)
                continue;

            byte level = definition.BasisLevel > 0 ? definition.BasisLevel : definition.MinimumLevel;
            if (level == 0)
                continue;
            // Reuse the ordinary parser for the replacement map rather than
            // inheriting the original tile's spawn order, NPCs or passive objects.
            string singleRoom = $"""
                [basis level]
                {level}
                [size]
                1 1
                [greed]
                AA
                [map specification]
                `map` 0 0 {map}
                [/map specification]
                [start map]
                0 0
                [/start map]
                [boss map]
                0 0
                [/boss map]
                """;
            LocalDungeonRoom materialized;
            try
            {
                materialized = ParseMazeDefinition(definition.Id, singleRoom, singleRoom, 0,
                    id => id == map ? mapText : readMap(id), knownMonster, true, knownApc,
                    objectTypes, optionalRank:true, isClient110:true).Start;
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            {
                continue;
            }
            var spawns = materialized.Monsters.ToBuilder();
            bool fullEncounter = true;
            LocalClassicHellFinalReward? finalReward=null;
            foreach (var phase in phases)
            {
                var choices = phase.Where(row => groups.ContainsKey((int)row[0])).ToArray();
                if (choices.Length != phase.Count())
                {
                    fullEncounter = false;
                    break;
                }
                ulong total = choices.Aggregate(0UL, (sum, row) => sum + (uint)row[1]);
                ulong pick = ((ulong)seed * 2654435761UL + map + (ulong)phase.Key * 2246822519UL) % total;
                foreach (var row in choices)
                {
                    if (pick >= (uint)row[1])
                    {
                        pick -= (uint)row[1];
                        continue;
                    }
                    var selected=groups[(int)row[0]];
                    finalReward=new(phase.Key,(int)row[0],selected.Difficulty,rollCounts[selected.Difficulty],rewardHash);
                    foreach (var actor in selected.Actors)
                        spawns.Add(new LocalDungeonMonster(actor.Code, level, 0, BlocksRoom:true)
                            { HellPhase = phase.Key, ClassicHellApc = actor.Apc });
                    break;
                }
            }
            if (!fullEncounter || finalReward is null || spawns.Count + materialized.Companions.Length > byte.MaxValue)
                continue;

            string title = Section(header, "name", optional:true).Trim().Trim('`');
            var admission = new LocalMaterialEntryCost(itemId, count, material,
                title.Length == 0 ? "旧深渊" : title, []);
            plans.Add(new LocalClassicHellPlan(admission, x, y, materialized with
            {
                X = x, Y = y, Gates = baseRoom.Gates, Monsters = spawns.ToImmutable()
            }, 0){FinalReward=finalReward});
        }

        return plans.Count == 0 ? null : plans[(int)(seed % (uint)plans.Count)];
    }
}
