using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 公会 P0 大厅 8 NPC、福利、训练官 Buff、待机贡献、硬币与养成资源产出 Host 业务模块。
/// 仅在 context.Client110Bridge == true 时接管，100 级会话完全透传原有处理器。
/// </summary>
public static class Client110GuildHallModule
{
    private const ushort GuildInfoNoticeOpcode = 70;
    private const ushort GuildGradeNoticeOpcode = 127;

    private sealed record HallSyncPayloads(
        byte[] GuildInfo,
        byte[] NpcInfoAll,
        byte[] BenefitInfoAll,
        byte[] TrainerBuff,
        byte[] WaitContrib);

    private sealed record HallActionOutcome(
        bool Accepted,
        uint Action,
        uint ErrorCode,
        string? NoticeText,
        string Reason,
        List<(ushort Opcode, byte[] Body)> Notices);

    /// <summary>
    /// 构造融合 110CN 扩展字段的完整 N70 负载：
    /// 自动融合 NameOverride、Mark32、自定义 6 档 GradeNames/GradePermissions、Experience、
    /// WeeklyContribution(作为 TodayGuildExperience)、PublicFunds、GuildCrystal 及守护石推算的 Class/Level。
    /// </summary>
    public static byte[] BuildGuildInfo110(
        LocalGuildView baseView,
        byte grade,
        Client110GuildRecord ext,
        byte reformState = 0)
    {
        ArgumentNullException.ThrowIfNull(baseView);
        ArgumentNullException.ThrowIfNull(ext);
        return Client110GuildHallPackets.BuildGuildInfo110(baseView, grade, CaptureGuildInfo(ext), reformState);
    }

    internal static Client110GuildInfoOverrides CaptureGuildInfo(Client110GuildRecord ext)
    {
        byte guardianLevel = Client110GuildStateStore.GuardianLevel(ext);
        (byte guildClass, byte guildLevel) = Client110GuildRules.ComputeGuildClassAndLevel(guardianLevel, ext.Experience);

        uint recommendedChannel = ext.RecommendedChannel;
        uint recommendedServerGroup = recommendedChannel > 0 ? Client110ChannelDirectoryPackets.DefaultServerGroup : 0u;

        return new Client110GuildInfoOverrides(
            NameOverride: ext.NameOverride,
            Mark32: ext.Mark32,
            GradeNames: [.. ext.GradeNames],
            GradePermissions: [.. ext.GradePermissions],
            ReformClass: guildClass,
            ReformLevel: guildLevel,
            Experience: ext.Experience,
            TodayGuildExperience: ext.WeeklyContribution,
            PublicFunds: ext.PublicFunds,
            GuildCrystal: ext.GuildCrystal,
            LegacyFundOverride: ext.LegacyGoldFund,
            RecommendedChannelServerGroup: recommendedServerGroup,
            RecommendedChannelId: recommendedChannel,
            CreateTime: ext.CachedCreatedAt,
            MasterName: ext.CachedMasterName);
    }

    public static IFrameHandler WrapHallAction(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(extStore);
        return new HallActionHandler(inner, extStore, guilds, now ?? (() => DateTimeOffset.UtcNow));
    }

    public static IFrameHandler WrapHallPopup(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(extStore);
        return new HallPopupHandler(inner, extStore, guilds);
    }

    public static IFrameHandler WrapGuildInfoRefresh(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(extStore);
        return new GuildInfoRefreshHandler(inner, extStore, guilds);
    }

    /// <summary>构造带 110CN 扩展字段的 N70（供核心生命周期/管理模块统一调用，避免发出未融合的旧 N70）。</summary>
    public static byte[] BuildGuildInfo110FromStore(
        LocalGuildView baseView,
        byte grade,
        Client110GuildStateStore extStore,
        LocalGuildSnapshot? coreGuild = null,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(baseView);
        ArgumentNullException.ThrowIfNull(extStore);
        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        return extStore.AdvanceAndSelect(
            baseView.Id,
            ts,
            rec => BuildGuildInfo110(baseView, grade, rec, reformState: 0),
            coreGuild);
    }

    /// <summary>构造带真实 contractEndsAt 的 110CN N1819（128B）帧（供核心生命周期/管理模块统一调用）。</summary>
    public static byte[] BuildHallFrame110FromStore(
        uint guildId,
        ushort sequence,
        Client110GuildStateStore extStore,
        LocalGuildSnapshot? coreGuild = null,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(extStore);
        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        byte[] body = extStore.AdvanceAndSelect(guildId, ts, BuildNpcInfoAll, coreGuild);
        return NoticeFrame(Client110GuildHallPackets.NpcInfoAllNoticeOpcode, body, sequence);
    }

    /// <summary>
    /// 若存在已到期的个人大厅制作产物（精炼时空石/变身药水），通过系统邮件安全发放给角色，
    /// 投递成功后才从待发队列移除。
    /// </summary>
    public static async ValueTask TryDeliverPendingCraftRewardsAsync(
        RouteContext context,
        Client110GuildStateStore extStore,
        uint guildId,
        ushort characterId,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        if (!context.Client110Bridge || guildId == 0 || characterId == 0)
            return;

        var snapshot = context.Session.Snapshot;
        if (snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } actor } account
            || actor.Id != characterId || actor.Gameplay.Guild?.Id != guildId)
            return;

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        var pending = extStore.Read(guildId, ts, rec =>
        {
            if (!rec.Members.TryGetValue(characterId, out var m) || m.PendingCraftRewards is not { Count: > 0 } list)
                return Array.Empty<Client110GuildPendingCraftReward>();
            return list.ToArray();
        });
        if (pending.Length == 0)
            return;

        var itemTemplates = Client110GuildRuntimeBridge.ItemTemplates;
        if (itemTemplates is null)
            return;

        uint createdUnix = (uint)Math.Max(0, ts.ToUnixTimeSeconds());
        LocalAccountSnapshot? latestAccount = null;
        var delivered = new List<Client110GuildPendingCraftReward>();
        foreach (var reward in pending)
        {
            if (reward.ItemId == 0 || reward.Count == 0)
            {
                delivered.Add(reward);
                continue;
            }
            try
            {
                Client110GuildRuntimeBridge.PrepareItems?.Invoke([reward.ItemId]);
                var template = itemTemplates.Get(reward.ItemId);
                if (template is null)
                    continue;
                uint stackLimit = Math.Max(1u, template.StackLimit);
                var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
                ulong remaining = reward.Count;
                while (remaining > 0)
                {
                    uint take = (uint)Math.Min(remaining, stackLimit);
                    attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(template, take, ts));
                    remaining -= take;
                }
                string key = FormattableString.Invariant($"guild-craft:{guildId}:{characterId}:{reward.BenefitId}:{reward.CompletedAt}");
                var draft = new LocalSystemMailDraft(
                    "公会大厅",
                    "公会大厅制作完成",
                    "您在公会大厅委托的制作已完成，请查收附件。",
                    Gold: 0,
                    attachments.ToImmutable());
                var effect = await context.Session.SubmitAsync(
                    new LocalSystemMailCommand(key, draft, createdUnix),
                    token);
                if (effect.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered, Account: { Selected: not null } deliveredAccount })
                {
                    latestAccount = deliveredAccount;
                    delivered.Add(reward);
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // 保留在待发队列中，下次进城/打开大厅重试
            }
        }

        if (delivered.Count > 0)
        {
            extStore.Mutate(guildId, ts, rec =>
            {
                if (rec.Members.TryGetValue(characterId, out var m) && m.PendingCraftRewards is { Count: > 0 } list)
                {
                    foreach (var d in delivered)
                        list.RemoveAll(x => x.BenefitId == d.BenefitId && x.CompletedAt == d.CompletedAt && x.ItemId == d.ItemId);
                }
                return true;
            });
            if (latestAccount is not null)
                await Client110AssetsSkillsModule.ProjectMailbox110Async(context, sequence, latestAccount, token);
            if (Client110GuildRuntimeBridge.SameMember(context.Session.Snapshot, context.Session))
            {
                await SendAnnouncementAsync(
                    context,
                    sequence,
                    FormattableString.Invariant($"公会大厅制作的 {delivered.Count} 份产物已发送至您的邮箱，请及时查收。"),
                    token);
            }
        }
    }

    /// <summary>
    /// 将公会硬币道具 (490011648) 直接发放到角色普通背包（背包满时自动回退系统邮件），
    /// 让客户端背包数量与公会面板左下角硬币显示实时同步。
    /// </summary>
    public static async ValueTask<bool> TryGrantGuildCoinsToBagAsync(
        RouteContext context,
        uint amount,
        string deliveryKey,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null,
        string sender = "公会",
        string subject = "公会硬币发放",
        string body = "您获得了公会硬币，请查收。")
    {
        if (!context.Client110Bridge || amount == 0 || string.IsNullOrWhiteSpace(deliveryKey))
            return false;

        var itemTemplates = Client110GuildRuntimeBridge.ItemTemplates;
        if (itemTemplates is null)
            return false;

        var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (priorAssets is null)
            return false;

        try
        {
            DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
            Client110GuildRuntimeBridge.PrepareItems?.Invoke([Client110GuildRules.GuildCoinItemId]);
            var template = itemTemplates.Get(Client110GuildRules.GuildCoinItemId);
            if (template is null)
                return false;

            uint stackLimit = Math.Max(1u, template.StackLimit);
            var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
            ulong remaining = amount;
            while (remaining > 0)
            {
                uint take = (uint)Math.Min(remaining, stackLimit);
                attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(template, take, ts));
                remaining -= take;
            }

            uint createdUnix = checked((uint)Math.Clamp(ts.ToUnixTimeSeconds(), 1, int.MaxValue));
            var draft = new LocalSystemMailDraft(sender, subject, body, Gold: 0, attachments.ToImmutable());
            var res = await context.Session.SubmitAsync(
                new LocalSystemMailCommand(deliveryKey, draft, createdUnix, PreferDirectBag: true),
                token);
            if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
            {
                await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(
                    context, sequence, priorAssets, deliveredOutcome, token);
                return true;
            }
            return false;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// 一次性迁移：将旧版本仅记录在扩展 JSON 的历史公会硬币补发为真实背包道具 490011648（幂等键防重）。
    /// </summary>
    public static async ValueTask TryMigrateLegacyGuildCoinsToBagAsync(
        RouteContext context,
        Client110GuildStateStore extStore,
        uint guildId,
        ushort characterId,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        if (!context.Client110Bridge || guildId == 0 || characterId == 0)
            return;
        if (context.Session.Snapshot.Get<LocalAssetsSnapshot>() is null)
            return;

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        var (needsMigration, legacyCoins) = extStore.Read(guildId, ts, rec =>
        {
            if (!rec.Members.TryGetValue(characterId, out var m) || m.BagCoinsMigrated)
                return (false, 0u);
            return (true, m.GuildCoin);
        });
        if (!needsMigration)
            return;

        if (legacyCoins == 0)
        {
            extStore.Mutate(guildId, ts, rec =>
            {
                if (rec.Members.TryGetValue(characterId, out var m))
                    m.BagCoinsMigrated = true;
                return true;
            });
            return;
        }

        string deliveryKey = FormattableString.Invariant($"guild-coin-migrate:{guildId}:{characterId}");
        bool ok = await TryGrantGuildCoinsToBagAsync(
            context,
            legacyCoins,
            deliveryKey,
            sequence,
            token,
            ts,
            sender: "公会",
            subject: "历史公会硬币补发",
            body: "已将您历史累计的公会硬币同步至背包，请查收。");
        if (ok)
        {
            extStore.Mutate(guildId, ts, rec =>
            {
                if (rec.Members.TryGetValue(characterId, out var m))
                    m.BagCoinsMigrated = true;
                return true;
            });
        }
    }

    private static uint CountGuildCoinsInBag(LocalAssetsSnapshot assets)
    {
        ulong sum = 0;
        foreach (var item in assets.Items)
        {
            if (item.Location == 0 && !item.Attributes.Locked && item.Template.TemplateId == Client110GuildRules.GuildCoinItemId)
                sum += item.Count;
        }
        return (uint)Math.Min(sum, uint.MaxValue);
    }

    /// <summary>
    /// 进城后同步 110CN 融合 N70、N1819(128B 含 contractEndTime)、N1821(1080B)、N1822(16B)、N1823(4B)。
    /// 不发 N1714（0x4a62540 会直接弹窗 Dialog 0x1ec“一周内累积的公会贡献度已换算为公会硬币发放”）。
    /// </summary>
    public static async ValueTask ProjectTownHallAsync(
        RouteContext context,
        LocalGuildSnapshot? coreGuild,
        Client110GuildStateStore extStore,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        if (!context.Client110Bridge)
            return;

        var initial = context.Session.Snapshot;
        if (!TryCaptureActorWithGuild(context, out _, out var actor, out var membership))
            return;

        uint guildId = coreGuild?.Id ?? membership.Id;
        if (guildId == 0 || guildId != membership.Id
            || coreGuild is not null && !coreGuild.Members.Any(m => m.Id == actor.Id))
            return;

        byte grade = ResolveMemberGrade(coreGuild, actor.Id, membership.Grade);
        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;

        HallSyncPayloads payloads = extStore.AdvanceAndSelect(
            guildId,
            ts,
            rec => BuildFullHallSyncLocked(rec, coreGuild, actor, membership, grade, ts, reformState: 0),
            coreGuild);

        await SendFullHallSyncAsync(context, initial, membership.Id, sequence, payloads, includeGradeNotice: false, grade, token);
        await TryMigrateLegacyGuildCoinsToBagAsync(context, extStore, membership.Id, actor.Id, sequence, token, ts);
        await TryDeliverPendingCraftRewardsAsync(context, extStore, membership.Id, actor.Id, sequence, token, ts);
    }

    /// <summary>
    /// 110CN 玩家通关副本后，按守护石等级上限发放公会经验、周贡献、公会资金、公会点与个人公会硬币，
    /// 记入 MileageHistory（上限 50 条）并静默推送 N70 刷新客户端 UI（不发 N1714，避免弹出周结算领硬币弹窗 Dialog 0x1ec）。
    /// </summary>
    public static async ValueTask AwardDungeonClearAsync(
        RouteContext context,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        uint dungeonId,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        if (!context.Client110Bridge)
            return;

        var initial = context.Session.Snapshot;
        if (!TryCaptureActorWithGuild(context, out var account, out var actor, out var membership))
            return;

        LocalGuildSnapshot? coreGuild = await TryReadCoreGuildAsync(guilds, account, token);
        if (!Client110GuildRuntimeBridge.SameMember(initial, context.Session)
            || guilds is not null && (coreGuild is null || coreGuild.Id != membership.Id
                || !coreGuild.Members.Any(m => m.Id == actor.Id)))
            return;
        byte grade = ResolveMemberGrade(coreGuild, actor.Id, membership.Grade);
        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        long unix = ts.ToUnixTimeSeconds();

        (byte[] n70Body, uint fundsGain, uint coinGain) = extStore.Mutate(
            membership.Id,
            ts,
            rec =>
            {
                var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, ts);
                byte guardianLevel = Client110GuildStateStore.GuardianLevel(rec);
                uint weeklyCap = Client110GuildRules.GetWeeklyContributionCap(guardianLevel);
                uint fundsCap = Client110GuildRules.GetPublicFundsCap(guardianLevel);
                uint coinCap = Client110GuildRules.GetGuildCoinCap(guardianLevel);

                const uint expGain = 5000u;
                const uint rawFundsGain = 500u;
                const uint pointsGain = 10u;
                const uint rawCoinGain = 30u;

                rec.Experience = unchecked(rec.Experience + expGain);
                uint actualWeekly = rec.WeeklyContribution < weeklyCap
                    ? Math.Min(expGain, weeklyCap - rec.WeeklyContribution)
                    : 0u;
                rec.WeeklyContribution += actualWeekly;

                member.WeeklyContribution = AddSaturated(member.WeeklyContribution, expGain);
                member.TotalContribution = AddSaturated(member.TotalContribution, expGain);

                uint actualFunds = rec.PublicFunds < fundsCap
                    ? Math.Min(rawFundsGain, fundsCap - rec.PublicFunds)
                    : 0u;
                rec.PublicFunds += actualFunds;

                rec.GuildPoints = AddSaturated(rec.GuildPoints, pointsGain);

                uint actualCoin = member.GuildCoin < coinCap
                    ? Math.Min(rawCoinGain, coinCap - member.GuildCoin)
                    : 0u;
                member.GuildCoin += actualCoin;

                AppendMileageHistory(
                    rec,
                    unix,
                    reasonType: 0,
                    actor.Name,
                    deltaPoints: (int)pointsGain,
                    deltaFunds: (int)actualFunds,
                    deltaExperience: (int)expGain);

                LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);
                byte[] n70 = BuildGuildInfo110(baseView, grade, rec, reformState: 0);
                return (n70, actualFunds, actualCoin);
            },
            coreGuild);

        await context.SendAsync(NoticeFrame(GuildInfoNoticeOpcode, n70Body, sequence), token);
        if (coinGain > 0)
        {
            string coinKey = FormattableString.Invariant($"guild-dungeon-coin:{membership.Id}:{actor.Id}:{dungeonId}:{unix}:{sequence}");
            await TryGrantGuildCoinsToBagAsync(context, coinGain, coinKey, sequence, token, ts);
        }
        await context.RecordResultAsync(
            "Client110GuildDungeonClearAward",
            FormattableString.Invariant($"guild={membership.Id}; dungeon={dungeonId}; actor={actor.Id}; funds=+{fundsGain}; coin=+{coinGain}"));
    }

    /// <summary>
    /// 供 /公会捐献 联动：按每 1000 金币 -> 10 公会资金 + 100 公会经验 + 1 公会硬币同步到 110CN 公会扩展状态并推送 N70（不发 N1714，避免弹出周结算领硬币弹窗 Dialog 0x1ec）。
    /// </summary>
    public static async ValueTask AwardChatDonationAsync(
        RouteContext context,
        Client110GuildStateStore extStore,
        uint guildId,
        uint goldAmount,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null,
        ILocalGuildStore? guilds = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        if (!context.Client110Bridge || guildId == 0 || goldAmount < 1000u)
            return;

        var snapshot = context.Session.Snapshot;
        if (!snapshot.Active)
            return;

        var account = snapshot.Get<LocalAccountSnapshot>();
        if (account is null || !LocalEntryRules.Owns(account, context.Session.Id) || account.Selected is not { } actor)
            return;

        var membership = actor.Gameplay.Guild;
        if (membership is null || membership.Id != guildId)
            return;
        LocalGuildSnapshot? coreGuild = await TryReadCoreGuildAsync(guilds, account, token);
        if (guilds is not null && !Client110GuildRuntimeBridge.SameMember(snapshot, context.Session))
            return;
        byte grade = ResolveMemberGrade(coreGuild, actor.Id, membership.Grade);
        uint units = goldAmount / 1000u;
        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        long unix = ts.ToUnixTimeSeconds();

        (byte[] n70Body, uint fundsGain, uint coinGain) = extStore.Mutate(
            guildId,
            ts,
            rec =>
            {
                var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, ts);
                byte guardianLevel = Client110GuildStateStore.GuardianLevel(rec);
                uint weeklyCap = Client110GuildRules.GetWeeklyContributionCap(guardianLevel);
                uint fundsCap = Client110GuildRules.GetPublicFundsCap(guardianLevel);
                uint coinCap = Client110GuildRules.GetGuildCoinCap(guardianLevel);

                ulong expGain = (ulong)units * 100ul;
                uint rawFundsGain = (uint)Math.Min((ulong)units * 10ul, uint.MaxValue);
                uint rawCoinGain = units;

                rec.Experience = unchecked(rec.Experience + expGain);
                uint actualWeekly = rec.WeeklyContribution < weeklyCap
                    ? (uint)Math.Min(expGain, weeklyCap - rec.WeeklyContribution)
                    : 0u;
                rec.WeeklyContribution += actualWeekly;

                uint memberExpDelta = (uint)Math.Min(expGain, uint.MaxValue);
                member.WeeklyContribution = AddSaturated(member.WeeklyContribution, memberExpDelta);
                member.TotalContribution = AddSaturated(member.TotalContribution, memberExpDelta);

                uint actualFunds = rec.PublicFunds < fundsCap
                    ? Math.Min(rawFundsGain, fundsCap - rec.PublicFunds)
                    : 0u;
                rec.PublicFunds += actualFunds;

                uint actualCoin = member.GuildCoin < coinCap
                    ? Math.Min(rawCoinGain, coinCap - member.GuildCoin)
                    : 0u;
                member.GuildCoin += actualCoin;

                rec.LegacyGoldFund = (uint)Math.Min((ulong)rec.LegacyGoldFund + goldAmount, int.MaxValue);

                AppendMileageHistory(
                    rec,
                    unix,
                    reasonType: 2,
                    actor.Name,
                    deltaPoints: 0,
                    deltaFunds: (int)actualFunds,
                    deltaExperience: (int)Math.Min(expGain, int.MaxValue));

                LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);
                byte[] n70 = BuildGuildInfo110(baseView, grade, rec, reformState: 0);
                return (n70, actualFunds, actualCoin);
            },
            coreGuild);

        await context.SendAsync(NoticeFrame(GuildInfoNoticeOpcode, n70Body, sequence), token);
        if (coinGain > 0)
        {
            string coinKey = FormattableString.Invariant($"guild-donate-coin:{guildId}:{actor.Id}:{goldAmount}:{unix}:{sequence}");
            await TryGrantGuildCoinsToBagAsync(context, coinGain, coinKey, sequence, token, ts);
        }
        await context.RecordResultAsync(
            "Client110GuildChatDonationAward",
            FormattableString.Invariant($"guild={guildId}; actor={actor.Id}; gold={goldAmount}; funds=+{fundsGain}; coin=+{coinGain}"));
    }

    private sealed class HallActionHandler(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            Client110GuildHallRequest req;
            try
            {
                req = Client110GuildHallPackets.ReadHallAction110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, Client110GuildHallPackets.HallActionFailed(0)), token);
                await SendAnnouncementAsync(context, packet.Sequence, "公会大厅请求格式有误，请重新打开面板后重试。", token);
                await context.RecordResultAsync("Client110GuildHallRejected", $"action=invalid; reason={ex.Message}");
                return new("Client110GuildHallRejected", ex.Message);
            }

            var initial = context.Session.Snapshot;
            if (!TryCaptureActorWithGuild(context, out var account, out var actor, out var membership))
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, Client110GuildHallPackets.HallActionResult(req.Action, 14)), token);
                await SendAnnouncementAsync(context, packet.Sequence, "当前角色尚未加入公会或状态未就绪。", token);
                await context.RecordResultAsync("Client110GuildHallRejected", $"action={req.Action}; reason=no_guild");
                return new("Client110GuildHallRejected", "no_guild");
            }

            if (context.NativeRequestIsNew == false)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence,
                    Client110GuildHallPackets.HallActionResult(req.Action, 14)), token);
                return new("Client110GuildHallRejected", "stale_request");
            }
            LocalGuildSnapshot? coreGuild = await TryReadCoreGuildAsync(guilds, account, token);
            if (!Client110GuildRuntimeBridge.SameMember(initial, context.Session)
                || guilds is not null && (coreGuild is null || coreGuild.Id != membership.Id
                    || !coreGuild.Members.Any(m => m.Id == actor.Id)))
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence,
                    Client110GuildHallPackets.HallActionResult(req.Action, 14)), token);
                return new("Client110GuildHallRejected", "membership_changed");
            }
            byte grade = ResolveMemberGrade(coreGuild, actor.Id, membership.Grade);
            DateTimeOffset now = clock();

            bool bagPaymentVerified = false;
            uint syncedBagCoins = 0;
            if (req.Action is 3 or 4
                && Client110GuildRules.BenefitSpecs.TryGetValue(req.Arg0, out var paySpec)
                && !paySpec.IsCommon
                && (paySpec.GuildCoinCost > 0 || paySpec.GoldCost > 0)
                && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } beforeAssets)
            {
                HallActionOutcome? precheckFailure = extStore.Read(
                    membership.Id,
                    now,
                    rec => ValidatePersonalBenefitPreconditionsLocked(rec, actor.Id, req, paySpec, now),
                    coreGuild);
                if (precheckFailure is not null)
                {
                    await context.SendAsync(
                        AckFrame(packet.Opcode, packet.Sequence, Client110GuildHallPackets.HallActionResult(precheckFailure.Action, precheckFailure.ErrorCode)),
                        token);
                    if (!string.IsNullOrWhiteSpace(precheckFailure.NoticeText)
                        && Client110GuildRuntimeBridge.SameMember(initial, context.Session))
                        await SendAnnouncementAsync(context, packet.Sequence, precheckFailure.NoticeText, token);
                    await context.RecordResultAsync(
                        "Client110GuildHallRejected",
                        FormattableString.Invariant($"guild={membership.Id}; actor={actor.Id}; action={req.Action}; npc={req.NpcId}; arg0={req.Arg0}; err={precheckFailure.ErrorCode}; reason={precheckFailure.Reason}"));
                    return new("Client110GuildHallRejected", precheckFailure.Reason);
                }

                var payEffect = await context.Session.SubmitAsync(
                    new LocalGuildHallPaymentCommand(paySpec.GuildCoinCost, paySpec.GoldCost),
                    token);
                if (payEffect.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } afterAssets })
                {
                    bagPaymentVerified = true;
                    syncedBagCoins = CountGuildCoinsInBag(afterAssets);
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(
                        context, packet.Sequence, beforeAssets, afterAssets, token);
                }
                else if (payEffect.Outcome is LocalAssetsOutcome failedAssets)
                {
                    string failReason = failedAssets.Reason ?? "insufficient_guild_coin";
                    uint errCode = req.Action == 4 ? 17u : 21u;
                    string failNotice = failReason == "insufficient_gold"
                        ? FormattableString.Invariant($"金币不足：购买需要 {paySpec.GoldCost:N0} 金币。")
                        : FormattableString.Invariant($"个人公会硬币不足：背包内需要至少 {paySpec.GuildCoinCost} 枚公会硬币。");
                    await context.SendAsync(
                        AckFrame(packet.Opcode, packet.Sequence, Client110GuildHallPackets.HallActionResult(req.Action, errCode)),
                        token);
                    if (Client110GuildRuntimeBridge.SameMember(initial, context.Session))
                        await SendAnnouncementAsync(context, packet.Sequence, failNotice, token);
                    await context.RecordResultAsync(
                        "Client110GuildHallRejected",
                        FormattableString.Invariant($"guild={membership.Id}; actor={actor.Id}; action={req.Action}; npc={req.NpcId}; arg0={req.Arg0}; err={errCode}; reason={failReason}"));
                    return new("Client110GuildHallRejected", failReason);
                }
            }

            HallActionOutcome outcome = extStore.Mutate(
                membership.Id,
                now,
                rec => ExecuteHallActionLocked(rec, coreGuild, actor, membership, grade, req, now, bagPaymentVerified, syncedBagCoins),
                coreGuild);

            await context.SendAsync(
                AckFrame(packet.Opcode, packet.Sequence, Client110GuildHallPackets.HallActionResult(outcome.Action, outcome.ErrorCode)),
                token);

            if (outcome.Notices.Count != 0)
            {
                var updates = outcome.Notices.Select(row => NoticeFrame(row.Opcode, row.Body, packet.Sequence)).ToArray();
                await Client110GuildManageModule.SendMemberFramesAsync(context, membership.Id, updates, token, initial);
            }

            if (outcome.Accepted && outcome.Action == 6
                && actor.Stats.Values.ContainsKey("hp_max")
                && Client110GuildRuntimeBridge.SameMember(initial, context.Session))
            {
                // 训练教官 Buff 激活槽位变更后立即重推 N2，使城镇面板四维/三速实时生效
                var refreshedView = LocalEntryModule.View(actor);
                var statFrames = new byte[][]
                {
                    NoticeFrame(2, LocalActorProjection.Mode0(context, refreshedView), packet.Sequence),
                    NoticeFrame(2, LocalActorProjection.Mode1(context, refreshedView), packet.Sequence)
                };
                await Client110GuildManageModule.SendMemberFramesAsync(context, membership.Id, statFrames, token, initial);
            }

            if (outcome.Accepted && outcome.Action is (3 or 4 or 5) &&
                Client110GuildRules.BenefitSpecs.TryGetValue(req.Arg0,out var benefit) && benefit.IsCommon)
                await NotifyCommonBenefitsAsync(context,extStore,membership.Id,coreGuild,now,packet.Sequence);

            if (!string.IsNullOrWhiteSpace(outcome.NoticeText)
                && Client110GuildRuntimeBridge.SameMember(initial, context.Session))
                await SendAnnouncementAsync(context, packet.Sequence, outcome.NoticeText, token);

            string status = outcome.Accepted ? "Client110GuildHallChanged" : "Client110GuildHallRejected";
            await context.RecordResultAsync(
                status,
                FormattableString.Invariant($"guild={membership.Id}; actor={actor.Id}; action={req.Action}; npc={req.NpcId}; arg0={req.Arg0}; err={outcome.ErrorCode}; reason={outcome.Reason}"));
            return new(status, outcome.Reason);
        }
    }

    private sealed class HallPopupHandler(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            var initial = context.Session.Snapshot;
            if (packet.Body.Length != 0)
            {
                await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalGuildPackets.Rejected()), token);
                return new("Client110GuildHallPopupRejected", "invalid_body_length");
            }

            await context.SendAsync(AckFrame(packet.Opcode, packet.Sequence, LocalGuildPackets.Accepted()), token);

            if (TryCaptureActorWithGuild(context, out var account, out var actor, out var membership))
            {
                LocalGuildSnapshot? coreGuild = await TryReadCoreGuildAsync(guilds, account, token);
                if (!Client110GuildRuntimeBridge.SameMember(initial, context.Session)
                    || guilds is not null && (coreGuild is null || coreGuild.Id != membership.Id
                        || !coreGuild.Members.Any(m => m.Id == actor.Id)))
                    return new("Client110GuildHallStale", "membership_changed");
                byte grade = ResolveMemberGrade(coreGuild, actor.Id, membership.Grade);
                DateTimeOffset now = DateTimeOffset.UtcNow;

                HallSyncPayloads payloads = extStore.AdvanceAndSelect(
                    membership.Id,
                    now,
                    rec => BuildFullHallSyncLocked(rec, coreGuild, actor, membership, grade, now, reformState: 0),
                    coreGuild);

                await SendFullHallSyncAsync(context, initial, membership.Id, packet.Sequence, payloads, includeGradeNotice: false, grade, token);
                await TryMigrateLegacyGuildCoinsToBagAsync(context, extStore, membership.Id, actor.Id, packet.Sequence, token, now);
                await TryDeliverPendingCraftRewardsAsync(context, extStore, membership.Id, actor.Id, packet.Sequence, token, now);
                await context.RecordResultAsync("Client110GuildHallPopup", $"guild={membership.Id}; actor={actor.Id}");
                return new("Client110GuildHallPopup");
            }

            await context.RecordResultAsync("Client110GuildHallPopup", "no_guild");
            return new("Client110GuildHallPopup", "no_guild");
        }
    }

    private sealed class GuildInfoRefreshHandler(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            var initial = context.Session.Snapshot;
            if (packet.Body.Length != 0 || !TryCaptureActorWithGuild(context, out var account, out var actor, out var membership))
                return await inner.HandleAsync(packet, context, token);

            LocalGuildSnapshot? coreGuild = await TryReadCoreGuildAsync(guilds, account, token);
            if (!Client110GuildRuntimeBridge.SameMember(initial, context.Session)
                || guilds is not null && (coreGuild is null || coreGuild.Id != membership.Id
                    || !coreGuild.Members.Any(m => m.Id == actor.Id)))
                return new("Client110GuildHallStale", "membership_changed");
            byte grade = ResolveMemberGrade(coreGuild, actor.Id, membership.Grade);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            HallSyncPayloads payloads = extStore.AdvanceAndSelect(
                membership.Id,
                now,
                rec => BuildFullHallSyncLocked(rec, coreGuild, actor, membership, grade, now, reformState: 0),
                coreGuild);

            await SendFullHallSyncAsync(context, initial, membership.Id, packet.Sequence, payloads, includeGradeNotice: true, grade, token);
            await TryDeliverPendingCraftRewardsAsync(context, extStore, membership.Id, actor.Id, packet.Sequence, token, now);
            await context.RecordResultAsync("Client110GuildInfoRefreshed", $"guild={membership.Id}; actor={actor.Id}; grade={grade}");
            return new("Client110GuildInfoRefreshed");
        }
    }

    private static HallActionOutcome? ValidatePersonalBenefitPreconditionsLocked(
        Client110GuildRecord rec,
        ushort actorId,
        Client110GuildHallRequest req,
        Client110GuildBenefitSpec spec,
        DateTimeOffset now)
    {
        long unix = now.ToUnixTimeSeconds();
        if (req.Action == 3)
        {
            if (req.NpcId != 0 && req.NpcId != spec.NpcId)
                return RejectAction(3, 10, "福利编号与目标大厅 NPC 不匹配。", "npc_benefit_mismatch");
            if (IsCraftBenefit(spec))
                return RejectAction(3, 10, "制作类项目请使用制作操作。", "craft_requires_action4");
            if (!rec.Npcs.TryGetValue(spec.NpcId, out var npc) || npc.Level < spec.RequiredNpcLevel)
                return RejectAction(3, 10, "对应大厅 NPC 等级不足，无法购买该项福利。", "npc_level_too_low");
            if (spec.Kind == "training buff" && spec.BenefitId is >= 5001u and <= 5016u
                && rec.Members.TryGetValue(actorId, out var existingMember)
                && existingMember.TrainerBuffStates[(int)(spec.BenefitId - 5001u)] >= 2)
                return RejectAction(3, 17, "已购买该项训练官 Buff，无需重复购买。", "trainer_buff_already_owned");
            return null;
        }
        if (req.Action == 4)
        {
            if (!IsCraftBenefit(spec))
                return RejectAction(4, 14, "未找到对应的公会大厅制作配方。", "unknown_craft_benefit");
            if (req.NpcId != 0 && req.NpcId != spec.NpcId)
                return RejectAction(4, 14, "制作配方与目标大厅 NPC 不匹配。", "npc_craft_mismatch");
            if (!rec.Npcs.TryGetValue(spec.NpcId, out var npc) || npc.Level < spec.RequiredNpcLevel)
                return RejectAction(4, 14, "对应大厅 NPC 等级不足，无法开始制作。", "npc_level_too_low");
            if (rec.Members.TryGetValue(actorId, out var existingMember)
                && HasActiveCraftForNpc(existingMember.IndividualBenefits, spec.NpcId, unix))
                return RejectAction(4, 23, "当前已存在进行中的个人制作任务。", "craft_already_in_progress");
            return null;
        }
        return null;
    }

    private static HallActionOutcome ExecuteHallActionLocked(
        Client110GuildRecord rec,
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        byte grade,
        Client110GuildHallRequest req,
        DateTimeOffset now,
        bool bagPaymentVerified = false,
        uint syncedBagCoins = 0)
    {
        var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, now);
        long unix = now.ToUnixTimeSeconds();

        return req.Action switch
        {
            1 => ExecuteUpgradeNpcLocked(rec, coreGuild, actor, membership, grade, req.NpcId, unix),
            2 => ExecuteContractNpcLocked(rec, coreGuild, actor, membership, grade, req.NpcId, req.Arg0, unix),
            3 => ExecutePurchaseBenefitLocked(rec, member, coreGuild, actor, membership, grade, req.NpcId, req.Arg0, unix, bagPaymentVerified, syncedBagCoins),
            4 => ExecuteCraftStartLocked(rec, member, coreGuild, actor, membership, grade, req.NpcId, req.Arg0, unix, bagPaymentVerified, syncedBagCoins),
            5 => ExecuteCraftCancelLocked(rec, member, grade, req.NpcId, req.Arg0),
            6 when req.NpcId is 0 or Client110GuildRules.TrainerNpcId
                => ExecuteTrainerSaveSlotsLocked(member, req.TrainerActiveIds, unix),
            6 => RejectAction(6, 14, "训练官配置与目标大厅 NPC 不匹配。", "npc_trainer_mismatch"),
            _ => RejectAction(req.Action, 14, "不支持的公会大厅操作。", "unsupported_action")
        };
    }

    private static HallActionOutcome ExecuteUpgradeNpcLocked(
        Client110GuildRecord rec,
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        byte grade,
        uint npcId,
        long unix)
    {
        if (!rec.Npcs.TryGetValue(npcId, out var npc))
            return RejectAction(1, 14, "目标公会大厅 NPC 不存在。", "unknown_npc");

        if (grade is not (1 or 2))
            return RejectAction(1, 14, "仅公会会长或副会长可以升级大厅 NPC。", "permission_denied");

        if (npc.UpgradeEndsAt > unix)
            return RejectAction(1, 18, "该大厅 NPC 正在升级中，请等待升级完成。", "upgrade_in_progress");

        var tier = Client110GuildRules.GetUpgradeTier(npcId, npc.Level);
        if (tier is null)
            return RejectAction(1, 14, "该大厅 NPC 已达到最高等级。", "max_level");

        byte guardianLevel = Client110GuildStateStore.GuardianLevel(rec);
        (byte curClass, byte curLevel) = Client110GuildRules.ComputeGuildClassAndLevel(guardianLevel, rec.Experience);
        if (curClass < tier.RequiredClass || (curClass == tier.RequiredClass && curLevel < tier.RequiredLevel))
        {
            string msg = FormattableString.Invariant(
                $"升级前置条件未满足，当前为{GuildClassName(curClass)}Lv.{curLevel}，需要{GuildClassName(tier.RequiredClass)}Lv.{tier.RequiredLevel}。");
            return RejectAction(1, 19, msg, "level_requirement_unmet");
        }

        if (rec.PublicFunds < tier.PublicFunds || rec.GuildCrystal < tier.GuildCrystal)
        {
            string msg = FormattableString.Invariant(
                $"公会资源不足：资金 {rec.PublicFunds}/{tier.PublicFunds}，纯粹的结晶体 {rec.GuildCrystal}/{tier.GuildCrystal}。");
            return RejectAction(1, 22, msg, "insufficient_resources");
        }

        long endsAt = checked(unix + tier.UpgradeSeconds);
        if (endsAt <= 0 || endsAt > uint.MaxValue)
            return RejectAction(1, 14, "升级截止时间超出协议范围。", "deadline_out_of_range");

        rec.PublicFunds -= tier.PublicFunds;
        rec.GuildCrystal -= tier.GuildCrystal;
        npc.UpgradeEndsAt = endsAt;

        AppendMileageHistory(rec, unix, reasonType: 3, actor.Name, deltaPoints: 0, deltaFunds: -(int)tier.PublicFunds, deltaExperience: 0);

        LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);
        var notices = new List<(ushort Opcode, byte[] Body)>(3)
        {
            (Client110GuildHallPackets.NpcInfoNoticeOpcode, Client110GuildHallPackets.NpcInfo(npc.NpcId, npc.Level, npc.UpgradeEndsAt, npc.ContractEndsAt)),
            (Client110GuildHallPackets.NpcInfoAllNoticeOpcode, BuildNpcInfoAll(rec)),
            (GuildInfoNoticeOpcode, BuildGuildInfo110(baseView, grade, rec, reformState: 4))
        };

        return new(true, 1, 0, null, "npc_upgrade_started", notices);
    }

    private static HallActionOutcome ExecuteContractNpcLocked(
        Client110GuildRecord rec,
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        byte grade,
        uint npcId,
        uint optionOrDays,
        long unix)
    {
        if (!Client110GuildRules.IsContractNpc(npcId) || !rec.Npcs.TryGetValue(npcId, out var npc))
            return RejectAction(2, 14, "该大厅 NPC 无需签订契约。", "not_contract_npc");

        if (grade is not (1 or 2))
            return RejectAction(2, 14, "仅公会会长或副会长可以续约契约 NPC。", "permission_denied");

        if (!Client110GuildRules.TryGetContractCost(npc.Level, optionOrDays, out uint days, out uint fundsCost))
            return RejectAction(2, 14, "无效的续约时长选项。", "invalid_contract_option");

        long baseTime = npc.ContractEndsAt > unix ? npc.ContractEndsAt : unix;
        long newEndsAt = checked(baseTime + days * 86400L);
        long maxEndsAt = checked(unix + Client110GuildRules.MaxContractDays * 86400L);
        if (newEndsAt > maxEndsAt)
            return RejectAction(2, 95, "契约累计时长不能超过 90 天上限。", "contract_limit_exceeded");

        if (rec.PublicFunds < fundsCost)
        {
            string msg = FormattableString.Invariant($"公会资金不足：现有 {rec.PublicFunds}，续约 {days} 天需要 {fundsCost}。");
            return RejectAction(2, 22, msg, "insufficient_funds");
        }

        rec.PublicFunds -= fundsCost;
        npc.ContractEndsAt = newEndsAt;

        AppendMileageHistory(rec, unix, reasonType: 3, actor.Name, deltaPoints: 0, deltaFunds: -(int)fundsCost, deltaExperience: 0);

        LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);
        var notices = new List<(ushort Opcode, byte[] Body)>(3)
        {
            (Client110GuildHallPackets.NpcInfoNoticeOpcode, Client110GuildHallPackets.NpcInfo(npc.NpcId, npc.Level, npc.UpgradeEndsAt, npc.ContractEndsAt)),
            (Client110GuildHallPackets.NpcInfoAllNoticeOpcode, BuildNpcInfoAll(rec)),
            (GuildInfoNoticeOpcode, BuildGuildInfo110(baseView, grade, rec, reformState: 0))
        };

        return new(true, 2, 0, null, $"contract_extended_{days}d", notices);
    }

    private static HallActionOutcome ExecutePurchaseBenefitLocked(
        Client110GuildRecord rec,
        Client110GuildMemberExtState member,
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        byte grade,
        uint requestedNpcId,
        uint benefitId,
        long unix,
        bool bagPaymentVerified = false,
        uint syncedBagCoins = 0)
    {
        if (!Client110GuildRules.BenefitSpecs.TryGetValue(benefitId, out var spec))
            return RejectAction(3, 10, "未找到对应的公会大厅福利配置。", "unknown_benefit");

        if (requestedNpcId != 0 && requestedNpcId != spec.NpcId)
            return RejectAction(3, 10, "福利编号与目标大厅 NPC 不匹配。", "npc_benefit_mismatch");

        if (IsCraftBenefit(spec))
            return RejectAction(3, 10, "制作类项目请使用制作操作。", "craft_requires_action4");

        if (!rec.Npcs.TryGetValue(spec.NpcId, out var npc) || npc.Level < spec.RequiredNpcLevel)
            return RejectAction(3, 10, "对应大厅 NPC 等级不足，无法购买该项福利。", "npc_level_too_low");

        // 分支 1：训练官 Buff (5001..5016)
        if (spec.Kind == "training buff" && benefitId is >= 5001u and <= 5016u)
        {
            int slot = (int)(benefitId - 5001u);
            if (member.TrainerBuffStates[slot] >= 2)
                return RejectAction(3, 17, "已购买该项训练官 Buff，无需重复购买。", "trainer_buff_already_owned");

            if (bagPaymentVerified)
            {
                member.GuildCoin = syncedBagCoins;
            }
            else
            {
                if (member.GuildCoin < spec.GuildCoinCost)
                {
                    string msg = FormattableString.Invariant($"个人公会硬币不足：现有 {member.GuildCoin}，购买需要 {spec.GuildCoinCost}。");
                    return RejectAction(3, 21, msg, "insufficient_guild_coin");
                }
                member.GuildCoin -= spec.GuildCoinCost;
            }
            member.TrainerBuffStates[slot] = 2; // 已购买未激活

            var trainerNotices = new List<(ushort Opcode, byte[] Body)>(1)
            {
                (Client110GuildHallPackets.TrainerBuffNoticeOpcode, Client110GuildHallPackets.TrainerBuffInfo(member.TrainerBuffStates))
            };
            return new(true, 3, 0, null, $"trainer_buff_purchased_{benefitId}", trainerNotices);
        }

        // 分支 1.5：常驻被动福利（守护石综合进图 Buff 1003..1023 / 守护精灵地下城经验 2002..2010）
        if (spec.Kind is "guild various buff" or "dungeon exp increase")
        {
            var passiveNotices = new List<(ushort Opcode, byte[] Body)>(2)
            {
                (Client110GuildHallPackets.NpcBenefitNoticeOpcode, Client110GuildHallPackets.BenefitInfo(spec.BenefitId, spec.DefaultCountOrValue, 0)),
                (Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, BuildBenefitInfoAll(rec, member))
            };
            return new(true, 3, 0, null, $"passive_benefit_synced_{benefitId}", passiveNotices);
        }

        // 分支 2：公共 / 个人 Buff（强化、锻造、徽章、增幅 3001..8008）
        long expireAt = spec.DurationMinutes > 0 ? checked(unix + spec.DurationMinutes * 60L) : 0L;
        if (spec.IsCommon)
        {
            if (grade is not (1 or 2))
                return RejectAction(3, 10, "仅公会会长或副会长可以开启公会公共福利。", "permission_denied");

            if (rec.PublicFunds < spec.PublicFundsCost)
            {
                string msg = FormattableString.Invariant($"公会资金不足：现有 {rec.PublicFunds}，开启需要 {spec.PublicFundsCost}。");
                return RejectAction(3, 21, msg, "insufficient_funds");
            }

            rec.PublicFunds -= spec.PublicFundsCost;
            UpsertBenefit(rec.CommonBenefits, spec.BenefitId, spec.DefaultCountOrValue, expireAt);
            AppendMileageHistory(rec, unix, reasonType: 3, actor.Name, deltaPoints: 0, deltaFunds: -(int)spec.PublicFundsCost, deltaExperience: 0);

            LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);
            var commonNotices = new List<(ushort Opcode, byte[] Body)>(3)
            {
                (Client110GuildHallPackets.NpcBenefitNoticeOpcode, Client110GuildHallPackets.BenefitInfo(spec.BenefitId, spec.DefaultCountOrValue, expireAt)),
                (Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, BuildBenefitInfoAll(rec, member)),
                (GuildInfoNoticeOpcode, BuildGuildInfo110(baseView, grade, rec, reformState: 0))
            };
            return new(true, 3, 0, null, $"common_benefit_activated_{benefitId}", commonNotices);
        }
        else
        {
            if (bagPaymentVerified)
            {
                member.GuildCoin = syncedBagCoins;
            }
            else
            {
                if (member.GuildCoin < spec.GuildCoinCost)
                {
                    string msg = FormattableString.Invariant($"个人公会硬币不足：现有 {member.GuildCoin}，购买需要 {spec.GuildCoinCost}。");
                    return RejectAction(3, 21, msg, "insufficient_guild_coin");
                }
                member.GuildCoin -= spec.GuildCoinCost;
            }
            UpsertBenefit(member.IndividualBenefits, spec.BenefitId, spec.DefaultCountOrValue, expireAt);

            var indivNotices = new List<(ushort Opcode, byte[] Body)>(2)
            {
                (Client110GuildHallPackets.NpcBenefitNoticeOpcode, Client110GuildHallPackets.BenefitInfo(spec.BenefitId, spec.DefaultCountOrValue, expireAt)),
                (Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, BuildBenefitInfoAll(rec, member))
            };
            return new(true, 3, 0, null, $"individual_benefit_activated_{benefitId}", indivNotices);
        }
    }

    private static HallActionOutcome ExecuteCraftStartLocked(
        Client110GuildRecord rec,
        Client110GuildMemberExtState member,
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        byte grade,
        uint requestedNpcId,
        uint benefitId,
        long unix,
        bool bagPaymentVerified = false,
        uint syncedBagCoins = 0)
    {
        if (!Client110GuildRules.BenefitSpecs.TryGetValue(benefitId, out var spec) || !IsCraftBenefit(spec))
            return RejectAction(4, 14, "未找到对应的公会大厅制作配方。", "unknown_craft_benefit");

        if (requestedNpcId != 0 && requestedNpcId != spec.NpcId)
            return RejectAction(4, 14, "制作配方与目标大厅 NPC 不匹配。", "npc_craft_mismatch");

        if (!rec.Npcs.TryGetValue(spec.NpcId, out var npc) || npc.Level < spec.RequiredNpcLevel)
            return RejectAction(4, 14, "对应大厅 NPC 等级不足，无法开始制作。", "npc_level_too_low");

        long expireAt = checked(unix + Math.Max(1u, spec.DurationMinutes) * 60L);

        if (spec.IsCommon)
        {
            if (grade is not (1 or 2))
                return RejectAction(4, 14, "仅公会会长或副会长可以启动公会公共制作。", "permission_denied");

            if (HasActiveCraftForNpc(rec.CommonBenefits, spec.NpcId, unix))
                return RejectAction(4, 23, "该大厅 NPC 当前已有进行中的制作任务。", "craft_already_in_progress");

            if (rec.PublicFunds < spec.PublicFundsCost)
            {
                string msg = FormattableString.Invariant($"公会资金不足：现有 {rec.PublicFunds}，制作需要 {spec.PublicFundsCost}。");
                return RejectAction(4, 17, msg, "insufficient_funds");
            }

            rec.PublicFunds -= spec.PublicFundsCost;
            UpsertBenefit(rec.CommonBenefits, spec.BenefitId, spec.DefaultCountOrValue, expireAt);
            AppendMileageHistory(rec, unix, reasonType: 3, actor.Name, deltaPoints: 0, deltaFunds: -(int)spec.PublicFundsCost, deltaExperience: 0);

            LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);
            var notices = new List<(ushort Opcode, byte[] Body)>(3)
            {
                (Client110GuildHallPackets.NpcBenefitNoticeOpcode, Client110GuildHallPackets.BenefitInfo(spec.BenefitId, spec.DefaultCountOrValue, expireAt)),
                (Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, BuildBenefitInfoAll(rec, member)),
                (GuildInfoNoticeOpcode, BuildGuildInfo110(baseView, grade, rec, reformState: 0))
            };
            return new(true, 4, 0, null, $"common_craft_started_{benefitId}", notices);
        }
        else
        {
            if (HasActiveCraftForNpc(member.IndividualBenefits, spec.NpcId, unix))
                return RejectAction(4, 23, "当前已存在进行中的个人制作任务。", "craft_already_in_progress");

            if (bagPaymentVerified)
            {
                member.GuildCoin = syncedBagCoins;
            }
            else
            {
                if (member.GuildCoin < spec.GuildCoinCost)
                {
                    string msg = FormattableString.Invariant($"个人公会硬币不足：现有 {member.GuildCoin}，制作需要 {spec.GuildCoinCost}。");
                    return RejectAction(4, 17, msg, "insufficient_guild_coin");
                }
                member.GuildCoin -= spec.GuildCoinCost;
            }
            UpsertBenefit(member.IndividualBenefits, spec.BenefitId, spec.DefaultCountOrValue, expireAt);

            var notices = new List<(ushort Opcode, byte[] Body)>(2)
            {
                (Client110GuildHallPackets.NpcBenefitNoticeOpcode, Client110GuildHallPackets.BenefitInfo(spec.BenefitId, spec.DefaultCountOrValue, expireAt)),
                (Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, BuildBenefitInfoAll(rec, member))
            };
            string craftTip = spec.OutputItemId > 0 && spec.OutputCount > 0
                ? FormattableString.Invariant($"已开始制作，预计 {Math.Max(1u, spec.DurationMinutes)} 分钟后完成，届时产物将自动发送至您的邮箱。")
                : "已开始制作。";
            return new(true, 4, 0, craftTip, $"individual_craft_started_{benefitId}", notices);
        }
    }

    private static HallActionOutcome ExecuteCraftCancelLocked(
        Client110GuildRecord rec,
        Client110GuildMemberExtState member,
        byte grade,
        uint requestedNpcId,
        uint benefitId)
    {
        if (!Client110GuildRules.BenefitSpecs.TryGetValue(benefitId, out var spec) || !IsCraftBenefit(spec))
            return RejectAction(5, 14, "未找到对应的制作项目。", "unknown_craft_benefit");

        if (requestedNpcId != 0 && requestedNpcId != spec.NpcId)
            return RejectAction(5, 14, "制作配方与目标大厅 NPC 不匹配。", "npc_craft_mismatch");

        List<uint> removedIds;
        if (spec.IsCommon)
        {
            if (grade is not (1 or 2))
                return RejectAction(5, 14, "仅公会会长或副会长可以取消公会公共制作。", "permission_denied");
            removedIds = RemoveMatchingCraftEntries(rec.CommonBenefits, spec);
        }
        else
        {
            removedIds = RemoveMatchingCraftEntries(member.IndividualBenefits, spec);
        }

        if (removedIds.Count == 0)
            return RejectAction(5, 14, "当前没有正在进行的该项制作任务。", "craft_not_active");

        var notices = new List<(ushort Opcode, byte[] Body)>(removedIds.Count + 1);
        for (int i = 0; i < removedIds.Count; i++)
            notices.Add((Client110GuildHallPackets.NpcBenefitNoticeOpcode, Client110GuildHallPackets.BenefitInfo(removedIds[i], 0, 0)));
        notices.Add((Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, BuildBenefitInfoAll(rec, member)));
        return new(true, 5, 0, null, $"craft_cancelled_{benefitId}", notices);
    }

    private static HallActionOutcome ExecuteTrainerSaveSlotsLocked(
        Client110GuildMemberExtState member,
        uint[] requestedActiveIds,
        long unix)
    {
        var activeSet = new HashSet<uint>(Client110GuildRules.MaxTrainerActiveBuffs);
        foreach (uint id in requestedActiveIds)
        {
            if (id == 0)
                continue;
            if (id is < 5001u or > 5016u)
                return RejectAction(6, 14, "训练官 Buff 槽位编号无效。", "invalid_trainer_buff_id");

            int slot = (int)(id - 5001u);
            if (member.TrainerBuffStates[slot] is not (2 or 3))
                return RejectAction(6, 14, "包含尚未购买的训练官 Buff，无法保存。", "trainer_buff_not_owned");

            activeSet.Add(id);
            if (activeSet.Count > Client110GuildRules.MaxTrainerActiveBuffs)
                return RejectAction(6, 14, "最多只能同时激活 12 项训练官 Buff。", "trainer_buff_limit_exceeded");
        }

        bool changed = false;
        for (int i = 0; i < 16; i++)
            changed |= (member.TrainerBuffStates[i] == 3) != activeSet.Contains((uint)(5001 + i));
        if (changed && member.LastTrainerSwitchAt > 0
            && unix - member.LastTrainerSwitchAt < Client110GuildRules.TrainerSwitchCooldownSeconds)
            return RejectAction(6, 14, "训练官 Buff 切换仍在冷却中。", "trainer_switch_cooldown");

        for (int i = 0; i < 16; i++)
        {
            if (member.TrainerBuffStates[i] is 2 or 3)
            {
                uint id = (uint)(5001 + i);
                member.TrainerBuffStates[i] = activeSet.Contains(id) ? (byte)3 : (byte)2;
            }
        }

        if (changed) member.LastTrainerSwitchAt = unix;

        var notices = new List<(ushort Opcode, byte[] Body)>(1)
        {
            (Client110GuildHallPackets.TrainerBuffNoticeOpcode, Client110GuildHallPackets.TrainerBuffInfo(member.TrainerBuffStates))
        };
        return new(true, 6, 0, null, $"trainer_slots_saved_{activeSet.Count}", notices);
    }

    private static HallSyncPayloads BuildFullHallSyncLocked(
        Client110GuildRecord rec,
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        byte grade,
        DateTimeOffset now,
        byte reformState)
    {
        var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, now);
        LocalGuildView baseView = ResolveBaseGuildView(coreGuild, actor, membership, rec);

        return new HallSyncPayloads(
            GuildInfo: BuildGuildInfo110(baseView, grade, rec, reformState),
            NpcInfoAll: BuildNpcInfoAll(rec),
            BenefitInfoAll: BuildBenefitInfoAll(rec, member),
            TrainerBuff: Client110GuildHallPackets.TrainerBuffInfo(member.TrainerBuffStates),
            WaitContrib: Client110GuildHallPackets.WaitContribInfo(member.WaitContribution));
    }

    private static ValueTask SendFullHallSyncAsync(
        RouteContext context,
        SessionSnapshot initial,
        uint guildId,
        ushort sequence,
        HallSyncPayloads payloads,
        bool includeGradeNotice,
        byte grade,
        CancellationToken token)
    {
        var frames = new List<byte[]>(6) { NoticeFrame(GuildInfoNoticeOpcode, payloads.GuildInfo, sequence) };
        if (includeGradeNotice)
            frames.Add(NoticeFrame(GuildGradeNoticeOpcode, [grade], sequence));
        frames.Add(NoticeFrame(Client110GuildHallPackets.NpcInfoAllNoticeOpcode, payloads.NpcInfoAll, sequence));
        frames.Add(NoticeFrame(Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, payloads.BenefitInfoAll, sequence));
        frames.Add(NoticeFrame(Client110GuildHallPackets.TrainerBuffNoticeOpcode, payloads.TrainerBuff, sequence));
        frames.Add(NoticeFrame(Client110GuildHallPackets.WaitContribNoticeOpcode, payloads.WaitContrib, sequence));
        return Client110GuildManageModule.SendMemberFramesAsync(context, guildId, frames, token, initial);
    }

    private static byte[] BuildNpcInfoAll(Client110GuildRecord rec)
    {
        var rows = new (uint NpcId, byte Level, long UpgradeEndsAt, long ContractEndsAt)[Client110GuildHallPackets.HallNpcCount];
        for (int i = 0; i < Client110GuildRules.AllHallNpcIds.Length; i++)
        {
            uint npcId = Client110GuildRules.AllHallNpcIds[i];
            if (rec.Npcs.TryGetValue(npcId, out var state))
                rows[i] = (npcId, state.Level, state.UpgradeEndsAt, state.ContractEndsAt);
            else
                rows[i] = (npcId, 1, 0, 0);
        }

        return Client110GuildHallPackets.NpcInfoAll(rows);
    }

    private static async ValueTask NotifyCommonBenefitsAsync(RouteContext source,Client110GuildStateStore store,
        uint guildId,LocalGuildSnapshot? guild,DateTimeOffset now,ushort sequence)
    {
        var targets=Client110GuildManageModule.CollectOnlineGuildPeers(source,guildId,includeSelf:false)
            .Select(pair=>pair.Peer).Where(peer=>peer.Client110Bridge)
            .Select(peer=>(Peer:peer,Snapshot:peer.Session.Snapshot))
            .Select(pair=>(pair.Peer,pair.Snapshot,Character:pair.Snapshot.Get<LocalAccountSnapshot>()?.Selected))
            .Where(pair=>pair.Character?.Gameplay.Guild?.Id==guildId).ToArray();
        if(targets.Length==0)return;
        // 一次读取已提交的公共福利，每名收件人只带上自己的个人福利。
        var frames=store.Mutate(guildId,now,rec=>targets.Select(pair=>
        {
            var member=Client110GuildStateStore.EnsureMember(rec,pair.Character!.Id,pair.Character.Name,now);
            return NoticeFrame(Client110GuildHallPackets.NpcBenefitAllNoticeOpcode,BuildBenefitInfoAll(rec,member),sequence);
        }).ToArray(),guild,persist:false);
        for(int i=0;i<targets.Length;i++)
        {
            var (peer,snapshot,_)=targets[i];
            await Client110GuildManageModule.SendMemberFramesAsync(peer, guildId, [frames[i]], CancellationToken.None, snapshot);
        }
    }

    /// <summary>
    /// 进图前同步最新的 N1821（含守护石常驻进图 Buff 1003..1023、守护精灵经验 2002..2010 与限时福利）
    /// 和 N1822（16 槽位训练官实战 Buff），确保客户端在 N28 建图前拿到完整公会进图 Buff 状态。
    /// </summary>
    public static async ValueTask ProjectDungeonGuildBuffsAsync(
        RouteContext context,
        LocalCharacter actor,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        if (!context.Client110Bridge
            || actor.Gameplay.Guild is not { Id: > 0 } guild
            || Client110GuildRuntimeBridge.GuildExtStore is not { } extStore)
            return;

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        (byte[] n1821Body, byte[] n1822Body) = extStore.AdvanceAndSelect(
            guild.Id,
            ts,
            rec =>
            {
                var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, ts);
                return (
                    BuildBenefitInfoAll(rec, member),
                    Client110GuildHallPackets.TrainerBuffInfo(member.TrainerBuffStates));
            });

        await context.SendAsync(NoticeFrame(Client110GuildHallPackets.NpcBenefitAllNoticeOpcode, n1821Body, sequence), token);
        await context.SendAsync(NoticeFrame(Client110GuildHallPackets.TrainerBuffNoticeOpcode, n1822Body, sequence), token);
    }

    private static byte[] BuildBenefitInfoAll(Client110GuildRecord rec, Client110GuildMemberExtState member)
    {
        var common = new List<(uint BenefitId, short CountOrValue, long ExpireAt)>(rec.CommonBenefits.Count + 1);
        uint passiveGuardianBuffId = Client110GuildRules.GuardianVariousBuffBenefitId(Client110GuildStateStore.GuardianLevel(rec));
        bool hasGuardianBuff = false;
        for (int i = 0; i < rec.CommonBenefits.Count; i++)
        {
            var e = rec.CommonBenefits[i];
            if (e.BenefitId == passiveGuardianBuffId)
                hasGuardianBuff = true;
            common.Add((e.BenefitId, e.CountOrValue, e.ExpireAt));
        }
        if (!hasGuardianBuff)
            common.Add((passiveGuardianBuffId, 1, 0));

        var individual = new List<(uint BenefitId, short CountOrValue, long ExpireAt)>(member.IndividualBenefits.Count + 1);
        uint passiveSpriteExpId = Client110GuildRules.SpriteDungeonExpBenefitId(Client110GuildStateStore.SpriteLevel(rec));
        bool hasSpriteExp = false;
        for (int i = 0; i < member.IndividualBenefits.Count; i++)
        {
            var e = member.IndividualBenefits[i];
            if (e.BenefitId == passiveSpriteExpId)
                hasSpriteExp = true;
            individual.Add((e.BenefitId, e.CountOrValue, e.ExpireAt));
        }
        if (!hasSpriteExp)
            individual.Add((passiveSpriteExpId, Client110GuildRules.GuildDungeonExpBonusPercent, 0));

        return Client110GuildHallPackets.BenefitInfoAll(common, individual);
    }

    private static LocalGuildView ResolveBaseGuildView(
        LocalGuildSnapshot? coreGuild,
        LocalCharacter actor,
        LocalGuildMembership membership,
        Client110GuildRecord rec)
    {
        if (coreGuild is not null && coreGuild.Id == membership.Id)
            return LocalGuildModule.InfoView(coreGuild);

        string name = !string.IsNullOrEmpty(rec.NameOverride)
            ? rec.NameOverride
            : !string.IsNullOrEmpty(rec.CachedName)
                ? rec.CachedName
                : membership.Name;
        uint mark = rec.Mark32 != 0 ? rec.Mark32 : (membership.Mark != 0 ? membership.Mark : 1u);
        var selfMember = new LocalGuildMemberView(
            actor.Id,
            actor.Name,
            actor.Job,
            actor.Gameplay.Progression.GrowType,
            actor.Level,
            membership.Grade,
            0);

        return new LocalGuildView(membership.Id, name, mark, [selfMember])
        {
            LegacyFund = rec.LegacyGoldFund,
            MasterName = rec.CachedMasterName,
            Created = rec.CachedCreatedAt
        };
    }

    private static bool TryCaptureActorWithGuild(
        RouteContext context,
        out LocalAccountSnapshot account,
        out LocalCharacter actor,
        out LocalGuildMembership membership)
    {
        account = null!;
        actor = null!;
        membership = null!;

        var snapshot = context.Session.Snapshot;
        if (!snapshot.Active)
            return false;

        var acc = snapshot.Get<LocalAccountSnapshot>();
        if (acc is null || !LocalEntryRules.Owns(acc, context.Session.Id) || acc.Selected is not { } selected)
            return false;

        if (selected.Gameplay.Guild is not { } guild || guild.Id == 0)
            return false;

        account = acc;
        actor = selected;
        membership = guild;
        return true;
    }

    private static async ValueTask<LocalGuildSnapshot?> TryReadCoreGuildAsync(
        ILocalGuildStore? guilds,
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        if (guilds is null)
            return null;

        try
        {
            return await guilds.ReadGuildAsync(account, token);
        }
        catch (Exception ex) when (ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException)
        {
            return null;
        }
    }

    private static byte ResolveMemberGrade(LocalGuildSnapshot? coreGuild, ushort characterId, byte fallbackGrade)
    {
        if (coreGuild is not null)
        {
            var found = coreGuild.Members.FirstOrDefault(m => m.Id == characterId);
            if (found is not null)
                return found.Grade;
        }

        return fallbackGrade;
    }

    private static bool IsCraftBenefit(Client110GuildBenefitSpec spec)
        => spec.Kind is "pure will crystal craft" or "purified teranium craft" or "crafting item";

    private static bool IsTieredNpcCraft(Client110GuildBenefitSpec spec)
        => spec.Kind is "pure will crystal craft" or "purified teranium craft";

    private static List<uint> RemoveMatchingCraftEntries(List<Client110GuildBenefitEntry> entries, Client110GuildBenefitSpec spec)
    {
        var removedIds = new List<uint>(1);
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].BenefitId == spec.BenefitId)
            {
                removedIds.Add(entries[i].BenefitId);
                entries.RemoveAt(i);
            }
        }

        // 守护石(1004/1009/1014/1019/1024)与守护精灵(2001/2003/2005/2007/2009)在制作期间升级后，
        // 客户端界面会按当前 NPC 等级对应的配方 ID 发送取消请求，需兼容取消同 NPC 同类旧等级制作任务。
        if (removedIds.Count == 0 && IsTieredNpcCraft(spec))
        {
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                uint activeId = entries[i].BenefitId;
                if (Client110GuildRules.BenefitSpecs.TryGetValue(activeId, out var activeSpec)
                    && activeSpec.NpcId == spec.NpcId
                    && activeSpec.Kind == spec.Kind)
                {
                    removedIds.Add(activeId);
                    entries.RemoveAt(i);
                }
            }
        }

        return removedIds;
    }

    private static bool HasActiveCraftForNpc(List<Client110GuildBenefitEntry> entries, uint npcId, long unix)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.ExpireAt > unix
                && Client110GuildRules.BenefitSpecs.TryGetValue(entry.BenefitId, out var spec)
                && spec.NpcId == npcId
                && IsCraftBenefit(spec))
            {
                return true;
            }
        }

        return false;
    }

    private static void UpsertBenefit(
        List<Client110GuildBenefitEntry> list,
        uint benefitId,
        short countOrValue,
        long expireAt)
    {
        list.RemoveAll(e => e.BenefitId == benefitId);
        list.Add(new Client110GuildBenefitEntry
        {
            BenefitId = benefitId,
            CountOrValue = countOrValue,
            ExpireAt = expireAt
        });
    }

    private static void AppendMileageHistory(
        Client110GuildRecord rec,
        long unix,
        byte reasonType,
        string characterName,
        int deltaPoints,
        int deltaFunds,
        int deltaExperience)
    {
        rec.MileageHistory.Add(new Client110GuildMileageHistoryRow
        {
            Timestamp = unix,
            ReasonType = reasonType,
            CharacterName = characterName,
            DeltaPoints = deltaPoints,
            DeltaFunds = deltaFunds,
            DeltaExperience = deltaExperience
        });

        int overflow = rec.MileageHistory.Count - Client110GuildRules.MaxMileageHistoryCount;
        if (overflow > 0)
            rec.MileageHistory.RemoveRange(0, overflow);
    }

    private static uint AddSaturated(uint current, uint delta)
        => current > uint.MaxValue - delta ? uint.MaxValue : current + delta;

    private static string GuildClassName(byte guildClass) => guildClass switch
    {
        0 => "初级公会",
        1 => "中级公会",
        2 => "高级公会",
        3 => "守护之翼",
        4 => "征服之翼",
        _ => "公会"
    };

    private static HallActionOutcome RejectAction(uint action, uint errorCode, string noticeText, string reason)
        => new(false, action, errorCode, noticeText, reason, []);

    private static byte[] AckFrame(ushort opcode, ushort sequence, ReadOnlySpan<byte> body)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.RequestClass, opcode, sequence, body);

    private static byte[] NoticeFrame(ushort opcode, ReadOnlySpan<byte> body, ushort sequence)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, opcode, sequence, body);

    private static ValueTask SendAnnouncementAsync(
        RouteContext context,
        ushort sequence,
        string text,
        CancellationToken token)
        => context.SendAsync(NoticeFrame(LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(text), sequence), token);
}
