using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// Version-specific packet decisions live at the connection boundary. Both
// variants submit the same gameplay commands and honour the same entry denial.
internal abstract class PartyDungeonWire
{
    internal static PartyDungeonWire Client100 { get; } = new LegacyWire();
    internal static PartyDungeonWire Client110 { get; } = new BridgeWire();

    internal abstract SessionCommand Enter(byte[] body);
    internal abstract SessionCommand Move(WirePacket packet);
    internal abstract byte[] SelectFailure();
    protected abstract byte[] Reject(LocalDungeonRejection? reason, byte slot);

    internal byte[] EntryFailure(LocalPartyDungeonResult result)
    {
        var failed = result.Members.FirstOrDefault(m => m.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.Rejected });
        var slot = result.Roster?.Members.FirstOrDefault(m => m.Identity == failed?.Identity)?.Slot ?? 0;
        return Reject((failed?.Outcome as LocalDungeonOutcome)?.Rejection, slot);
    }

    private sealed class LegacyWire : PartyDungeonWire
    {
        internal override SessionCommand Enter(byte[] body)
        {
            var dto = RequestParser.Enter(body);
            return new LocalDungeonEnterCommand(dto.Dungeon, LocalDungeonPackets.SupportedOptions(dto), dto.QuestHint)
                { Difficulty = dto.Difficulty, ChallengeStage = dto.Field5 };
        }

        internal override SessionCommand Move(WirePacket packet)
        {
            var move = LocalDungeonPackets.ReadMove(packet.Body);
            return new LocalDungeonMoveCommand(move.X, move.Y) { Layer = move.Layer, Sequence = packet.Sequence };
        }

        internal override byte[] SelectFailure() => LocalEntryPackets.Failure(4);
        protected override byte[] Reject(LocalDungeonRejection? reason, byte slot) => reason switch
        {
            LocalDungeonRejection.FatigueUnavailable => LocalDungeonPackets.EntryFatigueRejected(slot),
            LocalDungeonRejection.LevelTooLow => LocalDungeonPackets.EntryLevelRejected(slot),
            _ => LocalDungeonPackets.EntryRejected()
        };
    }

    private sealed class BridgeWire : PartyDungeonWire
    {
        internal override SessionCommand Enter(byte[] body)
        {
            var dto = RequestParser.Enter(body);
            return new LocalDungeonEnterCommand(dto.Dungeon, Client110DungeonModule.SupportedOptions110(dto), dto.QuestHint)
                { Difficulty = dto.Difficulty, ChallengeStage = dto.Field5, HellMode = dto.Field7, ClassicHellRequested = Client110DungeonModule.ClassicHellMarker110(dto) };
        }

        internal override SessionCommand Move(WirePacket packet)
        {
            var move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
            return new LocalDungeonMoveCommand(move.X, move.Y) { Layer = move.Layer, Sequence = packet.Sequence };
        }

        internal override byte[] SelectFailure() => Client110DungeonPackets.SelectRejected(4);
        protected override byte[] Reject(LocalDungeonRejection? reason, byte slot) => reason switch
        {
            LocalDungeonRejection.FatigueUnavailable => Client110DungeonPackets.EnterFatigueRejected(slot),
            LocalDungeonRejection.LevelTooLow => Client110DungeonPackets.EnterLevelRejected(slot),
            _ => Client110DungeonPackets.EnterRejected(4, slot)
        };
    }
}
