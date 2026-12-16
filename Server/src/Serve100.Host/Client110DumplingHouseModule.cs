using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Original restaurant event adapter. The caller controls activation and supplies the
/// verified native projection, so an unverified inventory offset is never silently enabled.
/// C680 reward grants are deliberately kept separate from ordinary C681 restaurant play.
/// </summary>
public static class Client110DumplingHouseModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        IClient110DumplingHouseStore store, Func<bool> enabled,
        Func<Client110DumplingHouseState, long, byte[]> nativeSnapshot,
        Func<DateTimeOffset>? clock = null,
        Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>>? rewardHandler = null)
    {
        var now = clock ?? (() => DateTimeOffset.UtcNow);
        var visits = new ConditionalWeakTable<GameSession, OpenVisit>();
        var preloads = new ConditionalWeakTable<GameSession, OpenVisit>();
        bool requestMounted = false;
        foreach (var route in inner)
        {
            if (route.Key is not { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            { yield return route; continue; }
            if (route.Key.Opcode is 680 or 681)
            {
                if (route.Key.Opcode == 681) requestMounted = true;
                yield return new(route.Key, new Operation(route.Value, store, enabled, nativeSnapshot, now, rewardHandler, visits, preloads));
            }
            else if (route.Key.Opcode is 4 or 7 or 36 or 120 or 143)
                yield return new(route.Key, new TownTransition(route.Value, store, enabled, nativeSnapshot, now, visits, preloads));
            else if (route.Key.Opcode == 1715)
                yield return new(route.Key, new Pulse(route.Value, store, enabled, nativeSnapshot, now, visits));
            else yield return route;
        }
        if (!requestMounted)
            yield return new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 681),
                new Operation(null, store, enabled, nativeSnapshot, now, rewardHandler, visits, preloads));
    }

    private sealed record OpenVisit(string Account, long Epoch, ushort Character);

    private sealed class Pulse(IFrameHandler inner, IClient110DumplingHouseStore store, Func<bool> enabled,
        Func<Client110DumplingHouseState, long, byte[]> snapshot, Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, OpenVisit> visits) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (!enabled() || account is not { Phase: LocalEntryPhase.TownReady, Selected: { Town: 127, Area: 0 } character }
                || !LocalEntryRules.Owns(account, context.Session.Id) || !visits.TryGetValue(context.Session, out var visit)
                || visit.Account != account.Account || visit.Epoch != account.Epoch || visit.Character != character.Id) return result;
            return await LocalSessionProjectionGate.RunAsync(context, token, async () =>
            {
                long utc = clock().ToUnixTimeSeconds();
                bool changed = false;
                var after = await store.UpdateAsync(account, state =>
                {
                    var next = Client110DumplingHousePlay.Advance(state, utc);
                    changed = next != state;
                    return next;
                }, token);
                if (changed)
                    await Notice(context, packet.Sequence, snapshot(after, utc), token);
                return result;
            });
        }
    }

    // Native 4ad5e62/4ad5e6e resolves the pub row while the scene/UI is being built,
    // before action 0. Its default pub level 0 has no PVF row. Prime the real snapshot
    // before the first successful scene frame; opening the business remains a separate handshake.
    private sealed class TownTransition(IFrameHandler inner, IClient110DumplingHouseStore store, Func<bool> enabled,
        Func<Client110DumplingHouseState, long, byte[]> snapshot, Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, OpenVisit> visits,
        ConditionalWeakTable<GameSession, OpenVisit> preloads) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var before = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool observed = false;
            void ObserveTransition()
            {
                if (observed) return;
                observed = true;
                var after = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                bool identityChanged = before?.Account != after?.Account || before?.OwnerGuid != after?.OwnerGuid || before?.Epoch != after?.Epoch
                    || before?.Selected?.Id != after?.Selected?.Id || before?.Selected?.Town != after?.Selected?.Town
                    || before?.Selected?.Area != after?.Selected?.Area;
                // Selected -> TownLoading -> TownReady is the same native scene, including
                // a legitimate action 0 sent while ACK4 is loading the saved restaurant.
                if (identityChanged || after?.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady))
                { visits.Remove(context.Session); preloads.Remove(context.Session); }
            }

            if (!context.Client110Bridge || !MayEnter(packet, context.Session, before) || !enabled()
                || (CurrentRestaurant(context.Session, before) && Matches(preloads, context.Session, before!)))
            {
                var legacyResult = await inner.HandleAsync(packet, context, token);
                ObserveTransition();
                return legacyResult;
            }
            var enteringAccount = before!;
            ushort enteringCharacter = packet.Opcode == 4
                ? enteringAccount.Characters[BinaryPrimitives.ReadUInt16LittleEndian(packet.Body)].Id
                : enteringAccount.Selected!.Id;
            void RequireEntryOwner()
            {
                var current = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (!CurrentRestaurant(context.Session, current) || current!.Account != enteringAccount.Account
                    || current.Epoch != enteringAccount.Epoch || current.Selected!.Id != enteringCharacter || !enabled())
                    throw new LocalEntryLeaseException();
            }
            var intercepted = context with
            {
                SendAsync = async (frame, sendToken) =>
                {
                    ObserveTransition();
                    if (SceneBoundary(frame, enteringCharacter))
                    {
                        // Never leak this old target scene after a lease/character change,
                        // including changes while the DB read or transport admission awaited.
                        RequireEntryOwner();
                        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                        if (!Matches(preloads, context.Session, account))
                        {
                            var state = await store.ReadAsync(account, sendToken);
                            RequireEntryOwner();
                            var body = snapshot(state, clock().ToUnixTimeSeconds());
                            await Notice(context, packet.Sequence, body, sendToken);
                            RequireEntryOwner();
                            preloads.AddOrUpdate(context.Session, new(account.Account, account.Epoch, account.Selected!.Id));
                            await context.RecordResultAsync("Client110DumplingHousePreloaded", JsonSerializer.Serialize(new
                            { Character = account.Selected.Id, account.Epoch, BeforeOpcode = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)), NativeUI = "NOT_OBSERVED" }));
                        }
                        RequireEntryOwner();
                    }
                    await context.SendAsync(frame, sendToken);
                },
                SendCompletedAsync = null,
                TrySendBatch = null,
                TrySendProjection = null
            };
            var result = await inner.HandleAsync(packet, intercepted, token);
            ObserveTransition();
            return result;
        }

        private static bool MayEnter(WirePacket packet, GameSession session, LocalAccountSnapshot? account)
        {
            if (!session.Snapshot.Active || account is null || !LocalEntryRules.Owns(account, session.Id)) return false;
            if (packet.Opcode == 4 && account.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList)
            {
                if (packet.Body.Length != 2) return false;
                ushort index = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body);
                return index < account.Characters.Length && account.Characters[index] is { Town: 127, Area: 0 };
            }
            if (packet.Opcode == 36 && account is { Phase: LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady, Selected: not null })
                return packet.Body.Length == Client110EntryPackets.TownChangeRequestBytes
                    && BinaryPrimitives.ReadUInt32LittleEndian(packet.Body) == 127
                    && BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(4)) == 0;
            return packet.Opcode is 120 or 143 && CurrentRestaurant(session, account);
        }

        private static bool SceneBoundary(byte[] frame, ushort character)
        {
            if (frame.Length < 13) return false;
            ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));
            if (!((frame[0] == 0 && opcode is 23 or 24) || (frame[0] == 1 && opcode == 4))) return false;
            var body = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient).Body.AsSpan();
            if (frame[0] == 1)
            {
                // ACK4 initialTown is read at native 3f60f7d. The existing encoder has
                // a fixed 222B prefix plus 9B for each of its at most four premium rows.
                if (body.Length < 18 || body[0] != 1 || body[17] > 4) return false;
                int townOffset = 222 + body[17] * 9;
                return body.Length >= townOffset + 4 && BinaryPrimitives.ReadUInt16LittleEndian(body[9..]) == character
                    && BinaryPrimitives.ReadUInt32LittleEndian(body[townOffset..]) == 127;
            }
            if (opcode == 23)
                return body.Length >= 10 && BinaryPrimitives.ReadUInt16LittleEndian(body) == character
                    && BinaryPrimitives.ReadUInt32LittleEndian(body[2..]) == 127
                    && BinaryPrimitives.ReadUInt32LittleEndian(body[6..]) == 0;
            return body.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(body) == 127
                && BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) == 0;
        }
    }

    private static bool CurrentRestaurant(GameSession session, LocalAccountSnapshot? account)
        => session.Snapshot.Active && account is { Phase: LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady,
            Selected: { Town: 127, Area: 0 } } && LocalEntryRules.Owns(account, session.Id);

    private static bool Matches(ConditionalWeakTable<GameSession, OpenVisit> table, GameSession session, LocalAccountSnapshot account)
        => table.TryGetValue(session, out var visit) && visit.Account == account.Account
            && visit.Epoch == account.Epoch && visit.Character == account.Selected?.Id;

    private sealed class Operation(IFrameHandler? inner, IClient110DumplingHouseStore store, Func<bool> enabled,
        Func<Client110DumplingHouseState, long, byte[]> snapshot, Func<DateTimeOffset> clock,
        Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>>? rewardHandler,
        ConditionalWeakTable<GameSession, OpenVisit> visits,
        ConditionalWeakTable<GameSession, OpenVisit> preloads) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!Client110DumplingHousePackets.IsRestaurant(packet.Body))
                return inner is null ? new("Client110EventRequestUnsupported", "No registered event handler")
                    : await inner.HandleAsync(packet, context, token);
            // Existing event handlers may already own the shared projection gate.
            // Acquire it only for 4163; pass-through must never nest that gate.
            return await LocalSessionProjectionGate.RunAsync(context, token,
                () => HandleRestaurantAsync(packet, context, token));
        }

        private async ValueTask<RouteResult> HandleRestaurantAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            // Native scene teardown can arrive after C7 has already cleared Selected.
            // Closing a visit is an idempotent session lifecycle acknowledgment, not play.
            // Validate the native action and zero padding before bypassing activity checks.
            Client110DumplingHousePackets.Request request = default;
            if (packet.Opcode == Client110DumplingHousePackets.RequestOpcode)
            {
                try
                {
                    request = Client110DumplingHousePackets.ReadRequest(packet.Body);
                    if (request.Action == 2) _ = Client110DumplingHousePackets.ReadGuests(request);
                }
                catch (ProtocolException ex)
                {
                    await Ack(context, packet, false, token);
                    return new("Client110DumplingHouseRejected", ex.Message);
                }
            }
            if (packet.Opcode == Client110DumplingHousePackets.RequestOpcode && request.Action == 1)
            {
                bool owned = account is { Phase: LocalEntryPhase.CharacterList or LocalEntryPhase.Selected
                    or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady }
                    && LocalEntryRules.Owns(account, context.Session.Id);
                if (owned) { visits.Remove(context.Session); preloads.Remove(context.Session); }
                await Ack(context, packet, owned, token);
                return new(owned ? "Client110DumplingHouseExited" : "Client110DumplingHouseRejected",
                    owned ? "Restaurant scene exit acknowledged" : "Restaurant exit requires an owned roster or character session");
            }
            bool entryHandshake = packet.Opcode == Client110DumplingHousePackets.RequestOpcode && request.Action == 0
                && CurrentRestaurant(context.Session, account) && Matches(preloads, context.Session, account!);
            if (!enabled() || account is not { Selected: { Town: 127, Area: 0 } }
                || !CurrentRestaurant(context.Session, account)
                || (account.Phase != LocalEntryPhase.TownReady && !entryHandshake))
            {
                await Ack(context, packet, false, token);
                return new("Client110DumplingHouseRejected", "Original restaurant is closed or caller is outside its owned town session");
            }
            bool open = Matches(visits, context.Session, account);
            bool fever = packet.Opcode == Client110DumplingHousePackets.RewardOpcode;
            if ((fever || request.Action != 0) && !open)
            {
                await Ack(context, packet, false, token);
                return new("Client110DumplingHouseRejected", "Restaurant scene has not opened");
            }
            if (fever)
            {
                int kind;
                try { kind = Client110DumplingHousePackets.ReadReward(packet.Body); }
                catch (ProtocolException ex)
                {
                    await Ack(context, packet, false, token);
                    return new("Client110DumplingHouseRewardRejected", ex.Message);
                }
                if (kind == 1)
                {
                    if (rewardHandler is not null) return await rewardHandler(packet, context, token);
                    await Ack(context, packet, false, token);
                    return new("Client110DumplingHouseRewardRejected", "Restaurant mission rewards unavailable");
                }
            }
            long utc = clock().ToUnixTimeSeconds();
            string receipt = context.Session.Id + ":" + packet.Sequence + ":" +
                (fever ? "fever" : Convert.ToHexString(packet.Body.AsSpan()));
            Client110DumplingHousePlayResult? operation = null;
            var committed = await store.UpdateAsync(account, current =>
            {
                operation = fever
                    ? Client110DumplingHousePlay.ClaimFever(current, utc, receipt)
                    : Client110DumplingHousePlay.Apply(current, request.Action, request.Argument0, request.Argument1, utc, receipt);
                return operation.State;
            }, token);
            if (operation is null) throw new ProtocolException("Restaurant store did not execute the atomic update");
            if (!fever && operation.Accepted && request.Action == 0)
            {
                visits.AddOrUpdate(context.Session, new(account.Account, account.Epoch, account.Selected.Id));
                preloads.AddOrUpdate(context.Session, new(account.Account, account.Epoch, account.Selected.Id));
            }
            await Ack(context, packet, operation.Accepted, token);
            if (open || operation.Accepted)
                await Notice(context, packet.Sequence, snapshot(committed, utc), token);
            await context.RecordResultAsync("Client110DumplingHouse" + (operation.Accepted ? "Committed" : "Rejected"),
                JsonSerializer.Serialize(new { fever, committed.FeverProgress, request.Action, request.Argument0, request.Argument1, operation.Reason,
                    committed.Dumplings, committed.ServingCount, committed.TotalScore, NativeUI = "NOT_OBSERVED" }));
            return new("Client110DumplingHouse" + (operation.Accepted ? "Committed" : "Rejected"), operation.Reason);
        }
    }

    private static ValueTask Ack(RouteContext context, WirePacket request, bool accepted, CancellationToken token)
    {
        const int eventId = Client110DumplingHousePackets.EventId;
        byte[] body = request.Opcode switch
        {
            Client110DumplingHousePackets.RequestOpcode => accepted
                ? Client110DumplingHousePackets.Accepted() : Client110DumplingHousePackets.Rejected(),
            Client110DumplingHousePackets.RewardOpcode => accepted
                ? Client110FestivalItemsPackets.EventRewardAccepted45(eventId)
                : Client110FestivalItemsPackets.EventRewardRejected7(eventId, 19),
            _ => throw new ProtocolException("Unexpected restaurant acknowledgment opcode")
        };
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, request.Opcode, request.Sequence, body), token);
    }

    private static ValueTask Notice(RouteContext context, ushort sequence, byte[] snapshot, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1899, sequence,
            Client110DumplingHousePackets.Info(snapshot)), token);

    /// <summary>
    /// Struct fields proved by the native fixed read and their getters.
    /// Tail 0x181 is the dailyScore UI counter (868b350 decoded by the native string reader).
    /// Unverified tail words remain zero; reward progress is not invented.
    /// </summary>
    public static byte[] BuildNativeInfo(Client110DumplingHouseState state, long utc)
    {
        state = Client110DumplingHouseMissions.Normalize(state.NormalizeEquipment(), utc);
        var body = new byte[389];
        void I32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), value);
        I32(4, checked((int)utc));
        I32(8, state.NextStockRechargeAt == 0 ? 0 : (int)Math.Clamp(300 - (state.NextStockRechargeAt - utc), 0L, 300L));
        I32(0x0c, state.TotalScore);
        I32(0x10, state.RestaurantCoins);
        I32(0x14, state.PubLevel is >= 1 and <= 5 ? state.PubLevel : 1);
        I32(0x18, state.DirtyCount);
        I32(0x1c, state.GuestCount);
        for (int i = 0; i < 4; i++)
        {
            // Equipment uses the same legacy-zero repair as gameplay and settlement.
            int level = i < state.FoodLevels.Length ? state.FoodLevels[i] : 0;
            I32(0x20 + i * 8, level is >= 1 and <= 10 ? level : 1);
            I32(0x24 + i * 8, i < state.FoodCounts.Length ? state.FoodCounts[i] : 0);
        }
        for (int i = 0; i < 3; i++)
        {
            byte level = i < state.CookwareLevels.Length ? state.CookwareLevels[i] : (byte)0;
            body[0x40 + i] = level is >= 1 and <= 10 ? level : (byte)1;
            // Native getter 1b781b0 and refresh 4ad8ff3..9075 rebuild the
            // carrying queue from these three codes, independently of pot timers.
            body[0x43 + i] = i < state.HeldFood.Length ? state.HeldFood[i] : (byte)0;
        }
        var rows = Client110DumplingHousePlay.Rows(Client110DumplingHousePlay.Expire(state, utc));
        for (int i = 0; i < 15; i++)
        {
            var row = rows[i];
            for (int j = 0; j < Math.Min(3, row.Orders.Length); j++) body[0x46 + i * 4 + j] = row.Orders[j];
            body[0x49 + i * 4] = row.Orders.IsEmpty ? (byte)0 : (byte)Math.Clamp(utc - row.WaitingSince, 0L, 60L);
        }
        Client110DumplingHouseMissions.ProjectNativeInfo(body, state, utc);
        I32(0x175, checked((int)state.NextDumplingAt));
        // 4ad96b4 compares the last counter to this one. 29 selects a guest, 0 ends the effect.
        I32(0x17d, state.FeverProgress);
        I32(0x181, state.DailyScore);
        return body;
    }
}
