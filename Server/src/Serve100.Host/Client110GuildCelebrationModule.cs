using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 公会庆典活动（Event 2528）完整业务处理器：
/// 1. 跳舞使用券（490015900，C507）激活公会庆典跳舞舞台并广播 N1919，跳舞心跳 C1777 -> ACK1777 + N1919 + 发放公会硬币（490011648）；
/// 2. 石头剪刀布使用券（490015909，C1776 Action 1..6）创建/加入/离开/关闭/开局/出拳 -> ACK1776 + N1915..N1918 + 终局发放公会硬币；
/// 3. 地下城使用券（490015901，C507）接取公会庆典特别任务 8724（[公会庆典]公会地下城，通关永恒殿堂 8508 得特别的公会庆典礼盒 490015903）。
/// </summary>
public static class Client110GuildCelebrationModule
{
    public const ushort GuildCelebrationEventId = 2528;
    public const uint DanceTicketItemId = 490015900u;
    public const uint RpsTicketItemId = 490015909u;
    public const uint DungeonTicketItemId = 490015901u;
    public const ushort FestivalDungeonQuestId = 8724;

    public const byte DanceEventType = 15;
    public const byte DanceSubType = 0;
    public const uint DanceDurationSeconds = 1800u;
    public const byte DanceDailyMaxCount = 5;
    public const uint DanceCoinsPerTick = 10u;

    public const byte RpsWinCoins = 5;
    public const byte RpsDrawCoins = 2;
    public const byte RpsLoseCoins = 1;

    private sealed class RpsRoomState
    {
        public uint RoomId { get; init; }
        public uint GuildId { get; init; }
        public ushort OwnerCharId { get; set; }
        public ushort X { get; init; }
        public ushort Y { get; init; }
        public byte State { get; set; } = 1; // 1=等待中, 2=进行中
        public bool Started { get; set; }
        public short CurrentRound { get; set; }
        public uint TotalRewardCoins { get; set; }
        public ushort[] Opponents { get; set; } = [];
        public HashSet<ushort> Members { get; } = [];
        public object Sync { get; } = new();
    }

    private sealed class RpsRoomRegistry
    {
        private int _nextRoomId;
        private readonly ConcurrentDictionary<uint, RpsRoomState> _rooms = new();
        private readonly ConcurrentDictionary<ushort, uint> _charToRoom = new();

        public RpsRoomState CreateRoom(uint guildId, ushort ownerCharId, ushort x, ushort y)
        {
            LeaveExisting(ownerCharId);
            uint id = (uint)Interlocked.Increment(ref _nextRoomId);
            var room = new RpsRoomState
            {
                RoomId = id,
                GuildId = guildId,
                OwnerCharId = ownerCharId,
                X = x,
                Y = y,
                State = 1
            };
            room.Members.Add(ownerCharId);
            _rooms[id] = room;
            _charToRoom[ownerCharId] = id;
            return room;
        }

        public bool TryGetRoom(uint roomId, out RpsRoomState room)
            => _rooms.TryGetValue(roomId, out room!);

        public bool TryGetMemberRoom(ushort charId, out RpsRoomState room)
        {
            if (_charToRoom.TryGetValue(charId, out uint roomId) && _rooms.TryGetValue(roomId, out room!))
                return true;
            room = null!;
            return false;
        }

        public RpsRoomState? FindJoinableGuildRoom(uint guildId, uint requestedRoomId)
        {
            if (requestedRoomId > 0 && _rooms.TryGetValue(requestedRoomId, out var direct))
                return direct.GuildId == guildId && !direct.Started ? direct : null;
            return _rooms.Values.FirstOrDefault(r => r.GuildId == guildId && !r.Started);
        }

        public void BindMember(ushort charId, uint roomId) => _charToRoom[charId] = roomId;

        public RpsRoomState? LeaveExisting(ushort charId)
        {
            if (!_charToRoom.TryRemove(charId, out uint roomId))
                return null;
            if (!_rooms.TryGetValue(roomId, out var room))
                return null;
            lock (room.Sync)
            {
                room.Members.Remove(charId);
                if (room.Members.Count == 0 || room.OwnerCharId == charId)
                {
                    _rooms.TryRemove(roomId, out _);
                    foreach (ushort memberId in room.Members)
                        _charToRoom.TryRemove(memberId, out _);
                    room.Members.Clear();
                    room.State = 0;
                }
            }
            return room;
        }

        public RpsRoomState? RemoveRoom(uint roomId)
        {
            if (!_rooms.TryRemove(roomId, out var room))
                return null;
            lock (room.Sync)
            {
                foreach (ushort memberId in room.Members)
                    _charToRoom.TryRemove(memberId, out _);
                room.Members.Clear();
                room.State = 0;
            }
            return room;
        }
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds = null,
        Func<DateTimeOffset>? clock = null,
        Func<int>? rpsHandGenerator = null)
    {
        ArgumentNullException.ThrowIfNull(extStore);
        var resolvedClock = clock ?? (() => DateTimeOffset.UtcNow);
        var resolvedHand = rpsHandGenerator ?? (() => Random.Shared.Next(0, 3));
        var rooms = new RpsRoomRegistry();
        yield return new(RouteTableBuilder.GameKey(Client110GuildCelebrationPackets.MiniGameRoomOpcode),
            new MiniGameRoomHandler(extStore, guilds, rooms, resolvedClock, resolvedHand));
        yield return new(RouteTableBuilder.GameKey(Client110GuildCelebrationPackets.MiniGameDanceOpcode),
            new MiniGameDanceHandler(extStore, guilds, resolvedClock));
    }

    /// <summary>
    /// 进入城镇 / 切入公会基地（Town 8）时同步当前进行中的公会庆典跳舞活动（N1919）。
    /// </summary>
    public static async ValueTask ProjectTownEntryAsync(
        RouteContext context,
        Client110GuildStateStore extStore,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        if (!context.Client110Bridge)
            return;
        if (!TryCaptureGuildMember(context, out _, out var actor, out var membership))
            return;

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        long unixNow = ts.ToUnixTimeSeconds();
        uint todayKey = Client110GuildRules.CurrentDayKey(ts);

        (byte eventType, byte subType, byte count, uint remainSeconds)? active = extStore.Read(
            membership.Id,
            ts,
            rec =>
            {
                if (rec.DanceActiveUntil <= unixNow)
                    return ((byte, byte, byte, uint)?)null;
                byte todayCount = 0;
                if (rec.Members.TryGetValue(actor.Id, out var m) && m.DanceTodayDay == todayKey)
                    todayCount = Math.Min(DanceDailyMaxCount, m.DanceTodayCount);
                uint remain = (uint)Math.Min(uint.MaxValue, rec.DanceActiveUntil - unixNow);
                byte evType = rec.DanceEventType == 0 ? DanceEventType : rec.DanceEventType;
                return (evType, rec.DanceSubType, todayCount, remain);
            });

        if (active is { } d)
        {
            await SendNoticeAsync(context, Client110GuildCelebrationPackets.GuildMiniGameDanceNoticeOpcode, sequence,
                Client110GuildCelebrationPackets.GuildMiniGameDanceNotice(d.eventType, d.subType, d.count, state: 1, d.remainSeconds), token);
        }
    }

    /// <summary>
    /// 拦截 C507 中属于公会庆典使用券的动作（490015900 跳舞使用券 / 490015901 地下城使用券）。
    /// 若该槽位不是这两张券，返回 null 交回原有 C507 分发。
    /// </summary>
    internal static async ValueTask<RouteResult?> TryHandleTicketAction507Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        ILocalQuestCatalog? quests,
        bool unlockSpecialChannelQuests,
        CancellationToken token,
        Client110GuildStateStore? extStoreOverride = null,
        DateTimeOffset? now = null)
    {
        if (!context.Client110Bridge || dto.List != 0)
            return null;

        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null)
            return null;

        var source = LocalItemRules.All(assets).SingleOrDefault(row => row.Location == dto.List && row.Slot == dto.Slot);
        if (source is null)
            return null;

        uint templateId = source.Template.TemplateId;
        if (templateId == DanceTicketItemId)
            return await HandleDanceTicket507Async(dto, sequence, context, extStoreOverride ?? Client110GuildRuntimeBridge.GuildExtStore, now ?? DateTimeOffset.UtcNow, token);

        if (templateId == DungeonTicketItemId)
            return await HandleDungeonTicket507Async(dto, sequence, context, quests, unlockSpecialChannelQuests, token);

        return null;
    }

    private static async ValueTask<RouteResult> HandleDanceTicket507Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        Client110GuildStateStore? extStore,
        DateTimeOffset ts,
        CancellationToken token)
    {
        if (extStore is null || !TryCaptureGuildMember(context, out _, out var actor, out var membership))
        {
            await SendAck507RejectedAsync(context, dto, sequence, "加入公会后才可使用公会庆典跳舞使用券。", token);
            return new("Client110GuildDanceTicketRejected", "no_guild");
        }

        if (membership.Grade is not (1 or 2))
        {
            await SendAck507RejectedAsync(context, dto, sequence, "仅公会会长或副会长可以开启公会庆典跳舞活动。", token);
            return new("Client110GuildDanceTicketRejected", "permission_denied");
        }

        var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var consumeEffect = await context.Session.SubmitAsync(
            new LocalGuildCelebrationTicketConsumeCommand(dto.Slot, DanceTicketItemId, dto.List), token);
        if (consumeEffect.Outcome is not LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } afterAssets })
        {
            string reason = (consumeEffect.Outcome as LocalAssetsOutcome)?.Reason ?? "ticket_consume_failed";
            string msg = reason == "ticket_locked" ? "跳舞使用券已锁定，请先解锁后再使用。" : "背包中未找到可用的公会庆典跳舞使用券。";
            await SendAck507RejectedAsync(context, dto, sequence, msg, token);
            return new("Client110GuildDanceTicketRejected", reason);
        }

        long unixNow = ts.ToUnixTimeSeconds();
        long activeUntil = unixNow + DanceDurationSeconds;
        uint todayKey = Client110GuildRules.CurrentDayKey(ts);

        byte actorCount = extStore.Mutate(
            membership.Id,
            ts,
            rec =>
            {
                var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, ts);
                if (member.DanceTodayDay != todayKey)
                {
                    member.DanceTodayDay = todayKey;
                    member.DanceTodayCount = 0;
                }
                rec.DanceEventType = DanceEventType;
                rec.DanceSubType = DanceSubType;
                rec.DanceActiveUntil = activeUntil;
                return Math.Min(DanceDailyMaxCount, member.DanceTodayCount);
            });

        if (beforeAssets is not null)
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, sequence, beforeAssets, afterAssets, token);

        await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Accepted(dto), token);
        await SendNoticeAsync(context, Client110GuildCelebrationPackets.GuildMiniGameDanceNoticeOpcode, sequence,
            Client110GuildCelebrationPackets.GuildMiniGameDanceNotice(DanceEventType, DanceSubType, actorCount, state: 1, DanceDurationSeconds), token);
        await SendAnnouncementAsync(context, sequence, "公会庆典跳舞舞台已开启，持续 30 分钟！前往公会基地外部舞台跳舞可获得公会硬币。", token);

        // 广播给其他在线同公会成员
        foreach (var peer in context.OnlinePeers?.Invoke() ?? [])
        {
            if (ReferenceEquals(peer.Session, context.Session)) continue;
            var peerSnap = peer.Session.Snapshot;
            if (!peerSnap.Active || peerSnap.Get<LocalAccountSnapshot>() is not { Selected: { Gameplay.Guild: { } peerGuild } peerChar })
                continue;
            if (peerGuild.Id != membership.Id) continue;

            byte peerCount = extStore.Read(membership.Id, ts, rec =>
                rec.Members.TryGetValue(peerChar.Id, out var m) && m.DanceTodayDay == todayKey
                    ? Math.Min(DanceDailyMaxCount, m.DanceTodayCount)
                    : (byte)0);
            try
            {
                await SendNoticeAsync(peer, Client110GuildCelebrationPackets.GuildMiniGameDanceNoticeOpcode, sequence,
                    Client110GuildCelebrationPackets.GuildMiniGameDanceNotice(DanceEventType, DanceSubType, peerCount, state: 1, DanceDurationSeconds), token);
            }
            catch
            {
                // 同公会广播失败不影响发起者
            }
        }

        await context.RecordResultAsync("Client110GuildDanceStarted",
            FormattableString.Invariant($"guild={membership.Id}; actor={actor.Id}; duration={DanceDurationSeconds}"));
        return new("Client110GuildDanceStarted", $"guild={membership.Id}");
    }

    private static async ValueTask<RouteResult> HandleDungeonTicket507Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        ILocalQuestCatalog? quests,
        bool unlockSpecialChannelQuests,
        CancellationToken token)
    {
        if (!TryCaptureGuildMember(context, out _, out var actor, out var membership))
        {
            await SendAck507RejectedAsync(context, dto, sequence, "加入公会后才可使用公会庆典地下城使用券。", token);
            return new("Client110GuildDungeonTicketRejected", "no_guild");
        }

        if (actor.Gameplay.Quests.Active.ContainsKey(FestivalDungeonQuestId))
        {
            await SendAck507RejectedAsync(context, dto, sequence, "已接取「[公会庆典]公会地下城」任务，请先完成后再使用。", token);
            return new("Client110GuildDungeonTicketRejected", "quest_already_active");
        }

        var acceptEffect = await context.Session.SubmitAsync(
            new LocalQuestAcceptCommand(FestivalDungeonQuestId) { OpenHidden = true }, token);
        if (acceptEffect.Outcome is not LocalGameplayOutcome { Result: LocalGameplayStatus.Accepted, Account.Selected: { } acceptedChar } acceptOutcome)
        {
            string reason = (acceptEffect.Outcome as LocalGameplayOutcome)?.Reason ?? "quest_accept_failed";
            await SendAck507RejectedAsync(context, dto, sequence, "无法接取「[公会庆典]公会地下城」任务，请确认角色等级与任务栏状态。", token);
            return new("Client110GuildDungeonTicketRejected", reason);
        }

        var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var consumeEffect = await context.Session.SubmitAsync(
            new LocalGuildCelebrationTicketConsumeCommand(dto.Slot, DungeonTicketItemId, dto.List), token);
        var committedAssets = (consumeEffect.Outcome as LocalAssetsOutcome)?.Assets ?? acceptOutcome.Assets;

        if (beforeAssets is not null && committedAssets is not null)
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, sequence, beforeAssets, committedAssets, token);

        await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Accepted(dto), token);
        if (quests is not null)
        {
            await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(
                context, sequence, acceptedChar, quests, committedAssets, token, unlockSpecialChannelQuests);
        }
        await SendAnnouncementAsync(context, sequence, "已接取「[公会庆典]公会地下城」任务！通关公会地下城「永恒殿堂」即可领取特别的公会庆典礼盒。", token);

        await context.RecordResultAsync("Client110GuildDungeonTicketAccepted",
            FormattableString.Invariant($"guild={membership.Id}; actor={actor.Id}; quest={FestivalDungeonQuestId}"));
        return new("Client110GuildDungeonTicketAccepted", $"quest={FestivalDungeonQuestId}");
    }

    // ======================== C1777 跳舞心跳 ========================

    private sealed class MiniGameDanceHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return new("Client110GuildDanceIgnored");

            try
            {
                Client110GuildCelebrationPackets.ReadMiniGameDance(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameDanceOpcode, packet.Sequence,
                    Client110GuildCelebrationPackets.MiniGameDanceFailed(1), token);
                return new("Client110GuildDanceRejected", ex.Message);
            }

            if (!TryCaptureGuildMember(context, out var account, out var actor, out var membership))
            {
                await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameDanceOpcode, packet.Sequence,
                    Client110GuildCelebrationPackets.MiniGameDanceFailed(1), token);
                return new("Client110GuildDanceRejected", "no_guild");
            }

            DateTimeOffset ts = clock();
            long unixNow = ts.ToUnixTimeSeconds();
            uint todayKey = Client110GuildRules.CurrentDayKey(ts);
            LocalGuildSnapshot? coreGuild = guilds is null ? null : await guilds.ReadGuildAsync(account, token);

            var (ok, errCode, count, remainSeconds, eventType, subType) = extStore.Mutate(
                membership.Id,
                ts,
                rec =>
                {
                    var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, ts);
                    if (member.DanceTodayDay != todayKey)
                    {
                        member.DanceTodayDay = todayKey;
                        member.DanceTodayCount = 0;
                    }

                    byte evType = rec.DanceEventType == 0 ? DanceEventType : rec.DanceEventType;
                    if (rec.DanceActiveUntil <= unixNow)
                        return (false, (ushort)1, member.DanceTodayCount, 0u, evType, rec.DanceSubType);

                    uint remain = (uint)Math.Min(uint.MaxValue, rec.DanceActiveUntil - unixNow);
                    if (member.DanceTodayCount >= DanceDailyMaxCount)
                        return (false, (ushort)2, DanceDailyMaxCount, remain, evType, rec.DanceSubType);

                    member.DanceTodayCount++;
                    member.GuildCoin += DanceCoinsPerTick;
                    return (true, (ushort)0, member.DanceTodayCount, remain, evType, rec.DanceSubType);
                },
                coreGuild);

            if (!ok)
            {
                await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameDanceOpcode, packet.Sequence,
                    Client110GuildCelebrationPackets.MiniGameDanceFailed(errCode), token);
                uint state = remainSeconds > 0 ? 1u : 2u;
                await SendNoticeAsync(context, Client110GuildCelebrationPackets.GuildMiniGameDanceNoticeOpcode, packet.Sequence,
                    Client110GuildCelebrationPackets.GuildMiniGameDanceNotice(eventType, subType, count, state, remainSeconds), token);
                return new("Client110GuildDanceRejected", errCode == 2 ? "daily_limit_reached" : "dance_not_active");
            }

            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameDanceOpcode, packet.Sequence,
                Client110GuildCelebrationPackets.MiniGameDanceAck(count), token);
            await SendNoticeAsync(context, Client110GuildCelebrationPackets.GuildMiniGameDanceNoticeOpcode, packet.Sequence,
                Client110GuildCelebrationPackets.GuildMiniGameDanceNotice(eventType, subType, count, state: 1, remainSeconds), token);

            string coinKey = FormattableString.Invariant($"guild-dance-coin:{membership.Id}:{actor.Id}:{todayKey}:{count}");
            await Client110GuildHallModule.TryGrantGuildCoinsToBagAsync(
                context, DanceCoinsPerTick, coinKey, packet.Sequence, token, ts,
                sender: "公会庆典", subject: "公会庆典跳舞奖励", body: "参加公会庆典跳舞活动获得了公会硬币！");

            await context.RecordResultAsync("Client110GuildDanceTick",
                FormattableString.Invariant($"guild={membership.Id}; actor={actor.Id}; count={count}/{DanceDailyMaxCount}; coins=+{DanceCoinsPerTick}"));
            return new("Client110GuildDanceTick", $"count={count}");
        }
    }

    // ======================== C1776 合作石头剪刀布 ========================

    private sealed class MiniGameRoomHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        RpsRoomRegistry rooms,
        Func<DateTimeOffset> clock,
        Func<int> rpsHandGenerator) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return new("Client110GuildRpsIgnored");

            Client110GuildMiniGameRoomRequest req;
            try
            {
                req = Client110GuildCelebrationPackets.ReadMiniGameRoom(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, packet.Sequence,
                    Client110GuildCelebrationPackets.MiniGameRoomFailed(1), token);
                return new("Client110GuildRpsRejected", ex.Message);
            }

            if (!TryCaptureGuildMember(context, out _, out var actor, out var membership))
            {
                await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, packet.Sequence,
                    Client110GuildCelebrationPackets.MiniGameRoomFailed(1), token);
                return new("Client110GuildRpsRejected", "no_guild");
            }

            _ = guilds;
            DateTimeOffset ts = clock();

            return req.Action switch
            {
                Client110GuildCelebrationPackets.RoomActionCreate => await HandleCreateAsync(req, actor, membership, packet.Sequence, context, token),
                Client110GuildCelebrationPackets.RoomActionClose => await HandleCloseAsync(req, actor, membership, packet.Sequence, context, token),
                Client110GuildCelebrationPackets.RoomActionJoin => await HandleJoinAsync(req, actor, membership, packet.Sequence, context, token),
                Client110GuildCelebrationPackets.RoomActionLeave => await HandleLeaveAsync(req, actor, membership, packet.Sequence, context, token),
                Client110GuildCelebrationPackets.RoomActionStart => await HandleStartAsync(req, actor, membership, packet.Sequence, context, token),
                Client110GuildCelebrationPackets.RoomActionSubmitHand => await HandleSubmitHandAsync(req, actor, membership, packet.Sequence, context, ts, token),
                _ => await RejectAsync(req.Action, 1, "unknown_action", packet.Sequence, context, token)
            };
        }

        private async ValueTask<RouteResult> HandleCreateAsync(
            Client110GuildMiniGameRoomRequest req,
            LocalCharacter actor,
            LocalGuildMembership membership,
            ushort sequence,
            RouteContext context,
            CancellationToken token)
        {
            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var consumeEffect = await context.Session.SubmitAsync(
                new LocalGuildCelebrationTicketConsumeCommand(req.Arg, RpsTicketItemId, 0), token);
            if (consumeEffect.Outcome is not LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } afterAssets })
            {
                string reason = (consumeEffect.Outcome as LocalAssetsOutcome)?.Reason ?? "ticket_consume_failed";
                await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                    Client110GuildCelebrationPackets.MiniGameRoomFailed(2), token);
                await SendAnnouncementAsync(context, sequence, "背包中未找到可用的公会庆典石头剪刀布使用券。", token);
                return new("Client110GuildRpsCreateRejected", reason);
            }

            if (beforeAssets is not null)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, sequence, beforeAssets, afterAssets, token);

            var room = rooms.CreateRoom(membership.Id, actor.Id, req.X, req.Y);
            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomAck(req.Action, 0), token);
            await BroadcastRoomStateAsync(context, room, sequence, token);

            await context.RecordResultAsync("Client110GuildRpsRoomCreated",
                FormattableString.Invariant($"guild={membership.Id}; room={room.RoomId}; owner={actor.Id}"));
            return new("Client110GuildRpsRoomCreated", $"room={room.RoomId}");
        }

        private async ValueTask<RouteResult> HandleCloseAsync(
            Client110GuildMiniGameRoomRequest req,
            LocalCharacter actor,
            LocalGuildMembership membership,
            ushort sequence,
            RouteContext context,
            CancellationToken token)
        {
            RpsRoomState? closed = null;
            if (rooms.TryGetMemberRoom(actor.Id, out var existing) && existing.OwnerCharId == actor.Id)
                closed = rooms.RemoveRoom(existing.RoomId);
            else if (req.Arg > 0 && rooms.TryGetRoom(req.Arg, out var byId) && byId.OwnerCharId == actor.Id)
                closed = rooms.RemoveRoom(byId.RoomId);

            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomAck(req.Action, 0), token);
            if (closed is not null)
            {
                await SendNoticeAsync(context, Client110GuildCelebrationPackets.MiniGameRoomStateNoticeOpcode, sequence,
                    Client110GuildCelebrationPackets.MiniGameRoomStateNotice(closed.RoomId, closed.OwnerCharId, 0, 0), token);
            }
            return new("Client110GuildRpsRoomClosed", $"guild={membership.Id}");
        }

        private async ValueTask<RouteResult> HandleJoinAsync(
            Client110GuildMiniGameRoomRequest req,
            LocalCharacter actor,
            LocalGuildMembership membership,
            ushort sequence,
            RouteContext context,
            CancellationToken token)
        {
            var room = rooms.FindJoinableGuildRoom(membership.Id, req.Arg);
            if (room is null)
                return await RejectAsync(req.Action, 3, "room_not_found", sequence, context, token);

            lock (room.Sync)
            {
                room.Members.Add(actor.Id);
            }
            rooms.BindMember(actor.Id, room.RoomId);

            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomAck(req.Action, 0), token);
            await BroadcastRoomStateAsync(context, room, sequence, token);
            return new("Client110GuildRpsRoomJoined", $"room={room.RoomId}");
        }

        private async ValueTask<RouteResult> HandleLeaveAsync(
            Client110GuildMiniGameRoomRequest req,
            LocalCharacter actor,
            LocalGuildMembership membership,
            ushort sequence,
            RouteContext context,
            CancellationToken token)
        {
            var room = rooms.LeaveExisting(actor.Id);
            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomAck(req.Action, 0), token);
            if (room is not null)
                await BroadcastRoomStateAsync(context, room, sequence, token);
            return new("Client110GuildRpsRoomLeft", $"guild={membership.Id}");
        }

        private async ValueTask<RouteResult> HandleStartAsync(
            Client110GuildMiniGameRoomRequest req,
            LocalCharacter actor,
            LocalGuildMembership membership,
            ushort sequence,
            RouteContext context,
            CancellationToken token)
        {
            RpsRoomState? room = null;
            if (req.Arg > 0 && rooms.TryGetRoom(req.Arg, out var byId) && byId.GuildId == membership.Id)
                room = byId;
            else if (rooms.TryGetMemberRoom(actor.Id, out var mine))
                room = mine;

            if (room is null)
                return await RejectAsync(req.Action, 3, "room_not_found", sequence, context, token);

            ushort[] opponents;
            lock (room.Sync)
            {
                room.Started = true;
                room.State = 2;
                room.CurrentRound = 0;
                room.TotalRewardCoins = 0;
                room.Members.Add(actor.Id);
                opponents = new ushort[Client110GuildCelebrationPackets.RpsTotalRounds];
                for (int i = 0; i < opponents.Length; i++)
                    opponents[i] = (ushort)(i + 1);
                room.Opponents = opponents;
            }
            rooms.BindMember(actor.Id, room.RoomId);

            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomAck(req.Action, 0), token);
            await BroadcastRoomStateAsync(context, room, sequence, token);

            byte[] startBody = Client110GuildCelebrationPackets.MiniGameRpsStartNotice(opponents);
            byte[] firstRoundBody = Client110GuildCelebrationPackets.MiniGameRpsNextRoundNotice(0);
            await SendToRoomMembersAsync(context, room, sequence,
            [
                (Client110GuildCelebrationPackets.MiniGameRpsStartNoticeOpcode, startBody),
                (Client110GuildCelebrationPackets.MiniGameRpsNextRoundNoticeOpcode, firstRoundBody)
            ], token);

            await context.RecordResultAsync("Client110GuildRpsStarted",
                FormattableString.Invariant($"guild={membership.Id}; room={room.RoomId}; actor={actor.Id}"));
            return new("Client110GuildRpsStarted", $"room={room.RoomId}");
        }

        private async ValueTask<RouteResult> HandleSubmitHandAsync(
            Client110GuildMiniGameRoomRequest req,
            LocalCharacter actor,
            LocalGuildMembership membership,
            ushort sequence,
            RouteContext context,
            DateTimeOffset ts,
            CancellationToken token)
        {
            if (!rooms.TryGetMemberRoom(actor.Id, out var room))
                return await RejectAsync(req.Action, 4, "not_in_room", sequence, context, token);

            byte playerHand = (byte)(req.Arg % 3);
            byte npcHand = (byte)(Math.Abs(rpsHandGenerator()) % 3);
            short rpsResult = ResolveRpsOutcome(playerHand, npcHand); // 0=lose, 1=draw, 2=win
            byte roundCoins = rpsResult switch { 2 => RpsWinCoins, 1 => RpsDrawCoins, _ => RpsLoseCoins };

            short roundIdx;
            short nextRound;
            bool finished;
            uint totalCoins;
            uint roomId;

            bool notRunning = false;
            lock (room.Sync)
            {
                if (!room.Started || room.CurrentRound >= Client110GuildCelebrationPackets.RpsTotalRounds)
                {
                    notRunning = true;
                    roundIdx = 0;
                    nextRound = 0;
                    finished = false;
                    totalCoins = 0;
                    roomId = room.RoomId;
                }
                else
                {
                    roundIdx = room.CurrentRound;
                    room.TotalRewardCoins += roundCoins;
                    room.CurrentRound++;
                    nextRound = room.CurrentRound;
                    finished = nextRound >= Client110GuildCelebrationPackets.RpsTotalRounds;
                    totalCoins = room.TotalRewardCoins;
                    roomId = room.RoomId;
                }
            }
            if (notRunning)
                return await RejectAsync(req.Action, 5, "game_not_running", sequence, context, token);

            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomAck(req.Action, 0), token);

            var notices = new List<(ushort Opcode, byte[] Body)>
            {
                (Client110GuildCelebrationPackets.MiniGameRpsResultNoticeOpcode,
                    Client110GuildCelebrationPackets.MiniGameRpsRoundResultNotice(
                        roundIdx, roundCoins, Client110GuildRules.GuildCoinItemId, rpsResult, playerHand, npcHand))
            };

            if (!finished)
            {
                notices.Add((Client110GuildCelebrationPackets.MiniGameRpsNextRoundNoticeOpcode,
                    Client110GuildCelebrationPackets.MiniGameRpsNextRoundNotice(nextRound)));
                await SendToRoomMembersAsync(context, room, sequence, notices, token);
                return new("Client110GuildRpsRound", $"room={roomId}; round={roundIdx}; result={rpsResult}");
            }

            ushort[] participants;
            lock (room.Sync)
            {
                participants = room.Members.Count > 0 ? room.Members.ToArray() : [actor.Id];
            }

            byte displayTotal = (byte)Math.Min(byte.MaxValue, totalCoins);
            notices.Add((Client110GuildCelebrationPackets.MiniGameRpsResultNoticeOpcode,
                Client110GuildCelebrationPackets.MiniGameRpsEndNotice(displayTotal, Client110GuildRules.GuildCoinItemId)));
            await SendToRoomMembersAsync(context, room, sequence, notices, token);
            rooms.RemoveRoom(roomId);

            if (totalCoins > 0)
            {
                var recipients = new List<(RouteContext Peer, LocalCharacter Char)> { (context, actor) };
                var seenChars = new HashSet<ushort> { actor.Id };
                foreach (var peer in context.OnlinePeers?.Invoke() ?? [])
                {
                    if (ReferenceEquals(peer.Session, context.Session)) continue;
                    var peerSnap = peer.Session.Snapshot;
                    if (!peerSnap.Active
                        || peerSnap.Get<LocalAccountSnapshot>() is not { Selected: { Gameplay.Guild: { } peerGuild } peerChar })
                        continue;
                    if (peerGuild.Id != membership.Id || !participants.Contains(peerChar.Id) || !seenChars.Add(peerChar.Id))
                        continue;
                    recipients.Add((peer, peerChar));
                }

                extStore.Mutate(membership.Id, ts, rec =>
                {
                    foreach (var (_, ch) in recipients)
                    {
                        var m = Client110GuildStateStore.EnsureMember(rec, ch.Id, ch.Name, ts);
                        m.GuildCoin += totalCoins;
                    }
                    return 0;
                });

                long tsUnix = ts.ToUnixTimeSeconds();
                foreach (var (peer, ch) in recipients)
                {
                    string coinKey = FormattableString.Invariant($"guild-rps-coin:{membership.Id}:{ch.Id}:{roomId}:{tsUnix}");
                    try
                    {
                        await Client110GuildHallModule.TryGrantGuildCoinsToBagAsync(
                            peer, totalCoins, coinKey, sequence, token, ts,
                            sender: "公会庆典", subject: "合作石头剪刀布奖励", body: "完成公会庆典合作石头剪刀布小游戏，获得公会硬币奖励！");
                    }
                    catch
                    {
                        if (ReferenceEquals(peer, context))
                            throw;
                    }
                }
            }

            await context.RecordResultAsync("Client110GuildRpsFinished",
                FormattableString.Invariant($"guild={membership.Id}; room={roomId}; actor={actor.Id}; coins=+{totalCoins}"));
            return new("Client110GuildRpsFinished", $"room={roomId}; coins={totalCoins}");
        }

        private static async ValueTask<RouteResult> RejectAsync(
            uint action, ushort errorCode, string reason, ushort sequence, RouteContext context, CancellationToken token)
        {
            await SendAckAsync(context, Client110GuildCelebrationPackets.MiniGameRoomOpcode, sequence,
                Client110GuildCelebrationPackets.MiniGameRoomFailed(errorCode), token);
            return new("Client110GuildRpsRejected", $"action={action}; reason={reason}");
        }

        private static async ValueTask BroadcastRoomStateAsync(
            RouteContext context, RpsRoomState room, ushort sequence, CancellationToken token)
        {
            uint count;
            uint owner;
            byte state;
            lock (room.Sync)
            {
                count = (uint)room.Members.Count;
                owner = room.OwnerCharId;
                state = room.State;
            }
            byte[] body = Client110GuildCelebrationPackets.MiniGameRoomStateNotice(room.RoomId, owner, count, state);
            await SendNoticeAsync(context, Client110GuildCelebrationPackets.MiniGameRoomStateNoticeOpcode, sequence, body, token);

            foreach (var peer in context.OnlinePeers?.Invoke() ?? [])
            {
                if (ReferenceEquals(peer.Session, context.Session)) continue;
                var snap = peer.Session.Snapshot;
                if (!snap.Active || snap.Get<LocalAccountSnapshot>() is not { Selected: { Gameplay.Guild: { } pg } })
                    continue;
                if (pg.Id != room.GuildId) continue;
                try
                {
                    await SendNoticeAsync(peer, Client110GuildCelebrationPackets.MiniGameRoomStateNoticeOpcode, sequence, body, token);
                }
                catch
                {
                }
            }
        }

        private static async ValueTask SendToRoomMembersAsync(
            RouteContext context,
            RpsRoomState room,
            ushort sequence,
            IReadOnlyList<(ushort Opcode, byte[] Body)> notices,
            CancellationToken token)
        {
            HashSet<ushort> membersCopy;
            lock (room.Sync)
            {
                membersCopy = [.. room.Members];
            }

            foreach (var (opcode, body) in notices)
                await SendNoticeAsync(context, opcode, sequence, body, token);

            foreach (var peer in context.OnlinePeers?.Invoke() ?? [])
            {
                if (ReferenceEquals(peer.Session, context.Session)) continue;
                var snap = peer.Session.Snapshot;
                if (!snap.Active || snap.Get<LocalAccountSnapshot>() is not { Selected: { } pc })
                    continue;
                if (!membersCopy.Contains(pc.Id)) continue;
                foreach (var (opcode, body) in notices)
                {
                    try
                    {
                        await SendNoticeAsync(peer, opcode, sequence, body, token);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }

    /// <summary>0=石头, 1=剪刀, 2=布；返回 0=负, 1=平, 2=胜。</summary>
    internal static short ResolveRpsOutcome(byte playerHand, byte npcHand)
    {
        if (playerHand == npcHand) return 1;
        return (playerHand + 1) % 3 == npcHand ? (short)2 : (short)0;
    }

    private static bool TryCaptureGuildMember(
        RouteContext context,
        out LocalAccountSnapshot account,
        out LocalCharacter actor,
        out LocalGuildMembership membership)
    {
        var snap = context.Session.Snapshot;
        if (snap.Active
            && snap.Get<LocalAccountSnapshot>() is { Selected: { Gameplay.Guild: { Id: > 0 } g } c } a
            && LocalEntryRules.Owns(a, context.Session.Id))
        {
            account = a;
            actor = c;
            membership = g;
            return true;
        }
        account = null!;
        actor = null!;
        membership = null!;
        return false;
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, opcode, sequence, body), token);

    private static ValueTask SendAnnouncementAsync(RouteContext context, ushort sequence, string text, CancellationToken token)
        => SendNoticeAsync(context, LocalServerNoticePackets.Opcode, sequence, LocalServerNoticePackets.Announcement(text), token);

    private static async ValueTask SendAck507RejectedAsync(
        RouteContext context, LocalQuestTicketDto dto, ushort sequence, string notice, CancellationToken token)
    {
        await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Rejected(dto), token);
        await SendAnnouncementAsync(context, sequence, notice, token);
    }
}
