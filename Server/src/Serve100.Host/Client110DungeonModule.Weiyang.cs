using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110DungeonModule
{
    /// <summary>
    /// Native 110CN Weiyang (Channel 69) dungeon entry sequence:
    /// 44B N27 -> 18B N1926 (active compass info) -> N5 -> N2 Mode0 -> N2 Mode1 ->
    /// 188B N14(list=3) worn snapshot (prevents 110CN Mode1 naked bug) -> 41B N28 -> 110CN N29 -> 11B N36 -> N120.
    /// Does not emit ACK16 because C1782 already acknowledged admission.
    /// </summary>
    internal static async ValueTask SendWeiyangEntryAsync(
        LocalDungeonOutcome outcome,
        LocalWeiyangDungeonInfo info,
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        byte? recipientSlot = null,
        bool selectorPrepared = false)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(context);

        if (outcome is not { Result: LocalDungeonStatus.EntryStarted, Apply: true, Run.WeiyangEntry: not null }
            || outcome.Run.Phase != LocalDungeonPhase.Loading
            || !outcome.Run.Current(outcome.Account))
        {
            throw new ProtocolException("110CN Weiyang entry requires its committed current loading run");
        }

        var selected = outcome.Account.Selected ?? throw new ProtocolException("110CN Weiyang entry has no committed character");
        var definition = outcome.Run.Definition ?? throw new ProtocolException("110CN Weiyang entry has no committed definition");
        var room = outcome.Run.Room ?? definition.Start;

        // Validate and encode N1926 up front so malformed dungeon info fails closed before sending N27.
        byte[] activeTicket = Client110WeiyangPackets.ActiveTicket(info);
        var actor = LocalEntryModule.View(selected);
        var ctx110 = context.Client110Bridge ? context : context with { Client110Bridge = true };
        var wireRun = BuildWeiyangEntryWireRun(outcome.Run, definition, room);

        LocalAssetsSnapshot? wornAssets = outcome.Assets;
        if (wornAssets is null)
        {
            var snapshotAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if (snapshotAssets?.BelongsTo(outcome.Account) == true)
                wornAssets = snapshotAssets;
        }

        // C15 has already opened the loader for a reserved compass on this session.
        if (!selectorPrepared)
            await SendWeiyangNoticeAsync(ctx110, 27, sequence, Client110DungeonPackets.EmptyN27(), token);
        await SendWeiyangNoticeAsync(ctx110, Client110WeiyangPackets.DungeonInfoNotification, sequence, activeTicket, token);

        // 2) Native 110CN dungeon entry sequence (matching Client110DungeonModule.SendEntryAsync without ACK16)
        await SendWeiyangNoticeAsync(ctx110, 5, sequence, LocalDungeonPackets.Permissions([definition.Id]), token);
        await SendWeiyangNoticeAsync(ctx110, 2, sequence, LocalActorProjection.Mode0(ctx110, actor), token);
        await SendWeiyangNoticeAsync(ctx110, 2, sequence, LocalActorProjection.Mode1(ctx110, actor), token);

        // P0-1: Native 110CN N2 Mode1 clears all 38 worn slots and resets rune/talisman bindings.
        // Immediately restore committed ordinary + special worn equipment before N28/N29.
        foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(selected, wornAssets))
        {
            await SendWeiyangNoticeAsync(ctx110, wornOpcode, sequence, wornBody, token);
        }

        await SendWeiyangNoticeAsync(ctx110, 28, sequence, Client110DungeonPackets.DungeonStateN28(wireRun), token);
        bool consumablesBlocked = outcome.Run.WeiyangEntry?.Compass.Attributes.WeiyangCompass?.BuffIds().Contains((byte)145) == true;
        await SendWeiyangNoticeAsync(
            ctx110,
            Client110DungeonPackets.ConsumableUseLimitNoticeOpcode,
            sequence,
            Client110DungeonPackets.ConsumableUseLimitN1584(consumablesBlocked ? 0u : Client110DungeonPackets.DefaultConsumableUseLimit),
            token);
        byte[] n29Body = recipientSlot is { } slot and <= 3
            ? Client110DungeonPackets.RoomStateSharedN29(wireRun, slot)
            : Client110DungeonPackets.RoomStateN29(wireRun);
        await SendWeiyangNoticeAsync(ctx110, 29, sequence, n29Body, token);
        await SendWeiyangNoticeAsync(ctx110, 36, sequence, Client110EntryPackets.Fatigue(actor), token);
        await SendWeiyangNoticeAsync(ctx110, 120, sequence, LocalEntryPackets.TownScene(), token);
    }

    /// <summary>
    /// Drains deferred Weiyang boss confirmation and/or deferred C46 result after room load (C37 -> Ready),
    /// emitting strictly 110CN settlement notices (N34, N37, 277B N35, 11B N36, 188B N14 list=47/48, 0B N31).
    /// Returns true if any deferred Weiyang confirmation or settlement result was processed.
    /// </summary>
    internal static async ValueTask<bool> TryWeiyangSettlementAfterLoadAsync(
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(context);

        var snapshot = context.Session.Snapshot;
        var run = snapshot.Get<LocalDungeonState>() ?? outcome.Run;
        var account = snapshot.Get<LocalAccountSnapshot>() ?? outcome.Account;
        if (run is not { Phase: LocalDungeonPhase.Ready, DungeonCleared: true, WeiyangEntry: not null }
            || account.Selected is null
            || snapshot.Get<LocalDungeonPendingConfirmationState>() is not { } pending
            || !pending.Current(account, run))
        {
            return false;
        }

        bool handled = false;
        if (!pending.Confirmations.IsDefaultOrEmpty)
        {
            ushort confirmSeq = pending.Confirmations[0].Sequence != 0 ? pending.Confirmations[0].Sequence : sequence;
            var confirmEffect = await context.Session.SubmitAsync(new LocalDungeonTryConfirmPendingCommand(), token);
            var confirmation = confirmEffect.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("Deferred 110CN Weiyang confirmation outcome is absent");
            await context.RecordResultAsync("Client110WeiyangLoadedConfirmation" + confirmation.Result, confirmation.Reason);
            if (await ProjectWeiyangConfirmation110Async(confirmation, context, confirmSeq, token))
                handled = true;
        }

        snapshot = context.Session.Snapshot;
        account = snapshot.Get<LocalAccountSnapshot>() ?? account;
        run = snapshot.Get<LocalDungeonState>() ?? run;
        if (snapshot.Get<LocalDungeonPendingConfirmationState>() is not { WeiyangResult: { } report } currentPending
            || !currentPending.Current(account, run))
        {
            return handled;
        }

        var drainEffect = await context.Session.SubmitAsync(new LocalDungeonDrainWeiyangResultCommand(run.RunId), token);
        var settlement = drainEffect.Outcome as LocalDungeonSettlementOutcome
            ?? throw new ProtocolException("Deferred 110CN Weiyang settlement outcome is absent");
        await context.RecordResultAsync("Client110WeiyangLoadedResult" + settlement.Result, settlement.Reason);
        if (settlement.Result == LocalDungeonSettlementStatus.ConfirmationSkipped)
            return handled;
        if (settlement.Result != LocalDungeonSettlementStatus.WeiyangCompleted)
            throw new ProtocolException(settlement.Reason ?? "Deferred 110CN Weiyang result failed");

        if (settlement.Apply)
        {
            ushort resultSeq = report.Sequence != 0 ? report.Sequence : sequence;
            await ProjectWeiyangResult110Async(settlement, context, resultSeq, token);
        }

        return true;
    }

    private static async ValueTask<bool> ProjectWeiyangConfirmation110Async(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        switch (outcome.Result)
        {
            case LocalDungeonSettlementStatus.ObjectConfirmed:
            case LocalDungeonSettlementStatus.PendingConfirmation:
                await SendWeiyangNoticeAsync(context, 115, sequence,
                    LocalDungeonSettlementPackets.ObjectConfirmed(outcome.ConfirmationActor), token);
                return true;

            case LocalDungeonSettlementStatus.Entered:
                if (!LocalDungeonCombatRules.PassiveQuestTerminal(outcome.Run))
                {
                    await SendWeiyangNoticeAsync(context, 115, sequence,
                        LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor), token);
                }
                if (outcome.Oculus is null)
                    await SendWeiyangNoticeAsync(context, 31, sequence, Client110DungeonPackets.DungeonClearedNoticeN31(), token);
                return true;

            case LocalDungeonSettlementStatus.EntryReplay:
                if (!LocalDungeonCombatRules.PassiveQuestTerminal(outcome.Run))
                {
                    await SendWeiyangNoticeAsync(context, 115, sequence,
                        LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor), token);
                }
                return true;

            case LocalDungeonSettlementStatus.Rejected:
                await SendWeiyangNoticeAsync(context, 115, sequence, LocalDungeonSettlementPackets.ConfirmationRejected(), token);
                return true;

            case LocalDungeonSettlementStatus.ConfirmationSkipped:
                return false;

            default:
                throw new ProtocolException(outcome.Reason ?? "110CN deferred Weiyang boss confirmation failed");
        }
    }

    private static async ValueTask ProjectWeiyangResult110Async(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        if (outcome.Result != LocalDungeonSettlementStatus.WeiyangCompleted || outcome.Run.WeiyangEntry is null)
            throw new ProtocolException("Deferred 110CN result has no committed Weiyang clear");

        var character = outcome.Account.Selected ?? throw new ProtocolException("110CN Weiyang settlement has no selected character");
        var actor = LocalEntryModule.View(character);

        await SendWeiyangNoticeAsync(context, 34, sequence,
            LocalDungeonSettlementPackets.PlayResult(character.Id, outcome.Run.ClearElapsedMilliseconds, outcome.NoResultRankPoint), token);
        await SendWeiyangNoticeAsync(context, 37, sequence, LocalEntryModule.CharacterState(character), token);
        await SendWeiyangNoticeAsync(context, 35, sequence, Client110DungeonPackets.SettlementWithoutCardsN35(), token);
        await SendWeiyangNoticeAsync(context, 36, sequence, Client110EntryPackets.Fatigue(actor), token);

        LocalAssetsSnapshot? assets = outcome.Assets;
        if (assets is null)
        {
            var snapshotAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if (snapshotAssets?.BelongsTo(outcome.Account) == true)
                assets = snapshotAssets;
        }

        if (assets is not null)
        {
            var oddRows = assets.Items
                .Where(row => row.Location == LocalWeiyangAssetRules.OddInventory && !LocalWeiyangAssetRules.Worn(row))
                .OrderBy(row => row.Slot)
                .Select(LocalWeiyangProjection.OddRow)
                .ToArray();
            if (oddRows.Length != 0)
            {
                await SendWeiyangNoticeAsync(context, 14, sequence,
                    Client110WeiyangPackets.ItemRows(LocalWeiyangAssetRules.OddInventory, oddRows), token);
            }

            var compassRows = assets.Items
                .Where(row => row.Location == LocalWeiyangAssetRules.CompassInventory)
                .OrderBy(row => row.Slot)
                .Select(LocalWeiyangProjection.CompassRow)
                .ToArray();
            if (compassRows.Length != 0)
            {
                await SendWeiyangNoticeAsync(context, 14, sequence,
                    Client110WeiyangPackets.ItemRows(LocalWeiyangAssetRules.CompassInventory, compassRows), token);
            }
        }
    }

    private static LocalDungeonWireRun BuildWeiyangEntryWireRun(
        LocalDungeonState run,
        LocalDungeonDefinition definition,
        LocalDungeonRoom room)
        => new(
            definition.Id,
            definition.MazeIndex,
            definition.BossX,
            definition.BossY,
            room.X,
            room.Y,
            room.MapId,
            run.Seed,
            room.Monsters
                .Where(m => !m.WatcherIntruder)
                .Select(m => new LocalDungeonWireMonster(m.Code, m.Level, m.Type)
                {
                    AiScriptIndex = m.AiScriptIndex,
                    NativeSpawnIndex = m.NativeSpawnIndex,
                    HellPhase = m.HellPhase
                })
                .ToArray(),
            LocalDungeonNavigation.ActorBase(run),
            CreateRoom: true)
        {
            Companions = room.Companions.Select(c => new LocalDungeonWireCompanion(c.Code, c.Level, c.Type, c.ScriptIndex)).ToArray(),
            Difficulty = definition.Difficulty,
            ChallengeStage = definition.ChallengeStage
        };

    private static ValueTask SendWeiyangNoticeAsync(
        RouteContext context,
        ushort opcode,
        ushort sequence,
        byte[] body,
        CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);
}
