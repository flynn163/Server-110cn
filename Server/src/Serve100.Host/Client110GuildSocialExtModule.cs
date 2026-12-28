using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>110CN `/抢红包` 辅助命令执行结果。</summary>
public sealed record Client110HongbaoTakeResult(
    bool Success,
    uint HongbaoId,
    string SenderName,
    uint RewardCoins,
    uint NewGuildCoinBalance,
    int RemainingTakableCount,
    int TodayTakenCount,
    string Message);

/// <summary>
/// 110CN 公会 P2 社交扩展业务模块：
/// 负责公会排名（C1498/1499/1500 + N1438）、公会红包（C1294/1297 + N1256 + /抢红包辅助）、
/// 公会规格与新人活动（C1299/1300 + N1241/1242）以及进城投影。
/// 仅在 110CN 桥接开启时挂载，绝不污染 100 级路由与单人无公会进房零多余帧约束。
/// </summary>
public static class Client110GuildSocialExtModule
{
    public const int RankingPageSize = 10;
    public const int MaxDailyHongbaoGiveCount = 10;
    public const int HongbaoLifetimeHours = 24;
    public const byte MinHongbaoShareCount = 5;
    public const byte MaxHongbaoShareCount = 30;
    public const int GuildSpecTierCount = 5;

    private sealed record GuildRankRow(
        uint GuildId,
        uint Rank,
        double Score,
        uint MarkPacked,
        string GuildName,
        string MasterName,
        ushort MemberCount,
        ulong Experience,
        uint WeeklyContribution);

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds)
        => Routes(extStore, guilds, clock: null);

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset>? clock)
    {
        ArgumentNullException.ThrowIfNull(extStore);
        var resolvedClock = clock ?? (() => DateTimeOffset.UtcNow);

        yield return Route(Client110GuildSocialExtPackets.JoinedGuildRankingOpcode, new JoinedGuildRankingHandler(extStore, guilds, resolvedClock));
        yield return Route(Client110GuildSocialExtPackets.SearchGuildRankingOpcode, new SearchGuildRankingHandler(extStore, guilds, resolvedClock));
        yield return Route(Client110GuildSocialExtPackets.MemberRankingScoreOpcode, new MemberRankingScoreHandler(extStore, guilds, resolvedClock));
        yield return Route(Client110GuildSocialExtPackets.HongbaoListOpcode, new HongbaoListHandler(extStore, guilds, resolvedClock));
        yield return Route(Client110GuildSocialExtPackets.GiveHongbaoOpcode, new GiveHongbaoHandler(extStore, guilds, resolvedClock));
        yield return Route(Client110GuildSocialExtPackets.SpecRewardOpcode, new SpecRewardHandler(extStore, guilds, resolvedClock));
        yield return Route(Client110GuildSocialExtPackets.SpecInfoOpcode, new SpecInfoHandler(extStore, guilds, resolvedClock));
    }

    /// <summary>
    /// 进城投影：向已加入公会的 110CN 玩家下发 N1256（可领红包数）、排名前 10 下发 N1438、
    /// 以及 N1242（公会规格进度）+ N1241（新人/规格活动已领标记）。无公会角色不发送任何帧。
    /// </summary>
    public static async ValueTask ProjectTownEntryAsync(
        RouteContext context,
        LocalGuildSnapshot? coreGuild,
        Client110GuildStateStore extStore,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        var original = context.Session.Snapshot;
        if (!TryCaptureCharacter(context, out _, out var character))
            return;

        uint guildId = character.Gameplay.Guild?.Id ?? 0u;
        if (guildId == 0 || coreGuild is not null
            && (coreGuild.Id != guildId || !coreGuild.Members.Any(m => m.Id == character.Id)))
            return;

        DateTimeOffset resolvedNow = now ?? DateTimeOffset.UtcNow;
        long unixNow = resolvedNow.ToUnixTimeSeconds();
        uint todayKey = Client110GuildRules.CurrentDayKey(resolvedNow);

        var (takableCount, todayTakenCount, specItems, newbyItems) = extStore.Read(
            guildId,
            resolvedNow,
            rec =>
            {
                SyncFallbackGuildHeader(rec, character.Gameplay.Guild);
                int takable = CountTakableHongbaos(rec, character.Id, unixNow);
                int takenToday = GetMemberTodayTakenCount(rec, character.Id, todayKey);
                var specs = BuildGuildSpecProgress(rec, coreGuild);
                rec.Members.TryGetValue(character.Id, out var member);
                var newby = BuildNewbyEventItems(member);
                return (takable, takenToday, specs, newby);
            },
            coreGuild);

        var ranking = ComputeGlobalGuildRanking(extStore, resolvedNow, rankCategory: 0, coreGuild);
        uint myRank = FindGuildRank(ranking, guildId);

        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(4)
        {
            (0, Client110GuildSocialExtPackets.TakableHongbaoCountNoticeOpcode,
                Client110GuildSocialExtPackets.TakableHongbaoCountNotice(takableCount, todayTakenCount))
        };

        if (myRank is >= 1 and <= 10)
        {
            frames.Add((0, Client110GuildSocialExtPackets.RankerGuildNoticeOpcode,
                Client110GuildSocialExtPackets.RankerGuildNotice((byte)myRank)));
        }

        frames.Add((0, Client110GuildSocialExtPackets.GuildSpecInfoNoticeOpcode,
            Client110GuildSocialExtPackets.GuildSpecInfoNotice(specItems)));
        frames.Add((0, Client110GuildSocialExtPackets.NewbyMemberEventNoticeOpcode,
            Client110GuildSocialExtPackets.NewbyMemberEventNotice(true, newbyItems)));

        await SendAllAsync(context, original, sequence, frames, token);
    }

    /// <summary>
    /// `/抢红包` 聊天命令辅助入口：因为 110CN 客户端已移除 C1298 发送端，
    /// 玩家可通过聊天命令领取公会内当前可领红包并获得公会硬币，同时推送 ACK1298 + N1256（不发 N1714 周结算弹窗）。
    /// </summary>
    public static async ValueTask<Client110HongbaoTakeResult> TryTakeLatestHongbaoAsync(
        RouteContext context,
        Client110GuildStateStore extStore,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null,
        uint? targetHongbaoId = null,
        ILocalGuildStore? guilds = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        var original = context.Session.Snapshot;
        if (!TryCaptureCharacter(context, out var account, out var character)
            || character.Gameplay.Guild is not { Id: > 0 } membership)
        {
            const string noGuildMsg = "请先加入公会后再抢公会红包。";
            await SendAnnouncementAsync(context, noGuildMsg, token);
            return new(false, 0, "", 0, 0, 0, 0, noGuildMsg);
        }

        var roster = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);
        if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
            || guilds is not null && (roster is null || !roster.Members.Any(m => m.Id == character.Id)))
        {
            const string stale = "公会成员身份发生变化，请重新打开公会面板。";
            if (Client110GuildRuntimeBridge.SameMember(original, context.Session))
                await SendAnnouncementAsync(context, stale, token);
            return new(false, 0, "", 0, 0, 0, 0, stale);
        }

        DateTimeOffset resolvedNow = now ?? DateTimeOffset.UtcNow;
        long unixNow = resolvedNow.ToUnixTimeSeconds();
        uint guildId = membership.Id;

        bool exhausted = false;
        var outcome = extStore.Mutate(
            guildId,
            resolvedNow,
            rec =>
            {
                SyncFallbackGuildHeader(rec, membership);
                var member = Client110GuildStateStore.EnsureMember(rec, character.Id, character.Name, resolvedNow);
                int currentTakable = CountTakableHongbaos(rec, character.Id, unixNow);

                if (member.HongbaoTodayTakenCount >= Client110GuildRules.MaxHongbaoDailyTake)
                {
                    return new Client110HongbaoTakeResult(
                        false,
                        0,
                        "",
                        0,
                        member.GuildCoin,
                        currentTakable,
                        member.HongbaoTodayTakenCount,
                        $"今日公会红包领取次数已达上限（{Client110GuildRules.MaxHongbaoDailyTake} 次）。");
                }

                Client110GuildHongbaoEntry? target = targetHongbaoId is { } wantedId
                    ? rec.Hongbaos.FirstOrDefault(h =>
                        h.HongbaoId == wantedId && CanTake(h, character.Id, unixNow))
                    : rec.Hongbaos
                        .Where(h => CanTake(h, character.Id, unixNow))
                        .OrderByDescending(h => h.CreatedAt)
                        .ThenByDescending(h => h.HongbaoId)
                        .FirstOrDefault();

                if (target is null)
                {
                    return new Client110HongbaoTakeResult(
                        false,
                        0,
                        "",
                        0,
                        member.GuildCoin,
                        currentTakable,
                        member.HongbaoTodayTakenCount,
                        "当前没有可领取的公会红包。");
                }

                uint coinCap = Client110GuildRules.GetGuildCoinCap(Client110GuildStateStore.GuardianLevel(rec));
                uint reward = ComputeHongbaoShareReward(target);
                if (reward == 0)
                    return new Client110HongbaoTakeResult(false, 0, "", 0, member.GuildCoin,
                        currentTakable, member.HongbaoTodayTakenCount, "公会红包剩余金额不足，暂时无法领取。");
                if (member.GuildCoin >= coinCap || reward > coinCap - member.GuildCoin)
                    return new Client110HongbaoTakeResult(false, 0, "", 0, member.GuildCoin,
                        currentTakable, member.HongbaoTodayTakenCount, "公会硬币余额空间不足，暂时无法领取红包。");
                target.RemainingShares = (byte)Math.Max(0, target.RemainingShares - 1);
                exhausted = target.RemainingShares == 0;
                target.Takers.Add(new Client110GuildHongbaoTakeRow
                {
                    CharacterId = character.Id,
                    CharacterName = character.Name,
                    Amount = reward,
                    TakenAt = unixNow
                });

                member.HongbaoTodayTakenCount++;
                member.GuildCoin += reward;

                int nextTakable = CountTakableHongbaos(rec, character.Id, unixNow);
                string successMsg = $"成功领取 [{target.SenderName}] 的公会红包，获得 {reward} 枚公会硬币（余额 {member.GuildCoin}）。";
                return new Client110HongbaoTakeResult(
                    true,
                    target.HongbaoId,
                    target.SenderName,
                    reward,
                    member.GuildCoin,
                    nextTakable,
                    member.HongbaoTodayTakenCount,
                    successMsg);
            });

        if (outcome.Success)
        {
            // N1714 (0x4a62540) 会直接弹出“一周内累积的公会贡献度已换算为公会硬币发放”居中窗口，领红包时不可误发。
            await SendAllAsync(context, original, sequence,
            [
                (1, Client110GuildSocialExtPackets.TakeHongbaoOpcode,
                    Client110GuildSocialExtPackets.TakeHongbaoAck(0, outcome.RewardCoins)),
                (0, Client110GuildSocialExtPackets.TakableHongbaoCountNoticeOpcode,
                    Client110GuildSocialExtPackets.TakableHongbaoCountNotice(outcome.RemainingTakableCount, outcome.TodayTakenCount))
            ], token);
            if (outcome.RewardCoins > 0)
            {
                string hbKey = FormattableString.Invariant($"guild-hongbao-coin:{guildId}:{character.Id}:{outcome.HongbaoId}");
                await Client110GuildHallModule.TryGrantGuildCoinsToBagAsync(context, outcome.RewardCoins, hbKey, sequence, token, resolvedNow);
            }
            if (exhausted)
                await BroadcastTakableHongbaoCountAsync(context, extStore, guildId, resolvedNow, sequence, token,
                    roster, includeOrigin: false);
        }

        if (Client110GuildRuntimeBridge.SameMember(original, context.Session))
            await SendAnnouncementAsync(context, outcome.Message, token);
        await context.RecordResultAsync(
            outcome.Success ? "Client110GuildHongbaoTaken" : "Client110GuildHongbaoTakeRejected",
            JsonSerializer.Serialize(new
            {
                guildId,
                outcome.HongbaoId,
                outcome.RewardCoins,
                outcome.NewGuildCoinBalance,
                outcome.RemainingTakableCount,
                outcome.TodayTakenCount,
                outcome.Message
            }));
        return outcome;
    }

    /// <summary>将指定红包的领取记录转换为 ACK1296 载荷（每条 36B）。</summary>
    public static byte[] BuildHongbaoHistoryPacket(Client110GuildHongbaoEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var rows = new List<Client110GuildHongbaoTakeRowView>(Math.Min(entry.Takers.Count, Client110GuildSocialExtPackets.MaxHongbaoHistoryEntries));
        for (int i = 0; i < entry.Takers.Count && i < Client110GuildSocialExtPackets.MaxHongbaoHistoryEntries; i++)
        {
            var taker = entry.Takers[i];
            rows.Add(new Client110GuildHongbaoTakeRowView((byte)(i + 1), taker.CharacterName, taker.Amount));
        }
        return Client110GuildSocialExtPackets.HongbaoHistoryAck(rows);
    }

    // ======================== C1498 本公会排名信息 ========================

    private sealed class JoinedGuildRankingHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort param;
            try
            {
                param = Client110GuildSocialExtPackets.ReadJoinedGuildRanking(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.JoinedGuildRankingOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.JoinedGuildRankingFailed(0), token);
                await context.RecordResultAsync("Client110GuildJoinedRankingRejected", ex.Message);
                return new("Client110GuildJoinedRankingRejected", ex.Message);
            }

            var original = context.Session.Snapshot;
            if (!TryCaptureCharacter(context, out var account, out var character)
                || character.Gameplay.Guild is not { Id: > 0 } membership)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.JoinedGuildRankingOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.JoinedGuildRankingFailed(0), token);
                return new("Client110GuildJoinedRankingNoGuild");
            }

            DateTimeOffset now = clock();
            var coreGuild = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);
            if (coreGuild is null) EnsureCurrentGuildSynced(extStore, membership, null, now);

            var ranking = ComputeGlobalGuildRanking(extStore, now, rankCategory: 0, coreGuild);
            if (guilds is ILocalGuildPanelStore panelStore)
            {
                if (await ReadLiveGuildDirectorySafeAsync(panelStore, account, token) is { } liveEntries)
                    ranking = MergeAndFilterRanking(ranking, liveEntries);
                else if (await ReadExistingGuildIdsSafeAsync(panelStore, account, token) is { } live)
                    ranking = FilterRanking(ranking, live);
            }
            if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
                || guilds is not null && (coreGuild is null || !coreGuild.Members.Any(m => m.Id == character.Id)))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence,
                    Client110GuildSocialExtPackets.JoinedGuildRankingFailed(0), token);
                return new("Client110GuildJoinedRankingNoGuild");
            }
            uint myRank = FindGuildRank(ranking, membership.Id);

            await SendAckAsync(context, Client110GuildSocialExtPackets.JoinedGuildRankingOpcode, packet.Sequence,
                Client110GuildSocialExtPackets.JoinedGuildRankingAck(myRank), token);
            await context.RecordResultAsync("Client110GuildJoinedRanking", $"guild={membership.Id}; param={param}; rank={myRank}");
            return new("Client110GuildJoinedRanking", $"rank={myRank}");
        }
    }

    // ======================== C1499 全服公会排行榜查询 ========================

    private sealed class SearchGuildRankingHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110SearchGuildRankingRequest req;
            try
            {
                req = Client110GuildSocialExtPackets.ReadSearchGuildRanking(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SearchGuildRankingOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SearchGuildRankingFailed(0), token);
                await context.RecordResultAsync("Client110GuildRankingSearchRejected", ex.Message);
                return new("Client110GuildRankingSearchRejected", ex.Message);
            }

            DateTimeOffset now = clock();
            LocalAccountSnapshot? capturedAccount = null;
            LocalGuildSnapshot? current = null;
            if (TryCaptureCharacter(context, out var account, out var character))
            {
                capturedAccount = account;
                if (character.Gameplay.Guild is { Id: > 0 } membership)
                {
                    current = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);
                    if (current is null) EnsureCurrentGuildSynced(extStore, membership, null, now);
                }
            }

            var ranking = ComputeGlobalGuildRanking(extStore, now, req.RankCategory, current);
            if (capturedAccount is not null && guilds is ILocalGuildPanelStore panelStore)
            {
                if (await ReadLiveGuildDirectorySafeAsync(panelStore, capturedAccount, token) is { } liveEntries)
                {
                    ranking = MergeAndFilterRanking(ranking, liveEntries);
                }
                else if (ranking.Count > 0)
                {
                    var existingIds = await ReadExistingGuildIdsSafeAsync(panelStore, capturedAccount, token);
                    if (existingIds is not null)
                    {
                        ranking = FilterRanking(ranking, existingIds);
                    }
                }
            }
            ushort totalPages;
            List<Client110GuildRankingEntryView> pageEntries;

            if (req.QueryMode == 1)
            {
                totalPages = 1;
                pageEntries = ranking
                    .Take(3)
                    .Select(ToRankingEntryView)
                    .ToList();
            }
            else
            {
                totalPages = (ushort)Math.Max(1, (ranking.Count + RankingPageSize - 1) / RankingPageSize);
                int clampedPage = Math.Clamp((int)req.PageNo, 1, totalPages);
                int skip = (clampedPage - 1) * RankingPageSize;
                pageEntries = ranking
                    .Skip(skip)
                    .Take(RankingPageSize)
                    .Select(ToRankingEntryView)
                    .ToList();
            }

            await SendAckAsync(context, Client110GuildSocialExtPackets.SearchGuildRankingOpcode, packet.Sequence,
                Client110GuildSocialExtPackets.SearchGuildRankingAck(req.QueryMode, totalPages, pageEntries), token);
            await context.RecordResultAsync("Client110GuildRankingSearch",
                $"mode={req.QueryMode}; cat={req.RankCategory}; page={req.PageNo}; total={ranking.Count}; sent={pageEntries.Count}");
            return new("Client110GuildRankingSearch", $"sent={pageEntries.Count}");
        }
    }

    // ======================== C1500 公会成员个人排名积分 ========================

    private sealed class MemberRankingScoreHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110MemberRankingScoreRequest req;
            try
            {
                req = Client110GuildSocialExtPackets.ReadMemberRankingScore(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.MemberRankingScoreOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.MemberRankingScoreFailed(0x64), token);
                await context.RecordResultAsync("Client110GuildMemberScoreRejected", ex.Message);
                return new("Client110GuildMemberScoreRejected", ex.Message);
            }

            DateTimeOffset now = clock();
            var original = context.Session.Snapshot;
            uint guildId = req.GuildKey;
            LocalGuildSnapshot? coreGuild = null;

            if (TryCaptureCharacter(context, out var account, out var character)
                && character.Gameplay.Guild is { Id: > 0 } membership)
            {
                if (guildId == 0)
                    guildId = membership.Id;
                if (guildId == membership.Id)
                {
                    coreGuild = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);
                    if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
                        || guilds is not null && (coreGuild is null || !coreGuild.Members.Any(m => m.Id == character.Id)))
                    {
                        await SendAckAsync(context, packet.Opcode, packet.Sequence,
                            Client110GuildSocialExtPackets.MemberRankingScoreFailed(0x64), token);
                        return new("Client110GuildMemberScoreNotFound");
                    }
                    EnsureCurrentGuildSynced(extStore, membership, coreGuild, now);
                }
            }

            if (guildId == 0)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.MemberRankingScoreOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.MemberRankingScoreFailed(0x64), token);
                return new("Client110GuildMemberScoreNotFound");
            }

            var (memberRank, weeklyScore, totalScore, attendedToday) = extStore.Read(
                guildId,
                now,
                rec =>
                {
                    var roster = coreGuild?.Members.ToDictionary(m => m.Id);
                    // A member need not have used any extension action to occupy a rank.
                    IEnumerable<Client110GuildMemberExtState> candidates = roster is null
                        ? rec.Members.Values
                        : roster.Values.Select(m => rec.Members.GetValueOrDefault(m.Id)
                            ?? new Client110GuildMemberExtState { CharacterId = m.Id, CharacterName = m.Name });
                    var ordered = candidates
                        .OrderByDescending(m => m.WeeklyContribution)
                        .ThenByDescending(m => m.TotalContribution)
                        .ThenByDescending(m => m.GuildCoin)
                        .ThenBy(m => m.CharacterId)
                        .ToList();

                    uint rank = 0;
                    Client110GuildMemberExtState? target = null;
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var name = roster is null ? ordered[i].CharacterName : roster[ordered[i].CharacterId].Name;
                        if (LocalEntryRules.NameKey(name) == LocalEntryRules.NameKey(req.MemberCharName))
                        {
                            rank = (uint)(i + 1);
                            target = ordered[i];
                            break;
                        }
                    }

                    int weekly = target is null ? 0 : (int)Math.Min(int.MaxValue, target.WeeklyContribution);
                    int total = target is null ? 0 : (int)Math.Min(int.MaxValue, target.TotalContribution);
                    int attended = target is not null && rec.TodayAttendedMembers.Contains(target.CharacterId) ? 100 : 0;
                    return (rank, weekly, total, attended);
                },
                coreGuild);

            byte[] ackBody = BuildMemberScoreAck(memberRank, weeklyScore, totalScore, attendedToday);
            await SendAckAsync(context, Client110GuildSocialExtPackets.MemberRankingScoreOpcode, packet.Sequence,
                ackBody, token);
            await context.RecordResultAsync("Client110GuildMemberScore",
                $"guild={guildId}; member={req.MemberCharName}; rank={memberRank}; weekly={weeklyScore}");
            return new("Client110GuildMemberScore", $"rank={memberRank}");
        }
    }

    // ======================== C1294 公会红包列表 ========================

    private sealed class HongbaoListHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            try
            {
                Client110GuildSocialExtPackets.ReadHongbaoList(packet.Body);
            }
            catch (ProtocolException ex)
            {
                // ⚠️ ACK1294 非对称失败包长必须严格为 7B！
                await SendAckAsync(context, Client110GuildSocialExtPackets.HongbaoListOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.HongbaoListFailed(0), token);
                await context.RecordResultAsync("Client110GuildHongbaoListRejected", ex.Message);
                return new("Client110GuildHongbaoListRejected", ex.Message);
            }

            var original = context.Session.Snapshot;
            if (!TryCaptureCharacter(context, out var account, out var character)
                || character.Gameplay.Guild is not { Id: > 0 } membership)
            {
                // ⚠️ 非公会成员必须返回 7B 非对称失败包，防止客户端 ReadU32 流错位！
                await SendAckAsync(context, Client110GuildSocialExtPackets.HongbaoListOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.HongbaoListFailed(0), token);
                return new("Client110GuildHongbaoListNoGuild");
            }

            DateTimeOffset now = clock();
            long unixNow = now.ToUnixTimeSeconds();
            uint todayKey = Client110GuildRules.CurrentDayKey(now);
            var coreGuild = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);

            if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
                || guilds is not null && (coreGuild is null || !coreGuild.Members.Any(m => m.Id == character.Id)))
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.HongbaoListOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.HongbaoListFailed(0), token);
                return new("Client110GuildHongbaoListNoGuild");
            }

            var (rows, remainTake, todayTaken, todayGiven) = extStore.Read(
                membership.Id,
                now,
                rec =>
                {
                    SyncFallbackGuildHeader(rec, membership);
                    int taken = GetMemberTodayTakenCount(rec, character.Id, todayKey);
                    int given = GetMemberTodayGiveCount(rec, character.Id, todayKey);
                    ushort remain = (ushort)Math.Max(0, Client110GuildRules.MaxHongbaoDailyTake - taken);

                    var list = new List<Client110GuildHongbaoRowView>(
                        Math.Min(rec.Hongbaos.Count, Client110GuildSocialExtPackets.MaxHongbaoListEntries));
                    foreach (var hb in rec.Hongbaos
                        .Where(h => h.ExpiresAt == 0 || h.ExpiresAt > unixNow)
                        .OrderByDescending(h => h.CreatedAt)
                        .ThenByDescending(h => h.HongbaoId)
                        .Take(Client110GuildSocialExtPackets.MaxHongbaoListEntries))
                    {
                        bool takenOrEmpty = !CanTake(hb, character.Id, unixNow);
                        byte stateFlag = takenOrEmpty ? (byte)1 : (byte)0;
                        uint amount = hb.TotalRewardAmount > 0 ? hb.TotalRewardAmount : (uint)hb.RemainingShares;
                        list.Add(new Client110GuildHongbaoRowView(
                            hb.HongbaoId,
                            unchecked((int)hb.ItemId),
                            hb.SenderName,
                            stateFlag,
                            amount));
                    }

                    return (list, remain, (uint)taken, (uint)given);
                },
                coreGuild);

            await SendAckAsync(context, Client110GuildSocialExtPackets.HongbaoListOpcode, packet.Sequence,
                Client110GuildSocialExtPackets.HongbaoListAck(rows, remainTake, todayTaken, todayGiven), token);
            await context.RecordResultAsync("Client110GuildHongbaoList",
                $"guild={membership.Id}; count={rows.Count}; takenToday={todayTaken}; givenToday={todayGiven}");
            return new("Client110GuildHongbaoList", $"count={rows.Count}");
        }
    }

    // ======================== C1297 发放公会红包 ========================

    private sealed class GiveHongbaoHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint itemId;
            byte shareCount;
            try
            {
                (itemId, shareCount) = Client110GuildSocialExtPackets.ReadGiveHongbao(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.GiveHongbaoOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.GiveHongbaoFailed(0), token);
                await context.RecordResultAsync("Client110GuildGiveHongbaoRejected", ex.Message);
                return new("Client110GuildGiveHongbaoRejected", ex.Message);
            }

            var original = context.Session.Snapshot;
            if (!TryCaptureCharacter(context, out var account, out var character)
                || character.Gameplay.Guild is not { Id: > 0 } membership)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.GiveHongbaoOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.GiveHongbaoFailed(0x22), token);
                return new("Client110GuildGiveHongbaoNoGuild");
            }

            if (context.NativeRequestIsNew == false)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.GiveHongbaoOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.GiveHongbaoFailed(0), token);
                return new("Client110GuildGiveHongbaoStale");
            }

            if (shareCount is < MinHongbaoShareCount or > MaxHongbaoShareCount)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.GiveHongbaoOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.GiveHongbaoAck(4, itemId, 0), token);
                await context.RecordResultAsync("Client110GuildGiveHongbaoInvalidShares",
                    $"guild={membership.Id}; itemId={itemId}; shareCount={shareCount}");
                return new("Client110GuildGiveHongbaoInvalidShares", $"shareCount={shareCount}");
            }

            DateTimeOffset now = clock();
            long unixNow = now.ToUnixTimeSeconds();
            var coreGuild = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);

            if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
                || guilds is not null && (coreGuild is null || !coreGuild.Members.Any(m => m.Id == character.Id)))
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.GiveHongbaoOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.GiveHongbaoFailed(0x22), token);
                return new("Client110GuildGiveHongbaoNoGuild");
            }

            var (innerResult, hongbaoId, remainGiveCount) = extStore.Mutate(
                membership.Id,
                now,
                rec =>
                {
                    SyncFallbackGuildHeader(rec, membership);
                    var member = Client110GuildStateStore.EnsureMember(rec, character.Id, character.Name, now);
                    if (member.HongbaoTodayGiveCount >= MaxDailyHongbaoGiveCount)
                        return (0x168u, 0u, 0u);

                    uint newId = rec.NextHongbaoId == 0 ? 1u : rec.NextHongbaoId;
                    // Older snapshots may have a counter that trails their active gifts.
                    var activeIds = rec.Hongbaos.Select(h => h.HongbaoId).ToHashSet();
                    while (activeIds.Contains(newId))
                        newId = newId == uint.MaxValue ? 1u : newId + 1;
                    rec.NextHongbaoId = newId == uint.MaxValue ? 1u : newId + 1;

                    var entry = new Client110GuildHongbaoEntry
                    {
                        HongbaoId = newId,
                        ItemId = itemId,
                        SenderCharacterId = character.Id,
                        SenderName = character.Name,
                        TotalShares = shareCount,
                        RemainingShares = shareCount,
                        TotalRewardAmount = (uint)shareCount * 50u,
                        CreatedAt = unixNow,
                        ExpiresAt = unixNow + HongbaoLifetimeHours * 3600L
                    };
                    rec.Hongbaos.Add(entry);
                    member.HongbaoTodayGiveCount++;

                    uint remain = (uint)Math.Max(0, MaxDailyHongbaoGiveCount - member.HongbaoTodayGiveCount);
                    return (0u, newId, remain);
                },
                coreGuild);

            await SendAckAsync(context, Client110GuildSocialExtPackets.GiveHongbaoOpcode, packet.Sequence,
                Client110GuildSocialExtPackets.GiveHongbaoAck(innerResult, itemId, remainGiveCount), token);

            if (innerResult == 0)
            {
                await BroadcastTakableHongbaoCountAsync(context, extStore, membership.Id, now, packet.Sequence, token, coreGuild);
            }

            await context.RecordResultAsync(
                innerResult == 0 ? "Client110GuildGiveHongbao" : "Client110GuildGiveHongbaoLimit",
                $"guild={membership.Id}; hongbaoId={hongbaoId}; itemId={itemId}; shares={shareCount}; remainGive={remainGiveCount}");
            return new(innerResult == 0 ? "Client110GuildGiveHongbao" : "Client110GuildGiveHongbaoLimit",
                $"hongbaoId={hongbaoId}");
        }
    }

    // ======================== C1300 公会规格 / 新人活动查询 ========================

    private sealed class SpecInfoHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            try
            {
                Client110GuildSocialExtPackets.ReadSpecInfo(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecInfoOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecInfoAck(), token);
                await context.RecordResultAsync("Client110GuildSpecInfoMalformed", ex.Message);
                return new("Client110GuildSpecInfoMalformed", ex.Message);
            }

            var original = context.Session.Snapshot;
            if (!TryCaptureCharacter(context, out var account, out var character)
                || character.Gameplay.Guild is not { Id: > 0 } membership)
            {
                await SendAllAsync(context, original, packet.Sequence,
                [
                    (1, Client110GuildSocialExtPackets.SpecInfoOpcode, Client110GuildSocialExtPackets.SpecInfoAck()),
                    (0, Client110GuildSocialExtPackets.GuildSpecInfoNoticeOpcode, Client110GuildSocialExtPackets.GuildSpecInfoNotice([])),
                    (0, Client110GuildSocialExtPackets.NewbyMemberEventNoticeOpcode, Client110GuildSocialExtPackets.NewbyMemberEventNotice(false, []))
                ], token);
                return new("Client110GuildSpecInfoNoGuild");
            }

            DateTimeOffset now = clock();
            var coreGuild = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);

            if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
                || guilds is not null && (coreGuild is null || !coreGuild.Members.Any(m => m.Id == character.Id)))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110GuildSocialExtPackets.SpecInfoAck(), token);
                return new("Client110GuildSpecInfoStale");
            }

            var (specItems, newbyItems) = extStore.Read(
                membership.Id,
                now,
                rec =>
                {
                    SyncFallbackGuildHeader(rec, membership);
                    var specs = BuildGuildSpecProgress(rec, coreGuild);
                    rec.Members.TryGetValue(character.Id, out var member);
                    var newby = BuildNewbyEventItems(member);
                    return (specs, newby);
                },
                coreGuild);

            await SendAllAsync(context, original, packet.Sequence,
            [
                (1, Client110GuildSocialExtPackets.SpecInfoOpcode, Client110GuildSocialExtPackets.SpecInfoAck()),
                (0, Client110GuildSocialExtPackets.GuildSpecInfoNoticeOpcode, Client110GuildSocialExtPackets.GuildSpecInfoNotice(specItems)),
                (0, Client110GuildSocialExtPackets.NewbyMemberEventNoticeOpcode, Client110GuildSocialExtPackets.NewbyMemberEventNotice(true, newbyItems))
            ], token);

            await context.RecordResultAsync("Client110GuildSpecInfo", $"guild={membership.Id}; tiers={specItems.Count}");
            return new("Client110GuildSpecInfo", $"tiers={specItems.Count}");
        }
    }

    // ======================== C1299 公会规格 / 新人活动领奖 ========================

    private sealed class SpecRewardHandler(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort rewardIndex;
            try
            {
                rewardIndex = Client110GuildSocialExtPackets.ReadSpecReward(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(7), token);
                await context.RecordResultAsync("Client110GuildSpecRewardRejected", ex.Message);
                return new("Client110GuildSpecRewardRejected", ex.Message);
            }

            var original = context.Session.Snapshot;
            if (!TryCaptureCharacter(context, out var account, out var character)
                || character.Gameplay.Guild is not { Id: > 0 } membership)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(0x12), token);
                return new("Client110GuildSpecRewardNoGuild");
            }

            if (context.NativeRequestIsNew == false)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(7), token);
                return new("Client110GuildSpecRewardStale");
            }

            if (rewardIndex >= GuildSpecTierCount)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(7), token);
                return new("Client110GuildSpecRewardInvalidIndex", $"rewardIndex={rewardIndex}");
            }

            DateTimeOffset now = clock();
            var coreGuild = await ReadCoreGuildSafeAsync(guilds, account, membership.Id, token);

            if (!Client110GuildRuntimeBridge.SameMember(original, context.Session)
                || guilds is not null && (coreGuild is null || !coreGuild.Members.Any(m => m.Id == character.Id)))
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(0x12), token);
                return new("Client110GuildSpecRewardNoGuild");
            }

            var (claimed, coinReward, newCoinBalance, specItems, newbyItems) = extStore.Mutate(
                membership.Id,
                now,
                rec =>
                {
                    SyncFallbackGuildHeader(rec, membership);
                    var member = Client110GuildStateStore.EnsureMember(rec, character.Id, character.Name, now);
                    if (member.ClaimedSpecRewards.Contains(rewardIndex))
                    {
                        return (false, 0u, member.GuildCoin, BuildGuildSpecProgress(rec, coreGuild), BuildNewbyEventItems(member));
                    }

                    uint reward = (uint)(100 * (rewardIndex + 1));
                    uint coinCap = Client110GuildRules.GetGuildCoinCap(Client110GuildStateStore.GuardianLevel(rec));
                    if (member.GuildCoin >= coinCap || reward > coinCap - member.GuildCoin)
                        return (false, reward, member.GuildCoin, BuildGuildSpecProgress(rec, coreGuild), BuildNewbyEventItems(member));
                    member.GuildCoin += reward;
                    member.ClaimedSpecRewards.Add(rewardIndex);

                    return (true, reward, member.GuildCoin, BuildGuildSpecProgress(rec, coreGuild), BuildNewbyEventItems(member));
                },
                coreGuild);

            if (!claimed && coinReward > 0)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(7), token);
                await SendAnnouncementAsync(context, "公会硬币余额空间不足，请腾出空间后再领取规格活动奖励。", token);
                return new("Client110GuildSpecRewardCoinLimit");
            }

            if (!claimed)
            {
                await SendAckAsync(context, Client110GuildSocialExtPackets.SpecRewardOpcode, packet.Sequence,
                    Client110GuildSocialExtPackets.SpecRewardFailed(0x13), token);
                await context.RecordResultAsync("Client110GuildSpecRewardAlreadyClaimed",
                    $"guild={membership.Id}; rewardIndex={rewardIndex}");
                return new("Client110GuildSpecRewardAlreadyClaimed", $"rewardIndex={rewardIndex}");
            }

            // N1714 (0x4a62540) 会直接弹出周贡献换算居中窗口，领取规格活动奖励时不可误发。
            await SendAllAsync(context, original, packet.Sequence,
            [
                (1, Client110GuildSocialExtPackets.SpecRewardOpcode, Client110GuildSocialExtPackets.SpecRewardAck()),
                (0, Client110GuildSocialExtPackets.NewbyMemberEventNoticeOpcode, Client110GuildSocialExtPackets.NewbyMemberEventNotice(true, newbyItems)),
                (0, Client110GuildSocialExtPackets.GuildSpecInfoNoticeOpcode, Client110GuildSocialExtPackets.GuildSpecInfoNotice(specItems))
            ], token);
            if (coinReward > 0)
            {
                string specKey = FormattableString.Invariant($"guild-spec-coin:{membership.Id}:{character.Id}:{rewardIndex}");
                await Client110GuildHallModule.TryGrantGuildCoinsToBagAsync(context, coinReward, specKey, packet.Sequence, token, now);
            }

            await context.RecordResultAsync("Client110GuildSpecRewardClaimed",
                $"guild={membership.Id}; rewardIndex={rewardIndex}; coinReward={coinReward}; balance={newCoinBalance}");
            return new("Client110GuildSpecRewardClaimed", $"rewardIndex={rewardIndex}; coinReward={coinReward}");
        }
    }

    // ======================== 排名、红包与规格内部计算辅助 ========================

    private static List<GuildRankRow> ComputeGlobalGuildRanking(
        Client110GuildStateStore extStore,
        DateTimeOffset now,
        byte rankCategory, LocalGuildSnapshot? current)
    {
        return extStore.ReadAll(now, records =>
        {
            var raw = new List<GuildRankRow>(records.Count);
            foreach (var rec in records.Values)
            {
                if (rec.GuildId == 0)
                    continue;

                double score = ComputeGuildRankingScore(rec, rankCategory);
                string guildName = !string.IsNullOrEmpty(rec.NameOverride)
                    ? rec.NameOverride
                    : (!string.IsNullOrEmpty(rec.CachedName) ? rec.CachedName : $"Guild#{rec.GuildId}");
                string masterName = !string.IsNullOrEmpty(rec.CachedMasterName)
                    ? rec.CachedMasterName
                    : (rec.Members.Values.FirstOrDefault()?.CharacterName ?? "");
                uint markPacked = rec.Mark32 != 0 ? rec.Mark32
                    : current?.Id == rec.GuildId && current.Mark != 0 ? current.Mark : 1u;
                // Extension rows survive departure. A known roster size takes priority over historical participants.
                ushort memberCount = rec.CachedMemberCount > 0 ? rec.CachedMemberCount
                    : (ushort)Math.Clamp(rec.Members.Count, 1, ushort.MaxValue);

                raw.Add(new GuildRankRow(
                    rec.GuildId,
                    0,
                    score,
                    markPacked,
                    guildName,
                    masterName,
                    memberCount,
                    rec.Experience,
                    rec.WeeklyContribution));
            }

            raw.Sort(static (a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0) return cmp;
                cmp = b.Experience.CompareTo(a.Experience);
                if (cmp != 0) return cmp;
                cmp = b.WeeklyContribution.CompareTo(a.WeeklyContribution);
                if (cmp != 0) return cmp;
                cmp = b.MemberCount.CompareTo(a.MemberCount);
                if (cmp != 0) return cmp;
                return a.GuildId.CompareTo(b.GuildId);
            });

            var ranked = new List<GuildRankRow>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
                ranked.Add(raw[i] with { Rank = (uint)(i + 1) });
            return ranked;
        }, current);
    }

    private static double ComputeGuildRankingScore(Client110GuildRecord rec, byte rankCategory)
    {
        double rawScore = rankCategory switch
        {
            1 => rec.Experience / 100.0,
            2 => rec.WeeklyContribution + rec.TodayAttendedMembers.Count * 100.0,
            _ => rec.WeeklyContribution + rec.Experience / 1000.0 + rec.GuildPoints
        };
        return Math.Clamp(rawScore, 0.0, 1_000_000_000.0);
    }

    private static List<GuildRankRow> FilterRanking(IEnumerable<GuildRankRow> ranking, IReadOnlySet<uint> live)
        => ranking.Where(row => live.Contains(row.GuildId))
            .Select((row, index) => row with { Rank = (uint)(index + 1) }).ToList();

    private static List<GuildRankRow> MergeAndFilterRanking(
        IReadOnlyList<GuildRankRow> ranking,
        IReadOnlyDictionary<uint, LocalGuildDirectoryEntry> liveEntries)
    {
        var merged = new List<(GuildRankRow Row, bool HasExtState)>(liveEntries.Count);
        var seen = new HashSet<uint>();
        foreach (var row in ranking)
        {
            if (!liveEntries.TryGetValue(row.GuildId, out var live))
                continue;
            seen.Add(row.GuildId);
            merged.Add((row with
            {
                MasterName = string.IsNullOrEmpty(row.MasterName) ? live.Master : row.MasterName,
                MemberCount = row.MemberCount > 0 ? row.MemberCount : (live.MemberCount > 0 ? live.MemberCount : (ushort)1),
                MarkPacked = row.MarkPacked != 0 ? row.MarkPacked : (live.Mark != 0 ? live.Mark : 1u)
            }, true));
        }
        foreach (var live in liveEntries.Values)
        {
            if (live.Id == 0 || !seen.Add(live.Id))
                continue;
            merged.Add((new GuildRankRow(
                live.Id,
                0,
                0.0,
                live.Mark != 0 ? live.Mark : 1u,
                string.IsNullOrEmpty(live.Name) ? $"Guild#{live.Id}" : live.Name,
                live.Master,
                live.MemberCount > 0 ? live.MemberCount : (ushort)1,
                0,
                0), false));
        }
        merged.Sort(static (a, b) =>
        {
            int cmp = b.Row.Score.CompareTo(a.Row.Score);
            if (cmp != 0) return cmp;
            cmp = b.Row.Experience.CompareTo(a.Row.Experience);
            if (cmp != 0) return cmp;
            cmp = b.Row.WeeklyContribution.CompareTo(a.Row.WeeklyContribution);
            if (cmp != 0) return cmp;
            cmp = b.HasExtState.CompareTo(a.HasExtState);
            if (cmp != 0) return cmp;
            cmp = b.Row.MemberCount.CompareTo(a.Row.MemberCount);
            if (cmp != 0) return cmp;
            return a.Row.GuildId.CompareTo(b.Row.GuildId);
        });
        var result = new List<GuildRankRow>(merged.Count);
        for (int i = 0; i < merged.Count; i++)
            result.Add(merged[i].Row with { Rank = (uint)(i + 1) });
        return result;
    }

    private static uint FindGuildRank(IReadOnlyList<GuildRankRow> ranking, uint guildId)
    {
        for (int i = 0; i < ranking.Count; i++)
        {
            if (ranking[i].GuildId == guildId)
                return ranking[i].Rank;
        }
        return 0u;
    }

    private static Client110GuildRankingEntryView ToRankingEntryView(GuildRankRow row)
        => new(
            row.GuildId,
            row.Rank,
            (float)row.Score,
            row.MarkPacked,
            row.GuildName,
            row.MasterName,
            row.MemberCount,
            StatusFlag: row.Rank <= 3 ? (byte)1 : (byte)0,
            ExtraFlag: 0);

    private static byte[] BuildMemberScoreAck(uint memberRank, int weeklyScore, int totalScore, int attendedToday)
    {
        Span<int> tab0 = stackalloc int[Client110GuildSocialExtPackets.MemberRankingScoreSlotsPerTab];
        Span<int> tab1 = stackalloc int[Client110GuildSocialExtPackets.MemberRankingScoreSlotsPerTab];
        Span<int> tab2 = stackalloc int[Client110GuildSocialExtPackets.MemberRankingScoreSlotsPerTab];
        tab0[0] = weeklyScore;
        tab0[1] = attendedToday;
        tab1[0] = totalScore;
        tab1[1] = attendedToday;
        tab2[0] = weeklyScore;
        tab2[1] = attendedToday;
        return Client110GuildSocialExtPackets.MemberRankingScoreAck(memberRank, tab2, tab0, tab1);
    }

    private static IReadOnlyList<(byte SpecId, ushort CurrentValue)> BuildGuildSpecProgress(
        Client110GuildRecord rec,
        LocalGuildSnapshot? coreGuild)
    {
        int memberCount = coreGuild?.Members.Length ?? Math.Max((int)rec.CachedMemberCount, rec.Members.Count);
        byte guardianLevel = Client110GuildStateStore.GuardianLevel(rec);
        var (guildClass, guildLevel) = Client110GuildRules.ComputeGuildClassAndLevel(guardianLevel, rec.Experience);
        int combinedLevel = guildClass * 10 + guildLevel;
        int weeklyContributionUnits = rec.WeeklyContribution == 0
            ? 0
            : (int)Math.Max(1u, rec.WeeklyContribution / 1000u);
        int attendanceCount = rec.TodayAttendedMembers.Count;

        return
        [
            (0, ClampU16(memberCount)),
            (1, ClampU16(combinedLevel)),
            (2, ClampU16(weeklyContributionUnits)),
            (3, ClampU16(attendanceCount)),
            (4, ClampU16(guardianLevel))
        ];
    }

    private static IReadOnlyList<(byte SpecId, bool IsRewarded)> BuildNewbyEventItems(Client110GuildMemberExtState? member)
    {
        var items = new (byte SpecId, bool IsRewarded)[GuildSpecTierCount];
        for (int i = 0; i < GuildSpecTierCount; i++)
            items[i] = ((byte)i, member?.ClaimedSpecRewards.Contains((uint)i) ?? false);
        return items;
    }

    private static bool CanTake(Client110GuildHongbaoEntry gift, ushort id, long unixNow)
        => Available(gift, unixNow) && !gift.Takers.Any(t => t.CharacterId == id);

    private static bool Available(Client110GuildHongbaoEntry gift, long unixNow)
        => (gift.ExpiresAt == 0 || gift.ExpiresAt > unixNow)
            && gift.RemainingShares > 0 && GiftPool(gift) >= gift.RemainingShares * 10L;

    private static int CountTakableHongbaos(Client110GuildRecord rec, ushort characterId, long unixNow)
    {
        int count = 0;
        for (int i = 0; i < rec.Hongbaos.Count; i++)
        {
            var hb = rec.Hongbaos[i];
            if (CanTake(hb, characterId, unixNow))
            {
                count++;
            }
        }
        return count;
    }

    private static int GetMemberTodayTakenCount(Client110GuildRecord rec, ushort characterId, uint todayKey)
        => rec.Members.TryGetValue(characterId, out var member) && member.HongbaoTodayDay >= todayKey
            ? member.HongbaoTodayTakenCount
            : 0;

    private static int GetMemberTodayGiveCount(Client110GuildRecord rec, ushort characterId, uint todayKey)
        => rec.Members.TryGetValue(characterId, out var member) && member.HongbaoTodayDay >= todayKey
            ? member.HongbaoTodayGiveCount
            : 0;

    private static long GiftPool(Client110GuildHongbaoEntry entry)
    {
        long alreadyDistributed = 0;
        for (int i = 0; i < entry.Takers.Count; i++)
            alreadyDistributed += entry.Takers[i].Amount;

        return (long)entry.TotalRewardAmount - alreadyDistributed;
    }

    private static uint ComputeHongbaoShareReward(Client110GuildHongbaoEntry entry)
    {
        long remainingPool = GiftPool(entry);
        int sharesLeft = Math.Max(1, (int)entry.RemainingShares);
        if (remainingPool < sharesLeft * 10L)
            return 0; // A depleted pool cannot fund the minimum share.

        if (sharesLeft == 1)
            return (uint)Math.Clamp(remainingPool, 10L, int.MaxValue);

        long avg = remainingPool / sharesLeft;
        long minReward = Math.Max(10L, (avg * 6L) / 10L);
        long maxByPool = remainingPool - (sharesLeft - 1L) * 10L;
        long maxReward = Math.Min(maxByPool, Math.Max(minReward, (avg * 14L) / 10L));
        if (maxReward <= minReward)
            return (uint)minReward;

        return (uint)Random.Shared.NextInt64(minReward, maxReward + 1L);
    }

    private static async ValueTask BroadcastTakableHongbaoCountAsync(
        RouteContext origin,
        Client110GuildStateStore extStore,
        uint guildId,
        DateTimeOffset now,
        ushort sequence,
        CancellationToken token,
        LocalGuildSnapshot? roster,
        bool includeOrigin = true)
    {
        long unixNow = now.ToUnixTimeSeconds();
        uint todayKey = Client110GuildRules.CurrentDayKey(now);

        var members = roster?.Members.Select(m => m.Id).ToHashSet();
        var peers = (origin.OnlinePeers?.Invoke() ?? [])
            .Append(origin)
            .Where(peer => includeOrigin || peer.Session != origin.Session)
            .DistinctBy(p => p.Session)
            .ToArray();

        var targets = new List<(RouteContext Peer, SessionSnapshot Snapshot, ushort CharacterId)>();
        foreach (var peer in peers)
        {
            var snapshot = peer.Session.Snapshot;
            if (!snapshot.Active
                || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { Gameplay.Initialized: true } member } account
                || member.Gameplay.Guild?.Id != guildId
                || members is not null && !members.Contains(member.Id)
                || !LocalEntryRules.Owns(account, peer.Session.Id))
                continue;
            targets.Add((peer, snapshot, member.Id));
        }

        if (targets.Count == 0) return;
        // A persistent Read loads the entire snapshot. Use one committed view for every recipient.
        var counts = extStore.Read(guildId, now, rec =>
        {
            var taken = new Dictionary<ushort, int>();
            var seen = new HashSet<ushort>();
            int available = 0;
            foreach (var gift in rec.Hongbaos)
            {
                if (!Available(gift, unixNow)) continue;
                available++;
                seen.Clear();
                foreach (var taker in gift.Takers)
                    if (seen.Add(taker.CharacterId))
                        taken[taker.CharacterId] = taken.GetValueOrDefault(taker.CharacterId) + 1;
            }
            return targets.Select(t => t.CharacterId).Distinct().ToDictionary(id => id,
                id => (available - taken.GetValueOrDefault(id), GetMemberTodayTakenCount(rec, id, todayKey)));
        });

        foreach (var (peer, snapshot, id) in targets)
        {
            if (!Client110GuildRuntimeBridge.SameMember(snapshot, peer.Session)) continue;
            var (takableCount, todayTakenCount) = counts[id];
            byte[] frame = PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                0,
                Client110GuildSocialExtPackets.TakableHongbaoCountNoticeOpcode,
                ReferenceEquals(peer.Session, origin.Session) ? sequence : (ushort)0,
                Client110GuildSocialExtPackets.TakableHongbaoCountNotice(takableCount, todayTakenCount));

            if (ReferenceEquals(peer.Session, origin.Session))
            {
                await origin.SendAsync(frame, token);
                continue;
            }

            bool StillValid() => Client110GuildRuntimeBridge.SameMember(snapshot, peer.Session);

            if (peer.TrySendBatch is { } enqueueBatch)
            {
                enqueueBatch([frame], StillValid);
            }
            else if (peer.TrySendProjection is { } enqueueProjection)
            {
                enqueueProjection([frame], StillValid, static () => { });
            }
            else if (StillValid())
            {
                try
                {
                    await peer.SendAsync(frame, CancellationToken.None);
                }
                catch
                {
                    // 单个离线/饱和对端不阻断发红包主流程
                }
            }
        }
    }

    // ======================== 通用会话与网络辅助 ========================

    private static bool TryCaptureCharacter(
        RouteContext context,
        out LocalAccountSnapshot account,
        out LocalCharacter character)
    {
        var snapshot = context.Session.Snapshot;
        var current = snapshot.Get<LocalAccountSnapshot>();
        if (snapshot.Active
            && current is { Selected: { Gameplay.Initialized: true } selected }
            && LocalEntryRules.Owns(current, context.Session.Id))
        {
            account = current;
            character = selected;
            return true;
        }

        account = null!;
        character = null!;
        return false;
    }

    private static async ValueTask<LocalGuildSnapshot?> ReadCoreGuildSafeAsync(
        ILocalGuildStore? guilds,
        LocalAccountSnapshot account,
        uint expectedGuildId,
        CancellationToken token)
    {
        if (guilds is null)
            return null;
        try
        {
            var snapshot = await guilds.ReadGuildAsync(account, token);
            return snapshot is not null && snapshot.Id == expectedGuildId ? snapshot : null;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static async ValueTask<Dictionary<uint, LocalGuildDirectoryEntry>?> ReadLiveGuildDirectorySafeAsync(
        ILocalGuildPanelStore panelStore,
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        try
        {
            var entries = new Dictionary<uint, LocalGuildDirectoryEntry>();
            for (int page = 0; page <= byte.MaxValue; page++)
            {
                var dir = await panelStore.ReadGuildDirectoryAsync(account, new LocalGuildSearch(2, "", 0, (byte)page), token);
                foreach (var entry in dir.Guilds)
                    entries[entry.Id] = entry;
                if (entries.Count == dir.Total)
                    return entries;
                if (dir.Guilds.Length < LocalGuildSearch.PageSize || entries.Count > dir.Total)
                    return null;
            }
            return null;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static async ValueTask<IReadOnlySet<uint>?> ReadExistingGuildIdsSafeAsync(
        ILocalGuildPanelStore panelStore,
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        try
        {
            if (panelStore is ILocalGuildIdIndex index)
                return await index.ReadExistingGuildIdsAsync(account, token);
            var ids = new HashSet<uint>();
            for (int page = 0; page <= byte.MaxValue; page++)
            {
                var dir = await panelStore.ReadGuildDirectoryAsync(account, new LocalGuildSearch(2, "", 0, (byte)page), token);
                foreach (var entry in dir.Guilds)
                    ids.Add(entry.Id);
                if (ids.Count == dir.Total)
                    return ids;
                if (dir.Guilds.Length < LocalGuildSearch.PageSize || ids.Count > dir.Total)
                    return null; // A concurrent directory change can leave a gap between pages.
            }
            // A partial directory is not proof of disbandment.
            return null;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static void EnsureCurrentGuildSynced(
        Client110GuildStateStore extStore,
        LocalGuildMembership membership,
        LocalGuildSnapshot? coreGuild,
        DateTimeOffset now)
    {
        extStore.Read(
            membership.Id,
            now,
            rec =>
            {
                SyncFallbackGuildHeader(rec, membership);
                return 0;
            },
            coreGuild);
    }

    private static void SyncFallbackGuildHeader(Client110GuildRecord rec, LocalGuildMembership? membership)
    {
        if (membership is null)
            return;
        if (string.IsNullOrEmpty(rec.CachedName) && !string.IsNullOrEmpty(membership.Name))
            rec.CachedName = membership.Name;
        if (rec.Mark32 == 0 && membership.Mark != 0)
            rec.Mark32 = membership.Mark;
        if (rec.CachedMemberCount == 0)
            rec.CachedMemberCount = (ushort)Math.Max(1, rec.Members.Count);
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private static ValueTask SendAckAsync(
        RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static async ValueTask SendAllAsync(
        RouteContext context,
        SessionSnapshot original,
        ushort sequence,
        IReadOnlyList<(byte Class, ushort Opcode, byte[] Body)> packets,
        CancellationToken token)
    {
        var frames = new byte[packets.Count][];
        for (int i = 0; i < packets.Count; i++)
        {
            var p = packets[i];
            frames[i] = PacketCodec.EncodeGame(PacketDirection.ServerToClient, p.Class, p.Opcode, sequence, p.Body);
        }
        if (original.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Guild is { Id: > 0 } guild)
        {
            await Client110GuildManageModule.SendMemberFramesAsync(context, guild.Id, frames, token, original);
            return;
        }
        for (int i = 0; i < frames.Length; i++)
            await context.SendAsync(frames[i], token);
    }

    private static ValueTask SendAnnouncementAsync(RouteContext context, string text, CancellationToken token)
        => context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, 0,
                LocalServerNoticePackets.Announcement(text)),
            token);

    private static ushort ClampU16(int value)
        => (ushort)Math.Clamp(value, 0, ushort.MaxValue);
}
