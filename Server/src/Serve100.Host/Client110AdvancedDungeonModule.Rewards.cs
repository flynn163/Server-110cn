using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
    private static bool IsTownOrSpecialLobbyReadyForMail(RouteContext context)
    {
        var snap = context.Session.Snapshot;
        var account = snap.Get<LocalAccountSnapshot>();
        if (account is not { Selected.Gameplay.Initialized: true }
            || !LocalEntryRules.Owns(account, context.Session.Id))
            return false;
        bool readyTown = account.Phase == LocalEntryPhase.TownReady;
        bool readySpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, snap.Get<LocalChannelState>())
            && snap.Get<LocalChannelState>() is { PendingPlacement: false };
        if (!readyTown && !readySpecialLobby)
            return false;
        if (snap.Get<LocalTownRecovery>()?.Current(account) == true)
            return false;
        var dungeon = snap.Get<LocalDungeonState>();
        return dungeon is null || dungeon.Phase == LocalDungeonPhase.Idle;
    }

    private static uint DeterministicSemiDraw(string seedKey, int step, uint modulus)
    {
        if (modulus <= 1)
            return 0u;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{seedKey}:{step}"));
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) % modulus;
    }

    private static uint RollSemiWeighted(string seedKey, ref int step, ReadOnlySpan<(uint Weight, uint Value)> table)
    {
        uint total = 0;
        foreach (var (w, _) in table)
            total += w;
        uint draw = DeterministicSemiDraw(seedKey, step++, total);
        uint acc = 0;
        foreach (var (w, v) in table)
        {
            acc += w;
            if (draw < acc)
                return v;
        }
        return table[^1].Value;
    }
}
