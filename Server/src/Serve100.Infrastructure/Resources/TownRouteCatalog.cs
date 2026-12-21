using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>A bounded, immutable catalog of the town36 roads declared by the supplied PVF.</summary>
internal sealed partial class TownRouteCatalog : ILocalTownRoutes
{
    private const int MaximumBytes = 1024 * 1024;
    private const int MaximumTowns = 256;
    private const int MaximumMaps = 4096;
    private const string WarpGateButtonListResource = "etc/warpgatebuttonlist.cos";
    private static readonly AreaKey Home = new(38, 1);
    private static readonly AreaKey Outdoor = new(38, 0);
    private static readonly AreaKey TeachingRoomReturn = new(117, 1);
    private static readonly AreaKey MarriageRoom = new(101, 0);
    private static readonly ImmutableHashSet<ushort> PhaseExemptAreaZero =
        ImmutableHashSet.Create<ushort>(19, 32, 51, 57, 59, 65, 129, 67, 81, 119, 124, 83, 126, 93, 94, 85, 47, 98);
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate = new();
    private Snapshot? _snapshot;
    public bool RelaxedClient110QuestGates { get; set; }
    private readonly record struct AreaKey(ushort Town, ushort Area);
    private sealed record Permission(byte Level, ImmutableArray<ushort> All, ImmutableArray<ushort> Any,
        ImmutableArray<ushort> Except, bool Blocked)
    {
        public ImmutableArray<ushort> Started { get; init; }=[];
        public ImmutableArray<ushort> ActiveAny { get; init; }=[];
        public bool DeathValleyEpisode { get; init; }
        public byte? ForceLevelMin { get; init; }
        public bool SaintLandStoryQualified { get; init; }
        public static readonly Permission Empty = new(0, [], [], [], false);
        public bool Unconditional => !Blocked && All.IsEmpty && Any.IsEmpty && Except.IsEmpty && Started.IsEmpty && ActiveAny.IsEmpty;
        public string Signature => $"{Level}:{Blocked}:{ForceLevelMin}:{string.Join(',', All)}:{string.Join(',', Any)}:{string.Join(',', Except)}:{string.Join(',', Started)}:{string.Join(',', ActiveAny)}:{DeathValleyEpisode}:{SaintLandStoryQualified}";
        public bool Allows(byte level, LocalCharacter? character, bool relaxedQuestGates = false)
        {
            if (Blocked) return false;
            bool forceLevelAllowed = ForceLevelMin is { } fl && level >= fl;
            if (!forceLevelAllowed && level < Level) return false;
            if (character is null) return Unconditional || forceLevelAllowed;
            if (forceLevelAllowed)
            {
                bool ClearedCheck(ushort id) => character.Gameplay.Quests.Cleared.GetValueOrDefault(id) != 0;
                return !Except.Any(ClearedCheck);
            }
            bool Cleared(ushort id) => character.Gameplay.Quests.Cleared.GetValueOrDefault(id) != 0;
            bool QuestOk(ushort id) => Cleared(id)
                || (relaxedQuestGates && !character.Gameplay.Quests.Active.ContainsKey(id));
            return All.All(QuestOk) && (Any.IsEmpty || Any.Any(QuestOk)) && !Except.Any(Cleared)
                && Started.All(id=>Cleared(id) || character.Gameplay.Quests.Active.ContainsKey(id))
                && (ActiveAny.IsEmpty || ActiveAny.Any(id=>character.Gameplay.Quests.Active.ContainsKey(id))
                    ||DeathValleyEpisode&&DeathValleyChapterCleared(character));
        }
    }
    private sealed record PhaseRule(string Kind, int Id, int Index);
    private sealed record Area(AreaKey Key, string Path, Permission Permission, ImmutableArray<string> Phases,
        LocalTownPoint? Gate, int? DungeonGate);
    private sealed record Map(ImmutableDictionary<AreaKey, Permission> Routes, ImmutableArray<string> Issues,
        ImmutableArray<string> MetadataTags, int DeclaredRoutes,
        ImmutableArray<TownNpcPlacements.Placement> Npcs, bool AirshipRoomMenu, bool DockMenu)
    {
        public ImmutableArray<RoomDoor> RoomDoors { get; init; }=[];
        public ImmutableArray<RoomDoor> DungeonGateDoors { get; init; }=[];
        public ImmutableArray<RoomDoor> WalkRegions { get; init; }=[];
        public ImmutableArray<RoomDoor> StreetGates { get; init; }=[];
        public bool HasWalkGeometry { get; init; }
        public bool HasOrdinaryOutdoorDoor { get; init; }
        public bool HasMarriageRoomDoor { get; init; }
        public bool UsesImportedRoomExit { get; init; }
    }
    private sealed record Snapshot(ImmutableDictionary<AreaKey, Area> Areas,
        ImmutableDictionary<string, Map> Maps, ImmutableDictionary<ushort, ImmutableArray<PhaseRule>> Phases,
        ImmutableDictionary<ushort, ImmutableArray<Area>> RoomStreets, LocalTownPoint RoomPoint,
        int Towns, int DeclaredAreas, int DeclaredRoutes, ImmutableArray<ResourceProbe> Probes,
        ImmutableArray<TownRoutingGap> Gaps, ImmutableArray<TownMetadataNote> MetadataNotes,
        ImmutableArray<TownProtocolNote> ProtocolNotes, ImmutableArray<InactiveActivityNpcNote> InactiveActivityNpcs,
        ImmutableArray<SeriaWarpCatalog.Warp> Warps, ImmutableArray<SeriaWarpCatalog.Warp> SpecialDungeonGuideWarps,
        ImmutableArray<NpcWarp> NpcWarps, TransportMenus Menus, ImmutableArray<NpcMove> NpcMoves,
        TownCommerceVisibility? NpcVisibility, DumplingHouse? DumplingHouse);
    private sealed class Gaps
    {
        private readonly HashSet<(ushort, ushort, string, string)> _seen = [];
        private readonly List<TownRoutingGap> _values = [];
        private readonly HashSet<(ushort, ushort, string, string)> _seenProtocol = [];
        private readonly List<TownProtocolNote> _protocol = [];
        public void Add(AreaKey key, string path, string reason)
        {
            if (TownStartupDiagnostics.IsProtocolBoundaryReason(reason, out string category))
            {
                if (_seenProtocol.Add((key.Town, key.Area, path.ToLowerInvariant(), reason)))
                    _protocol.Add(new(key.Town, key.Area, path, category, reason));
                return;
            }
            if (_seen.Add((key.Town, key.Area, path.ToLowerInvariant(), reason)))
                _values.Add(new(key.Town, key.Area, path, reason));
        }
        public ImmutableArray<TownRoutingGap> Freeze() => _values.ToImmutableArray();
        public ImmutableArray<TownProtocolNote> FreezeProtocolNotes() => _protocol.ToImmutableArray();
    }

    public TownRouteCatalog(PvfResourceProvider resources) => _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    private TownRouteCatalog(Snapshot snapshot) => _snapshot = snapshot;
    public int Prepare() => Current().Areas.Count;
    public int TownCount => Current().Towns;
    public int DeclaredAreaCount => Current().DeclaredAreas;
    public int DeclaredRouteCount => Current().DeclaredRoutes;
    public ImmutableArray<ResourceProbe> ResourceProbes => Current().Probes;
    public ImmutableArray<TownRoutingGap> CatalogGaps => Current().Gaps;
    public ImmutableArray<TownMetadataNote> MetadataNotes => Current().MetadataNotes;
    public ImmutableArray<TownProtocolNote> ProtocolNotes => Current().ProtocolNotes;
    public ImmutableArray<InactiveActivityNpcNote> InactiveActivityNpcs => Current().InactiveActivityNpcs;
    public LocalTownPoint RoomEntryPoint => Current().RoomPoint;

    public static TownRouteCatalog Parse(IReadOnlyDictionary<ushort, string> townDefinitions,
        IReadOnlyDictionary<string, string> maps, string? xui = null,IReadOnlyDictionary<uint,string>? npcDefinitions=null,
        string? dock = null, string? board = null, bool isClient110 = false, string? warpButtons = null,
        string? dungeonGuide = null)
    {
        ArgumentNullException.ThrowIfNull(townDefinitions);
        ArgumentNullException.ThrowIfNull(maps);
        if (maps.Count > MaximumMaps) throw new InvalidDataException("Town map catalog exceeds its entry capacity");
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in maps)
        {
            string key = Path(path, "map", ".map");
            Bounded(text);
            if (!normalized.TryAdd(key, text) && normalized[key] != text)
                throw new InvalidDataException("Town map has conflicting case-insensitive definitions");
        }
        return new(Build(townDefinitions.Select(row => (row.Key, $"town/synthetic-{row.Key}.twn", row.Value)),
            path => TownResourcePathResolver.ResolveText(path, candidate => normalized.GetValueOrDefault(candidate), out _)
                ?? throw new FileNotFoundException("Town map is unavailable", path), [], xui,npcDefinitions,dock,board,
            isClient110Override:isClient110,warpButtons:warpButtons,dungeonGuide:dungeonGuide));
    }

    private Snapshot Current()
    {
        lock (_gate)
        {
            if (_snapshot is not null) return _snapshot;
            var resources = _resources!;
            bool isClient110 = resources.BudgetPolicy.IsClient110;
            int listBudget = isClient110 ? resources.BudgetPolicy.MaxListBytes : MaximumBytes;
            int scriptBudget = isClient110 ? resources.BudgetPolicy.MaxScriptBytes : MaximumBytes;
            var probes = new List<ResourceProbe>();
            var probedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddProbe(string probePath)
            {
                if (probedPaths.Add(probePath)) probes.Add(resources.Probe(probePath));
            }
            var index = resources.ReadIndex("town", listBudget);
            AddProbe(index.SourcePath);
            if (index.Entries.Count > MaximumTowns) throw new InvalidDataException("Town index exceeds its entry capacity");
            var definitions = new List<(ushort Town, string Path, string Text)>();
            var preGaps = new List<TownRoutingGap>();
            foreach (var (id, source) in index.Entries.OrderBy(row => row.Key))
            {
                if (id is < 0 or > byte.MaxValue)
                {
                    if (isClient110)
                    {
                        preGaps.Add(new(0, 0, source, $"Town index ID {id} is outside the native byte range; this town stays closed"));
                        continue;
                    }
                    throw new InvalidDataException("Town index ID is outside the native byte range");
                }
                string path = NormalizeTownPath(source, isClient110);
                if (isClient110)
                {
                    string? townText = TownResourcePathResolver.ResolveText(path, candidate =>
                    {
                        try { return resources.ReadText(candidate, scriptBudget); }
                        catch (FileNotFoundException) { return null; }
                    }, out string resolvedTownPath);
                    if (townText is null)
                    {
                        preGaps.Add(new((ushort)id, 0, path, "Declared town resource is unavailable; this town stays closed"));
                        continue;
                    }
                    definitions.Add(((ushort)id, resolvedTownPath, townText));
                    AddProbe(resolvedTownPath);
                }
                else
                {
                    definitions.Add(((ushort)id, path, resources.ReadText(path, MaximumBytes)));
                    AddProbe(path);
                }
            }
            string? TryReadProviderText(string candidate)
            {
                try { return resources.ReadText(candidate, scriptBudget); }
                catch (FileNotFoundException) { return null; }
            }
            string ReadMap(string path)
            {
                string? text = TownResourcePathResolver.ResolveText(path, TryReadProviderText, out string resolvedPath);
                if (text is null) throw new FileNotFoundException("Town map is unavailable", path);
                AddProbe(resolvedPath);
                return text;
            }
            string xui = resources.ReadText(SeriaWarpCatalog.ResourcePath, scriptBudget);
            AddProbe(SeriaWarpCatalog.ResourcePath);
            var npcs=new Dictionary<uint,string>();
            bool hasEpisode=definitions.Any(d=>d.Town==82);
            bool hasDumplingHouse=isClient110 && definitions.Any(d=>d.Town==127);
            if(hasEpisode || hasDumplingHouse)
            {
                var npcIndex=resources.ReadIndex("npc",listBudget);AddProbe(npcIndex.SourcePath);
                if(hasEpisode)
                    foreach(uint npc in new uint[]{352,100000338})
                        if(npcIndex.Entries.TryGetValue(npc,out string? path))
                        {npcs[npc]=resources.ReadText(path,scriptBudget);AddProbe(path);}
                if(hasDumplingHouse)
                    foreach(uint npc in new uint[]{500000035,500000036})
                        if(npcIndex.Entries.TryGetValue(npc,out string? path) && TryReadProviderText(path) is {} text)
                        {npcs[npc]=text;AddProbe(path);}
            }
            string? ReadMenu(string path)
            {
                try { string text=resources.ReadText(path,scriptBudget);AddProbe(path);return text; }
                catch(FileNotFoundException) { return null; }
            }
            string? warpButtons = isClient110 ? ReadMenu(WarpGateButtonListResource) : null;
            string? dungeonGuide = isClient110 ? ReadMenu(DungeonListGuideResource) : null;
            _snapshot = Build(definitions, ReadMap, probes, xui,npcs,ReadMenu(DockResource),ReadMenu(BoardResource),resources,preGaps,
                warpButtons:warpButtons,dungeonGuide:dungeonGuide);
            return _snapshot;
        }
    }

    private static string NormalizeTownPath(string source, bool isClient110)
    {
        if (isClient110)
        {
            string candidate = source.Replace('\\', '/');
            if (candidate.StartsWith("live/event/", StringComparison.OrdinalIgnoreCase)
                && candidate.EndsWith(".twn", StringComparison.OrdinalIgnoreCase)
                && !candidate.Contains(':')
                && !candidate.Any(char.IsControl)
                && !candidate.Split('/').Any(part => part is "" or "." or ".."))
                return candidate;
        }
        return Path(source, "town", ".twn");
    }

    private static Snapshot Build(IEnumerable<(ushort Town, string Path, string Text)> townDefinitions,
        Func<string, string> readMap, List<ResourceProbe> probes, string? xui,IReadOnlyDictionary<uint,string>? npcDefinitions,
        string? dock,string? board,PvfResourceProvider? resources=null,IReadOnlyList<TownRoutingGap>? preGaps=null,
        bool? isClient110Override=null,string? warpButtons=null,string? dungeonGuide=null)
    {
        bool isClient110 = isClient110Override ?? (resources?.BudgetPolicy.IsClient110 == true);
        int textBudget = isClient110 && resources is not null ? Math.Max(MaximumBytes, resources.BudgetPolicy.MaxScriptBytes) : MaximumBytes;
        var gaps = new Gaps();
        if (preGaps is not null)
            foreach (var gap in preGaps) gaps.Add(new(gap.Town, gap.Area), gap.Path, gap.Reason);
        var declared = new Dictionary<AreaKey, Area>();
        var phases = new Dictionary<ushort, ImmutableArray<PhaseRule>>();
        var towns = new HashSet<ushort>();
        foreach (var (town, path, text) in townDefinitions)
        {
            Bounded(text, textBudget);
            if (town > byte.MaxValue || !towns.Add(town) || towns.Count > MaximumTowns)
                throw new InvalidDataException("Town definitions have duplicate or invalid IDs");
            var phaseRules = ReadPhases(text, new(town, 0), path, gaps);
            phases.Add(town, phaseRules);
            var areaBlocks = Blocks(text, "area");
            if (areaBlocks.Count > 256) throw new InvalidDataException("Town area catalog exceeds its entry capacity");
            foreach (Match block in areaBlocks)
            {
                string body = block.Groups[1].Value;
                var header = Match(body, @"\A\s*(\d+)\s+`([^`]+\.map)`");
                if (!header.Success || Number(header.Groups[1].Value) > byte.MaxValue)
                    throw new InvalidDataException("Town area has an invalid header");
                var key = new AreaKey(town, (ushort)Number(header.Groups[1].Value));
                string mapPath = Path(header.Groups[2].Value, "map", ".map");
                var permissionBlocks = Blocks(body, "permission");
                if (permissionBlocks.Count > 1) throw new InvalidDataException("Town area has duplicate permissions");
                Permission permission = ReadAreaPermission(key, permissionBlocks.Count == 0 ? "" : permissionBlocks[0].Groups[1].Value,
                    reason => gaps.Add(key, mapPath, reason), isClient110);
                if (BareTagCount(body, "permission") != permissionBlocks.Count || BareTagCount(body, "/permission") != permissionBlocks.Count)
                {
                    permission = permission with { Blocked = true };
                    gaps.Add(key, mapPath, "Area permission has an incomplete block boundary and stays closed");
                }
                var variants = Blocks(body, "phase");
                if (variants.Count > 1) throw new InvalidDataException("Town area has duplicate phase blocks");
                if (BareTagCount(body, "phase") != variants.Count || BareTagCount(body, "/phase") != variants.Count)
                {
                    permission = permission with { Blocked = true };
                    gaps.Add(key, mapPath, "Area phase maps have an incomplete block boundary and stay closed");
                }
                var variantPaths = variants.Count == 0 ? ImmutableArray<string>.Empty
                    : Matches(variants[0].Groups[1].Value, @"`([^`]+\.map)`").Select(m => Path(m.Groups[1].Value, "map", ".map")).ToImmutableArray();
                if (variantPaths.Length > 256) throw new InvalidDataException("Town area has too many phase variants");
                LocalTownPoint? gate = null;
                var gateMarker = Match(body, @"(?:`\[gate\]`|^\s*\[gate\])\s*(?:(-?\d+)\s+(-?\d+))?");
                if (gateMarker.Success)
                {
                    if (gateMarker.Groups[1].Success && Coordinate(gateMarker.Groups[1].Value, out ushort x)
                        && Coordinate(gateMarker.Groups[2].Value, out ushort y)) gate = new(town, key.Area, x, y, 5);
                    else gaps.Add(key, path, "Spawn gate has no usable signed-coordinate pair; it does not establish a Seria room");
                }
                var dungeonMarker = Match(body, @"`\[dungeon gate\]`\s*(-?\d+)");
                int? dungeon = dungeonMarker.Success ? Number(dungeonMarker.Groups[1].Value) : null;
                if (dungeon is < 0)
                    gaps.Add(key, path, "Negative dungeon selector category stays unavailable");
                if (!declared.TryAdd(key, new(key, mapPath, permission, variantPaths, gate, dungeon)))
                    throw new InvalidDataException("Town area is duplicated");
                foreach (var rule in phaseRules)
                {
                    if (rule.Kind == "completed quest")
                        gaps.Add(key, mapPath, "Completed-quest phase uses a fresh-entry baseline; native cached phase state is not owned by the server");
                    else if (rule.Kind is "by event" or "depend townarea event")
                        gaps.Add(key, mapPath, "Native event phase state is unavailable; only roads shared by base and every possible event variant are accepted");
                    else gaps.Add(key, mapPath, "Unknown phase condition closes this area's routes");
                    if (!variantPaths.IsEmpty && rule.Index >= variantPaths.Length)
                        gaps.Add(key, mapPath, "Phase index has no declared map variant; that selected variant stays unavailable");
                }
            }
        }
        if (!declared.TryGetValue(Home, out var room) || !declared.TryGetValue(Outdoor, out _))
            throw new InvalidDataException("Town catalog requires town38 outdoor and Seria-room definitions");
        if (room.Gate is null) throw new InvalidDataException("Town38 Seria room requires its explicit spawn point");
        var mapPaths = declared.Values.SelectMany(area => area.Phases.Prepend(area.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (mapPaths.Length > MaximumMaps) throw new InvalidDataException("Town map catalog exceeds its entry capacity");
        var maps = new Dictionary<string, Map>(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? roomText = null;
        foreach (string path in mapPaths.Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string text = readMap(path);
                bool homeMap = path.Equals(room.Path, StringComparison.OrdinalIgnoreCase);
                if (homeMap) roomText = text;
                maps.Add(path, ReadMap(text, homeMap, textBudget, isClient110));
            }
            catch (FileNotFoundException) { missing.Add(path); }
        }
        foreach (var key in new[] { Outdoor, Home })
            if (missing.Contains(declared[key].Path)) throw new FileNotFoundException("Mandatory town38 map is unavailable", declared[key].Path);
        var metadataNotes = new List<TownMetadataNote>();
        var seenMetadata = new HashSet<(ushort, ushort, string, string)>();
        foreach (var area in declared.Values)
            foreach (string path in area.Phases.Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (missing.Contains(path)) gaps.Add(area.Key, path, TownStartupDiagnostics.MissingRoutingMapReason);
                else
                {
                    foreach (string issue in maps[path].Issues) gaps.Add(area.Key, path, issue);
                    foreach (string tag in maps[path].MetadataTags)
                        if (seenMetadata.Add((area.Key.Town, area.Key.Area, path.ToLowerInvariant(), tag)))
                            metadataNotes.Add(new(area.Key.Town, area.Key.Area, path, tag));
                }
            }
        var readable = declared.Where(row => maps.ContainsKey(row.Value.Path)).ToImmutableDictionary();
        int declaredRoutes = 0;
        foreach (var area in declared.Values)
            foreach (string path in area.Phases.Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!maps.TryGetValue(path, out var map)) continue;
                declaredRoutes += map.DeclaredRoutes;
                foreach (var target in map.Routes.Keys)
                {
                    if (target == area.Key) gaps.Add(area.Key, path, "A same-area destination does not authorize a town36 shortcut");
                    if (!readable.ContainsKey(target)) gaps.Add(area.Key, path, $"Road destination {target.Town}/{target.Area} is undeclared or has no readable base map; this road stays closed");
                }
            }
        var sharedRoomMap = maps[room.Path];
        if (!sharedRoomMap.HasOrdinaryOutdoorDoor || !sharedRoomMap.Routes.TryGetValue(Outdoor, out var homeExit) || homeExit.Blocked)
        {
            if (isClient110 && roomText is not null && (BareTagCount(roomText, "is seria room warp") > 0 || BareTagCount(roomText, "import script") > 0))
            {
                sharedRoomMap = sharedRoomMap with
                {
                    Routes = sharedRoomMap.Routes.SetItem(Outdoor, Permission.Empty),
                    HasOrdinaryOutdoorDoor = true
                };
                maps[room.Path] = sharedRoomMap;
                gaps.Add(Home, room.Path, "110CN Seria room omits static [town movable area]; using warp/imported outdoor exit");
            }
            else
                throw new InvalidDataException("Town38 room has no declared ordinary outdoor exit");
        }
        var streetAreas = readable.Values.Where(area => IsReturnDistrict(area.Key)
            && area.Phases.Prepend(area.Path).Any(path => maps.TryGetValue(path, out var map) && !map.RoomDoors.IsEmpty));
        var roomStreets = streetAreas.GroupBy(area => area.Key.Town)
            .ToImmutableDictionary(group => group.Key, group => group.OrderBy(area => area.Key.Area).ToImmutableArray());
        ImmutableArray<SeriaWarpCatalog.Warp> warps;
        if (xui is null) warps = ImmutableArray<SeriaWarpCatalog.Warp>.Empty;
        else if (!isClient110) warps = SeriaWarpCatalog.Read(xui, roomText!);
        else
        {
            try { warps = SeriaWarpCatalog.Read(xui, roomText!); }
            catch (InvalidDataException) { warps = ReadClient110SeriaWarps(xui, roomText!, gaps, textBudget); }
        }
        if (isClient110 && warpButtons is not null)
        {
            var v2Warps = ReadClient110WarpGateButtons(warpButtons, gaps, textBudget);
            if (!v2Warps.IsEmpty)
            {
                var merged = ImmutableArray.CreateBuilder<SeriaWarpCatalog.Warp>(v2Warps.Length + warps.Length);
                merged.AddRange(v2Warps);
                foreach (var legacy in warps)
                {
                    if (!v2Warps.Any(w => w.SourceTown == legacy.SourceTown && w.SourceArea == legacy.SourceArea
                        && w.Town == legacy.Town && w.Area == legacy.Area && w.X == legacy.X && w.Y == legacy.Y
                        && w.Width == legacy.Width && w.Height == legacy.Height))
                        merged.Add(legacy);
                }
                warps = merged.ToImmutable();
            }
        }
        var npcWarps=ReadNpcWarps(readable,maps,npcDefinitions,gaps);
        var menus=ReadTransportMenus(dock,board,gaps,isClient110);
        var (npcMoves,npcVisibility,inactiveNpcs)=ReadNpcMoves(readable,maps,npcDefinitions,resources,probes,gaps);
        var dumplingHouse=isClient110 ? ReadDumplingHouse(readable,maps,npcDefinitions,readMap) : null;
        return new(readable, maps.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase), phases.ToImmutableDictionary(),
            roomStreets, room.Gate, towns.Count, declared.Count, declaredRoutes, probes.ToImmutableArray(), gaps.Freeze(),
            metadataNotes.ToImmutableArray(), gaps.FreezeProtocolNotes(), inactiveNpcs, warps,
            isClient110 ? ReadSpecialDungeonGuideWarps(dungeonGuide, textBudget) : [],
            npcWarps,menus,npcMoves,npcVisibility,dumplingHouse);
    }

    private static ImmutableArray<PhaseRule> ReadPhases(string text, AreaKey key, string path, Gaps gaps)
    {
        var rules = new Dictionary<(int Id, string Kind), PhaseRule>();
        var blocks = Blocks(text, "phase shift");
        if (BareTagCount(text, "phase shift") != blocks.Count || BareTagCount(text, "/phase shift") != blocks.Count)
        {
            gaps.Add(key, path, "Phase shift has an incomplete block boundary and closes this town's roads");
            rules[(-1, "unknown")] = new("unknown", -1, -1);
        }
        foreach (Match block in blocks)
        {
            var condition = Match(block.Groups[1].Value, @"^\s*\[condition\]\s*`\[([^`\]]+)\]`\s*(-?\d+)");
            var index = Match(block.Groups[1].Value, @"^\s*\[phase Index\]\s*(-?\d+)");
            if (!condition.Success || !index.Success)
            {
                gaps.Add(key, path, "Malformed phase condition is unsupported");
                rules[(-1, "unknown")] = new("unknown", -1, -1);
                continue;
            }
            string kind = condition.Groups[1].Value.ToLowerInvariant();
            int id = Number(condition.Groups[2].Value), value = Number(index.Groups[1].Value);
            if (value is < -1 or > 255 || id < 0)
            {
                gaps.Add(key, path, "Phase condition ID or phase index is out of range");
                kind = "unknown";
            }
            rules[(id, kind)] = new(kind, id, value);
        }
        return rules.Values.OrderBy(rule => rule.Id).ThenBy(rule => rule.Kind, StringComparer.Ordinal).ToImmutableArray();
    }

    private static Permission ReadAreaPermission(AreaKey key, string text, Action<string> issue, bool isClient110 = false) =>
        ReadPermission(text, route: false, issue,
            memoryEpisode: key == new AreaKey(82, 0),
            deathValleyEpisode: key == new AreaKey(75, 0),
            offQuestArea: key.Town == 97 || isClient110,
            isClient110: isClient110);

    private static Permission ReadPermission(string text, bool route, Action<string> issue,
        bool memoryEpisode = false, bool deathValleyEpisode = false, bool offQuestArea = false, bool isClient110 = false)
    {
        var fields = Fields(text);
        byte level = 0;
        byte? forceLevelMin = null;
        bool blocked = !PolicyBoundary(text, route, isClient110);
        if (blocked) issue("Qualification has an incomplete or unexpected token boundary and stays closed");
        // Keep the compound account-level clause closed everywhere else. This
        // exact road is interpreted only by the two verified 110CN map routes.
        bool saintLand = route && !blocked && fields.Count == 3
            && fields.TryGetValue("level acc level condition", out var levels) && levels.SequenceEqual(new[]{"101","101"})
            && fields.TryGetValue("quest condition", out var opens) && opens.SequenceEqual(new[]{"12411"})
            && fields.TryGetValue("close quest condition", out var closes) && closes.SequenceEqual(new[]{"12422"});
        var all = new List<ushort>(); var any = new List<ushort>(); var except = new List<ushort>();
        var started = new List<ushort>(); var activeAny = new List<ushort>();
        foreach (var (tag, values) in fields)
        {
            if (tag == "need level" && !route)
            {
                if (values.Count != 1 || !TryNumber(values[0], out int value) || value is < 0 or > 255)
                { blocked = true; issue("Area minimum level is malformed; this area stays closed"); }
                else level = (byte)value;
                continue;
            }
            if (tag == "level acc enter force level" && !route && isClient110)
            {
                if (values.Count >= 1 && TryNumber(values[0], out int minLv) && minLv is >= 1 and <= 255)
                    forceLevelMin = (byte)minLv;
                continue;
            }
            if (tag == "enterable on party except quest" && !route && isClient110)
                continue;
            if (tag == "legend area show gate rate" && !route)
            { issue("Legend gate display rate is visual metadata and does not authorize a town36 road"); continue; }
            List<ushort>? list = tag switch
            {
                "need quest" when !route => all,
                "need quest or" when !route => any,
                "except quest" when !route => except,
                // 混沌之门(97) 与已核实的记忆篇章(82/0)、亡者峡谷事件篇章(75/0) 使用 [off quest] 表示收尾任务完成后关闭；
                // 其他未核实区域的 off/progress 语义仍保持关闭并报告缺口。
                "off quest" when !route && (memoryEpisode || deathValleyEpisode || offQuestArea) => except,
                "in progress quest" when !route && memoryEpisode => started,
                "in progress quest" when !route && deathValleyEpisode => activeAny,
                "quest condition" when route => all,
                "quest condition or" when route => any,
                "close quest condition" when route => except,
                _ => null
            };
            if (list is null)
            { blocked = true; issue($"Unsupported {(route ? "road" : "area")} condition [{tag}] {string.Join(' ', values.Take(16))} stays closed"); continue; }
            foreach (string token in values)
            {
                if (tag == "need quest" && token == "-1") continue; // Native default need-list sentinel.
                if (!TryNumber(token, out int id) || id is <= 0 or > ushort.MaxValue)
                { blocked = true; issue($"Quest list [{tag}] contains an invalid ID and stays closed"); }
                else list.Add((ushort)id);
            }
        }
        // Explicit local policies for the matched third-awakening and Death Valley episodes only.
        // Do not infer generic off/progress semantics for other town resources.
        if (memoryEpisode && (level != 95 || !started.SequenceEqual(new ushort[] { 6420 })
            || !except.SequenceEqual(new ushort[] { 6423 }) || all.Count != 0 || any.Count != 0))
        { blocked = true; issue("Memory episode permission differs from the supported quest-stage policy and stays closed"); }
        if (deathValleyEpisode && (level != 95 || !activeAny.SequenceEqual(new ushort[] { 6061, 6062, 6063, 6064, 6065, 6066 })
            || !except.SequenceEqual(new ushort[] { 6066 }) || all.Count != 0 || any.Count != 0))
        { blocked = true; issue("Death Valley episode permission differs from the supported quest-stage policy and stays closed"); }
        return new(level, all.Distinct().Order().ToImmutableArray(), any.Distinct().Order().ToImmutableArray(),
            except.Distinct().Order().ToImmutableArray(), blocked)
        {
            Started = started.ToImmutableArray(),
            ActiveAny = activeAny.Distinct().Order().ToImmutableArray(),
            DeathValleyEpisode = isClient110&&deathValleyEpisode&&!blocked,
            ForceLevelMin = forceLevelMin,
            SaintLandStoryQualified = saintLand
        };
    }

    private static Map ReadMap(string text, bool room, int budget = MaximumBytes, bool isClient110 = false)
    {
        Bounded(text, budget);
        var issues = new List<string>();
        var routes = new Dictionary<AreaKey, Permission>();
        var roomDoors = new List<RoomDoor>();
        var dungeonGateDoors = new List<RoomDoor>();
        var roadGeometry = new List<(int[] Row,Permission Permission)>();
        bool ordinaryOutdoorDoor = false, marriageRoomDoor = false;
        var conflicts = new HashSet<AreaKey>();
        int declared = 0;
        void Add(int town, int area, Permission permission)
        {
            declared++;
            if (town is < 0 or > 255 || area is < 0 or > 255)
            { issues.Add($"Ordinary road destination {town}/{area} is outside the native town/area range; only that road stays closed"); return; }
            var key = new AreaKey((ushort)town, (ushort)area);
            if (conflicts.Contains(key)) return;
            if (routes.TryGetValue(key, out var previous) && previous.Signature != permission.Signature)
            {
                routes.Remove(key); conflicts.Add(key);
                issues.Add($"Conflicting qualifications for destination {town}/{area}; this destination stays closed");
            }
            else routes[key] = permission;
        }
        void Geometry(int[] row,Permission permission)
        {
            if(row[4] is <0 or >255||row[5] is <0 or >255)return;
            bool marker=row[2]==0&&row[3]==0,door=row[2]>0&&row[3]>0;
            if(!marker&&!door)return; // Line-shaped ordinary roads retain their original routing only.
            if(door)roadGeometry.Add((row,permission));
            if(row[4]==Home.Town&&row[5]==Home.Area)
                roomDoors.Add(new(row[0],row[1],row[2],row[3],permission,roomDoors.Count));
            if (room && door && row[4] == MarriageRoom.Town && row[5] == MarriageRoom.Area && !permission.Blocked)
                marriageRoomDoor = true;
        }
        var ordinary = Blocks(text, "town movable area");
        if (BareTagCount(text, "town movable area") != ordinary.Count || BareTagCount(text, "/town movable area") != ordinary.Count)
            issues.Add("Ordinary road block has an incomplete boundary; its roads stay closed");
        else if (ordinary.Count > 1) issues.Add("Duplicate ordinary road blocks are unsupported; their roads stay closed");
        else if (ordinary.Count == 1)
        {
            string body = ordinary[0].Groups[1].Value;
            foreach(var (row,permission) in MapGeometryRows(body,6,"Ordinary road",issues.Add))
            {
                if (row[4] == -1 && row[5] == -1)
                {
                    if (row[2] > 0 && row[3] > 0)
                        dungeonGateDoors.Add(new(row[0], row[1], row[2], row[3], permission, dungeonGateDoors.Count));
                    issues.Add("Dungeon selector destination -1/-1 requires its own owner and does not authorize town36");
                    continue;
                }
                if (row[4] == -2 && row[5] == -2)
                { issues.Add("Reserved destination -2/-2 has no confirmed town36 target and stays closed"); continue; }
                if (row[2] < 0 || row[3] < 0)
                { declared++; issues.Add("Road rectangle has a negative extent; only this road stays closed"); continue; }
                Add(row[4], row[5], permission);
                Geometry(row,permission);
                if (room && row[4] == Outdoor.Town && row[5] == Outdoor.Area && row[2] > 0 && row[3] > 0 && !permission.Blocked)
                    ordinaryOutdoorDoor = true;
            }
        }
        var animated = Blocks(text, "town movable area with animation");
        if (BareTagCount(text, "town movable area with animation") != animated.Count
            || BareTagCount(text, "/town movable area with animation") != animated.Count)
            issues.Add("Animated road block has an incomplete boundary; unparsed animated roads stay closed");
        foreach (Match block in animated)
        {
            if (BareTagCount(block.Groups[1].Value, "movable area") != Blocks(block.Groups[1].Value, "movable area").Count
                || BareTagCount(block.Groups[1].Value, "/movable area") != Blocks(block.Groups[1].Value, "movable area").Count)
                issues.Add("Animated movable area has an incomplete boundary; unparsed destinations stay closed");
            foreach (Match movable in Blocks(block.Groups[1].Value, "movable area"))
            {
                var fields = Fields(movable.Groups[1].Value);
                if (!fields.TryGetValue("move town", out var target))
                {
                    issues.Add(fields.ContainsKey("is seria room warp")
                        ? "Seria-room warp without move-town target belongs to bodyless1418 and is not a town36 road"
                        : "Animated area has no fixed town destination and does not authorize town36");
                    continue;
                }
                if (target.Count != 2 || !TryNumber(target[0], out int town) || !TryNumber(target[1], out int area)
                    || !fields.TryGetValue("area", out var rect) || rect.Count != 4 || rect.Any(token => !TryNumber(token, out _)))
                { issues.Add("Animated road has no unique numeric rectangle/destination and stays closed"); continue; }
                var conditionFields = fields.Where(row => row.Key is not ("move town" or "area" or "basic animation"
                    or "open animation" or "loop animation" or "close animation" or "animation change area"
                    or "draw layer" or "is seria room warp")).ToArray();
                string conditionText = string.Join(' ', conditionFields.Select(row => $"[{row.Key}] {string.Join(' ', row.Value)} [/{row.Key}]"));
                var permission = ReadPermission(conditionText, true, issues.Add);
                if (Number(rect[2]) < 0 || Number(rect[3]) < 0)
                { declared++; issues.Add("Animated road has a negative rectangle extent and stays closed"); continue; }
                Add(town, area, permission);
                Geometry([Number(rect[0]),Number(rect[1]),Number(rect[2]),Number(rect[3]),town,area],permission);
            }
        }
        foreach (string tag in new[] { "popup window", "teleport area option", "switch town area in condition", "town trigger area" })
            if (Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]").Count > 0)
                issues.Add($"[{tag}] is a separate transfer/event category and does not authorize a town36 road");
        var metadataTags = new List<string>();
        foreach (string tag in new[] { "virtual movable area", "can teleport", "town movable area arrival offset" })
            if (BareTagCount(text, tag) > 0)
                metadataTags.Add(tag);
        if (BareTagCount(text, "import script") > 0)
            issues.Add("Imported map assets are not expanded by the town36 catalog; only explicit source-map road declarations are used");
        // Other town maps keep their existing road/metadata contract. Only a
        // street with a room entrance needs retained collision/arrival geometry.
        bool roomStreet=!room&&roomDoors.Count!=0;
        ImmutableArray<RoomDoor> walkRegions=roomStreet
            ?ReadWalkRegions(text,issues.Add)
            :dungeonGateDoors.Count!=0?ReadWalkRegions(text,_=>{}):[];
        ImmutableArray<RoomDoor> streetGates=roomStreet?roadGeometry.Select((row,index)=>new RoomDoor(
            row.Row[0],row.Row[1],row.Row[2],row.Row[3],row.Permission,index)).ToImmutableArray():[];
        return new(routes.ToImmutableDictionary(), issues.Distinct().ToImmutableArray(),
            metadataTags.ToImmutableArray(), declared, TownNpcPlacements.Read(text, isClient110), HasAirshipRoomMenu(text),HasDockMenu(text))
        {
            RoomDoors=roomDoors.ToImmutableArray(),DungeonGateDoors=dungeonGateDoors.ToImmutableArray(),
            StreetGates=streetGates,WalkRegions=walkRegions,
            HasWalkGeometry=roomStreet&&BareTagCount(text,"virtual movable area")>0,
            HasOrdinaryOutdoorDoor = ordinaryOutdoorDoor, HasMarriageRoomDoor=marriageRoomDoor,
            UsesImportedRoomExit = isClient110 && room && BareTagCount(text, "import script") > 0
        };
    }

    public LocalTownPoint? ChannelEntry(ushort town,LocalCharacter character)
    {
        var snapshot=Current();var key=new AreaKey(town,0);
        return snapshot.Areas.TryGetValue(key,out var area)&&area.Gate is {} gate
            &&Position(snapshot,key,character.Level,gate.X,gate.Y,character,RelaxedClient110QuestGates)?gate:null;
    }
    public bool IsRoom(ushort town, ushort area) => new AreaKey(town, area) == Home && Current().Areas.ContainsKey(Home);
    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) =>
        Position(Current(), new(town, area), level, x, y, null, RelaxedClient110QuestGates);
    public bool AllowsPosition(LocalCharacter character, LocalTownPoint point)
    {
        var snapshot = Current();
        var key = new AreaKey(point.Town, point.Area);
        return Position(snapshot, key, character.Level, point.X, point.Y, character, RelaxedClient110QuestGates)
            || PositionInOccupiedOffQuestArea(snapshot, key, character.Level, point.X, point.Y, character, RelaxedClient110QuestGates);
    }
    public bool HasNpc(LocalCharacter character, LocalQuestNpcRangeTarget target)
    {
        var snapshot = Current();
        var key = new AreaKey(character.Town, character.Area);
        // This host sends no NOTI589 activation. Native mode4 therefore has an
        // empty townarea-event tree for the matched 40/3 NPC13 objective. Do
        // not generalize that fact to mode3/by-event (where missing value0 can match).
        bool emptyTownareaEvents = key == new AreaKey(40, 3) && target.NpcId == 13
            && snapshot.Phases.TryGetValue(40, out var phaseRules)
            && phaseRules.All(rule => rule.Kind == "completed quest"
                || rule.Kind == "depend townarea event" && rule.Id is >= 1 and <= 3);
        return key == new AreaKey(target.Town, target.Area) && target.NpcId != 0 && target.X <= short.MaxValue && target.Y <= short.MaxValue
            && Position(snapshot, key, character.Level, character.X, character.Y, character, RelaxedClient110QuestGates)
            && (PhaseExempt(key) || snapshot.Phases[key.Town].All(rule => rule.Kind is "completed quest" or "by event" or "depend townarea event"))
            // Native event maps start empty and only NOTI589 populates them;
            // this server has no event publisher. NPCs use the selected quest phase or base scene.
            && EffectiveMaps(snapshot, snapshot.Areas[key], character, includeEventVariants: !emptyTownareaEvents).All(path => snapshot.Maps.TryGetValue(path, out var map)
                && map.Npcs.Any(npc => npc.Id == target.NpcId && npc.X == target.X && npc.Y == target.Y));
    }
    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) =>
        Transition(Current(), from, to, level, null, RelaxedClient110QuestGates) is not null;
    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) => ResolveTransition(character, from, to) is not null;
    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested) =>
        Transition(Current(), from, requested, character.Level, character, RelaxedClient110QuestGates);
    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested, LocalSceneTransition? previous) =>
        Transition(Current(), from, requested, character.Level, character, RelaxedClient110QuestGates, previous);
    public bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind)
    {
        var snapshot = Current();
        var source = new AreaKey(from.Town, from.Area);
        bool sourceOk = Position(snapshot, source, character.Level, from.X, from.Y, character, RelaxedClient110QuestGates)
            || PositionInOccupiedOffQuestArea(snapshot, source, character.Level, from.X, from.Y, character, RelaxedClient110QuestGates);
        return sourceOk
            && Position(snapshot, new(to.Town, to.Area), character.Level, to.X, to.Y, character, RelaxedClient110QuestGates)
            && (SeriaWarpCatalog.Allows(snapshot.Warps, character, from, to, kind, RelaxedClient110QuestGates)
                || (to.Direction == 5 || to.Town == 136 && to.Area == 0)
                    // A guide card's explicit open condition is independent of town-area compatibility gates.
                    && SeriaWarpCatalog.Allows(snapshot.SpecialDungeonGuideWarps, character, from, to, kind));
    }
    public bool AllowsClient110SeonWarpGate(LocalCharacter character, LocalTownPoint from, LocalTownPoint to)
    {
        if (from is not { Town: 168, Area: 1, Direction: <= 7 }
            || to is not { Town: 78, Area: 0, X: 940, Y: 310, Direction: 5 })
            return false;

        var snapshot = Current();
        return Position(snapshot, new(from.Town, from.Area), character.Level, from.X, from.Y, character, RelaxedClient110QuestGates)
            && Position(snapshot, new(to.Town, to.Area), character.Level, to.X, to.Y, character, RelaxedClient110QuestGates)
            && snapshot.Warps.Any(warp => warp is { Client110DefaultButton: true, X: 940, Y: 310, Width: 0, Height: 0 }
                && SeriaWarpCatalog.AllowsDestination(warp, character, to, 5, RelaxedClient110QuestGates));
    }

    public ImmutableArray<uint> CollectUnlockQuestIds(byte level)
    {
        var snapshot = Current();
        var ids = new HashSet<uint>();
        void AddPerm(Permission perm)
        {
            if (perm.Blocked) return;
            bool levelOk = level >= perm.Level || (perm.ForceLevelMin is { } fl && level >= fl);
            if (!levelOk) return;
            foreach (ushort id in perm.All) if (id > 0) ids.Add(id);
            foreach (ushort id in perm.Any) if (id > 0) ids.Add(id);
        }
        foreach (var area in snapshot.Areas.Values)
            AddPerm(area.Permission);
        foreach (var map in snapshot.Maps.Values)
        {
            foreach (var perm in map.Routes.Values)
                AddPerm(perm);
            foreach (var door in map.RoomDoors)
                AddPerm(door.Permission);
        }
        foreach (var warp in snapshot.Warps)
        {
            if (level < warp.MinimumLevel) continue;
            if (warp.RequiredQuest is > 0 and { } q) ids.Add(q);
            if (!warp.ExtraRequiredQuests.IsDefaultOrEmpty)
                foreach (ushort eq in warp.ExtraRequiredQuests) if (eq > 0) ids.Add(eq);
        }
        var menus = snapshot.Menus;
        int minMenuLevel = int.MaxValue;
        foreach (var row in menus.Dock)
        {
            if (row.Level < minMenuLevel) minMenuLevel = row.Level;
            if (level >= row.Level)
                foreach (ushort id in row.Quests) if (id > 0) ids.Add(id);
        }
        foreach (var row in menus.Board)
        {
            if (row.Level < minMenuLevel) minMenuLevel = row.Level;
            if (level >= row.Level)
                foreach (ushort id in row.Quests) if (id > 0) ids.Add(id);
        }
        if (minMenuLevel == int.MaxValue) minMenuLevel = 95;
        if (level >= minMenuLevel)
        {
            if (menus.OpenQuest > 0) ids.Add(menus.OpenQuest);
            foreach (var phase in menus.Phases)
                if (phase.Quest > 0) ids.Add(phase.Quest);
        }
        return ids.Order().ToImmutableArray();
    }
    private static bool IsReturnDistrict(AreaKey key) => key != Home && key != TeachingRoomReturn && key != MarriageRoom;
    public bool RecordsRoomReturnFrom(ushort town, ushort area) => IsReturnDistrict(new(town, area))
        && !(town==127 && area==0 && Current().DumplingHouse is not null);
    private static bool Position(Snapshot snapshot, AreaKey key, byte level, ushort x, ushort y, LocalCharacter? character, bool relaxedQuestGates = false) =>
        x <= short.MaxValue && y <= short.MaxValue && snapshot.Areas.TryGetValue(key, out var area)
        && (area.Permission.Allows(level, character, relaxedQuestGates)
            // 110CN Lv100+ 预置前置会自动清 12422，导致携带进行中主线 12412（圣者的光杖）的角色被 Town 97 的 [off quest] 12422 拒入；
            // 仅在 110CN 宽松门禁且角色当前正进行 12412 时豁免 Town 97 的 [off quest] 关门。
            || relaxedQuestGates && key.Town == 97 && character is not null
                && character.Gameplay.Quests.Active.ContainsKey(12412)
                && !area.Permission.Except.IsEmpty
                && (area.Permission with { Except = [] }).Allows(level, character, relaxedQuestGates))
        && EffectiveMaps(snapshot, area, character).All(path => snapshot.Maps.ContainsKey(path));
    // Completing a town's [off quest] (e.g. 110CN WhiteCloudValley Town 177 quest 21185) closes new entry,
    // never movement/departure/login-room-entry for a character already standing in that saved area.
    private static bool PositionInOccupiedOffQuestArea(Snapshot snapshot, AreaKey key, byte level, ushort x, ushort y,
        LocalCharacter? character, bool relaxedQuestGates) =>
        relaxedQuestGates && character is not null && character.Town == key.Town && character.Area == key.Area
        && x <= short.MaxValue && y <= short.MaxValue && snapshot.Areas.TryGetValue(key, out var area)
        && !area.Permission.Except.IsEmpty
        && (area.Permission with { Except = [] }).Allows(level, character, relaxedQuestGates)
        && EffectiveMaps(snapshot, area, character).All(path => snapshot.Maps.ContainsKey(path));
    private static LocalTownPoint? Transition(Snapshot snapshot, LocalTownPoint from, LocalTownPoint to, byte level, LocalCharacter? character,
        bool relaxedQuestGates = false, LocalSceneTransition? previous = null)
    {
        var source = new AreaKey(from.Town, from.Area); var target = new AreaKey(to.Town, to.Area);
        bool sourceOk = Position(snapshot, source, level, from.X, from.Y, character, relaxedQuestGates)
            || PositionInOccupiedOffQuestArea(snapshot, source, level, from.X, from.Y, character, relaxedQuestGates);
        if (from.Direction > 7 || to.Direction > 7 || !sourceOk) return null;
        // 110CN 从比拉谢尔号 (76/0) 等飞艇/特殊区返回赛丽亚房间时发回城哨兵 (0xFFFF, 0xFF)。
        if (relaxedQuestGates && to.Town == ushort.MaxValue && to.Area == byte.MaxValue)
        {
            if (source == Home || !snapshot.Areas.ContainsKey(Home)) return null;
            ushort rx = to.X > 0 && to.X <= short.MaxValue ? to.X : (ushort)450;
            ushort ry = to.Y > 0 && to.Y <= short.MaxValue ? to.Y : (ushort)210;
            var homeTarget = new LocalTownPoint(Home.Town, Home.Area, rx, ry, to.Direction);
            return Position(snapshot, Home, level, homeTarget.X, homeTarget.Y, character, relaxedQuestGates) ? homeTarget : null;
        }
        if (!Position(snapshot, target, level, to.X, to.Y, character, relaxedQuestGates)) return null;
        if (relaxedQuestGates && BastetReturn(snapshot,source,from,to,character,previous)) return to;
        if (relaxedQuestGates && SaintLandStoryRoad(snapshot,source,target,level,character)) return to;
        if (snapshot.DumplingHouse is {} venue && source == new AreaKey(127, 0) && target == Home && to.Direction == 5)
        {
            // back_bt can restore the inn arrival XY rather than the position saved at NPC interaction.
            if (character is not null && character.Town == from.Town && character.Area == from.Area
                && venue.HomeFloor.Any(r => r.Contains(to.X, to.Y) && r.Allows(level, character))) return to;
            if (to == snapshot.RoomPoint || previous is { RoomReturn: false, TransitionKind: 0, TargetNpcId: 500000036,
                NativeNpc: false, From: { Town: 38, Area: 1 }, To: { Town: 127, Area: 0 } }
                && previous.CharacterId == character?.Id && previous.From.X == to.X && previous.From.Y == to.Y)
                return to;
        }
        if (source == target)
        {
            // 110CN 多阶段城镇（如 166/1、182/1、140/2、139/0）切阶段或退图后会发同区 C36 刷新坐标。
            return relaxedQuestGates ? to : null;
        }
        if (source == Home)
        {
            if (target == MarriageRoom && snapshot.Maps[snapshot.Areas[Home].Path].HasMarriageRoomDoor
                && Road(snapshot, source, target, level, character, relaxedQuestGates)) return to;
            var exit = RememberedExit(snapshot, character?.RoomReturnPoint, level, character, relaxedQuestGates);
            return exit is not null && LocalTownRules.SameArea(exit, to) ? exit : null;
        }
        bool road = target == Home && IsReturnDistrict(source)
            ? StreetPoint(snapshot, snapshot.Areas[source], level, character, from.X, from.Y, relaxedQuestGates) is not null
            : Road(snapshot, source, target, level, character, relaxedQuestGates);
        bool wahrheitReturn = relaxedQuestGates && target == new AreaKey(139, 0) && level >= 110;
        return road || wahrheitReturn || AirshipRoomReturn(snapshot, source, to, character, relaxedQuestGates) || MenuTransport(snapshot,source,to,character,relaxedQuestGates) ? to : null;
    }
    private static bool SaintLandStoryRoad(Snapshot snapshot, AreaKey source, AreaKey target, byte level, LocalCharacter? character)
    {
        if (source.Town != 80 || source.Area is not (0 or 3) || target != new AreaKey(97,0)
            || level < 101 || character is null || character.Town != source.Town || character.Area != source.Area
            || character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12411) == 0
            || character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12422) != 0
               && !character.Gameplay.Quests.Active.ContainsKey(12412)
            || !snapshot.Areas.TryGetValue(source,out var area)) return false;
        string expected = source.Area == 0
            ? "map/Cataclysm/Town/Destroyed_ChestTown/Destroyed_ChestTown_Main.map"
            : "map/Cataclysm/Town/Destroyed_ChestTown/BlackPurgatory_WaitRoom.map";
        return area.Phases.Prepend(area.Path).Contains(expected,StringComparer.OrdinalIgnoreCase)
            && snapshot.Maps.TryGetValue(expected,out var map)
            && map.Routes.TryGetValue(target,out var rule) && rule.SaintLandStoryQualified;
    }

    private static bool Road(Snapshot snapshot, AreaKey source, AreaKey target, byte level, LocalCharacter? character, bool relaxedQuestGates = false)
    {
        if (!snapshot.Areas.TryGetValue(source, out var area) || !snapshot.Areas.ContainsKey(target)) return false;
        if (!PhaseExempt(source) && snapshot.Phases[source.Town].Any(rule => rule.Kind is not ("completed quest" or "by event" or "depend townarea event"))) return false;
        if (EffectiveMaps(snapshot, area, character).All(path => snapshot.Maps.TryGetValue(path, out var map)
            && map.Routes.TryGetValue(target, out var permission) && permission.Allows(level, character, relaxedQuestGates)))
            return true;
        // Relaxing quest gates cannot establish which event map is active. In towns
        // with event phases the selected quest map or the common exits above are final.
        if (relaxedQuestGates && !area.Phases.IsEmpty
            && (PhaseExempt(source) || snapshot.Phases[source.Town].All(rule => rule.Kind == "completed quest")))
        {
            return area.Phases.Prepend(area.Path).Any(path => snapshot.Maps.TryGetValue(path, out var map)
                && map.Routes.TryGetValue(target, out var permission) && permission.Allows(level, character, relaxedQuestGates));
        }
        return false;
    }
    private static IEnumerable<string> EffectiveMaps(Snapshot snapshot, Area area, LocalCharacter? character,
        bool includeEventVariants = true)
    {
        if (PhaseExempt(area.Key)) return [area.Path];
        var rules = snapshot.Phases[area.Key.Town];
        int? completed = CompletedPhase(rules,character);
        string Variant(int index) => index < 0 || area.Phases.IsEmpty ? area.Path
            : index < area.Phases.Length ? area.Phases[index] : $"unavailable-phase/{area.Key.Town}/{area.Key.Area}/{index}";
        return completed is { } selected ? [Variant(selected)]
            : !includeEventVariants ? [area.Path]
            : rules.Where(rule => rule.Kind is "by event" or "depend townarea event").Select(rule => Variant(rule.Index))
                .Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase);
    }
    private static int? CompletedPhase(ImmutableArray<PhaseRule> rules,LocalCharacter? character)
    {
        int? result=null;
        if(character is not null)
            foreach(var rule in rules)
                if(rule.Kind=="completed quest" && rule.Index>-1 && rule.Id<=ushort.MaxValue
                    && character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)rule.Id)!=0)result=rule.Index;
        return result;
    }
    private static bool PhaseExempt(AreaKey key) => key == Home || key.Area == 0 && PhaseExemptAreaZero.Contains(key.Town);
    public LocalTownPoint? RoomEntry(ushort town, byte level) => RoomEntry(town, 0, level);
    public LocalTownPoint? RoomEntry(ushort town, ushort area, byte level)
    {
        var snapshot = Current(); var source = new AreaKey(town, area);
        if (!snapshot.Areas.TryGetValue(source, out var outdoor) || level < outdoor.Permission.Level
            || !snapshot.Areas[Home].Permission.Allows(level, null)) return null;
        if (town == 38 && area is 0 or 2 or 3) return snapshot.RoomPoint;
        // This level-only query describes a potential entrance. Selection and movement with an actual
        // character also check the area's quest requirements and resolve its qualified landing.
        bool enters = Road(snapshot, source, Home, level, null) && (!IsReturnDistrict(source)
            || EffectiveMaps(snapshot, outdoor, null).All(path => snapshot.Maps[path].RoomDoors.Any(door => door.Allows(level, null))));
        return enters ? snapshot.RoomPoint : null;
    }
    public LocalTownPoint? RoomEntry(LocalCharacter character)
    {
        var snapshot = Current(); var source = new AreaKey(character.Town, character.Area);
        // Selection is a login placement policy, not a town36 road traversal.
        // The saved outdoor point supplies the regional context for the shared
        // Seria room and is committed with the room position by LocalEntry.
        // Keep road/menu and level-only resource queries independent of it.
        return character.Direction<=7
            && (Position(snapshot, source, character.Level, character.X, character.Y, character, RelaxedClient110QuestGates)
                || PositionInOccupiedOffQuestArea(snapshot, source, character.Level, character.X, character.Y, character, RelaxedClient110QuestGates))
            && Position(snapshot, Home, character.Level, snapshot.RoomPoint.X, snapshot.RoomPoint.Y, character, RelaxedClient110QuestGates)
                ? snapshot.RoomPoint : null;
    }
    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
    {
        var snapshot = Current();
        return new AreaKey(town, area) == Home && Position(snapshot, Home, level, 0, 0, null)
            ? DefaultExit(snapshot, level, null) : null;
    }
    public LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character)
    {
        if(character is {Town:82,Area:0}&&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6423)>0)
            return CompletedEpisodeReturn(Current(),character);
        if (!RecordsRoomReturnFrom(character.Town, character.Area) && character.RoomReturnPoint is null) return null;
        return RoomReturnPoint(character);
    }
    public int? DungeonGate(ushort town, ushort area)
    {
        if(!Current().Areas.TryGetValue(new(town,area),out var value))return null;
        return value.DungeonGate is >=0 ? value.DungeonGate : null;
    }

    public LocalTownPoint? DungeonGateReturnPoint(LocalCharacter character)
    {
        var snapshot = Current();
        var key = new AreaKey(character.Town, character.Area);
        if (!snapshot.Areas.TryGetValue(key, out var area) || area.DungeonGate is not >= 0)
            return null;

        Map? map = null;
        foreach (string path in EffectiveMaps(snapshot, area, character, includeEventVariants: false))
        {
            if (snapshot.Maps.TryGetValue(path, out var candidate) && !candidate.DungeonGateDoors.IsEmpty)
            {
                map = candidate;
                break;
            }
        }
        if (map is null)
            return null;

        (ushort X, ushort Y, bool ContainsY, long DistSq)? best = null;
        void ConsiderRect(int x0, int y0, int x1, int y1)
        {
            int cx0 = Math.Max(0, x0);
            int cx1 = Math.Min(short.MaxValue + 1, x1);
            int cy0 = Math.Max(0, y0);
            int cy1 = Math.Min(short.MaxValue + 1, y1);
            if (cx1 <= cx0 || cy1 <= cy0)
                return;

            ushort rx = (ushort)((cx0 + cx1 - 1) / 2);
            ushort ry = (ushort)Math.Clamp(character.Y, cy0, cy1 - 1);
            bool containsY = character.Y >= cy0 && character.Y < cy1;
            long dx = rx - character.X;
            long dy = ry - character.Y;
            long distSq = dx * dx + dy * dy;
            if (best is null
                || (containsY && !best.Value.ContainsY)
                || (containsY == best.Value.ContainsY && distSq < best.Value.DistSq))
            {
                best = (rx, ry, containsY, distSq);
            }
        }

        foreach (var door in map.DungeonGateDoors)
        {
            if (!door.Allows(character.Level, character, RelaxedClient110QuestGates))
                continue;
            int dx0 = door.X, dy0 = door.Y, dx1 = door.X + door.Width, dy1 = door.Y + door.Height;
            bool intersected = false;
            foreach (var walk in map.WalkRegions)
            {
                if (!walk.Allows(character.Level, character, RelaxedClient110QuestGates))
                    continue;
                int ix0 = Math.Max(dx0, walk.X);
                int iy0 = Math.Max(dy0, walk.Y);
                int ix1 = Math.Min(dx1, walk.X + walk.Width);
                int iy1 = Math.Min(dy1, walk.Y + walk.Height);
                if (ix1 > ix0 && iy1 > iy0)
                {
                    intersected = true;
                    ConsiderRect(ix0, iy0, ix1, iy1);
                }
            }
            if (!intersected)
                ConsiderRect(dx0, dy0, dx1, dy1);
        }

        return best is { } picked
            ? new LocalTownPoint(character.Town, character.Area, picked.X, picked.Y, character.Direction)
            : null;
    }

    private static Dictionary<string, List<string>> Fields(string text)
    {
        var fields = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? current = null;
        foreach (string token in Tokens(text))
        {
            if (token.StartsWith('[') && token.EndsWith(']'))
            {
                if (token.StartsWith("[/", StringComparison.Ordinal)) current = null;
                else { current = token[1..^1].ToLowerInvariant(); fields.TryAdd(current, []); }
            }
            else if (current is not null) fields[current].Add(token);
        }
        return fields;
    }
    private static bool PolicyBoundary(string text, bool route, bool isClient110 = false)
    {
        string? current = null;
        bool Scalar(string? tag) => !route && (tag is "need level" or "legend area show gate rate"
            || (isClient110 && tag is "level acc enter force level" or "enterable on party except quest"));
        foreach (string token in Tokens(text))
        {
            if (token.StartsWith('[') && token.EndsWith(']'))
            {
                string tag = token[1..^1].ToLowerInvariant();
                if (tag.StartsWith('/'))
                {
                    if (current != tag[1..]) return false;
                    current = null;
                }
                else
                {
                    if (current is not null && !Scalar(current)) return false;
                    current = tag;
                }
            }
            else if (current is null) return false;
        }
        return current is null || Scalar(current);
    }
    private static int BareTagCount(string text, string tag) => Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]").Count;
    private static string[] Tokens(string text) => Matches(text, @"`[^`]*`|\[[^\]\r\n]+\]|-?\d+|[^\s]+").Select(match => match.Value).ToArray();
    private static MatchCollection Blocks(string text, string tag) => Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\s*\[/" + Regex.Escape(tag) + @"\]");
    private static Match Match(string text, string pattern) => Regex.Match(text, pattern,
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static MatchCollection Matches(string text, string pattern) => Regex.Matches(text, pattern,
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static int Number(string text) => TryNumber(text, out int value) ? value : throw new InvalidDataException("Town integer exceeds its range");
    private static bool TryNumber(string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    private static bool Coordinate(string text, out ushort value) => Coordinate(Number(text), out value);
    private static bool Coordinate(int number, out ushort value)
    { value = number is >= 0 and <= short.MaxValue ? (ushort)number : (ushort)0; return number is >= 0 and <= short.MaxValue; }
    private static string Path(string path, string prefix, string suffix) =>
        TownResourcePathResolver.Normalize(path, prefix, suffix);
    private static void Bounded(string text, int maximumBytes = MaximumBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > maximumBytes) throw new InvalidDataException("Town text exceeds its parser budget");
    }

    private static ImmutableArray<SeriaWarpCatalog.Warp> ReadClient110SeriaWarps(string xui, string roomText, Gaps gaps, int maximumBytes)
    {
        if (xui.Length > maximumBytes || roomText.Length > maximumBytes
            || !Match(roomText, @"^\s*\[is seria room warp\]\s*1\s*(?=\[|\z)").Success)
        {
            gaps.Add(Home, SeriaWarpCatalog.ResourcePath, "110CN Seria warp menu lacks enabled room marker or exceeds budget");
            return [];
        }
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xui.TrimEnd('\0')),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maximumBytes });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            gaps.Add(Home, SeriaWarpCatalog.ResourcePath, "110CN Seria warp menu XML is malformed");
            return [];
        }
        if (document.Root?.Name != "ROOT")
        {
            gaps.Add(Home, SeriaWarpCatalog.ResourcePath, "110CN Seria warp menu root is invalid");
            return [];
        }
        var warps = ImmutableArray.CreateBuilder<SeriaWarpCatalog.Warp>();
        foreach (var button in document.Descendants("CNButton"))
        {
            string? id = (string?)button.Attribute("ID");
            if (id is null || !Match(id, @"\ASTR:TeleportBtn\d+\z").Success) continue;
            if (button.Attribute("connectionEventIndex") is { } eventAttr && eventAttr.Value != "NUM:0")
            {
                gaps.Add(Home, SeriaWarpCatalog.ResourcePath, $"110CN Seria warp control {id} uses event gate {eventAttr.Value} and stays closed");
                continue;
            }
            if (!TryWarpNum(button, "townIndex", byte.MaxValue, out int town)
                || !TryWarpNum(button, "areaIndex", byte.MaxValue, out int area)
                || !TryWarpNum(button, "requireLevel", byte.MaxValue, out int minLevel)
                || !TryWarpNum(button, "clearQuest", 29999, out int quest)
                || !TryWarpNum(button, "townXPos", short.MaxValue, out int x)
                || !TryWarpNum(button, "townYPos", short.MaxValue, out int y)
                || !TryWarpNum(button, "townAreaWidth", short.MaxValue, out int width)
                || !TryWarpNum(button, "townAreaHeight", short.MaxValue, out int height)
                || width == 0 || height == 0 || x + width > short.MaxValue + 1 || y + height > short.MaxValue + 1)
            {
                gaps.Add(Home, SeriaWarpCatalog.ResourcePath, $"110CN Seria warp control {id} has unsupported attributes and stays closed");
                continue;
            }
            byte kind = id is "STR:TeleportBtn4" or "STR:TeleportBtn5" ? (byte)6 : (byte)5;
            warps.Add(new((ushort)town, (ushort)area, kind, (byte)minLevel, quest == 0 ? null : (ushort)quest,
                (ushort)x, (ushort)y, (ushort)width, (ushort)height));
        }
        return warps.ToImmutable();
    }

    private static ImmutableArray<SeriaWarpCatalog.Warp> ReadClient110WarpGateButtons(string text, Gaps gaps, int maximumBytes)
    {
        if (text.Length > maximumBytes)
        {
            gaps.Add(Home, WarpGateButtonListResource, "110CN warpgatebuttonlist exceeds parser budget");
            return [];
        }
        var warps = ImmutableArray.CreateBuilder<SeriaWarpCatalog.Warp>();
        void ParseSection(string sectionTag, ushort sourceTown, ushort sourceArea, bool anySource = false,
            bool zeroAsAnyBounds = false, bool defaultButton = false)
        {
            foreach (Match section in Blocks(text, sectionTag))
            {
                foreach (Match btn in Blocks(section.Groups[1].Value, "button"))
                {
                    // Format: btnIdx <nameKey> imgIdx <tooltipKey> flag eventIdx town area x y width height minLevel channelGroup questIds...
                    var tokens = Tokens(btn.Groups[1].Value);
                    if (tokens.Length < 14) continue;
                    if (!TryNumber(tokens[6], out int town) || town is < 0 or > byte.MaxValue
                        || !TryNumber(tokens[7], out int area) || area is < 0 or > byte.MaxValue
                        || !TryNumber(tokens[8], out int x) || x is < 0 or > short.MaxValue
                        || !TryNumber(tokens[9], out int y) || y is < 0 or > short.MaxValue
                        || !TryNumber(tokens[10], out int width) || width is < 0 or > short.MaxValue
                        || !TryNumber(tokens[11], out int height) || height is < 0 or > short.MaxValue
                        || !TryNumber(tokens[12], out int minLevel) || minLevel is < 0 or > byte.MaxValue)
                        continue;
                    if (zeroAsAnyBounds && x == 0 && y == 0 && width == 0 && height == 0)
                    {
                        width = short.MaxValue;
                        height = short.MaxValue;
                    }
                    if (x + width > short.MaxValue + 1 || y + height > short.MaxValue + 1) continue;
                    var quests = ImmutableArray.CreateBuilder<ushort>();
                    for (int i = 14; i < tokens.Length; i++)
                    {
                        if (TryNumber(tokens[i], out int qid) && qid is > 0 and <= ushort.MaxValue)
                            quests.Add((ushort)qid);
                    }
                    ushort? firstQuest = quests.Count == 1 ? quests[0] : null;
                    ImmutableArray<ushort> orQuests = quests.Count > 1 ? quests.ToImmutable() : [];
                    warps.Add(new((ushort)town, (ushort)area, 5, (byte)minLevel, firstQuest,
                        (ushort)x, (ushort)y, (ushort)width, (ushort)height)
                    {
                        SourceTown = sourceTown,
                        SourceArea = sourceArea,
                        AnySourceTown = anySource,
                        Client110DefaultButton = defaultButton,
                        AnyWarpKind = true,
                        ExtraRequiredQuests = orQuests
                    });
                }
            }
        }
        ParseSection("button list", Home.Town, Home.Area, defaultButton: true);
        ParseSection("wahrheit button list", 139, 0);
        ParseSection("bakal button list", Home.Town, Home.Area, anySource: true, zeroAsAnyBounds: true);
        return warps.ToImmutable();
    }

    private static bool TryWarpNum(XElement button, string name, int maximum, out int value)
    {
        value = 0;
        string? raw = (string?)button.Attribute(name);
        return raw is not null && raw.StartsWith("NUM:", StringComparison.Ordinal) && raw.Length > 4
            && int.TryParse(raw.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= 0 && value <= maximum;
    }
}
