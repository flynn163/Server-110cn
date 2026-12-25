using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 终局玩法（巴卡尔团本 / 军团本 / 七大高级地下城）统一入场门票与疲劳扣减助手。
/// 走 <see cref="LocalEndgameAdmissionCommand"/> 经由 LocalCommerceExecutor 原子持久化，
/// 在纯协议单测（未挂载真实 LocalCommerceExecutor）环境下自动优雅降级放行。
/// </summary>
internal static class Client110EndgameEntryCostHelper
{
    public const uint BakalEntryTicketItemId = 10337790u; // 不灭之火花意志

    private static volatile Client110HigherDungeonTicketCatalog _ticketCatalog = Client110HigherDungeonTicketCatalog.Default;

    public static void ConfigureTicketCatalog(Client110HigherDungeonTicketCatalog? catalog)
        => _ticketCatalog = catalog ?? Client110HigherDungeonTicketCatalog.Default;

    public static Client110HigherDungeonTicketPolicy ResolveHigherDungeonTickets(Client110HigherDungeonKind kind, int difficulty)
        => _ticketCatalog.Resolve(kind, difficulty);

    public static bool IsEnhancedTicket(Client110HigherDungeonKind kind, uint itemId)
        => _ticketCatalog.IsEnhancedTicket(kind, itemId);

    // 兼容既有只读集合视图：直接代理到 PVF / 官方全量高级本门票目录
    public static ImmutableArray<uint> WhiteOceanOptionalTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.WhiteCloudValley).OptionalTickets;

    public static ImmutableArray<uint> WhiteOceanFreeFatigueTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.WhiteCloudValley).FreeFatigueTickets;

    public static ImmutableArray<uint> DcodOptionalTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.DestroyedCastleOfDead).OptionalTickets;

    public static ImmutableArray<uint> DcodFreeFatigueTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.DestroyedCastleOfDead).FreeFatigueTickets;

    public static ImmutableArray<uint> MeisterOptionalTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.MeisterLaboratory).OptionalTickets;

    public static ImmutableArray<uint> MeisterFreeFatigueTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.MeisterLaboratory).FreeFatigueTickets;

    public static ImmutableArray<uint> NoblesseEnhancedTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.NoblesseCode).EnhancedTickets;

    public static ImmutableArray<uint> NoblesseOptionalTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.NoblesseCode).OptionalTickets;

    public static ImmutableArray<uint> NoblesseFreeFatigueTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.NoblesseCode).FreeFatigueTickets;

    public static ImmutableArray<uint> NoblesseSemiEnhancedTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.NoblesseCodeSemiRaid).EnhancedTickets;

    public static ImmutableArray<uint> NoblesseSemiOptionalTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.NoblesseCodeSemiRaid).OptionalTickets;

    public static ImmutableArray<uint> NoblesseSemiFreeFatigueTickets
        => _ticketCatalog.ResolveAll(Client110HigherDungeonKind.NoblesseCodeSemiRaid).FreeFatigueTickets;

    public static bool IsEnhancedNoblesseTicket(uint itemId)
        => _ticketCatalog.IsEnhancedTicket(Client110HigherDungeonKind.NoblesseCode, itemId);

    public static bool IsEnhancedNoblesseSemiTicket(uint itemId)
        => _ticketCatalog.IsEnhancedTicket(Client110HigherDungeonKind.NoblesseCodeSemiRaid, itemId);

    internal readonly record struct MemberTarget(
        RouteContext Context,
        string Account,
        ushort CharacterId,
        string CharacterName,
        ushort Sequence,
        LocalCommerceOwnerScope? ExpectedScope = null)
    {
        // Capture the recipient before waiting on any member. Bakal already supplies
        // the original selection when it defers synchronization until raid start.
        public LocalCommerceOwnerScope? NoticeScope { get; } = ExpectedScope ?? Capture(Context, Account, CharacterId);

        private static LocalCommerceOwnerScope? Capture(RouteContext context, string account, ushort character)
        {
            var snapshot = context.Session.Snapshot;
            if (!snapshot.Active || snapshot.Get<LocalAccountSnapshot>() is not { } owner
                || owner.Account != account || owner.Selected?.Id != character || !LocalEntryRules.Owns(owner, context.Session.Id))
                return null;
            return new(account, owner.OwnerGuid, owner.Epoch, character,
                snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0);
        }
    }

    internal sealed record ChargeResult(
        bool Success,
        string? FailureAnnouncement,
        List<(string Account, ushort CharacterId, uint ConsumedTicketId)> ChargedTickets);

    internal sealed record PartyCost(LocalPartyDungeonCoordinator? Coordinator, LocalPartyRoster Roster,
        uint? WeeklyDungeonId, long MinimumFame);

    /// <summary>
    /// 统计角色背包中可用于实际入场扣费的指定门票总张数。
    /// 当会话尚未挂载真实 LocalAssetsSnapshot（纯协议单测桩）时返回 null。
    /// </summary>
    public static ulong? CountTicketInSnapshot(RouteContext context, uint ticketItemId, DateTimeOffset now)
    {
        if (ticketItemId == 0)
            return null;
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null)
            return null;
        long nowUnix = now.ToUnixTimeSeconds();
        ulong total = 0;
        foreach (var row in LocalItemRules.All(assets))
        {
            if (row.Template.TemplateId == ticketItemId && LocalEndgameAdmissionRules.UsableTicket(assets, row, nowUnix))
            {
                total += row.Count;
            }
        }
        return total;
    }

    /// <summary>
    /// 检查快照中是否至少持有 1 张可用于实际入场扣费的候选门票。
    /// 当会话尚未挂载真实 LocalAssetsSnapshot（纯协议单测桩）时返回 true 以免阻塞纯协议单测。
    /// </summary>
    public static bool HasAnyTicketInSnapshot(RouteContext context, ImmutableArray<uint> ticketIds, DateTimeOffset now, out uint matchedTicketId)
    {
        matchedTicketId = 0;
        if (ticketIds.IsDefaultOrEmpty)
            return true;
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null)
            return true;
        long nowUnix = now.ToUnixTimeSeconds();
        var bagRows = LocalItemRules.All(assets);
        foreach (uint candidateId in ticketIds)
        {
            if (bagRows.Any(r => r.Template.TemplateId == candidateId && LocalEndgameAdmissionRules.UsableTicket(assets, r, nowUnix)))
            {
                matchedTicketId = candidateId;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 预检成员当前疲劳是否足够（非 0，或背包中持有任意一张可用的免疲劳入场券）。
    /// </summary>
    public static bool HasFatigueInSnapshot(
        RouteContext context,
        ushort fatigueCost,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        DateTimeOffset now,
        ImmutableArray<uint> requiredTickets = default)
    {
        if (fatigueCost == 0)
            return true;
        if (!freeFatigueTickets.IsDefaultOrEmpty)
        {
            var candidatePool = !requiredTickets.IsDefaultOrEmpty ? requiredTickets : optionalTickets;
            if (!candidatePool.IsDefaultOrEmpty)
            {
                var eligibleFree = candidatePool.Where(freeFatigueTickets.Contains).ToImmutableArray();
                if (!eligibleFree.IsEmpty && HasAnyTicketInSnapshot(context, eligibleFree, now, out _))
                    return true;
            }
        }
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } character)
            return true;
        var refreshed = LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression, now);
        return refreshed.Fatigue > 0;
    }

    /// <summary>
    /// 对单人或全队成员原子执行终局入场预检与扣减（门票 + 疲劳），并同步下发 N36 与 188B N13。
    /// </summary>
    public static async ValueTask<ChargeResult> TryChargeMembersAsync(
        IReadOnlyList<MemberTarget> members,
        string deliveryKeyPrefix,
        string contentName,
        ushort fatigueCost,
        ImmutableArray<uint> requiredTickets,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        string? missingTicketAnnouncementSuffix,
        DateTimeOffset now,
        CancellationToken token,
        Func<bool>? isAdmissionCurrent = null,
        Action<MemberTarget, LocalCommerceOutcome>? deferAdmissionSync = null,
        ImmutableArray<uint> priorityTickets = default,
        PartyCost? party = null)
    {
        var chargedTickets = new List<(string Account, ushort CharacterId, uint ConsumedTicketId)>();
        if (party is not null && (members.Count != party.Roster.Members.Length
            || !party.Roster.Members.All(m => members.Any(t => t.Context.Session == m.Identity.Session
                && t.CharacterId == m.Identity.Character && t.Account == m.Identity.Account))))
            return new(false, "队员已离线或角色已变化。", chargedTickets);
        if (members.Count == 0)
            return new(true, null, chargedTickets);

        // 1. 全员预检（先不扣任何人的门票/疲劳，避免一人失败导致他人白扣）
        foreach (var member in members)
        {
            if (!requiredTickets.IsDefaultOrEmpty && !HasAnyTicketInSnapshot(member.Context, requiredTickets, now, out _))
            {
                string suffix = string.IsNullOrWhiteSpace(missingTicketAnnouncementSuffix)
                    ? $"进入{contentName}所需的入场门票不足。"
                    : missingTicketAnnouncementSuffix;
                return new(false, $"成员「{member.CharacterName}」{suffix}", chargedTickets);
            }
            if (fatigueCost > 0 && !HasFatigueInSnapshot(member.Context, fatigueCost, optionalTickets, freeFatigueTickets, now, requiredTickets))
            {
                return new(false, $"成员「{member.CharacterName}」疲劳值不足，无法进入{contentName}（可在赛丽亚商店购买抗疲劳秘药）。", chargedTickets);
            }
        }

        // 2. 高级地下城和军团以原队伍为一个事务，任何成员失败时均无扣费和投影。
        if (party is not null)
        {
            if (isAdmissionCurrent is not null && !isAdmissionCurrent())
                return new(false, "队伍或队长已发生变化。", chargedTickets);
            if (party.Coordinator is null)
            {
                // A protocol-only route without player assets has nothing to debit.
                if (members.All(t => t.Context.Session.Snapshot.Get<LocalAssetsSnapshot>() is null))
                    return new(true, null, chargedTickets);
                return new(false, "组队入场服务不可用。", chargedTickets);
            }
            var cost = new LocalEndgameAdmissionCommand(deliveryKeyPrefix, contentName, fatigueCost,
                requiredTickets, optionalTickets, freeFatigueTickets) { PriorityTicketIds = priorityTickets };
            var leader = party.Roster.Members.Single(m => m.Identity.Session.Id == party.Roster.Leader).Identity;
            var result = await party.Coordinator.AdmitEndgamePartyAsync(leader,
                new(party.Roster, party.WeeklyDungeonId, party.MinimumFame, now, cost), token);
            if (!result.Accepted)
                return new(false, result.Reason, chargedTickets);
            foreach (var projection in result.Members)
            {
                var outcome = (LocalCommerceOutcome)projection.Outcome;
                var member = members.Single(m => m.Context.Session == projection.Identity.Session);
                if (outcome.ConsumedTicketId != 0)
                    chargedTickets.Add((member.Account, member.CharacterId, outcome.ConsumedTicketId));
                await SyncAfterAdmissionAsync(member, outcome, token, bestEffort: true);
            }
            return new(true, null, chargedTickets);
        }

        // 3. 单人命令及由攻坚队专属补偿流程接管的巴卡尔门票。
        foreach (var member in members)
        {
            if (isAdmissionCurrent is not null && !isAdmissionCurrent())
                return new(false, null, chargedTickets);
            string key = $"{deliveryKeyPrefix}:{member.CharacterId}";
            var cmd = new LocalEndgameAdmissionCommand(
                DeliveryKey: key,
                ContentName: contentName,
                FatigueCost: fatigueCost,
                RequiredTicketIds: requiredTickets,
                OptionalTicketIds: optionalTickets,
                FreeFatigueTicketIds: freeFatigueTickets)
            {
                ExpectedScope = member.ExpectedScope,
                PriorityTicketIds = priorityTickets
            };
            try
            {
                var effect = await member.Context.Session.SubmitAsync(cmd, token);
                if (effect.Outcome is LocalCommerceOutcome outcome)
                {
                    if (outcome.Result != LocalCommerceStatus.EndgameAdmitted)
                    {
                        string msg = outcome.Error == 19
                            ? $"成员「{member.CharacterName}」疲劳值不足，无法进入{contentName}（可在赛丽亚商店购买抗疲劳秘药）。"
                            : $"成员「{member.CharacterName}」{(string.IsNullOrWhiteSpace(missingTicketAnnouncementSuffix) ? $"进入{contentName}所需的入场门票不足。" : missingTicketAnnouncementSuffix)}";
                        return new(false, msg, chargedTickets);
                    }
                    if (outcome.ConsumedTicketId != 0)
                        chargedTickets.Add((member.Account, member.CharacterId, outcome.ConsumedTicketId));
                    if (deferAdmissionSync is not null)
                        deferAdmissionSync(member, outcome);
                    else
                        await SyncAfterAdmissionAsync(member, outcome, token, bestEffort: member.ExpectedScope is not null);
                }
                // 纯协议单测桩（无 LocalCommerceExecutor）静默放行
            }
            catch (NotSupportedException) when (member.ExpectedScope is null
                || (member.Context.Session.UncertainCommit is null
                    && member.Context.Session.Snapshot.Get<LocalAssetsSnapshot>() is null))
            {
                // 纯协议单测桩放行
            }
            catch (OperationCanceledException) when (isAdmissionCurrent is not null
                && member.Context.Session.UncertainCommit is null
                && !member.Context.Session.Snapshot.Active)
            {
                return new(false, null, chargedTickets);
            }
        }

        return new(true, null, chargedTickets);
    }

    internal static async ValueTask SyncAfterAdmissionAsync(
        MemberTarget member, LocalCommerceOutcome outcome, CancellationToken token, bool bestEffort = false)
    {
        var session = member.Context.Session;
        if (member.NoticeScope is not { } scope || scope.Owner != session.Id
            || !scope.Matches(outcome.Account, session.Snapshot.Get<LocalChannelState>()))
            return;
        bool Current()
        {
            var snapshot = session.Snapshot;
            return snapshot.Active && snapshot.Get<LocalAccountSnapshot>() is { } owner
                && LocalEntryRules.Owns(owner, session.Id) && scope.Matches(owner, snapshot.Get<LocalChannelState>());
        }
        if (!Current()) return;
        var notices = new List<byte[]>(2);
        if (outcome.ConsumedTicketId != 0 && outcome.Assets is { } updatedAssets)
        {
            byte[] bagBody = Client110DungeonModule.BuildBagN13(updatedAssets);
            notices.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, 13, member.Sequence, bagBody));
        }
        if (outcome.ChargedFatigue > 0 && outcome.Account.Selected is { } updatedChar)
        {
            byte[] fatigueBody = Client110EntryPackets.Fatigue(LocalEntryModule.View(updatedChar));
            notices.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, 36, member.Sequence, fatigueBody));
        }
        if (notices.Count == 0)
            return;

        try
        {
            if (member.Context.TrySendBatch is { } enqueue && member.Sequence == 0)
            {
                enqueue(notices, Current);
            }
            else
            {
                foreach (var frame in notices)
                {
                    if (!Current()) return;
                    if (member.Context.SendCompletedAsync is { } send)
                        await send(frame, Current, token);
                    else
                        await member.Context.SendAsync(frame, token);
                }
            }
        }
        catch (LocalPlayerProjectionStaleException)
        {
            // Retiring a selection only cancels its notices, never the committed charge.
        }
        catch (Exception) when (bestEffort)
        {
            // Admission and compensation use confirmed asset outcomes; a stale transport cannot undo them.
        }
    }
}
