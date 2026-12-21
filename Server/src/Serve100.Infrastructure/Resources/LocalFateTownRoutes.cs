using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Composes only the proved native NPC activity route with existing ordinary routes.</summary>
public sealed class LocalFateTownRoutes(ILocalTownRoutes ordinary,ILocalFateCatalog fate) : ILocalTownRoutes
{
    public LocalTownPoint? ChannelEntry(ushort town,LocalCharacter character)=>ordinary.ChannelEntry(town,character);
    public bool IsRoom(ushort town,ushort area)=>ordinary.IsRoom(town,area);
    public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>ordinary.RoomExit(town,area,level);
    public LocalTownPoint? RoomReturnPoint(LocalCharacter character) =>
        CampReturnPoint(character) ?? ordinary.RoomReturnPoint(character);
    private LocalTownPoint? CampReturnPoint(LocalCharacter character)
    {
        // The activity NPC supplies a complete origin. A readable camp map need not have an ordinary room door.
        if (fate.Definition is {} definition && character.Level >= definition.MinimumLevel)
        {
            var origin = IsRoom(character.Town, character.Area) ? character.RoomReturnPoint : LocalTownRules.Point(character);
            if (origin is not null && LocalTownRules.SameArea(origin, definition.Town.Camp) && origin.Direction <= 7
                && AllowsPosition(character, origin)) return origin;
        }
        return null;
    }
    public LocalTownPoint? RoomReturnAfterTravel(LocalCharacter character, LocalTownPoint destination) =>
        IsRoom(destination.Town, destination.Area) && fate.Definition is {} definition
            && LocalTownRules.SameArea(LocalTownRules.Point(character), definition.Town.Camp)
            ? RoomReturnPoint(character) : ordinary.RoomReturnAfterTravel(character, destination);
    public LocalTownPoint? RoomEntry(ushort town,byte level)=>ordinary.RoomEntry(town,level);
    public LocalTownPoint? RoomEntry(ushort town,ushort area,byte level)=>ordinary.RoomEntry(town,area,level);
    public LocalTownPoint? RoomEntry(LocalCharacter character)=>ordinary.RoomEntry(LoginOrigin(character));
    public LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character)
    {
        var origin = LoginOrigin(character);
        return IsRoom(origin.Town, origin.Area) && CampReturnPoint(origin) is {} camp
            ? camp : ordinary.LoginRoomReturnPoint(origin);
    }
    private LocalCharacter LoginOrigin(LocalCharacter character)
    {
        if(fate.Definition is not {} definition||!LocalTownRules.SameArea(LocalTownRules.Point(character),definition.Town.Camp)
            ||character.Direction>7||!AllowsPosition(character,LocalTownRules.Point(character)))return character;
        // The event's camp is entered through its NPC after event bootstrap;
        // a fresh native ACK4 must start in the frozen Seria return instead.
        var room=definition.Town.Seria;
        return character with {Town=room.Town,Area=room.Area,X=room.X,Y=room.Y,Direction=room.Direction,State=0};
    }
    public bool RecordsRoomReturnFrom(ushort town,ushort area)=>ordinary.RecordsRoomReturnFrom(town,area);
    public bool HasNpc(LocalCharacter character,LocalQuestNpcRangeTarget target)=>ordinary.HasNpc(character,target);
    public bool AllowsMovement(LocalCharacter character,LocalTownPoint point)=>
        LocalTownRules.SameArea(LocalTownRules.Point(character),point) && (ordinary.AllowsMovement(character,point)
            || fate.Definition is {} definition && point.Town==definition.Town.Camp.Town && point.Area==definition.Town.Camp.Area
                && character.Level>=definition.MinimumLevel && point.X<=short.MaxValue && point.Y<=short.MaxValue);
    public bool AllowsPosition(LocalCharacter character,LocalTownPoint point)=>ordinary.AllowsPosition(character,point)
        || fate.Definition is {} definition && point.Town==definition.Town.Camp.Town && point.Area==definition.Town.Camp.Area
            && character.Level>=definition.MinimumLevel && point.X<=short.MaxValue && point.Y<=short.MaxValue;
    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        ResolveTransition(character, from, to) is not null;
    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested) =>
        ResolveTransition(character, from, requested, null);
    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested, LocalSceneTransition? previous)
    {
        if (fate.Definition is not {} definition || !IsRoom(from.Town, from.Area) || !IsRoom(character.Town, character.Area)
            || character.RoomReturnPoint is not {} saved || !LocalTownRules.SameArea(saved, definition.Town.Camp))
            return ordinary.ResolveTransition(character, from, requested, previous);

        if (LocalTownRules.SameArea(requested, saved))
            return from.Direction <= 7 && requested.Direction <= 7 && ordinary.AllowsPosition(character, from)
                && AllowsPosition(character, requested) ? CampReturnPoint(character) : null;
        // Dedicated rooms such as the wedding room keep their own door and quest checks.
        return ordinary.RecordsRoomReturnFrom(requested.Town, requested.Area)
            ? null : ordinary.ResolveTransition(character, from, requested, previous);
    }
    public bool AllowsClient110SeonWarpGate(LocalCharacter character, LocalTownPoint from, LocalTownPoint to)
        => ordinary.AllowsClient110SeonWarpGate(character, from, to);

    public bool AllowsSeriaWarp(LocalCharacter character,LocalTownPoint from,LocalTownPoint to,byte kind)=>ordinary.AllowsSeriaWarp(character,from,to,kind);
    public bool AllowsNpcWarp(LocalCharacter character,LocalTownPoint from,LocalTownPoint to,uint targetNpcId)=>ordinary.AllowsNpcWarp(character,from,to,targetNpcId);
    public int? DungeonGate(ushort town,ushort area)=>fate.Definition is {} definition
        && town==definition.Town.Camp.Town && area==definition.Town.Camp.Area
        ?definition.Town.Gate:ordinary.DungeonGate(town,area);
    public LocalTownPoint? DungeonGateReturnPoint(LocalCharacter character)=>ordinary.DungeonGateReturnPoint(character);
    public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>ordinary.AllowsPosition(town,area,level,x,y)
        || fate.Definition is {} definition && town==definition.Town.Camp.Town && area==definition.Town.Camp.Area
            && level>=definition.MinimumLevel && x<=short.MaxValue && y<=short.MaxValue;
    public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>ordinary.AllowsTransition(from,to,level);
    public bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,byte level,uint npc)
    {
        if(fate.Definition is not {} definition || level<definition.MinimumLevel)return false;
        var route=definition.Town;
        return LocalTownRules.SameArea(from,route.Seria) && to==route.Camp && npc==route.CampNpc
            && ordinary.AllowsPosition(from.Town,from.Area,level,from.X,from.Y);
    }
    public bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,LocalCharacter character,uint npc)
    {
        if(fate.Definition is not {} definition || character.Level<definition.MinimumLevel)return false;
        var route=definition.Town;
        if(npc==0)return LocalTownRules.SameArea(from,route.Camp)
            && LocalTownRules.SameArea(to,route.Seria) && to.Direction==route.Seria.Direction
            && ordinary.AllowsPosition(character,to);
        return character.Gameplay.Quests.Cleared.GetValueOrDefault(route.EntryQuest)!=0
            && AllowsNpcTransition(from,to,character.Level,npc);
    }
}
