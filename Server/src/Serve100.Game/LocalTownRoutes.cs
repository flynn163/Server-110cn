namespace Serve100.Game;

public sealed record LocalTownPoint(ushort Town, ushort Area, ushort X, ushort Y, byte Direction);
public sealed record LocalSceneTransition(ushort CharacterId, LocalTownPoint From, LocalTownPoint To, bool RoomReturn)
{
    public byte TransitionKind { get; init; }
    public uint TargetNpcId { get; init; }
    public bool NativeNpc { get; init; }
    public LocalTownPoint? RequestedDestination { get; init; }
}

/// <summary>Resource-backed local routes; unknown resources never grant a route.</summary>
public interface ILocalTownRoutes
{
    bool IsRoom(ushort town, ushort area);
    // Special-channel selection uses the real area-zero gate, never saved town coordinates.
    LocalTownPoint? ChannelEntry(ushort town,LocalCharacter character)=>null;
    bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y);
    bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level);
    bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,byte level,uint destinationNpc)=>false;
    bool AllowsNpcTransition(LocalTownPoint from,LocalTownPoint to,LocalCharacter character,uint destinationNpc)
        =>AllowsNpcTransition(from,to,character.Level,destinationNpc);
    bool AllowsPosition(LocalCharacter character, LocalTownPoint point) =>
        AllowsPosition(point.Town, point.Area, character.Level, point.X, point.Y);
    bool AllowsMovement(LocalCharacter character, LocalTownPoint point) =>
        LocalTownRules.SameArea(LocalTownRules.Point(character), point) && AllowsPosition(character, point);
    bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        AllowsTransition(from, to, character.Level);
    LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested) =>
        AllowsTransition(character, from, requested) ? requested : null;
    LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested, LocalSceneTransition? previous) =>
        ResolveTransition(character, from, requested);
    bool AllowsClient110SeonWarpGate(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) => false;
    bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind) => false;
    bool AllowsNpcWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, uint targetNpcId) => false;
    bool RecordsRoomReturnFrom(ushort town, ushort area) => true;
    bool HasNpc(LocalCharacter character, LocalQuestNpcRangeTarget target) => false;
    LocalTownPoint? RoomExit(ushort town, ushort area, byte level);
    LocalTownPoint? RoomReturnPoint(LocalCharacter character) => IsRoom(character.Town, character.Area)
        ? character.RoomReturnPoint ?? RoomExit(character.Town, character.Area, character.Level)
        : RecordsRoomReturnFrom(character.Town, character.Area) ? LocalTownRules.Point(character) : character.RoomReturnPoint;
    LocalTownPoint? RoomReturnAfterTravel(LocalCharacter character, LocalTownPoint destination) =>
        IsRoom(destination.Town, destination.Area) && !IsRoom(character.Town, character.Area) && RecordsRoomReturnFrom(character.Town, character.Area)
            ? RoomReturnPoint(character) : character.RoomReturnPoint;
    LocalTownPoint? RoomEntry(ushort town, byte level) => null;
    LocalTownPoint? RoomEntry(ushort town, ushort area, byte level) => RoomEntry(town, level);
    LocalTownPoint? RoomEntry(LocalCharacter character) => RoomEntry(character.Town, character.Area, character.Level);
    LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character) => IsRoom(character.Town,character.Area)
        ||!RecordsRoomReturnFrom(character.Town,character.Area)?character.RoomReturnPoint:LocalTownRules.Point(character);
    int? DungeonGate(ushort town, ushort area) => null;
    LocalTownPoint? DungeonGateReturnPoint(LocalCharacter character) => null;
}

public sealed record LocalTownChangeCommand(uint Town, byte Area, ushort X, ushort Y, byte Direction,
    uint PreviousTown, byte PreviousArea) : SessionCommand
{
    public byte TransitionKind { get; init; }
    public uint TargetNpcId { get; init; }
    public bool NativeNpc { get; init; }
    public bool Client110WarpGateButton { get; init; }
}
public sealed record LocalRoomReturnCommand : SessionCommand;
public sealed record LocalMotionCommand(ushort X, ushort Y, byte GridDirection, ushort Speed,
    byte VisualState, ushort StateParameter) : SessionCommand
{
    public bool SkipTransientPersistence { get; init; }
}

public static class LocalTownRules
{
    public static LocalTownPoint Point(LocalCharacter character) =>
        new(character.Town, character.Area, character.X, character.Y, character.Direction);
    public static bool CanMove(LocalAccountSnapshot state) => state.Selected != null && state.Phase == LocalEntryPhase.TownReady;
    public static bool ValidMotion(LocalMotionCommand motion) => motion.GridDirection is >= 1 and <= 9
        && (motion.VisualState == 6 || motion.StateParameter == 0);
    public static bool ValidChangeFields(LocalTownChangeCommand command) =>
        (command.Town <= byte.MaxValue
            || command.Town == ushort.MaxValue && command.Area == byte.MaxValue
                && command.TransitionKind == 0 && command.TargetNpcId == 0 && !command.NativeNpc)
        && (command.PreviousTown <= byte.MaxValue || command.PreviousTown == uint.MaxValue)
        && command.X <= short.MaxValue && command.Y <= short.MaxValue
        && command.Direction <= 7 && command.TransitionKind is 0 or 5 or 6
        && (command.TargetNpcId==0 && !command.NativeNpc || command.TransitionKind==0);
    public static bool SameArea(LocalTownPoint left, LocalTownPoint right) => left.Town == right.Town && left.Area == right.Area;
    public static bool Replay(LocalAccountSnapshot state, LocalTownPoint destination, LocalTownPoint origin, bool roomReturn,
        byte transitionKind=0,uint targetNpcId=0,bool nativeNpc=false)
        => state.Selected is { } selected && state.LastSceneTransition is { } previous
        && previous.CharacterId == selected.Id && previous.RoomReturn == roomReturn
        && previous.TransitionKind == transitionKind
        && previous.NativeNpc == nativeNpc
        && previous.TargetNpcId == targetNpcId
        && (previous.To == destination || previous.RequestedDestination == destination)
        && previous.From.Town == origin.Town && previous.From.Area == origin.Area
        && selected.Town == previous.To.Town && selected.Area == previous.To.Area;
}
