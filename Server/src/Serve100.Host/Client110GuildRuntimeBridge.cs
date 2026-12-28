using System.Globalization;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 公会 P0/P1/P2 全套路由与跨模块事件钩子统一接线器（仅作用于 110CN 桥接，100 级零侵入）。
/// </summary>
internal static class Client110GuildRuntimeBridge
{
    internal static IClient110AdvancedDungeonStore? MailStore { get; private set; }
    internal static ILocalItemTemplates? ItemTemplates { get; private set; }
    internal static Action<IEnumerable<uint>>? PrepareItems { get; private set; }
    internal static Client110GuildStateStore? GuildExtStore { get; set; }

    public static void Apply(
        RouteTableBuilder builder,
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds,
        IClient110AdvancedDungeonStore? mailStore = null,
        ILocalItemTemplates? itemTemplates = null,
        Action<IEnumerable<uint>>? prepareItems = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(extStore);
        GuildExtStore = extStore;
        if (mailStore is not null) MailStore = mailStore;
        if (itemTemplates is not null) ItemTemplates = itemTemplates;
        if (prepareItems is not null) PrepareItems = prepareItems;

        // 1. P1 管理/外观/签到/推荐/历史 11 条新路由
        builder.AddRangeUnique(Client110GuildManageModule.Routes(extStore, guilds), "Client110GuildManage");

        // 1b. 公会庆典（Event 2528）跳舞 C1777 + 合作石头剪刀布 C1776 路由
        builder.AddRangeUnique(Client110GuildCelebrationModule.Routes(extStore, guilds), "Client110GuildCelebration");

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

        // 3b. 110CN 改名反查与核心流程后置融合投影（C348 自由入会补全大厅/社交投影，C737 改名详情映射，C1445 改名搜索映射，C732/成长操作后刷新融合 N70/N1819）
        WrapIfPresent(builder, 348, inner => new GuildApplicationJoinWrapHandler(inner, extStore, guilds));
        WrapIfPresent(builder, 737, inner => new GuildNameAliasWrapHandler(inner, extStore, opcode: 737));
        WrapIfPresent(builder, 1445, inner => new GuildNameAliasWrapHandler(inner, extStore, opcode: 1445));
        WrapIfPresent(builder, 732, inner => new GuildInfoPostRefreshWrapHandler(inner, extStore, guilds, includeHall: false));
        foreach (ushort growthOp in new ushort[] { 73, 265, 346, 753 })
            WrapIfPresent(builder, growthOp, inner => new GuildInfoPostRefreshWrapHandler(inner, extStore, guilds, includeHall: true));

        // 4. 公会仓库存/取历史记账钩子（C247=存入, C248=取出）
        WrapIfPresent(builder, 247, inner => new CargoHistoryWrapHandler(inner, extStore, action: 0));
        WrapIfPresent(builder, 248, inner => new CargoHistoryWrapHandler(inner, extStore, action: 1));

        // 5. 110CN 副本通关自动产出公会经验/资金/硬币/贡献钩子（C46）
        WrapIfPresent(builder, 46, inner => new DungeonClearGuildAwardHandler(inner, extStore, guilds));

        // 6. 110CN 聊天记录（N2081 回放）、/公会捐献扩展同步、/抢红包命令钩子（C17）
        WrapIfPresent(builder, Client110SocialPackets.ChatOpcode, inner => new GuildChatHookHandler(inner, extStore, guilds));

        // 7. 退回选角(C7) / 退出游戏(C3) 向同公会成员广播 N64 下线
        WrapIfPresent(builder, 7, inner => new OfflineBroadcastWrapHandler(inner, extStore));
        WrapIfPresent(builder, 3, inner => new OfflineBroadcastWrapHandler(inner, extStore));
    }

    private sealed class EnterGuildHallHandler(IFrameHandler inner,Client110GuildStateStore store,ILocalGuildStore? guilds) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var original = context.Session.Snapshot;
            if(context.Client110Bridge && result.Outcome=="LocalEntryTownAreaChanged" &&
               original.Get<LocalAccountSnapshot>() is
                   { Phase:LocalEntryPhase.TownReady, Selected:{Town:8,Gameplay.Guild:not null} } account)
            {
                var guild=guilds==null?null:await guilds.ReadGuildAsync(account,token);
                if (SameMember(original, context.Session)
                    && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Phase: LocalEntryPhase.TownReady, Selected.Town: 8 }
                    && (guilds is null || guild is not null))
                {
                    await Client110GuildHallModule.ProjectTownHallAsync(context,guild,store,packet.Sequence,token);
                    await Client110GuildCelebrationModule.ProjectTownEntryAsync(context, store, packet.Sequence, token);
                }
            }
            return result;
        }
    }

    private static string? ResolveCoreNameByOverride(Client110GuildStateStore store, string inputName, bool allowSubstring = false)
    {
        string key = LocalEntryRules.NameKey(inputName.Trim());
        if (string.IsNullOrEmpty(key)) return null;
        return store.ReadAll(DateTimeOffset.UtcNow, all =>
        {
            string? partialMatch = null;
            foreach (var rec in all.Values)
            {
                if (string.IsNullOrWhiteSpace(rec.NameOverride) || string.IsNullOrWhiteSpace(rec.CoreName))
                    continue;
                string overrideKey = LocalEntryRules.NameKey(rec.NameOverride);
                string coreKey = LocalEntryRules.NameKey(rec.CoreName);
                if (overrideKey == key && coreKey != key)
                    return rec.CoreName;
                if (allowSubstring && partialMatch is null
                    && overrideKey.Contains(key, StringComparison.Ordinal)
                    && !coreKey.Contains(key, StringComparison.Ordinal))
                {
                    partialMatch = rec.CoreName;
                }
            }
            return partialMatch;
        });
    }

    private static readonly System.Text.Encoding Cp936 = CreateCp936();
    private static System.Text.Encoding CreateCp936()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(54936, System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
    }

    private static WirePacket RewriteGuildNamePacket(WirePacket packet, ushort opcode, string newGuildName)
    {
        try
        {
            if (opcode == 737)
            {
                var parsed = LocalGuildPackets.Read(737, packet.Body);
                var body = new PacketWriter().Block(Cp936.GetBytes(newGuildName)).U32(parsed.Argument).Bytes();
                return packet with { Body = body };
            }
            if (opcode == 1445)
            {
                var parsed = LocalGuildPackets.Read(1445, packet.Body);
                if (parsed.SearchMode == 0)
                {
                    var body = new PacketWriter().U8(0).Block(Cp936.GetBytes(newGuildName)).Bytes();
                    return packet with { Body = body };
                }
            }
            if (opcode == 348)
            {
                var parsed = LocalGuildPackets.ReadApplication(348, packet.Body);
                var body = new PacketWriter()
                    .Block(Cp936.GetBytes(newGuildName))
                    .Block(Cp936.GetBytes(parsed.Message))
                    .Bytes();
                return packet with { Body = body };
            }
        }
        catch
        {
        }
        return packet;
    }

    private sealed class GuildNameAliasWrapHandler(IFrameHandler inner, Client110GuildStateStore store, ushort opcode) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return inner.HandleAsync(packet, context, token);
            try
            {
                string? name = null;
                bool allowSubstring = false;
                if (opcode == 737)
                {
                    name = LocalGuildPackets.Read(737, packet.Body).Name;
                }
                else if (opcode == 1445)
                {
                    var req = LocalGuildPackets.Read(1445, packet.Body);
                    if (req.SearchMode == 0)
                    {
                        name = req.Name;
                        allowSubstring = true;
                    }
                }
                else
                {
                    name = LocalGuildPackets.ReadApplication(348, packet.Body).Name;
                }
                if (!string.IsNullOrWhiteSpace(name) && ResolveCoreNameByOverride(store, name, allowSubstring) is { } coreName)
                    packet = RewriteGuildNamePacket(packet, opcode, coreName);
            }
            catch
            {
            }
            return inner.HandleAsync(packet, context, token);
        }
    }

    private sealed class GuildApplicationJoinWrapHandler(IFrameHandler inner, Client110GuildStateStore store, ILocalGuildStore? guilds) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            bool hadGuildBefore = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Guild is not null;
            try
            {
                string name = LocalGuildPackets.ReadApplication(348, packet.Body).Name;
                if (!string.IsNullOrWhiteSpace(name) && ResolveCoreNameByOverride(store, name) is { } coreName)
                    packet = RewriteGuildNamePacket(packet, 348, coreName);
            }
            catch
            {
            }

            var result = await inner.HandleAsync(packet, context, token);
            if (!hadGuildBefore && result.Outcome == "GuildApplicationAccepted"
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected.Gameplay.Guild: { Id: > 0 } } account)
            {
                var coreGuild = guilds is null ? null : await guilds.ReadGuildAsync(account, token);
                if (coreGuild is not null || guilds is null)
                {
                    var now = DateTimeOffset.UtcNow;
                    await Client110GuildManageModule.ProjectTownEntryAsync(context, coreGuild, store, packet.Sequence, token, now, sendPrevGuildChat: false);
                    await Client110GuildHallModule.ProjectTownHallAsync(context, coreGuild, store, packet.Sequence, token, now);
                    await Client110GuildManageModule.ProjectPrevGuildChatAsync(context, coreGuild, store, packet.Sequence, token, now);
                    await Client110GuildSocialExtModule.ProjectTownEntryAsync(context, coreGuild, store, packet.Sequence, token, now);
                    await Client110GuildCelebrationModule.ProjectTownEntryAsync(context, store, packet.Sequence, token, now);
                }
            }
            return result;
        }
    }

    private sealed class GuildInfoPostRefreshWrapHandler(
        IFrameHandler inner,
        Client110GuildStateStore store,
        ILocalGuildStore? guilds,
        bool includeHall) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge)
                return result;

            bool shouldRefresh = result.Outcome is "LocalGuildRecruitmentSaved" or "LocalGuildGrowthChanged";
            if (!shouldRefresh)
                return result;

            var snapshot = context.Session.Snapshot;
            if (snapshot.Get<LocalAccountSnapshot>() is not { Selected: { Gameplay.Guild: { Id: > 0 } membership } actor } account)
                return result;

            LocalGuildSnapshot? coreGuild = guilds is null ? null : await guilds.ReadGuildAsync(account, token);
            if (!SameMember(snapshot, context.Session)
                || (guilds is not null && (coreGuild is null || coreGuild.Id != membership.Id)))
                return result;

            var view = coreGuild is not null
                ? LocalGuildModule.InfoView(coreGuild)
                : new LocalGuildView(membership.Id, membership.Name, membership.Mark != 0 ? membership.Mark : 1u,
                    [new LocalGuildMemberView(actor.Id, actor.Name, actor.Job, actor.Gameplay.Progression.GrowType, actor.Level, membership.Grade)]);
            byte grade = coreGuild?.Members.FirstOrDefault(m => m.Id == actor.Id)?.Grade ?? membership.Grade;
            var now = DateTimeOffset.UtcNow;
            byte[] n70 = PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                LocalEntryPackets.NotificationClass,
                70,
                packet.Sequence,
                Client110GuildHallModule.BuildGuildInfo110FromStore(view, grade, store, coreGuild, now));
            await context.SendAsync(n70, token);
            if (includeHall)
            {
                byte[] n1819 = Client110GuildHallModule.BuildHallFrame110FromStore(membership.Id, packet.Sequence, store, coreGuild, now);
                await context.SendAsync(n1819, token);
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
            // Cargo may have committed before its ACK and bag projection finished.
            // The later selection did not make this deposit or withdrawal.
            var selected = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || result.Outcome != "LocalGuildCargoChanged")
                return result;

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
            var initial = context.Session.Snapshot;
            var beforeRun = initial.Get<LocalDungeonState>();
            Guid runId = beforeRun?.RunId ?? Guid.Empty;
            uint dungeonId = beforeRun?.Definition?.Id ?? 0u;

            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || dungeonId == 0 || runId == Guid.Empty)
                return result;

            if (result.Outcome.Contains("Rejected", StringComparison.OrdinalIgnoreCase)
                || result.Outcome.Contains("Failed", StringComparison.OrdinalIgnoreCase)
                || result.Outcome.Contains("Ignored", StringComparison.OrdinalIgnoreCase))
                return result;

            if (initial.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Guild is null || !SameMember(initial, context.Session))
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

    internal static bool SameMember(SessionSnapshot initial, GameSession session)
    {
        var current = session.Snapshot;
        if (initial.Get<LocalAccountSnapshot>() is not { Selected: { } actor } original
            || !initial.Active || !LocalEntryRules.Owns(original, session.Id)
            || current.Get<LocalAccountSnapshot>() is not { Selected: { } selected } account
            || !current.Active || !LocalEntryRules.Owns(account, session.Id))
            return false;
        var speaker = new LocalChatSpeakerIdentity(original.Account, original.Epoch, actor.Id, actor.Created,
            initial.Get<LocalChannelState>()?.SelectionGeneration);
        return speaker.Matches(account, current) && selected.Gameplay.Guild?.Id == actor.Gameplay.Guild?.Id;
    }

    private sealed class GuildChatHookHandler(IFrameHandler inner, Client110GuildStateStore extStore, ILocalGuildStore? guilds) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            var initial = context.Session.Snapshot;
            bool OriginalMember() => SameMember(initial, context.Session);
            LocalChatRequest? parsed = null;
            try
            {
                parsed = LocalChatPackets.Read(packet.Body);
            }
            catch
            {
                // 交给内层处理
            }

            if (parsed is { Kind: 3 or 6 })
            {
                string trimmed = parsed.Text.Trim();
                if (trimmed.Equals("/抢红包", StringComparison.Ordinal) || trimmed.StartsWith("/抢红包 ", StringComparison.Ordinal))
                {
                    if (!LocalChatRules.ValidMessage(parsed.Text, 0))
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                            packet.Opcode, packet.Sequence, LocalChatPackets.Reply(false)), token);
                        return new("Client110GuildHongbaoInvalidText");
                    }
                    if (context.NativeRequestIsNew == false)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                            packet.Opcode, packet.Sequence, LocalChatPackets.Reply(false)), token);
                        return new("Client110GuildHongbaoStale");
                    }
                    uint? targetId = null;
                    if (trimmed.Length > 4)
                    {
                        if (!uint.TryParse(trimmed[4..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0)
                        {
                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                                packet.Opcode, packet.Sequence, LocalChatPackets.Reply(false)), token);
                            return new("Client110GuildHongbaoInvalidId");
                        }
                        targetId = id;
                    }
                    await context.SendAsync(
                        PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, Client110SocialPackets.ChatOpcode, packet.Sequence, [1]),
                        token);
                    if (!OriginalMember())
                        return new("Client110GuildHongbaoStale");
                    var take = await Client110GuildSocialExtModule.TryTakeLatestHongbaoAsync(context, extStore, packet.Sequence, token, targetHongbaoId: targetId, guilds: guilds);
                    return new("Client110GuildHongbaoCommand", take.Message);
                }
            }

            var result = await inner.HandleAsync(packet, context, token);
            if (parsed is null || !OriginalMember())
                return result;

            var selected = initial.Get<LocalAccountSnapshot>()?.Selected;
            uint guildId = selected?.Gameplay.Guild?.Id ?? 0u;
            if (guildId == 0 || selected is null)
                return result;

            // 1. 聊天 /公会捐献 成功后同步追加 110CN 公会资金/经验/硬币
            if (result.Outcome == "LocalGuildGrowthChanged"
                && LocalGuildGrowthModule.CommandText(parsed.Text, "/公会捐献 ", out uint goldAmount, out bool valid) && valid)
            {
                try
                {
                    await Client110GuildHallModule.AwardChatDonationAsync(context, extStore, guildId, goldAmount, packet.Sequence, token, guilds: guilds);
                }
                catch
                {
                }
                return result;
            }

            // 仅已通过公会频道校验的发言可以进入 N2081，普通聊天不能跨场景回放。
            if (parsed.Kind == 6 && result.Outcome == "Client110GuildChatDelivered"
                && !string.IsNullOrWhiteSpace(parsed.Text) && !parsed.Text.StartsWith("/", StringComparison.Ordinal))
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
            var after = context.Session.Snapshot;
            if (guildId != 0 && !string.IsNullOrEmpty(charName)
                && !(after.Active && after.Get<LocalAccountSnapshot>() is
                    { Phase: not LocalEntryPhase.Exited, Selected: { } current }
                    && current.Id == beforeSelected!.Id && current.Created == beforeSelected.Created
                    && current.Gameplay.Guild?.Id == guildId))
            {
                try
                {
                    bool OnlineAgain(RouteContext peer)
                    {
                        var state = peer.Session.Snapshot;
                        return state.Active && state.Get<LocalAccountSnapshot>() is { Selected: { } selected } account
                            && LocalEntryRules.Owns(account, peer.Session.Id) && selected.Gameplay.Guild?.Id == guildId
                            && selected.Id == beforeSelected!.Id;
                    }
                    await Client110GuildManageModule.BroadcastMemberOfflineAsync(context, guildId, charName, extStore, token,
                        () => !OnlineAgain(context) && !(context.OnlinePeers?.Invoke() ?? []).Any(OnlineAgain));
                }
                catch
                {
                }
            }
            return result;
        }
    }
}
