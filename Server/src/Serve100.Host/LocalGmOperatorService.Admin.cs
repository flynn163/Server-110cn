using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalGmAdminRequest(string Op)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid OperationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Account { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CharacterId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmMaintenanceCommand? Maintenance { get; init; }
}

public sealed record LocalGmOnlinePlayerInfo(
    string Account,
    ushort CharacterId,
    string Name,
    byte Level,
    byte Job,
    byte GrowType,
    int ChannelId,
    string ChannelKind,
    string Scene,
    ushort Town,
    ushort Area);

public sealed record LocalGmInspectItem(
    string InstanceId,
    uint TemplateId,
    uint Count,
    byte Location,
    ushort Slot,
    byte Reinforcement,
    byte Forge,
    byte AmplificationType,
    ushort AmplificationValue,
    uint Enchantment,
    uint QualitySeed,
    byte QualityPercent,
    byte Binding,
    bool Locked,
    long? ExpiresAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OptionSummary { get; init; }
    public string Kind { get; init; } = "";
    public uint StackLimit { get; init; }
}

public sealed record LocalGmInspectMailAttachment(
    string ClaimId,
    uint TemplateId,
    uint Count,
    byte Reinforcement,
    byte Forge,
    byte AmplificationType,
    ushort AmplificationValue,
    bool Claimed,
    long? ExpiresAt,
    bool Expired);

public sealed record LocalGmInspectMail(
    string MailId,
    string Sender,
    string Title,
    string Body,
    uint Gold,
    bool GoldClaimed,
    uint Created,
    bool Read,
    bool Saved,
    bool FullyClaimed,
    bool SafeDeletable,
    LocalGmInspectMailAttachment[] Attachments);

public sealed record LocalGmInspectSpecialItem(
    string InstanceId, uint TemplateId, string Kind, byte Location, ushort Slot, bool Locked,
    long? ExpiresAt, ushort FirstSlot, ushort LastSlot, string? PetName, byte? PetLevel, byte? Satiety, uint? AvatarOption);

public sealed record LocalGmCharacterInspection(
    string Account,
    ushort CharacterId,
    string Name,
    byte Level,
    byte Job,
    byte GrowType,
    bool Online,
    string Scene,
    long Cera,
    long Gold,
    long AccountCargoGold,
    long Coin,
    ushort Fatigue,
    ushort FatigueLimit,
    long ConquerorExpiresAt,
    long SkillMasterExpiresAt,
    long CrystalExpiresAt,
    long GrowthExpiresAt,
    int VisibleMailCount,
    int UnreadMailCount,
    LocalGmInspectItem[] Worn,
    LocalGmInspectItem[] BagItems,
    LocalGmInspectItem[] CargoItems,
    LocalGmInspectMail[] Mails)
{
    public string Revision { get; init; } = "";
    public string AccountRevision { get; init; } = "";
    public LocalGmInspectSpecialItem[] SpecialItems { get; init; } = [];
    public ushort Sp { get; init; }
    public ushort Tp { get; init; }
    public uint Fame { get; init; }
    public LocalFameBreakdownRow[] FameBreakdown { get; init; } = [];
    public long Strength { get; init; }
    public long Intelligence { get; init; }
    public long Vitality { get; init; }
    public long Spirit { get; init; }
    public byte EquipmentSlotMask { get; init; }
}

public sealed record LocalGmAdminReply(string Status, string? Reason = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid OperationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SentCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FailedCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReadBack { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmOnlinePlayerInfo[]? OnlinePlayers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmCharacterInspection? Inspection { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmMaintenanceAuditResult? MaintenanceResult { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int NewCharacterId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewCharacterName { get; init; }
}

public sealed partial class LocalGmOperatorService
{
    private readonly SemaphoreSlim maintenanceGate = new(1, 1);

    private void NotifyOnlineMailDelivered(ushort characterId, LocalAccountSnapshot account, bool showNotice = true)
    {
        if (playerConnections is null || account.Selected?.Id != characterId) return;
        var view = playerConnections.CurrentPlayers().FirstOrDefault(v => v.Identity.Uid == characterId);
        if (view is null) return;
        int unread = LocalMailboxRules.Project(account.Selected.Gameplay.Mailbox).Unread;
        byte[] alarmFrame = PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 99, 0,
            LocalMailPackets.AlarmCount(unread));
        byte[]? noticeFrame = showNotice
            ? PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, 0,
                LocalServerNoticePackets.Announcement("您收到一封新的系统邮件，请前往邮箱查收。"))
            : null;
        _ = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await playerConnections.SendCompletedAsync(view.Identity, alarmFrame, cts.Token);
                if (noticeFrame is not null)
                    await playerConnections.SendCompletedAsync(view.Identity, noticeFrame, cts.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Best-effort live push; committed mail stays durable in mailbox.
            }
        });
    }

    private async Task<LocalGmAdminReply> HandleAdminAsync(LocalGmAdminRequest request, CancellationToken token)
    {
        return request.Op switch
        {
            "online" => GetOnlineReply(),
            "notice" => await SendNoticeAsync(request, token),
            "kick" => KickPlayer(request),
            "inspect" => await InspectCharacterAsync(request, token),
            "maintenance" => await ExecuteMaintenanceAsync(request, token),
            "copyCharacter" => await CopyCharacterAsync(request, token),
            _ => new("Rejected", "未知的管理命令：" + request.Op)
        };
    }

    private LocalGmAdminReply GetOnlineReply()
    {
        var list = new List<LocalGmOnlinePlayerInfo>();
        if (playerConnections is not null)
        {
            foreach (var view in playerConnections.CurrentPlayers())
            {
                var ch = view.Account.Selected!;
                list.Add(new(
                    view.Account.Account,
                    ch.Id,
                    ch.Name,
                    ch.Level,
                    ch.Job,
                    ch.Gameplay.Progression.GrowType,
                    view.Identity.ChannelId,
                    view.Channel.Kind.ToString(),
                    DescribeScene(view.Snapshot, view.Account, view.Channel, view.Identity.ChannelId),
                    view.Channel.Position?.Town ?? 0,
                    view.Channel.Position?.Area ?? 0));
            }
        }
        else
        {
            foreach (var session in _sessions.Values)
            {
                var snap = session.Snapshot;
                if (!snap.Active || snap.Get<LocalAccountSnapshot>() is not { Selected: { } ch } acc
                    || !LocalEntryRules.Owns(acc, session.Id)) continue;
                var channel = snap.Get<LocalChannelState>();
                list.Add(new(acc.Account, ch.Id, ch.Name, ch.Level, ch.Job, ch.Gameplay.Progression.GrowType,
                    channel?.SpecialChannelId ?? 0, channel?.Kind.ToString() ?? "Unknown",
                    DescribeScene(snap, acc, channel, channel?.SpecialChannelId ?? 0),
                    channel?.Position?.Town ?? 0, channel?.Position?.Area ?? 0));
            }
        }
        return new("Ok") { OnlinePlayers = list.OrderBy(r => r.CharacterId).ToArray() };
    }

    private static string DescribeScene(SessionSnapshot snap, LocalAccountSnapshot account, LocalChannelState? channel, int channelId = 0)
    {
        if (snap.Get<LocalRaidSharedPlayerProjection>() is { Active: true }) return "攻坚团本中";
        if (snap.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready or LocalDungeonPhase.Loading }) return "副本中";
        if (account.Phase == LocalEntryPhase.TownReady)
        {
            int specialId = channel?.SpecialChannelId is > 0 ? channel.SpecialChannelId : channelId;
            string? client110Channel = specialId switch
            {
                81 => "伊斯大陆",
                82 => "机械崛起：开战",
                83 => "巴卡尔攻坚战",
                84 => "次元回廊",
                91 => "幽暗岛",
                _ => null
            };
            if (client110Channel is not null) return client110Channel;
            return channel?.Kind switch
            {
                LocalChannelKind.Town => "城镇",
                LocalChannelKind.Oculus => "洞察之眼频道",
                LocalChannelKind.SpecialLobby => "特殊频道",
                LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel => "决斗场",
                _ => "攻坚频道"
            };
        }
        return account.Phase switch
        {
            LocalEntryPhase.CharacterList => "选角界面",
            _ => account.Phase.ToString()
        };
    }

    private async Task<LocalGmAdminReply> SendNoticeAsync(LocalGmAdminRequest request, CancellationToken token)
    {
        if (playerConnections is null)
            return new("Rejected", "当前运行模式未挂载在线连接表");
        string text = (request.Text ?? string.Empty).Trim();
        byte[] payload;
        try { payload = LocalServerNoticePackets.Announcement(text); }
        catch (ProtocolException error) { return new("Rejected", error.Message); }
        byte[] frame = PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, 0, payload);
        var targets = playerConnections.CurrentPlayers()
            .Where(v => request.CharacterId == 0 || v.Identity.Uid == request.CharacterId)
            .ToArray();
        if (request.CharacterId != 0 && targets.Length == 0)
            return new("Rejected", "目标角色当前不在线");
        int sent = 0, failed = 0;
        foreach (var target in targets)
        {
            using var one = CancellationTokenSource.CreateLinkedTokenSource(token);
            one.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await playerConnections.SendCompletedAsync(target.Identity, frame, one.Token);
                sent++;
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
            {
                failed++;
            }
        }
        log.LogInformation("OperatorNoticeSent Target={CharacterId} Sent={Sent} Failed={Failed} TextLength={Len}",
            request.CharacterId, sent, failed, text.Length);
        return new("Sent") { SentCount = sent, FailedCount = failed };
    }

    private LocalGmAdminReply KickPlayer(LocalGmAdminRequest request)
    {
        if (playerConnections is null)
            return new("Rejected", "当前运行模式未挂载在线连接表");
        var target = playerConnections.CurrentPlayers().FirstOrDefault(v =>
            (request.CharacterId != 0 && v.Identity.Uid == request.CharacterId)
            || (!string.IsNullOrWhiteSpace(request.Account) && v.Account.Account == request.Account));
        if (target is null)
            return new("Offline", "目标角色当前不在线");
        bool closed = playerConnections.Close(target.Identity);
        log.LogInformation("OperatorKick Account={Account} Character={CharacterId} Closed={Closed}",
            target.Account.Account, target.Identity.Uid, closed);
        return closed
            ? new("Disconnected", $"已断开在线连接：{target.Account.Selected?.Name} (#{target.Identity.Uid})")
            : new("Offline", "连接已关闭或发生切换");
    }

    private string? BuildOptionSummary(LocalItemAsset row)
    {
        var parts = new List<string>(3);
        if (row.Attributes.Epic110Options is { IsDefault: false } opt)
        {
            if (opt.OptionExp > 0)
            {
                if (growth110 is not null)
                    parts.Add($"词条Lv.{growth110.LevelForExp(opt.OptionExp, row.Template.MinimumLevel >= 110)}");
                else
                    parts.Add($"词条EXP:{opt.OptionExp}");
            }
            if (opt.IsMistGear) parts.Add("星辰百变");
            else if (opt.HasCustomOptions) parts.Add("自定义词条");
        }
        if (row.Attributes.Amalgamation is { SourceTemplateId: > 0 } fusion)
            parts.Add($"融合#{fusion.SourceTemplateId}");
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private async Task<LocalGmAdminReply> InspectCharacterAsync(LocalGmAdminRequest request, CancellationToken token)
    {
        if (request.CharacterId == 0 || string.IsNullOrWhiteSpace(request.Account))
            return new("Rejected", "缺少角色编号或账号");
        if (!policy.CanOperate(request.Account))
            return new("Forbidden", "此账号未授权运营查询");

        bool online = false;
        string scene = "离线";
        LocalAccountSnapshot? account = null;
        LocalAssetsSnapshot? assets = null;

        if (playerConnections is not null)
        {
            var view = playerConnections.CurrentPlayers().FirstOrDefault(v => v.Identity.Uid == request.CharacterId);
            if (view is not null && view.Account.Account == request.Account)
            {
                online = true;
                scene = DescribeScene(view.Snapshot, view.Account, view.Channel, view.Identity.ChannelId);
                if (view.Snapshot.Get<LocalAssetsSnapshot>() is { } liveAssets && liveAssets.CharacterId == request.CharacterId)
                {
                    account = view.Account;
                    assets = liveAssets;
                }
            }
        }
        if (account is null || assets is null)
        {
            if (offlineStore is null)
                return new("Rejected", "角色检视存储未就绪");
            var loaded = await offlineStore.InspectCharacterAsync(request.Account, request.CharacterId, token);
            if (loaded is null)
                return new("Rejected", "角色不存在或尚未初始化");
            (account, assets) = loaded.Value;
        }
        var selected = account.Selected!;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var refreshedFatigue = LocalProgressionRules.RefreshFatigue(selected.Gameplay.Progression, now);
        var allItems = LocalItemRules.All(assets);
        static byte SeedToPercent(uint seed) => seed == 0 ? (byte)0
            : seed >= LocalQualityBoxRules.TopSeed ? (byte)100
            : (byte)Math.Clamp((int)Math.Round(seed / 10_000_000.0), 1, 99);
        LocalGmInspectItem MapItem(LocalItemAsset row) => new(
            row.InstanceId.ToString("N"),
            row.Template.TemplateId,
            row.Count,
            row.Location,
            row.Slot,
            row.Attributes.Reinforcement,
            row.Attributes.Forge,
            row.Attributes.AmplificationType,
            row.Attributes.AmplificationValue,
            row.Attributes.Enchantment,
            row.Attributes.QualitySeed,
            row.Template.Kind == LocalItemKind.Stackable ? (byte)0 : SeedToPercent(row.Attributes.QualitySeed),
            row.Attributes.Binding,
            row.Attributes.Locked || row.Attributes.UnlockAt is not null,
            LocalFixedExpirationPolicy.EffectiveExpiry(row))
        {
            Kind = row.Template.Kind.ToString(),
            StackLimit = LocalItemRules.StackCapacity(row.Template),
            OptionSummary = BuildOptionSummary(row)
        };

        var worn = allItems.Where(x => x.Location == 3).OrderBy(x => x.Slot).Select(MapItem).ToArray();
        var bag = allItems.Where(x => x.Location is 0 or 7 or 46 or 47).OrderBy(x => x.Location).ThenBy(x => x.Slot).Select(MapItem).ToArray();
        var cargo = allItems.Where(x => x.Location is 2 or 12 or 45 or LocalItemRules.ExtendedPersonalCargoLocation).OrderBy(x => x.Location).ThenBy(x => x.Slot).Select(MapItem).ToArray();

        var visibleMails = selected.Gameplay.Mailbox.Mails.Where(m => !m.Deleted).OrderByDescending(m => m.Created).ThenByDescending(m => m.MailId).ToArray();
        int unreadCount = LocalMailboxRules.Project(selected.Gameplay.Mailbox).Unread;
        var mails = visibleMails.Select(mail =>
        {
            var atts = mail.Attachments.Select(a =>
            {
                bool expired = LocalFixedExpirationPolicy.IsExpired(a.Asset, now.ToUnixTimeSeconds());
                return new LocalGmInspectMailAttachment(
                    a.ClaimId.ToString(CultureInfo.InvariantCulture),
                    a.Asset.Template.TemplateId,
                    a.Asset.Count,
                    a.Asset.Attributes.Reinforcement,
                    a.Asset.Attributes.Forge,
                    a.Asset.Attributes.AmplificationType,
                    a.Asset.Attributes.AmplificationValue,
                    a.Claimed,
                    a.Asset.Attributes.ExpiresAt,
                    expired);
            }).ToArray();
            bool safeDeletable = mail.FullyClaimed || ((mail.Gold == 0 || mail.GoldClaimed) && atts.All(a => a.Claimed || a.Expired));
            return new LocalGmInspectMail(
                mail.MailId.ToString(CultureInfo.InvariantCulture),
                mail.Sender,
                mail.Title,
                mail.Body,
                mail.Gold,
                mail.GoldClaimed,
                mail.Created,
                mail.Read,
                mail.Saved,
                mail.FullyClaimed,
                safeDeletable,
                atts);
        }).ToArray();

        var fameBreakdown = fameCatalog?.ComputeFameBreakdown(account, selected, assets, _collectBoxes);
        var inspection = new LocalGmCharacterInspection(
            account.Account,
            selected.Id,
            selected.Name,
            selected.Level,
            selected.Job,
            selected.Gameplay.Progression.GrowType,
            online,
            scene,
            assets.Cera,
            assets.Gold,
            assets.AccountCargoGold,
            assets.Coin,
            refreshedFatigue.Fatigue,
            refreshedFatigue.FatigueLimit,
            assets.Premium.ConquerorExpiresAt,
            assets.Premium.SkillMasterExpiresAt,
            assets.Premium.CrystalExpiresAt,
            assets.Premium.GrowthExpiresAt,
            visibleMails.Length,
            unreadCount,
            worn,
            bag,
            cargo,
            mails)
        {
            Revision = assets.Revision.ToString(CultureInfo.InvariantCulture),
            AccountRevision = assets.AccountRevision.ToString(CultureInfo.InvariantCulture),
            Sp = selected.Gameplay.Progression.Sp,
            Tp = selected.Gameplay.Progression.Tp,
            Fame = fameBreakdown?.Total ?? 0,
            FameBreakdown = fameBreakdown?.Rows.ToArray() ?? [],
            Strength = selected.Stats.Values.GetValueOrDefault("strength"),
            Intelligence = selected.Stats.Values.GetValueOrDefault("intelligence"),
            Vitality = selected.Stats.Values.GetValueOrDefault("vitality"),
            Spirit = selected.Stats.Values.GetValueOrDefault("spirit"),
            EquipmentSlotMask = (byte)(LocalEquipmentSlotRules.UnlockMask(selected.Gameplay.Quests)
                | (selected.Gameplay.AuraSkinUnlocked ? 8 : 0) | (selected.Gameplay.PetSkinUnlocked ? 32 : 0)),
            SpecialItems = selected.Gameplay.SpecialAssets.Items
                .Where(x => x.Template.Kind is LocalSpecialItemKind.Avatar or LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact)
                .OrderBy(x => x.Location).ThenBy(x => x.Slot).Select(row =>
                {
                    var range = LocalSpecialAssetsRules.Bag(row.Template.Kind, selected.Gameplay.SpecialAssets.AvatarExpansion);
                    return new LocalGmInspectSpecialItem(row.InstanceId.ToString("N"), row.Template.TemplateId,
                        row.Template.Kind.ToString(), row.Location, row.Slot, row.Attributes.Locked || row.Attributes.UnlockAt is not null,
                        LocalFixedExpirationPolicy.EffectiveExpiry(row), range.First, range.Last,
                        row.Pet?.Name, row.Pet?.Level, row.Pet?.Satiety, row.Avatar?.Option);
                }).ToArray()
        };
        return new("Ok") { Inspection = inspection };
    }

    private async Task<LocalGmAdminReply> CopyCharacterAsync(LocalGmAdminRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Account) || request.CharacterId == 0 || string.IsNullOrWhiteSpace(request.Text))
            return new("Rejected", "缺少源角色、账号或新角色名");
        if (!policy.CanOperate(request.Account))
            return new("Forbidden", "此账号未授权运营维护");
        if (playerConnections is not null && playerConnections.CurrentPlayers().Any(v => v.Account.Account == request.Account))
            return new("Rejected", "请完全关闭游戏客户端（角色必须离线）后再复制角色");
        if (offlineStore is null)
            return new("Rejected", "离线维护存储未启用");
        await maintenanceGate.WaitAsync(token);
        try
        {
            var result = await offlineStore.CopyCharacterAsync(request.Account, request.CharacterId,
                request.Text.Trim(), token);
            if (result.Status == LocalGmOfflineGrantStatus.Busy)
                return new("Rejected", "账号当前在线或正在写入，请完全关闭游戏客户端后重试");
            if (result.Status != LocalGmOfflineGrantStatus.Granted)
                return new("Rejected", result.Reason ?? "角色复制失败");
            log.LogInformation("OperatorCopyCharacter {Account} {Source} -> {NewId} {NewName}",
                request.Account, request.CharacterId, result.NewCharacterId, result.NewCharacterName);
            return new("Ok", result.Reason) { NewCharacterId = result.NewCharacterId, NewCharacterName = result.NewCharacterName };
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or OverflowException or LocalEntryPersistenceException)
        {
            return new("Rejected", error.Message);
        }
        finally { maintenanceGate.Release(); }
    }

    private async Task<LocalGmAdminReply> ExecuteMaintenanceAsync(LocalGmAdminRequest request, CancellationToken token)
    {
        if (request.Maintenance is not { } intent)
            return new("Rejected", "缺少维护命令参数");
        if (intent.Kind == LocalGmMaintenanceKind.EditItem && !policy.OperatorAllAccounts)
            return new("Forbidden", "物品编辑需要全账号运营权限");
        if (!policy.CanOperate(intent.Account))
            return new("Forbidden", "此账号未授权运营维护");
        bool offlineEditAttempted = false;
        bool detachedIdleSession = false;
        await maintenanceGate.WaitAsync(token);
        try
        {
            LocalGmMaintenanceRules.ValidateIntent(intent);
            var owners = _sessions.Values
                .Where(s => s.Snapshot.Active && s.Snapshot.Get<LocalAccountSnapshot>() is { } acc
                    && LocalEntryRules.Owns(acc, s.Id) && acc.Account == intent.Account)
                .OrderByDescending(s => s.Snapshot.Get<LocalAccountSnapshot>()!.Epoch)
                .ToArray();
            if (owners.Length > 0)
            {
                if (intent.Kind == LocalGmMaintenanceKind.EditItem)
                    return new("Rejected", "请先让整个账号退出游戏，再刷新角色信息") { OperationId = intent.OperationId };
                var session = owners[0];
                var acc = session.Snapshot.Get<LocalAccountSnapshot>()!;
                if (acc.Selected?.Id != intent.Character)
                {
                    var liveForAccount = playerConnections?.CurrentPlayers()
                        .Where(v => v.Account.Account == intent.Account).ToArray() ?? [];
                    if (liveForAccount.Length > 0)
                    {
                        string who = string.Join("、", liveForAccount.Select(v =>
                            $"{v.Account.Selected?.Name ?? "?"}(#{v.Identity.Uid})"));
                        return new("Rejected", $"账号当前在线角色为 {who}，不是目标角色；请先切到目标角色或退回选角界面后再操作") { OperationId = intent.OperationId };
                    }
                    // 账号只停在登录/选角界面（未进入任何角色）：断开这条空闲连接并等待它释放账号，
                    // 随后走离线维护写入目标角色，避免“在线但未选中目标角色”挡掉全部 GM 操作。
                    log.LogInformation("OperatorMaintenanceDetachIdleSession {OperationId} {Account} {Character} {Kind} {Phase}",
                        intent.OperationId, intent.Account, intent.Character, intent.Kind, acc.Phase);
                    session.Cancel();
                    try { await session.Completion.WaitAsync(TimeSpan.FromSeconds(4), token); }
                    catch (TimeoutException)
                    {
                        return new("Rejected", "账号的登录/选角会话未能及时断开，请关闭客户端后重试") { OperationId = intent.OperationId };
                    }
                    detachedIdleSession = true;
                }
                else
                {
                var beforePremium = acc.Premium;
                var first = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
                    ?? throw new InvalidDataException("Unexpected maintenance owner result");
                if (first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
                    return new(first.Status, first.Reason) { OperationId = intent.OperationId };
                var read = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
                    ?? throw new InvalidDataException("Unexpected maintenance readback result");
                if (read.Result != LocalGmStatus.Replay || read.Assets is not { } assets)
                    return new("Unconfirmed", "维护操作已完成但冷读核验失败") { OperationId = intent.OperationId };
                string key = LocalGmMaintenanceRules.ReceiptKey(intent.OperationId);
                if (!assets.Receipts.TryGetValue(key, out var receipt))
                    throw new InvalidDataException("Committed maintenance receipt is absent");
                var audit = JsonSerializer.Deserialize<LocalGmMaintenanceAuditResult>(receipt.Result)
                    ?? throw new InvalidDataException("Committed maintenance audit is absent");
                if (first.Result == LocalGmStatus.Granted)
                {
                    if (intent.Kind == LocalGmMaintenanceKind.DeleteMails)
                    {
                        NotifyOnlineMailDelivered(intent.Character, first.Account, showNotice: false);
                    }
                    else
                    {
                        var onlineContext = findOnlineContext?.Invoke(session.Id);
                        var live = playerConnections?.CurrentPlayers().FirstOrDefault(v => v.Identity.Uid == intent.Character);
                        var pushFrames = new List<byte[]>(8);
                        if (intent.Kind == LocalGmMaintenanceKind.SetContract)
                        {
                            bool client110Bridge = onlineContext?.Client110Bridge ?? true;
                            pushFrames.AddRange(BuildOnlineContractPushFrames(
                                beforePremium,
                                assets.Premium,
                                intent.ContractType,
                                first.Account.Selected,
                                live?.Channel ?? session.Snapshot.Get<LocalChannelState>(),
                                DateTimeOffset.UtcNow,
                                client110Bridge,
                                session.Snapshot.Get<LocalDungeonState>(),
                                session.Snapshot.Get<LocalHpMpRecoveryReceipt>()));
                            if (client110Bridge && intent.ContractType == LocalPremiumRules.BlackDiamond
                                && onlineContext is not null && first.Account.Selected is { } bdChar)
                            {
                                var run = session.Snapshot.Get<LocalDungeonState>();
                                bool inDungeon = run is not null && run.Owner == first.Account.OwnerGuid && run.Epoch == first.Account.Epoch
                                    && run.CharacterId == bdChar.Id && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
                                if (!inDungeon)
                                {
                                    pushFrames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, 0,
                                        LocalActorProjection.Mode0(onlineContext, session.Snapshot, LocalEntryModule.View(bdChar))));
                                }
                            }
                        }
                        if (intent.Kind == LocalGmMaintenanceKind.SetSkillPoints && first.Account.Selected is { } skillCharacter)
                        {
                            var duel = LocalSkillBuilds.IsDuel(session.Snapshot.Get<LocalChannelState>());
                            var shown = LocalSkillBuilds.Display(skillCharacter, duel);
                            pushFrames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 19, 0,
                                LocalSkillsModule.SkillsBody(shown, _skills)));
                            foreach (var combo in LocalSkillsModule.ComboProjection(shown, _skills))
                                pushFrames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, combo.Opcode, 0, combo.Body));
                        }
                        pushFrames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, 0,
                            LocalServerNoticePackets.Announcement(intent.Kind switch
                            {
                                LocalGmMaintenanceKind.SetContract or LocalGmMaintenanceKind.SetSkillPoints =>
                                    $"GM 已更新角色状态（{audit.Summary}）。",
                                LocalGmMaintenanceKind.SetJob =>
                                    $"GM 已完成转职（{audit.Summary}），请返回选角界面重新进入角色使新职业生效。",
                                LocalGmMaintenanceKind.SetLevel =>
                                    $"GM 已调整等级（{audit.Summary}），请返回选角界面重新进入角色后生效。",
                                _ => $"GM 已更新角色状态（{audit.Summary}），切图或重选角色后完全刷新。"
                            })));

                        if (live is not null && playerConnections is not null)
                        {
                            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                            cts.CancelAfter(TimeSpan.FromSeconds(3));
                            try
                            {
                                foreach (var frame in pushFrames)
                                    await playerConnections.SendCompletedAsync(live.Identity, frame, cts.Token);
                            }
                            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
                            {
                                // Best-effort live push; committed state is already durable.
                            }
                        }
                        else if (onlineContext?.TrySendBatch is { } push)
                        {
                            push(pushFrames, () => true);
                        }
                    }
                }
                log.LogInformation("OperatorMaintenanceOnline {OperationId} {Account} {Character} {Kind} {Summary}",
                    intent.OperationId, intent.Account, intent.Character, intent.Kind, audit.Summary);
                return new(first.Status) { OperationId = intent.OperationId, ReadBack = true, MaintenanceResult = audit };
                }
            }

            if (offlineStore is null)
                return new("Rejected", "离线维护存储未启用") { OperationId = intent.OperationId };
            offlineEditAttempted = intent.Kind == LocalGmMaintenanceKind.EditItem;
            LocalGmOfflineGrantResult offline;
            var releaseDeadline = DateTimeOffset.UtcNow.AddSeconds(detachedIdleSession ? 6 : 4);
            while (true)
            {
                offline = await offlineStore.ExecuteMaintenanceAsync(intent, token);
                if (offline.Status != LocalGmOfflineGrantStatus.Busy || DateTimeOffset.UtcNow >= releaseDeadline) break;
                await Task.Delay(120, token);
            }
            if (offline.Status == LocalGmOfflineGrantStatus.Busy)
                return new("Rejected", detachedIdleSession ? "已断开选角/登录界面连接，但账号仍未释放，请稍后重试" : "账号刚上线，请重试原操作") { OperationId = intent.OperationId };
            if (offline.Status == LocalGmOfflineGrantStatus.Rejected)
                return new("Rejected", offline.Reason) { OperationId = intent.OperationId };
            if (offline.Status is not (LocalGmOfflineGrantStatus.Granted or LocalGmOfflineGrantStatus.Replay)
                || !offline.ReadBack || offline.Assets is not { } savedAssets)
                return new("Unconfirmed", offline.Reason ?? "离线维护结果未确认") { OperationId = intent.OperationId };
            string offlineKey = LocalGmMaintenanceRules.ReceiptKey(intent.OperationId);
            if (!savedAssets.Receipts.TryGetValue(offlineKey, out var offlineReceipt))
                return new("Unconfirmed", "离线维护回执缺失") { OperationId = intent.OperationId };
            var offlineAudit = JsonSerializer.Deserialize<LocalGmMaintenanceAuditResult>(offlineReceipt.Result)
                ?? throw new InvalidDataException("Committed offline maintenance audit is absent");
            if (detachedIdleSession)
                offlineAudit = offlineAudit with { Summary = offlineAudit.Summary + "；已自动断开选角/登录界面的空闲连接，请重新登录游戏查看" };
            log.LogInformation("OperatorMaintenanceOffline {OperationId} {Account} {Character} {Kind} {Summary}",
                intent.OperationId, intent.Account, intent.Character, intent.Kind, offlineAudit.Summary);
            return new(offline.Status.ToString()) { OperationId = intent.OperationId, ReadBack = true, MaintenanceResult = offlineAudit };
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or OverflowException)
        {
            // Offline validation failures return Rejected from the store. A thrown readback
            // exception may follow COMMIT, so the operator must reconcile the original ID.
            return new(offlineEditAttempted ? "Unconfirmed" : "Rejected", error.Message) { OperationId = intent.OperationId };
        }
        finally { maintenanceGate.Release(); }
    }

    internal static byte[][] BuildOnlineContractPushFrames(
        LocalAccountPremium beforePremium,
        LocalAccountPremium afterPremium,
        byte contractType,
        LocalCharacter? character,
        LocalChannelState? channel,
        DateTimeOffset now,
        bool client110Bridge,
        LocalDungeonState? run = null,
        LocalHpMpRecoveryReceipt? receipt = null)
    {
        bool duel = LocalSkillBuilds.IsDuel(channel);
        var frames = new List<byte[]>(8);
        var activeBatch = new List<(byte Type, ulong Remaining)>(4);

        foreach (byte type in new[] { LocalPremiumRules.Conqueror, LocalPremiumRules.SkillMaster, LocalPremiumRules.BlackDiamond, LocalPremiumRules.Crystal, LocalPremiumRules.Growth })
        {
            long beforeDeadline = LocalPremiumRules.Deadline(beforePremium, type);
            long deadline = LocalPremiumRules.Deadline(afterPremium, type);
            ulong remaining = duel && type != LocalPremiumRules.Crystal
                ? 0
                : LocalPremiumRules.Remaining(afterPremium, type, now);
            if (deadline != 0 || type == contractType || beforeDeadline != deadline)
            {
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110MallGiftPackets.PremiumNoticeOpcode, 0, LocalPremiumPackets.Status(type, remaining)));
            }
            if (remaining > 0)
                activeBatch.Add((type, remaining));
        }

        if (client110Bridge)
        {
            byte vipTier = !duel && LocalPremiumRules.IsBlackDiamondActive(afterPremium, now)
                ? LocalPremiumRules.BlackDiamondVipTier
                : (byte)0;
            if (vipTier > 0 || contractType == LocalPremiumRules.BlackDiamond
                || beforePremium.BlackDiamondExpiresAt != afterPremium.BlackDiamondExpiresAt)
            {
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110MallGiftPackets.VipServiceNoticeOpcode, 0, Client110MallGiftPackets.VipServiceNoticeN487(vipTier)));
            }
            frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                Client110MallGiftPackets.PremiumBatchNoticeOpcode, 0,
                Client110MallGiftPackets.PremiumBatchNoticeN1755(activeBatch)));

            if (contractType == LocalPremiumRules.Crystal
                && LocalPremiumRules.Remaining(afterPremium, LocalPremiumRules.Crystal, now) > 0
                && character is not null)
            {
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110MallGiftPackets.CrystalContractNoticeOpcode, 0,
                    LocalCrystalContractPackets.Selection(character.Gameplay.CrystalContractSelection)));
            }
        }

        if (afterPremium.Services != beforePremium.Services && character is not null)
        {
            byte usedRecovery = receipt is not null && run is not null
                && receipt.Character == character.Id && receipt.Run == run.RunId
                ? (byte)1
                : (byte)0;
            frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 897, 0,
                LocalCharacterServiceModule.Packet(afterPremium.Services, character.Gameplay.CharacterServices, now, usedRecovery)));
        }

        return frames.ToArray();
    }

    public static async Task<LocalGmAdminReply> CallAdminAsync(string root, LocalGmAdminRequest request,
        CancellationToken token, Guid databaseId = default)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(root, databaseId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(2000, token); }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        { return new("NotConnected", "未连接到游戏服务端；请确认主服正在运行。"); }
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(request, AdminJson), MaximumRequestFrame, token);
        return JsonSerializer.Deserialize<LocalGmAdminReply>(await ReadFrameAsync(pipe, MaximumResponseFrame, token), AdminJson)
            ?? throw new InvalidDataException("Admin response is absent");
    }
}
