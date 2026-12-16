using System.Globalization;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 公会 P0/P1/P2 全套路由与跨模块事件钩子统一接线器（仅作用于 110CN 桥接，100 级零侵入）。
/// </summary>
internal static class Client110GuildRuntimeBridge
{
    public static void Apply(
        RouteTableBuilder builder,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(extStore);

        // 1. P1 管理/外观/签到/推荐/历史 11 条新路由
        builder.AddRangeUnique(Client110GuildManageModule.Routes(extStore, guilds), "Client110GuildManage");

        // 2. P2 排名/红包/规格活动路由（1499 位于 LocalClientReportModule，需用 Wrap 避免重复键）
        IFrameHandler? rankingSearch1499 = null;
        var socialRoutes = new List<KeyValuePair<RouteKey, IFrameHandler>>();
        foreach (var route in Client110GuildSocialExtModule.Routes(extStore, guilds))
        {
            if (route.Key.Opcode == Client110GuildSocialExtPackets.SearchGuildRankingOpcode)
                rankingSearch1499 = route.Value;
            else
                socialRoutes.Add(route);
        }
        builder.AddRangeUnique(socialRoutes, "Client110GuildSocialExt");
        if (rankingSearch1499 is not null)
        {
            var key1499 = RouteTableBuilder.GameKey(Client110GuildSocialExtPackets.SearchGuildRankingOpcode);
            if (builder.Contains(key1499))
                builder.Wrap(key1499, inner => new Bridge110PreferHandler(rankingSearch1499, inner));
            else
                builder.AddRangeUnique([new KeyValuePair<RouteKey, IFrameHandler>(key1499, rankingSearch1499)], "Client110GuildRanking1499");
        }

        // 3. P0 大厅 8 NPC / 弹窗 / 刷新包装（100 级透传 inner）
        WrapIfPresent(builder, Client110GuildHallPackets.HallActionOpcode, inner => Client110GuildHallModule.WrapHallAction(inner, extStore, guilds));
        WrapIfPresent(builder, Client110GuildHallPackets.HallPopupOpcode, inner => Client110GuildHallModule.WrapHallPopup(inner, extStore, guilds));
        WrapIfPresent(builder, 36, inner => new EnterGuildHallHandler(inner,extStore,guilds));
        WrapIfPresent(builder, 339, inner => Client110GuildHallModule.WrapGuildInfoRefresh(inner, extStore, guilds));

        // 4. 公会仓库存/取历史记账钩子（C247=存入, C248=取出）
        WrapIfPresent(builder, 247, inner => new CargoHistoryWrapHandler(inner, extStore, action: 0));
        WrapIfPresent(builder, 248, inner => new CargoHistoryWrapHandler(inner, extStore, action: 1));

        // 5. 110CN 副本通关自动产出公会经验/资金/硬币/贡献钩子（C46）
        WrapIfPresent(builder, 46, inner => new DungeonClearGuildAwardHandler(inner, extStore, guilds));

        // 6. 110CN 聊天记录（N2081 回放）、/公会捐献扩展同步、/抢红包命令钩子（C17）
        WrapIfPresent(builder, Client110SocialPackets.ChatOpcode, inner => new GuildChatHookHandler(inner, extStore));

        // 7. 退回选角(C7) / 退出游戏(C3) 向同公会成员广播 N64 下线
        WrapIfPresent(builder, 7, inner => new OfflineBroadcastWrapHandler(inner, extStore));
        WrapIfPresent(builder, 3, inner => new OfflineBroadcastWrapHandler(inner, extStore));
    }

    private sealed class EnterGuildHallHandler(IFrameHandler inner,Client110GuildStateStore store,ILocalGuildStore? guilds) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(context.Client110Bridge && result.Outcome=="LocalEntryTownAreaChanged" &&
               context.Session.Snapshot.Get<LocalAccountSnapshot>() is
                   { Phase:LocalEntryPhase.TownReady, Selected:{Town:8,Gameplay.Guild:not null} } account)
            {
                var guild=guilds==null?null:await guilds.ReadGuildAsync(account,token);
                await Client110GuildHallModule.ProjectTownHallAsync(context,guild,store,packet.Sequence,token);
            }
            return result;
        }
    }

    private static void WrapIfPresent(RouteTableBuilder builder, ushort opcode, Func<IFrameHandler, IFrameHandler> wrapper)
    {
        var key = RouteTableBuilder.GameKey(opcode);
        if (builder.Contains(key))
            builder.Wrap(key, wrapper);
    }

    private sealed class Bridge110PreferHandler(IFrameHandler bridge110, IFrameHandler fallback) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => context.Client110Bridge
                ? bridge110.HandleAsync(packet, context, token)
                : fallback.HandleAsync(packet, context, token);
    }

    private sealed class CargoHistoryWrapHandler(IFrameHandler inner, Client110GuildStateStore extStore, byte action) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || !result.Outcome.Contains("Changed", StringComparison.Ordinal))
                return result;

            var selected = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            uint guildId = selected?.Gameplay.Guild?.Id ?? 0u;
            if (guildId == 0 || selected is null)
                return result;

            try
            {
                var req = LocalGuildCargoPackets.Read(packet.Opcode, packet.Body);
                Client110GuildManageModule.RecordCargoHistory(extStore, guildId, action, selected.Name, req.TemplateId, Math.Max(1u, req.Count));
            }
            catch
            {
                // 日志记录失败绝不阻断仓库业务结果
            }
            return result;
        }
    }

    private sealed class DungeonClearGuildAwardHandler(
        IFrameHandler inner,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds) : IFrameHandler
    {
        private readonly HashSet<Guid> _awardedRuns = [];
        private readonly object _gate = new();

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            Guid runId = beforeRun?.RunId ?? Guid.Empty;
            uint dungeonId = beforeRun?.Definition?.Id ?? 0u;

            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || dungeonId == 0 || runId == Guid.Empty)
                return result;

            if (result.Outcome.Contains("Rejected", StringComparison.OrdinalIgnoreCase)
                || result.Outcome.Contains("Failed", StringComparison.OrdinalIgnoreCase)
                || result.Outcome.Contains("Ignored", StringComparison.OrdinalIgnoreCase))
                return result;

            if (context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Guild is null)
                return result;

            bool firstForRun;
            lock (_gate)
            {
                if (_awardedRuns.Count > 4096) _awardedRuns.Clear();
                firstForRun = _awardedRuns.Add(runId);
            }
            if (!firstForRun)
                return result;

            try
            {
                await Client110GuildHallModule.AwardDungeonClearAsync(context, extStore, guilds, dungeonId, packet.Sequence, token);
            }
            catch
            {
                // 附加工会奖励异常不影响副本主结算
            }
            return result;
        }
    }

    private sealed class GuildChatHookHandler(IFrameHandler inner, Client110GuildStateStore extStore) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            LocalChatRequest? parsed = null;
            try
            {
                parsed = LocalChatPackets.Read(packet.Body);
            }
            catch
            {
                // 交给内层处理
            }

            if (parsed is not null)
            {
                string trimmed = parsed.Text.Trim();
                if (trimmed.Equals("/抢红包", StringComparison.Ordinal) || trimmed.StartsWith("/抢红包 ", StringComparison.Ordinal))
                {
                    uint? targetId = null;
                    if (trimmed.Length > 4 && uint.TryParse(trimmed[4..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id > 0)
                        targetId = id;
                    await context.SendAsync(
                        PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, Client110SocialPackets.ChatOpcode, packet.Sequence, [1]),
                        token);
                    var take = await Client110GuildSocialExtModule.TryTakeLatestHongbaoAsync(context, extStore, packet.Sequence, token, targetHongbaoId: targetId);
                    return new("Client110GuildHongbaoCommand", take.Message);
                }
            }

            var result = await inner.HandleAsync(packet, context, token);
            if (parsed is null)
                return result;

            var selected = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            uint guildId = selected?.Gameplay.Guild?.Id ?? 0u;
            if (guildId == 0 || selected is null)
                return result;

            // 1. 聊天 /公会捐献 成功后同步追加 110CN 公会资金/经验/硬币
            if (parsed.Text.StartsWith("/公会捐献 ", StringComparison.Ordinal)
                && result.Outcome.Contains("Changed", StringComparison.Ordinal)
                && uint.TryParse(parsed.Text["/公会捐献 ".Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint goldAmount)
                && goldAmount > 0)
            {
                try
                {
                    await Client110GuildHallModule.AwardChatDonationAsync(context, extStore, guildId, goldAmount, packet.Sequence, token);
                }
                catch
                {
                }
                return result;
            }

            // 2. 公会频道聊天（Kind == 3）记录至 N2081 历史队列（环形保留 20 条）
            if (parsed.Kind == 3 && !string.IsNullOrWhiteSpace(parsed.Text) && !parsed.Text.StartsWith("/", StringComparison.Ordinal))
            {
                Client110GuildManageModule.RecordGuildChat(extStore, guildId, selected.Id, selected.Name, selected.Job, parsed.Text);
            }
            return result;
        }
    }

    private sealed class OfflineBroadcastWrapHandler(IFrameHandler inner, Client110GuildStateStore extStore) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeSelected = context.Client110Bridge
                ? context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                : null;
            uint guildId = beforeSelected?.Gameplay.Guild?.Id ?? 0u;
            string charName = beforeSelected?.Name ?? "";

            var result = await inner.HandleAsync(packet, context, token);
            if (guildId != 0 && !string.IsNullOrEmpty(charName))
            {
                try
                {
                    await Client110GuildManageModule.BroadcastMemberOfflineAsync(context, guildId, charName, extStore, token);
                }
                catch
                {
                }
            }
            return result;
        }
    }
}
