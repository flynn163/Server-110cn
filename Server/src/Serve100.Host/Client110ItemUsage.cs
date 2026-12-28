using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class Client110ItemUsage
{
    internal static ValueTask AfterGiftAsync(RouteContext context, ushort sequence,
        LocalCommerceOutcome outcome, DateTimeOffset now, CancellationToken token)
    {
        if (outcome.Result is not (LocalCommerceStatus.PackageOpened or LocalCommerceStatus.Replayed)
            && outcome.GiftFailure is not (LocalGiftFailure.DailyLimit or LocalGiftFailure.WeeklyLimit))
            return ValueTask.CompletedTask;
        var use = outcome.Account.Selected?.Gameplay.GiftBoxUses.GetValueOrDefault(outcome.OpenedBoxTemplate);
        if (use is null || (use.DailyCount == 0 && use.WeeklyCount == 0 && use.AccumulatedCount == 0))
            return ValueTask.CompletedTask;
        return SendAsync(context, sequence, outcome.Account, now, false, token);
    }

    internal static async ValueTask SendAsync(RouteContext context, ushort sequence,
        LocalAccountSnapshot account, DateTimeOffset now, bool reset, CancellationToken token)
    {
        if (!context.Client110Bridge) return;
        // Other entry projections and the daily heartbeat can publish a newer account snapshot.
        var current = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (current?.Selected is not { } character || !LocalEntryRules.Owns(current, context.Session.Id)
            || current.OwnerGuid != account.OwnerGuid || current.Epoch != account.Epoch
            || current.Account != account.Account || character.Id != account.Selected?.Id) return;
        var counts = LocalItemUsageCounts.Read(character.Gameplay, now);
        foreach (var body in Client110ItemUsagePackets.Snapshot(
            counts.Daily, counts.Weekly, counts.Accumulated, reset))
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                Client110ItemUsagePackets.NoticeOpcode, sequence, body), token);
        }
    }
}
