using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 公会 P1 日常管理、外观设置、签到出勤、历史记录与上下线/聊天回放模块。
/// 覆盖 C740/741/125/779/179/824/826/738/754/262/739 共 11 条 C2S 路由，
/// 并提供进城自动出勤+上线广播+历史聊天回放、离线广播、聊天/仓库日志记录钩子。
/// </summary>
public static class Client110GuildManageModule
{
    private const ushort PermissionDeniedError = 7;
    private const ushort MemberNotFoundError = 1;
    private const ulong AttendanceGuildExpReward = 1000ul;
    private const uint AttendancePublicFundsReward = 100u;
    private const uint AttendanceGuildCoinReward = 50u;
    private const long AttendanceNpcUpgradeShortenSeconds = 3600L;
    private const int MaxRecommendGuildCount = 20;

    private static readonly Encoding Cp936 = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        Client110GuildStateStore extStore,
        ILocalGuildStore? guilds = null,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(extStore);
        var handler = new Handler(extStore, guilds, now ?? (() => DateTimeOffset.UtcNow));
        ushort[] opcodes =
        [
            Client110GuildManagePackets.ChangeGradeAuthorityOpcode,  // 740
            Client110GuildManagePackets.ChangeGradeNameOpcode,       // 741
            Client110GuildManagePackets.MemberNamingOpcode,          // 125
            Client110GuildManagePackets.ChangeMarkOpcode,            // 779
            Client110GuildManagePackets.ChangeGuildNameOpcode,       // 179
            Client110GuildManagePackets.RecommendChannelOpcode,      // 824
            Client110GuildManagePackets.FlagAuraOpcode,              // 826 (无 ACK!)
            Client110GuildManagePackets.AttendanceDetailOpcode,      // 738
            Client110GuildManagePackets.RecommendGuildListOpcode,    // 754
            Client110GuildManagePackets.CargoHistoryOpcode,          // 262
            Client110GuildManagePackets.MileageHistoryOpcode         // 739
        ];

        foreach (ushort opcode in opcodes)
        {
            yield return new(
                new(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode),
                handler);
        }
    }

    /// <summary>
    /// 角色进城投影钩子：
    /// 1. 自动记录今日出勤（每人每天首次出勤：公会经验+1000、公会资金+100、个人硬币+50受上限约束、
    ///    缩短正在升级的大厅 NPC 剩余时间 1 小时、写入 MileageHistory）；
    /// 2. 向在线同公会其他成员广播 N64(上线)；
    /// 3. 可选立即向当前角色回放 N2081（默认 true；完整进城序列应先发 N70 再调用 ProjectPrevGuildChatAsync，
    ///    否则客户端 0x3fe2b40 -> 0x4b2bea0 会在 [g_Guild+0x40] 尚未写入公告前打印空的“[公会名] 公会公告：”并清零首次提示标记）。
    /// </summary>
    public static async ValueTask ProjectTownEntryAsync(
        RouteContext context,
        LocalGuildSnapshot? coreGuild,
        Client110GuildStateStore extStore,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null,
        bool sendPrevGuildChat = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        if (!snapshot.Active
            || account is not { Selected: { } actor }
            || !LocalEntryRules.Owns(account, context.Session.Id)
            || actor.Gameplay.Guild is not { } membership
            || membership.Id == 0
            || coreGuild is not null && (coreGuild.Id != membership.Id || !coreGuild.Members.Any(m => m.Id == actor.Id)))
        {
            return;
        }

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        long unix = ts.ToUnixTimeSeconds();
        uint todayKey = Client110GuildRules.CurrentDayKey(ts);

        var (chatEntries, attendanceCoins) = extStore.Mutate(membership.Id, ts, rec =>
        {
            var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, ts);
            uint grantedCoins = 0;
            if (rec.TodayAttendanceDay == todayKey && rec.TodayAttendedMembers.Add(actor.Id))
            {
                member.TodayAttendanceDay = todayKey;

                byte guardianLevel = Client110GuildStateStore.GuardianLevel(rec);
                uint fundsCap = Client110GuildRules.GetPublicFundsCap(guardianLevel);
                uint coinCap = Client110GuildRules.GetGuildCoinCap(guardianLevel);

                rec.Experience += AttendanceGuildExpReward;
                uint funds = rec.PublicFunds < fundsCap ? Math.Min(AttendancePublicFundsReward, fundsCap - rec.PublicFunds) : 0;
                uint coins = member.GuildCoin < coinCap ? Math.Min(AttendanceGuildCoinReward, coinCap - member.GuildCoin) : 0;
                rec.PublicFunds += funds;
                member.GuildCoin += coins;
                grantedCoins = coins;

                // 缩短当前正在升级的大厅 NPC 剩余时间 1 小时
                foreach (var npc in rec.Npcs.Values)
                {
                    if (npc.UpgradeEndsAt > unix)
                    {
                        npc.UpgradeEndsAt = Math.Max(unix, npc.UpgradeEndsAt - AttendanceNpcUpgradeShortenSeconds);
                        if (npc.UpgradeEndsAt <= unix)
                        {
                            byte maxLv = Client110GuildRules.MaxNpcLevel(npc.NpcId);
                            if (npc.Level < maxLv)
                                npc.Level++;
                            npc.UpgradeEndsAt = 0;
                        }
                    }
                }

                rec.MileageHistory.Add(new Client110GuildMileageHistoryRow
                {
                    Timestamp = unix,
                    ReasonType = 1, // 1 = 签到
                    CharacterName = actor.Name,
                    DeltaPoints = (int)coins,
                    DeltaFunds = (int)funds,
                    DeltaExperience = (int)AttendanceGuildExpReward
                });
                if (rec.MileageHistory.Count > Client110GuildRules.MaxMileageHistoryCount)
                {
                    rec.MileageHistory.RemoveRange(
                        0,
                        rec.MileageHistory.Count - Client110GuildRules.MaxMileageHistoryCount);
                }
            }

            return (BuildChatHistoryEntries(rec.ChatHistory), grantedCoins);
        }, coreGuild, persist: true);

        if (attendanceCoins > 0)
        {
            string attendKey = FormattableString.Invariant($"guild-attend-coin:{membership.Id}:{actor.Id}:{todayKey}");
            await Client110GuildHallModule.TryGrantGuildCoinsToBagAsync(context, attendanceCoins, attendKey, sequence, token, ts);
        }

        // 广播上线通知 N64 给在线同公会其他成员
        byte channelNo = ResolveChannelByte(context);
        byte serverId = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
        if (!string.IsNullOrWhiteSpace(actor.Name))
        {
            byte[] loginNotice = NoticeFrame(
                Client110GuildManagePackets.MemberLoginOutNoticeOpcode,
                Client110GuildManagePackets.MemberLoginOutNotice(
                    isLogin: true,
                    charName: actor.Name,
                    channelNo: channelNo,
                    serverId: serverId),
                sequence);
            await BroadcastToGuildPeersAsync(context, membership.Id, [loginNotice], includeSelf: false, token,
                () => Client110GuildRuntimeBridge.SameMember(snapshot, context.Session));
        }

        // 回放历史公会聊天 N2081（最多 20 条）；若未设置延迟则在当前位置发送
        if (sendPrevGuildChat && (chatEntries.Count > 0 || !string.IsNullOrWhiteSpace(coreGuild?.Notice)))
        {
            byte[] chatNotice = NoticeFrame(
                Client110GuildManagePackets.PrevGuildChatNoticeOpcode,
                Client110GuildManagePackets.PrevGuildChatNotice(chatEntries),
                sequence);
            await SendMemberFramesAsync(context, membership.Id, [chatNotice], token, snapshot);
        }
    }

    /// <summary>
    /// 在 N70（公会资料与公告）下发后再发送 N2081，使客户端 0x3fe2b40 -> 0x4b2bea0
    /// 读取到已同步的 [g_Guild+0x40] 公告正文并输出“[公会名] 公会公告：&lt;内容&gt;”，同时回放最多 20 条历史公会聊天。
    /// 即使历史聊天为空，只要公会设置了公告，仍需下发 0 条 N2081 以触发登录公告展示。
    /// </summary>
    public static async ValueTask ProjectPrevGuildChatAsync(
        RouteContext context,
        LocalGuildSnapshot? coreGuild,
        Client110GuildStateStore extStore,
        ushort sequence,
        CancellationToken token,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        if (!snapshot.Active
            || account is not { Selected: { } actor }
            || !LocalEntryRules.Owns(account, context.Session.Id)
            || actor.Gameplay.Guild is not { } membership
            || membership.Id == 0
            || coreGuild is not null && (coreGuild.Id != membership.Id || !coreGuild.Members.Any(m => m.Id == actor.Id)))
        {
            return;
        }

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        var chatEntries = extStore.ReadIfPresent(
            membership.Id,
            ts,
            rec => BuildChatHistoryEntries(rec.ChatHistory),
            new List<Client110GuildChatHistoryEntry>());

        if (chatEntries.Count == 0 && string.IsNullOrWhiteSpace(coreGuild?.Notice))
            return;

        byte[] chatNotice = NoticeFrame(
            Client110GuildManagePackets.PrevGuildChatNoticeOpcode,
            Client110GuildManagePackets.PrevGuildChatNotice(chatEntries),
            sequence);
        await SendMemberFramesAsync(context, membership.Id, [chatNotice], token, snapshot);
    }

    /// <summary>
    /// 离线/退回选角广播钩子：向同公会在线其他成员广播 N64(下线)。
    /// </summary>
    public static async ValueTask BroadcastMemberOfflineAsync(
        RouteContext context,
        uint guildId,
        string charName,
        Client110GuildStateStore extStore,
        CancellationToken token,
        Func<bool>? stillOffline = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(extStore);

        if (guildId == 0 || string.IsNullOrWhiteSpace(charName))
            return;

        byte channelNo = ResolveChannelByte(context);
        byte serverId = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
        byte[] logoutNotice = NoticeFrame(
            Client110GuildManagePackets.MemberLoginOutNoticeOpcode,
            Client110GuildManagePackets.MemberLoginOutNotice(
                isLogin: false,
                charName: charName,
                channelNo: channelNo,
                serverId: serverId),
            sequence: 0);

        await BroadcastToGuildPeersAsync(context, guildId, [logoutNotice], includeSelf: false, token, stillOffline);
    }

    /// <summary>
    /// 记录公会聊天到环形缓冲（保留最新 Client110GuildRules.MaxChatHistoryCount = 20 条）。
    /// </summary>
    public static void RecordGuildChat(
        Client110GuildStateStore extStore,
        uint guildId,
        ushort characterId,
        string characterName,
        byte job,
        string text,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(extStore);
        if (guildId == 0 || string.IsNullOrWhiteSpace(characterName) || string.IsNullOrEmpty(text))
            return;

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        long unix = ts.ToUnixTimeSeconds();

        extStore.Mutate(guildId, ts, rec =>
        {
            rec.ChatHistory.Add(new Client110GuildChatHistoryRow
            {
                Timestamp = unix,
                CharacterId = characterId,
                CharacterName = characterName,
                Job = job,
                Text = text
            });
            if (rec.ChatHistory.Count > Client110GuildRules.MaxChatHistoryCount)
            {
                rec.ChatHistory.RemoveRange(
                    0,
                    rec.ChatHistory.Count - Client110GuildRules.MaxChatHistoryCount);
            }
            return true;
        }, persist: true);
    }

    /// <summary>
    /// 记录公会仓库存取历史（action: 0=存入, 1=取出；保留最新 50 条）。
    /// </summary>
    public static void RecordCargoHistory(
        Client110GuildStateStore extStore,
        uint guildId,
        byte action,
        string characterName,
        uint itemId,
        uint count,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(extStore);
        if (guildId == 0 || itemId == 0)
            return;

        DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
        long unix = ts.ToUnixTimeSeconds();

        extStore.Mutate(guildId, ts, rec =>
        {
            rec.CargoHistory.Add(new Client110GuildCargoHistoryRow
            {
                Timestamp = unix,
                Action = action,
                CharacterName = characterName ?? "",
                ItemId = itemId,
                Count = count
            });
            if (rec.CargoHistory.Count > Client110GuildRules.MaxCargoHistoryCount)
            {
                rec.CargoHistory.RemoveRange(
                    0,
                    rec.CargoHistory.Count - Client110GuildRules.MaxCargoHistoryCount);
            }
            return true;
        }, persist: true);
    }

    // =========================================================================
    // 路由处理器
    // =========================================================================

    private sealed class Handler(Client110GuildStateStore extStore, ILocalGuildStore? guilds, Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            DateTimeOffset now = clock();

            var snapshot = context.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>();
            if (!snapshot.Active
                || account is not { Selected: { } actor }
                || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                if (packet.Opcode == Client110GuildManagePackets.FlagAuraOpcode)
                    return new("Client110GuildFlagAuraIgnored", "Unauthenticated session");
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildManageRejected", "Unauthenticated session");
            }

            // C754 推荐公会允许无公会玩家查询
            if (packet.Opcode == Client110GuildManagePackets.RecommendGuildListOpcode)
            {
                return await HandleRecommendGuildListAsync(packet, context, account, now, token);
            }

            if (actor.Gameplay.Guild is not { } membership || membership.Id == 0)
            {
                if (packet.Opcode == Client110GuildManagePackets.FlagAuraOpcode)
                    return new("Client110GuildFlagAuraIgnored", "Character has no guild");
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildManageRejected", "Character has no guild");
            }

            if (context.NativeRequestIsNew == false && packet.Opcode is
                Client110GuildManagePackets.ChangeGradeAuthorityOpcode or Client110GuildManagePackets.ChangeGradeNameOpcode
                or Client110GuildManagePackets.MemberNamingOpcode or Client110GuildManagePackets.ChangeMarkOpcode
                or Client110GuildManagePackets.ChangeGuildNameOpcode or Client110GuildManagePackets.RecommendChannelOpcode
                or Client110GuildManagePackets.FlagAuraOpcode)
            {
                if (packet.Opcode != Client110GuildManagePackets.FlagAuraOpcode)
                    await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildManageRejected", "stale_request");
            }

            LocalGuildSnapshot? coreGuild = await TryReadCoreGuildAsync(guilds, account, membership.Id, token);

            if (guilds is not null)
            {
                var member = coreGuild?.Members.FirstOrDefault(m => m.Id == actor.Id);
                if (member is null || !Client110GuildRuntimeBridge.SameMember(snapshot, context.Session))
                {
                    if (packet.Opcode != Client110GuildManagePackets.FlagAuraOpcode)
                        await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                    return new("Client110GuildManageRejected", "Membership unavailable");
                }
                membership = membership with { Grade = member.Grade };
            }

            return packet.Opcode switch
            {
                Client110GuildManagePackets.ChangeGradeAuthorityOpcode =>
                    await HandleChangeGradeAuthorityAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.ChangeGradeNameOpcode =>
                    await HandleChangeGradeNameAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.MemberNamingOpcode =>
                    await HandleMemberNamingAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.ChangeMarkOpcode =>
                    await HandleChangeMarkAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.ChangeGuildNameOpcode =>
                    await HandleChangeGuildNameAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.RecommendChannelOpcode =>
                    await HandleRecommendChannelAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.FlagAuraOpcode =>
                    await HandleFlagAuraAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.AttendanceDetailOpcode =>
                    await HandleAttendanceDetailAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.CargoHistoryOpcode =>
                    await HandleCargoHistoryAsync(packet, context, membership, coreGuild, now, token),
                Client110GuildManagePackets.MileageHistoryOpcode =>
                    await HandleMileageHistoryAsync(packet, context, membership, coreGuild, now, token),
                _ => throw new ProtocolException($"Unsupported 110CN guild manage opcode {packet.Opcode}")
            };
        }

        private async ValueTask<RouteResult> HandleChangeGradeAuthorityAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            var (grade, authorityMask) = Client110GuildManagePackets.ReadChangeGradeAuthority(packet.Body);
            if (membership.Grade != 1)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                return new("Client110GuildGradeAuthorityDenied", "Master grade required");
            }
            if (grade is < 2 or > 5)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildGradeAuthorityInvalid", $"Invalid grade {grade}");
            }

            var updated = extStore.Mutate(membership.Id, now, rec =>
            {
                rec.GradePermissions[grade] = authorityMask;
                return Client110GuildHallModule.CaptureGuildInfo(rec);
            }, coreGuild, persist: true);

            await SendAckAsync(context, packet, Client110GuildManagePackets.ChangeGradeAuthorityAck(grade, authorityMask), token);
            await BroadcastGuildInfoRefreshAsync(context, membership.Id, coreGuild, updated, packet.Sequence, token);
            await context.RecordResultAsync("Client110GuildGradeAuthorityUpdated", $"guild={membership.Id}; grade={grade}; mask=0x{authorityMask:X}");
            return new("Client110GuildGradeAuthorityUpdated");
        }

        private async ValueTask<RouteResult> HandleChangeGradeNameAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            var (grade, rawName) = Client110GuildManagePackets.ReadChangeGradeName(packet.Body);
            if (membership.Grade != 1)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                return new("Client110GuildGradeNameDenied", "Master grade required");
            }

            string trimmed = rawName.Trim();
            if (grade is < 1 or > 5 || !IsValidCp936Text(trimmed, minBytes: 1, maxBytes: 23))
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildGradeNameInvalid", $"Invalid grade={grade} or name");
            }

            var updated = extStore.Mutate(membership.Id, now, rec =>
            {
                rec.GradeNames[grade] = trimmed;
                return Client110GuildHallModule.CaptureGuildInfo(rec);
            }, coreGuild, persist: true);

            await SendAckAsync(context, packet, Client110GuildManagePackets.ChangeGradeNameAck(), token);
            await BroadcastGuildInfoRefreshAsync(context, membership.Id, coreGuild, updated, packet.Sequence, token);
            await context.RecordResultAsync("Client110GuildGradeNameUpdated", $"guild={membership.Id}; grade={grade}");
            return new("Client110GuildGradeNameUpdated");
        }

        private async ValueTask<RouteResult> HandleMemberNamingAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            var (targetCharName, rawTitle) = Client110GuildManagePackets.ReadMemberNaming(packet.Body);
            if (membership.Grade is not (1 or 2))
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                return new("Client110GuildMemberNamingDenied", "Officer grade required");
            }

            string targetName = targetCharName.Trim();
            string title = rawTitle.Trim();
            if (string.IsNullOrEmpty(targetName) || !IsValidCp936Text(title, minBytes: 0, maxBytes: 20))
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildMemberNamingInvalid", "Invalid target name or title");
            }

            bool found = extStore.Mutate(membership.Id, now, rec =>
            {
                if (coreGuild is not null)
                {
                    var coreMember = coreGuild.Members.FirstOrDefault(
                        m => LocalEntryRules.NameKey(m.Name) == LocalEntryRules.NameKey(targetName));
                    if (coreMember is not null)
                    {
                        var extMember = Client110GuildStateStore.EnsureMember(rec, coreMember.Id, coreMember.Name, now);
                        extMember.CustomTitle = title;
                        return true;
                    }
                    return false;
                }

                var existing = rec.Members.Values.FirstOrDefault(
                    m => LocalEntryRules.NameKey(m.CharacterName) == LocalEntryRules.NameKey(targetName));
                if (existing is not null)
                {
                    existing.CustomTitle = title;
                    return true;
                }

                return false;
            }, coreGuild, persist: true);

            if (!found)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(MemberNotFoundError), token);
                return new("Client110GuildMemberNamingNotFound", $"Target member '{targetName}' not found");
            }

            await SendAckAsync(context, packet, Client110GuildManagePackets.MemberNamingAck(), token);
            await context.RecordResultAsync("Client110GuildMemberNamed", $"guild={membership.Id}; target={targetName}");
            return new("Client110GuildMemberNamed");
        }

        private async ValueTask<RouteResult> HandleChangeMarkAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            uint mark32 = Client110GuildManagePackets.ReadChangeMark(packet.Body);
            if (membership.Grade != 1)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                return new("Client110GuildMarkDenied", "Master grade required");
            }
            if (mark32 == 0)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildMarkInvalid", "Zero mark value");
            }

            var updated = extStore.Mutate(membership.Id, now, rec =>
            {
                rec.Mark32 = mark32;
                return Client110GuildHallModule.CaptureGuildInfo(rec);
            }, coreGuild, persist: true);

            await SendAckAsync(context, packet, Client110GuildManagePackets.ChangeMarkAck(), token);

            // 广播 N60(guildKey) 给在线同公会成员（含操作者），并同步推送 N70
            byte[] n60 = NoticeFrame(
                Client110GuildManagePackets.MarkChangedNoticeOpcode,
                Client110GuildManagePackets.MarkChangedNotice(membership.Id),
                packet.Sequence);
            await BroadcastToGuildPeersAsync(context, membership.Id, [n60], includeSelf: true, token);
            await BroadcastGuildInfoRefreshAsync(context, membership.Id, coreGuild, updated, packet.Sequence, token);

            await context.RecordResultAsync("Client110GuildMarkChanged", $"guild={membership.Id}; mark32=0x{mark32:X8}");
            return new("Client110GuildMarkChanged");
        }

        private async ValueTask<RouteResult> HandleChangeGuildNameAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            var (_, _, rawNewName) = Client110GuildManagePackets.ReadChangeGuildName(packet.Body);
            if (membership.Grade != 1)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                return new("Client110GuildRenameDenied", "Master grade required");
            }

            string newName = rawNewName.Trim();
            if (!IsValidCp936Text(newName, minBytes: 1, maxBytes: 28))
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(0), token);
                return new("Client110GuildRenameInvalid", "Invalid guild name");
            }

            string newNameKey = LocalEntryRules.NameKey(newName);
            bool nameTaken = extStore.ReadAll(now, all => all.Values.Any(other =>
                other.GuildId != membership.Id && (
                    (!string.IsNullOrWhiteSpace(other.NameOverride) && LocalEntryRules.NameKey(other.NameOverride) == newNameKey)
                    || (!string.IsNullOrWhiteSpace(other.CoreName) && LocalEntryRules.NameKey(other.CoreName) == newNameKey)
                    || (!string.IsNullOrWhiteSpace(other.CachedName) && LocalEntryRules.NameKey(other.CachedName) == newNameKey))));
            if (!nameTaken && guilds is ILocalGuildPanelStore panelStore
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { } renameAccount)
            {
                try
                {
                    var detail = await panelStore.FindGuildDetailAsync(renameAccount, newName, token);
                    if (detail is not null && detail.Guild.Id != membership.Id)
                        nameTaken = true;
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                }
            }
            if (nameTaken)
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(107), token);
                return new("Client110GuildRenameTaken", "Guild name is already taken");
            }

            var updated = extStore.Mutate(membership.Id, now, rec =>
            {
                if (coreGuild is not null && !string.IsNullOrEmpty(coreGuild.Name))
                    rec.CoreName = coreGuild.Name;
                rec.NameOverride = newName;
                rec.CachedName = newName;
                return Client110GuildHallModule.CaptureGuildInfo(rec);
            }, coreGuild, persist: true);

            await SendAckAsync(context, packet, Client110GuildManagePackets.ChangeGuildNameAck(), token);

            // 向在线同公会所有成员广播 N218(newName)，并同步推送 N70
            byte[] n218 = NoticeFrame(
                Client110GuildManagePackets.GuildNameChangedNoticeOpcode,
                Client110GuildManagePackets.GuildNameChangedNotice(newName),
                packet.Sequence);
            await BroadcastToGuildPeersAsync(context, membership.Id, [n218], includeSelf: true, token);
            await BroadcastGuildInfoRefreshAsync(context, membership.Id, coreGuild, updated, packet.Sequence, token);

            await context.RecordResultAsync("Client110GuildRenamed", $"guild={membership.Id}; name={newName}");
            return new("Client110GuildRenamed");
        }

        private async ValueTask<RouteResult> HandleRecommendChannelAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            Client110GuildManagePackets.ReadRecommendChannel(packet.Body);
            if (membership.Grade is not (1 or 2))
            {
                await SendAckAsync(context, packet, Client110GuildManagePackets.Rejected(PermissionDeniedError), token);
                return new("Client110GuildRecommendChannelDenied", "Officer grade required");
            }

            uint channelId = context.ChannelId > 0 ? (uint)context.ChannelId : 0u;
            var updated = extStore.Mutate(membership.Id, now, rec =>
            {
                rec.RecommendedChannel = channelId;
                return Client110GuildHallModule.CaptureGuildInfo(rec);
            }, coreGuild, persist: true);

            await SendAckAsync(context, packet, Client110GuildManagePackets.RecommendChannelAck(), token);
            await BroadcastGuildInfoRefreshAsync(context, membership.Id, coreGuild, updated, packet.Sequence, token);
            await context.RecordResultAsync("Client110GuildRecommendChannelSet", $"guild={membership.Id}; channel={channelId}");
            return new("Client110GuildRecommendChannelSet");
        }

        private async ValueTask<RouteResult> HandleFlagAuraAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            var (flagItemId, auraId) = Client110GuildManagePackets.ReadFlagAura(packet.Body);

            // C826 在 110CN 全二进制中无 ACK 注册 (expects_ack = 0)，严禁发送 ACK826！
            if (membership.Grade is not (1 or 2))
            {
                await context.RecordResultAsync("Client110GuildFlagAuraDenied", $"guild={membership.Id}; grade={membership.Grade}");
                return new("Client110GuildFlagAuraDenied", "Officer grade required");
            }

            extStore.Mutate(membership.Id, now, rec =>
            {
                rec.FlagItemId = flagItemId;
                rec.FlagAuraId = auraId;
                return true;
            }, coreGuild, persist: true);

            _ = token;
            await context.RecordResultAsync("Client110GuildFlagAuraUpdated", $"guild={membership.Id}; flag={flagItemId}; aura={auraId}");
            return new("Client110GuildFlagAuraUpdated");
        }

        private async ValueTask<RouteResult> HandleAttendanceDetailAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            Client110GuildManagePackets.ReadAttendanceDetail(packet.Body);

            var names = extStore.Read(membership.Id, now, rec =>
            {
                var list = new List<string>(rec.TodayAttendedMembers.Count);
                foreach (ushort charId in rec.TodayAttendedMembers)
                {
                    string? charName = null;
                    if (coreGuild is not null)
                        charName = coreGuild.Members.FirstOrDefault(m => m.Id == charId)?.Name;
                    if (string.IsNullOrWhiteSpace(charName) && rec.Members.TryGetValue(charId, out var extMember))
                        charName = extMember.CharacterName;

                    if (!string.IsNullOrWhiteSpace(charName))
                        list.Add(charName);
                }
                return list;
            }, coreGuild);

            await SendAckAsync(context, packet, Client110GuildManagePackets.AttendanceDetailAck(names), token);
            await context.RecordResultAsync("Client110GuildAttendanceDetail", $"guild={membership.Id}; count={names.Count}");
            return new("Client110GuildAttendanceDetail");
        }

        private async ValueTask<RouteResult> HandleRecommendGuildListAsync(
            WirePacket packet,
            RouteContext context,
            LocalAccountSnapshot account,
            DateTimeOffset now,
            CancellationToken token)
        {
            Client110GuildManagePackets.ReadRecommendGuildList(packet.Body);

            var existing = guilds is ILocalGuildPanelStore panel
                ? await Client110GuildSocialExtModule.ReadExistingGuildIdsSafeAsync(panel, account, token)
                : null;
            var entries = extStore.ReadAll(now, allGuilds =>
            {
                return allGuilds.Values
                    .Where(rec => rec.GuildId != 0 && (existing is null || existing.Contains(rec.GuildId))
                        && !string.IsNullOrWhiteSpace(ResolveGuildDisplayName(rec)))
                    .OrderByDescending(rec => rec.CachedMemberCount)
                    .ThenByDescending(rec => rec.Experience)
                    .ThenBy(rec => rec.GuildId)
                    .Take(MaxRecommendGuildCount)
                    .Select(rec =>
                    {
                        string displayName = ResolveGuildDisplayName(rec);
                        string promote = string.IsNullOrWhiteSpace(rec.CachedMasterName)
                            ? $"成员 {Math.Max((int)rec.CachedMemberCount, 1)} 人，欢迎加入！"
                            : $"会长 {rec.CachedMasterName} · 成员 {Math.Max((int)rec.CachedMemberCount, 1)} 人";
                        return new Client110GuildRecommendEntry(rec.GuildId, displayName, promote);
                    })
                    .ToList();
            });

            await SendAckAsync(context, packet, Client110GuildManagePackets.RecommendGuildListAck(entries), token);
            await context.RecordResultAsync("Client110GuildRecommendList", $"count={entries.Count}");
            return new("Client110GuildRecommendList");
        }

        private async ValueTask<RouteResult> HandleCargoHistoryAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            Client110GuildManagePackets.ReadCargoHistory(packet.Body);

            var entries = extStore.Read(membership.Id, now, rec =>
            {
                return rec.CargoHistory
                    .OrderByDescending(r => r.Timestamp)
                    .Take(Client110GuildRules.MaxCargoHistoryCount)
                    .Select(r => new Client110GuildCargoHistoryEntry(
                        UnixTimestamp: ToUnixU32(r.Timestamp),
                        ActionType: MapCargoActionToWire(r.Action),
                        CharName: r.CharacterName ?? "",
                        ItemId: r.ItemId,
                        ItemCount: r.Count))
                    .ToList();
            }, coreGuild);

            await SendAckAsync(context, packet, Client110GuildManagePackets.CargoHistoryAck(entries), token);
            await context.RecordResultAsync("Client110GuildCargoHistory", $"guild={membership.Id}; count={entries.Count}");
            return new("Client110GuildCargoHistory");
        }

        private async ValueTask<RouteResult> HandleMileageHistoryAsync(
            WirePacket packet,
            RouteContext context,
            LocalGuildMembership membership,
            LocalGuildSnapshot? coreGuild,
            DateTimeOffset now,
            CancellationToken token)
        {
            Client110GuildManagePackets.ReadMileageHistory(packet.Body);

            var entries = extStore.Read(membership.Id, now, rec =>
            {
                return rec.MileageHistory
                    .OrderByDescending(r => r.Timestamp)
                    .Take(Client110GuildRules.MaxMileageHistoryCount)
                    .Select(r => new Client110GuildMileageHistoryEntry(
                        UnixTimestamp: ToUnixU32(r.Timestamp),
                        CharName: r.CharacterName ?? "",
                        HistoryType: unchecked((sbyte)r.ReasonType),
                        ContentIndex: 0u,
                        MileageAmount: ResolveMileageAmount(r)))
                    .ToList();
            }, coreGuild);

            await SendAckAsync(context, packet, Client110GuildManagePackets.MileageHistoryAck(entries), token);
            await context.RecordResultAsync("Client110GuildMileageHistory", $"guild={membership.Id}; count={entries.Count}");
            return new("Client110GuildMileageHistory");
        }
    }

    // =========================================================================
    // 内部工具方法
    // =========================================================================

    private static ValueTask SendAckAsync(RouteContext context, WirePacket packet, byte[] body, CancellationToken token)
        => context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.RequestClass, packet.Opcode, packet.Sequence, body),
            token);

    private static byte[] NoticeFrame(ushort opcode, byte[] body, ushort sequence)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, opcode, sequence, body);

    private static byte ResolveChannelByte(RouteContext context)
        => context.ChannelId is >= 0 and <= byte.MaxValue ? (byte)context.ChannelId : (byte)0;

    private static string ResolveGuildDisplayName(Client110GuildRecord rec)
        => !string.IsNullOrWhiteSpace(rec.NameOverride) ? rec.NameOverride : rec.CachedName;

    private static uint ToUnixU32(long unixSeconds)
        => unixSeconds <= 0 ? 0u : unixSeconds > uint.MaxValue ? uint.MaxValue : (uint)unixSeconds;

    /// <summary>
    /// Client110GuildCargoHistoryRow.Action (0=存入, 1=取出) 映射到 ACK 262 协议线值 (1=存入图标, 2=取出图标)。
    /// 若调用方已传入 2 也兼容为取出。
    /// </summary>
    private static byte MapCargoActionToWire(byte storedAction)
        => storedAction switch
        {
            0 => 1,
            1 => 2,
            2 => 2,
            _ => 1
        };

    private static uint ResolveMileageAmount(Client110GuildMileageHistoryRow row)
    {
        if (row.DeltaPoints != 0) return (uint)Math.Min(int.MaxValue, Math.Abs((long)row.DeltaPoints));
        if (row.DeltaFunds != 0) return (uint)Math.Min(int.MaxValue, Math.Abs((long)row.DeltaFunds));
        if (row.DeltaExperience != 0) return (uint)Math.Min(int.MaxValue, Math.Abs((long)row.DeltaExperience));
        return 0u;
    }

    private static List<Client110GuildChatHistoryEntry> BuildChatHistoryEntries(
        IReadOnlyList<Client110GuildChatHistoryRow> rows)
    {
        if (rows.Count == 0)
            return [];

        int start = rows.Count > Client110GuildRules.MaxChatHistoryCount
            ? rows.Count - Client110GuildRules.MaxChatHistoryCount
            : 0;
        var list = new List<Client110GuildChatHistoryEntry>(rows.Count - start);
        for (int i = start; i < rows.Count; i++)
        {
            var row = rows[i];
            list.Add(new Client110GuildChatHistoryEntry(
                UnixTimestamp: ToUnixU32(row.Timestamp),
                SenderName: row.CharacterName ?? "",
                Message: row.Text ?? "",
                GradeOrColorType: 0,
                PrefixOrServer: "",
                ExtraParam: row.Job));
        }
        return list;
    }

    private static bool IsValidCp936Text(string value, int minBytes, int maxBytes)
    {
        if (value.Any(c => char.IsControl(c) || c == '\uFFFD'))
            return false;
        try
        {
            int byteCount = Cp936.GetByteCount(value);
            return byteCount >= minBytes && byteCount <= maxBytes;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    private static async ValueTask<LocalGuildSnapshot?> TryReadCoreGuildAsync(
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
        catch (Exception ex) when (ex is InvalidDataException or ProtocolException or LocalEntryLeaseException)
        {
            return null;
        }
    }

    internal static List<(RouteContext Peer, byte Grade)> CollectOnlineGuildPeers(
        RouteContext context,
        uint guildId,
        bool includeSelf)
    {
        var result = new List<(RouteContext Peer, byte Grade)>();
        IEnumerable<RouteContext> candidates = context.OnlinePeers?.Invoke() ?? [];
        if (includeSelf)
            candidates = candidates.Append(context);

        foreach (var peer in candidates.DistinctBy(p => p.Session))
        {
            if (!includeSelf && ReferenceEquals(peer.Session, context.Session))
                continue;

            var snap = peer.Session.Snapshot;
            var acc = snap.Get<LocalAccountSnapshot>();
            if (!snap.Active
                || acc is not { Selected: { } member }
                || member.Gameplay.Guild is not { } guild
                || guild.Id != guildId
                || !LocalEntryRules.Owns(acc, peer.Session.Id))
            {
                continue;
            }

            result.Add((peer, guild.Grade));
        }

        return result;
    }

    internal static ValueTask SendMemberFramesAsync(RouteContext peer, uint guildId, IReadOnlyList<byte[]> frames,
        CancellationToken token, SessionSnapshot initial, byte? grade = null, Func<bool>? stillRelevant = null)
    {
        if (initial.Get<LocalAccountSnapshot>() is not { Selected: { } actor } original
            || actor.Gameplay.Guild?.Id != guildId || !initial.Active || !LocalEntryRules.Owns(original, peer.Session.Id))
            return ValueTask.CompletedTask;
        var identity = new LocalChatSpeakerIdentity(original.Account, original.Epoch, actor.Id, actor.Created,
            initial.Get<LocalChannelState>()?.SelectionGeneration);
        return LocalSocialDelivery.SendFramesAsync(peer, frames, token, TimeSpan.FromSeconds(5), current =>
            current.Get<LocalAccountSnapshot>() is { Selected.Gameplay.Guild: { } guild } account
            && LocalEntryRules.Owns(account, peer.Session.Id) && identity.Matches(account, current)
            && guild.Id == guildId && (grade is null || guild.Grade == grade)
            && (stillRelevant is null || stillRelevant()));
    }

    private static async ValueTask BroadcastToGuildPeersAsync(
        RouteContext context,
        uint guildId,
        IReadOnlyList<byte[]> frames,
        bool includeSelf,
        CancellationToken token,
        Func<bool>? stillRelevant = null)
    {
        if (frames.Count == 0)
            return;

        foreach (var (peer, _) in CollectOnlineGuildPeers(context, guildId, includeSelf))
        {
            await SendMemberFramesAsync(peer, guildId, frames,
                ReferenceEquals(peer.Session, context.Session) ? token : CancellationToken.None, peer.Session.Snapshot,
                stillRelevant: stillRelevant);
        }
    }

    private static async ValueTask BroadcastGuildInfoRefreshAsync(
        RouteContext context,
        uint guildId,
        LocalGuildSnapshot? coreGuild,
        Client110GuildInfoOverrides updated,
        ushort sequence,
        CancellationToken token)
    {
        if (coreGuild is null || coreGuild.Members.Length == 0)
            return;

        var view = LocalGuildModule.InfoView(coreGuild);
        string nameOverride = updated.NameOverride;
        uint mark32 = updated.Mark32;
        if (!string.IsNullOrWhiteSpace(nameOverride) && IsValidCp936Text(nameOverride, 1, 49))
            view = view with { Name = nameOverride };
        // LocalGuildPackets.Validate 要求 Mark 在 1..15 范围；新版 32 位会标通过 N60 触发客户端重载
        if (mark32 is >= 1 and <= 15)
            view = view with { Mark = mark32 };

        var grades = coreGuild.Members.ToDictionary(m => m.Id, m => m.Grade);
        foreach (var (peer, grade) in CollectOnlineGuildPeers(context, guildId, includeSelf: true))
        {
            var initial = peer.Session.Snapshot;
            if (initial.Get<LocalAccountSnapshot>()?.Selected is not { } actor
                || !grades.TryGetValue(actor.Id, out var currentGrade) || currentGrade != grade)
                continue;
            byte[] n70 = NoticeFrame(
                70,
                peer.Client110Bridge ? Client110GuildHallPackets.BuildGuildInfo110(view, grade, updated)
                    : LocalGuildPackets.Info(view, grade),
                sequence);
            await SendMemberFramesAsync(peer, guildId, [n70],
                ReferenceEquals(peer.Session, context.Session) ? token : CancellationToken.None, initial, grade);
        }
    }
}
