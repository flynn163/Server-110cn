using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class Client110FateTown
{
    private const ushort EventId = LocalFatePackets.EventId;

    // Routes are constructed before FoundationService freezes the optional catalog.
    // Each N108 replaces the previous list, so check readiness at projection time.
    internal static IReadOnlyList<ushort> OpenEventIds(IReadOnlyList<ushort> ids, ILocalFateCatalog? catalog)
    {
        bool ready = catalog?.Definition is { EventId: EventId, ArchivedEventReactivated: true };
        if (ids.Contains(EventId))
            return ready ? ids : ids.Where(id => id != EventId).ToArray();
        return ready ? [.. ids, EventId] : ids;
    }

    internal static bool IsCampTravel(LocalTownChangeRequest request) =>
        request.Town == 135 || request.PreviousTown == 135 || request.CanonicalTargetNpcId == 400001286;

    // Preserve the normal C36 owner, persistence, replay checks and N23/N24 projection.
    // The 110CN producer writes a U32 area, a U16 previous area and two trailing bytes.
    internal static LocalTownChangeCommand? Travel(LocalTownChangeRequest request, ReadOnlySpan<byte> body,
        ILocalFateCatalog? catalog)
    {
        if (catalog?.Definition is not { EventId: EventId, ArchivedEventReactivated: true } definition
            || body.Length != Client110EntryPackets.TownChangeRequestBytes || body[23] != 0 || body[24] != 0)
            return null;

        var route = definition.Town;
        var npc = request.CanonicalTargetNpcId;
        LocalTownPoint target;
        if (request.PreviousTown == route.Seria.Town && request.PreviousArea == route.Seria.Area
            && npc == route.CampNpc && request.Town == route.Camp.Town && request.Area == route.Camp.Area
            && request.X == route.Camp.X && request.Y == route.Camp.Y && request.Direction == route.Camp.Direction)
            target = route.Camp;
        else if (request.PreviousTown == route.Camp.Town && request.PreviousArea == route.Camp.Area
            && npc == 0 && request.Direction == route.Seria.Direction)
        {
            if (request.Town == uint.MaxValue && BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) == uint.MaxValue
                && request.X == 0 && request.Y == 0)
                target = route.Seria;
            else if (request.Town == route.Seria.Town && request.Area == route.Seria.Area)
                target = route.Seria with { X = request.X, Y = request.Y };
            else return null;
        }
        else return null;
        return new(target.Town, checked((byte)target.Area), target.X, target.Y, target.Direction,
            request.PreviousTown, request.PreviousArea) { NativeNpc = true, TargetNpcId = npc };
    }
}
