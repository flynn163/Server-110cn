using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record TownRoutingGap(ushort Town, ushort Area, string Path, string Reason);

/// <summary>One immutable PVF town catalog; focused text fixtures retain their existing API.</summary>
public sealed class LocalTownRoutes : ILocalTownRoutes
{
    private readonly ILocalTownRoutes _routes;
    private readonly TownRouteCatalog? _catalog;
    private readonly FocusedTownRoutes? _focused;
    public LocalTownRoutes(PvfResourceProvider resources) : this(new TownRouteCatalog(resources)) { }
    private LocalTownRoutes(TownRouteCatalog catalog) { _routes = _catalog = catalog; }
    private LocalTownRoutes(FocusedTownRoutes focused) { _routes = _focused = focused; }
    public bool RelaxedClient110QuestGates
    {
        get => _catalog?.RelaxedClient110QuestGates ?? false;
        set { if (_catalog is not null) _catalog.RelaxedClient110QuestGates = value; }
    }
    public ImmutableArray<uint> CollectUnlockQuestIds(byte level) => _catalog?.CollectUnlockQuestIds(level) ?? [];
    public int Prepare() => _catalog?.Prepare() ?? _focused!.Prepare();
    public int TownCount => _catalog?.TownCount ?? 0;
    public int DeclaredAreaCount => _catalog?.DeclaredAreaCount ?? Prepare();
    public int DeclaredRouteCount => _catalog?.DeclaredRouteCount ?? 0;
    public ImmutableArray<ResourceProbe> ResourceProbes => _catalog?.ResourceProbes ?? _focused!.ResourceProbes;
    public ImmutableArray<TownRoutingGap> CatalogGaps => _catalog?.CatalogGaps ?? [];
    public ImmutableArray<TownMetadataNote> MetadataNotes => _catalog?.MetadataNotes ?? [];
    public ImmutableArray<TownProtocolNote> ProtocolNotes => _catalog?.ProtocolNotes ?? [];
    public ImmutableArray<InactiveActivityNpcNote> InactiveActivityNpcs => _catalog?.InactiveActivityNpcs ?? [];
    public LocalTownPoint RoomEntryPoint => _catalog?.RoomEntryPoint ?? _focused!.RoomEntryPoint;
    public bool IsRoom(ushort town, ushort area) => _routes.IsRoom(town, area);
    public LocalTownPoint? ChannelEntry(ushort town,LocalCharacter character)=>_routes.ChannelEntry(town,character);
    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) =>
        _routes.AllowsPosition(town, area, level, x, y);
    public bool AllowsPosition(LocalCharacter character, LocalTownPoint point) => _routes.AllowsPosition(character, point);
    public bool AllowsMovement(LocalCharacter character, LocalTownPoint point) => _routes.AllowsMovement(character, point);
    public bool HasNpc(LocalCharacter character, LocalQuestNpcRangeTarget target) => _routes.HasNpc(character, target);
    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => _routes.AllowsTransition(from, to, level);
    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        _routes.AllowsTransition(character, from, to);
    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested) =>
        _routes.ResolveTransition(character, from, requested);
    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested, LocalSceneTransition? previous) =>
        _routes.ResolveTransition(character, from, requested, previous);
    public bool AllowsClient110SeonWarpGate(LocalCharacter character, LocalTownPoint from, LocalTownPoint to)
        => _routes.AllowsClient110SeonWarpGate(character, from, to);

    public bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind) =>
        _routes.AllowsSeriaWarp(character, from, to, kind);
    public bool AllowsNpcWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, uint targetNpcId) =>
        _routes.AllowsNpcWarp(character,from,to,targetNpcId);
    public bool RecordsRoomReturnFrom(ushort town, ushort area) => _routes.RecordsRoomReturnFrom(town, area);
    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => _routes.RoomExit(town, area, level);
    public LocalTownPoint? RoomReturnPoint(LocalCharacter character) => _routes.RoomReturnPoint(character);
    public LocalTownPoint? RoomReturnAfterTravel(LocalCharacter character, LocalTownPoint destination) =>
        _routes.RoomReturnAfterTravel(character, destination);
    public LocalTownPoint? RoomEntry(ushort town, byte level) => _routes.RoomEntry(town, level);
    public LocalTownPoint? RoomEntry(ushort town, ushort area, byte level) => _routes.RoomEntry(town, area, level);
    public LocalTownPoint? RoomEntry(LocalCharacter character) => _routes.RoomEntry(character);
    public LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character) => _routes.LoginRoomReturnPoint(character);
    public int? DungeonGate(ushort town, ushort area) => _routes.DungeonGate(town, area);
    public LocalTownPoint? DungeonGateReturnPoint(LocalCharacter character) => _routes.DungeonGateReturnPoint(character);
    /// <summary>Synthetic texts exercise the same catalog parser as production.</summary>
    public static LocalTownRoutes ParseCatalog(IReadOnlyDictionary<ushort, string> townDefinitions,
        IReadOnlyDictionary<string, string> maps, string? xui = null,IReadOnlyDictionary<uint,string>? npcDefinitions=null,
        string? dock=null,string? board=null,bool isClient110=false,string? warpButtons=null,string? dungeonGuide=null) =>
        new(TownRouteCatalog.Parse(townDefinitions, maps, xui,npcDefinitions,dock,board,isClient110,warpButtons,dungeonGuide));
    /// <summary>Compatibility parser for historical focused synthetic fixtures.</summary>
    public static LocalTownRoutes Parse(string townDefinition, string outdoorMap, string roomMap, string? entranceMap = null,
        string? bridgeMap = null, string? hendonTownDefinition = null, string? hendonMap = null,
        IReadOnlyDictionary<ushort, string>? hendonAreaMaps = null, string? westTownDefinition = null,
        IReadOnlyDictionary<ushort, string>? westAreaMaps = null, string? xui = null,
        string? teachingTownDefinition = null, string? teachingMap = null) => new(FocusedTownRoutes.Parse(townDefinition,
            outdoorMap, roomMap, entranceMap, bridgeMap, hendonTownDefinition, hendonMap, hendonAreaMaps,
            westTownDefinition, westAreaMaps, xui, teachingTownDefinition, teachingMap));
}
