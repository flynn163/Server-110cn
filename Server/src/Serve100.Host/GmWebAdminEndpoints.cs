using System.Collections.Immutable;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed record GmWebMaintenanceRequest(
    ushort CharacterId,
    string Kind,
    Guid RequestId,
    string SourceIdentity,
    long CeraDelta = 0,
    long GoldDelta = 0,
    long CoinDelta = 0,
    byte ContractType = 0,
    int ContractDays = 0,
    string[]? MailIds = null,
    bool ForceDelete = false,
    string? Reason = null,
    LocalGmItemEdit? ItemEdit = null,
    int? Sp = null,
    int? Tp = null,
    int? Job = null,
    int? GrowType = null,
    int? Level = null);

public sealed record GmWebCopyCharacterRequest(ushort CharacterId, string NewName);

public sealed record GmWebNoticeRequest(string Text, ushort CharacterId = 0);
public sealed record GmWebKickRequest(ushort CharacterId = 0, string? Account = null);

public static partial class GmWebCommand
{
    private static void MapAdmin(WebApplication app,
        GmBackend? storage, GmWebCatalog catalog, string? creditSource, string pvfHash,
        LocalGmPolicy policy, SemaphoreSlim grants, GmWebAuditLog audit, bool client110)
    {
        app.MapGet("/api/s9a1/categories", () =>
        {
            if (!catalog.Ready) return Results.Json(new { error = catalog.Error ?? "物品索引正在加载" }, statusCode: 503);
            return Results.Json(new
            {
                tags = catalog.Categories.Tags,
                weaponSubs = catalog.Categories.WeaponSubs,
                kinds = catalog.Categories.Kinds
            });
        });

        app.MapGet("/api/s9a1/online", async (HttpContext context) =>
        {
            if (storage is null) return DatabaseUnavailable();
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { online = false, players = Array.Empty<LocalGmOnlinePlayerInfo>() });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var reply = await storage.CallAdminAsync(new("online"), timeout.Token);
            if (reply.Status != "Ok")
                return Results.Json(new { online = false, error = reply.Reason, players = Array.Empty<LocalGmOnlinePlayerInfo>() }, statusCode: 503);
            return Results.Json(new { online = true, players = reply.OnlinePlayers ?? [] });
        });

        app.MapGet("/api/s9a1/characters/{characterId:int}/inspect", async (int characterId, HttpContext context) =>
        {
            if (characterId is <= 0 or > ushort.MaxValue)
                return Results.Json(new { error = "角色编号无效" }, statusCode: 400);
            if (storage is null) return DatabaseUnavailable();
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪" }, statusCode: 503);
            var roles = await storage.ReadAsync(context.RequestAborted, (ushort)characterId);
            if (roles.Status != CharacterDirectoryStatus.Ready) return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(r => r.CharacterId == characterId);
            if (target is null) return Results.Json(new { error = "角色不存在" }, statusCode: 404);
            if (!policy.CanOperate(target.Account))
                return Results.Json(new { error = "此账号未授权运营查询" }, statusCode: 403);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var reply = await storage.CallAdminAsync(
                new("inspect") { Account = target.Account, CharacterId = target.CharacterId },
                timeout.Token);
            if (reply.Status != "Ok" || reply.Inspection is null)
                return Results.Json(new { error = reply.Reason ?? "读取角色状态失败" }, statusCode: 409);

            var data = reply.Inspection;
            object EnrichItem(LocalGmInspectItem item)
            {
                var meta = catalog.Ready ? catalog.FindById(item.TemplateId) : null;
                return new
                {
                    item.InstanceId, item.TemplateId, item.Kind, item.StackLimit,
                    name = meta?.Name ?? $"#{item.TemplateId}",
                    rarity = meta?.Rarity ?? 0,
                    tag = meta?.Tag ?? "",
                    item.Count, item.Location, item.Slot,
                    item.Reinforcement, item.Forge, item.AmplificationType, item.AmplificationValue,
                    item.Enchantment, item.QualitySeed, item.QualityPercent, item.Binding, item.Locked, item.ExpiresAt,
                    optionSummary = item.OptionSummary
                };
            }
            var mails = data.Mails.Select(mail => new
            {
                mail.MailId, mail.Sender, mail.Title, mail.Body, mail.Gold, mail.GoldClaimed,
                mail.Created, mail.Read, mail.Saved, mail.FullyClaimed, mail.SafeDeletable,
                attachments = mail.Attachments.Select(a =>
                {
                    var meta = catalog.Ready ? catalog.FindById(a.TemplateId) : null;
                    return new
                    {
                        a.ClaimId, a.TemplateId,
                        name = meta?.Name ?? $"#{a.TemplateId}",
                        rarity = meta?.Rarity ?? 0,
                        a.Count, a.Reinforcement, a.Forge, a.AmplificationType, a.AmplificationValue,
                        a.Claimed, a.ExpiresAt, a.Expired
                    };
                }).ToArray()
            }).ToArray();

            return Results.Json(new
            {
                data.Account, data.CharacterId, data.Name, data.Level, data.Job, data.GrowType,
                data.Sp, data.Tp, data.Fame, fameBreakdown = data.FameBreakdown,
                data.Strength, data.Intelligence, data.Vitality, data.Spirit, data.EquipmentSlotMask,
                data.Online, data.Scene, data.Cera, data.Gold, data.AccountCargoGold, data.Coin,
                data.Fatigue, data.FatigueLimit,
                data.ConquerorExpiresAt, data.SkillMasterExpiresAt, data.CrystalExpiresAt, data.GrowthExpiresAt,
                data.VisibleMailCount, data.UnreadMailCount, data.Revision, data.AccountRevision,
                specialItems = data.SpecialItems.Select(item => new
                {
                    item.InstanceId, item.TemplateId, item.Kind, item.Location, item.Slot,
                    name = (catalog.Ready ? catalog.FindById(item.TemplateId)?.Name : null) ?? $"#{item.TemplateId}",
                    item.Locked, item.ExpiresAt, item.FirstSlot, item.LastSlot,
                    item.PetName, item.PetLevel, item.Satiety, item.AvatarOption
                }).ToArray(),
                worn = data.Worn.Select(EnrichItem).ToArray(),
                bagItems = data.BagItems.Select(EnrichItem).ToArray(),
                cargoItems = data.CargoItems.Select(EnrichItem).ToArray(),
                mails
            });
        });

        app.MapPost("/api/s9a1/maintenance", async (GmWebMaintenanceRequest request, HttpContext context) =>
        {
            if (request.CharacterId == 0 || request.RequestId == Guid.Empty)
                return Results.Json(new { error = "角色或请求编号无效", status = "Rejected" }, statusCode: 400);
            if (!Enum.TryParse<LocalGmMaintenanceKind>(request.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
                return Results.Json(new { error = "未知维护操作类型", status = "Rejected" }, statusCode: 400);
            if (storage is null) return DatabaseUnavailable();
            if (kind == LocalGmMaintenanceKind.EditItem && (!client110 || !policy.OperatorAllAccounts))
                return Results.Json(new { error = "物品编辑仅限 110CN 全账号运营模式", status = "Forbidden" }, statusCode: 403);
            if (kind == LocalGmMaintenanceKind.EditItem && request.MailIds is not null)
                return Results.Json(new { error = "物品编辑不能包含邮件编号", status = "Rejected" }, statusCode: 400);
            if (kind == LocalGmMaintenanceKind.SetLevel && request.Level is null)
                return Results.Json(new { error = "请填写目标等级（1–110）", status = "Rejected" }, statusCode: 400);
            if (request.SourceIdentity != creditSource)
                return Results.Json(new { error = "数据源已变化，请刷新页面后重试", status = "Rejected" }, statusCode: 409);
            var roles = await storage.ReadAsync(context.RequestAborted, request.CharacterId);
            if (roles.Status != CharacterDirectoryStatus.Ready) return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(r => r.CharacterId == request.CharacterId);
            if (target is null)
                return Results.Json(new { error = "角色不属于当前存档", status = "Rejected" }, statusCode: 400);
            if (!policy.CanOperate(target.Account))
                return Results.Json(new { error = "此账号未授权运营维护", status = "Forbidden" }, statusCode: 403);
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪" }, statusCode: 503);

            ImmutableArray<long> parsedMails = default;
            if (kind == LocalGmMaintenanceKind.DeleteMails)
            {
                if (request.MailIds is null || request.MailIds.Length is 0 or > 100)
                    return Results.Json(new { error = "请选择 1–100 封邮件", status = "Rejected" }, statusCode: 400);
                var ids = ImmutableArray.CreateBuilder<long>(request.MailIds.Length);
                foreach (string rawId in request.MailIds)
                {
                    if (!long.TryParse(rawId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
                        return Results.Json(new { error = "包含无效邮件编号：" + rawId, status = "Rejected" }, statusCode: 400);
                    ids.Add(id);
                }
                parsedMails = ids.MoveToImmutable();
            }

            string reason = string.IsNullOrWhiteSpace(request.Reason) ? $"GM Web {kind}" : request.Reason.Trim();
            var command = new LocalGmMaintenanceCommand(target.Account, target.CharacterId, kind, request.RequestId, reason)
            {
                CeraDelta = request.CeraDelta,
                GoldDelta = request.GoldDelta,
                CoinDelta = request.CoinDelta,
                ContractType = request.ContractType,
                ContractDays = request.ContractDays,
                MailIds = parsedMails,
                ForceDelete = request.ForceDelete,
                ItemEdit = request.ItemEdit,
                Sp = request.Sp,
                Tp = request.Tp,
                Job = request.Job,
                GrowType = request.GrowType,
                Level = request.Level
            };
            try { LocalGmMaintenanceRules.ValidateIntent(command); }
            catch (InvalidDataException error)
            {
                return Results.Json(new { error = error.Message, status = "Rejected" }, statusCode: 400);
            }

            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条运营操作，请稍候" }, statusCode: 409);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var reply = await storage.CallAdminAsync(
                    new("maintenance") { OperationId = request.RequestId, Maintenance = command },
                    timeout.Token);
                bool ok = reply.Status is "Granted" or "Replay" && reply.ReadBack && reply.MaintenanceResult is not null;
                audit.Append(new(DateTimeOffset.UtcNow, kind.ToString(), reply.Status, target.Account, target.CharacterId, target.Name,
                    request.RequestId.ToString("D"), reply.MaintenanceResult?.Summary ?? (reply.Reason ?? reply.Status), reason));
                return ok
                    ? Results.Json(new { success = true, status = reply.Status, readBack = true, requestId = request.RequestId, result = reply.MaintenanceResult })
                    : Results.Json(new { success = false, status = reply.Status, error = reply.Reason ?? reply.Status, requestId = request.RequestId }, statusCode: 409);
            }
            finally { grants.Release(); }
        });

        app.MapPost("/api/s9a1/copy-character", async (GmWebCopyCharacterRequest request, HttpContext context) =>
        {
            if (request.CharacterId == 0 || string.IsNullOrWhiteSpace(request.NewName))
                return Results.Json(new { error = "请选择源角色并填写新角色名", status = "Rejected" }, statusCode: 400);
            if (storage is null) return DatabaseUnavailable();
            var roles = await storage.ReadAsync(context.RequestAborted, request.CharacterId);
            if (roles.Status != CharacterDirectoryStatus.Ready) return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(r => r.CharacterId == request.CharacterId);
            if (target is null) return Results.Json(new { error = "源角色不存在" }, statusCode: 404);
            if (!policy.CanOperate(target.Account))
                return Results.Json(new { error = "此账号未授权运营维护", status = "Forbidden" }, statusCode: 403);
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪" }, statusCode: 503);
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条运营操作，请稍候" }, statusCode: 409);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                string newName = request.NewName.Trim();
                var reply = await storage.CallAdminAsync(new("copyCharacter")
                {
                    Account = target.Account,
                    CharacterId = target.CharacterId,
                    Text = newName
                }, timeout.Token);
                bool ok = reply.Status == "Ok";
                audit.Append(new(DateTimeOffset.UtcNow, "CopyCharacter", reply.Status, target.Account, target.CharacterId, target.Name,
                    "", reply.Reason ?? (ok ? $"复制为 {newName} (#{reply.NewCharacterId})" : reply.Status), "GM Web 角色复制"));
                return ok
                    ? Results.Json(new
                    {
                        success = true, status = reply.Status, sourceCharacterId = target.CharacterId,
                        newCharacterId = reply.NewCharacterId, newName = reply.NewCharacterName ?? newName,
                        message = reply.Reason ?? $"已复制角色「{target.Name}」→「{newName}」"
                    })
                    : Results.Json(new { success = false, status = reply.Status, error = reply.Reason ?? reply.Status }, statusCode: 409);
            }
            finally { grants.Release(); }
        });

        app.MapPost("/api/s9a1/notice", async (GmWebNoticeRequest request, HttpContext context) =>
        {
            if (storage is null) return DatabaseUnavailable();
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪" }, statusCode: 503);
            string text = (request.Text ?? string.Empty).Trim();
            if (text.Length == 0)
                return Results.Json(new { error = "公告内容不能为空" }, statusCode: 400);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var reply = await storage.CallAdminAsync(
                new("notice") { CharacterId = request.CharacterId, Text = text },
                timeout.Token);
            audit.Append(new(DateTimeOffset.UtcNow, "Notice", reply.Status,
                request.CharacterId == 0 ? "ALL" : "", request.CharacterId, request.CharacterId == 0 ? "全服在线" : $"#{request.CharacterId}",
                Guid.NewGuid().ToString("D"),
                reply.Status == "Sent" ? $"已发送 {reply.SentCount} 人（失败 {reply.FailedCount}）" : (reply.Reason ?? reply.Status),
                text));
            return reply.Status == "Sent"
                ? Results.Json(new { success = true, status = reply.Status, sentCount = reply.SentCount, failedCount = reply.FailedCount })
                : Results.Json(new { success = false, error = reply.Reason ?? reply.Status }, statusCode: 400);
        });

        app.MapPost("/api/s9a1/kick", async (GmWebKickRequest request, HttpContext context) =>
        {
            if (storage is null) return DatabaseUnavailable();
            if (request.CharacterId == 0 && string.IsNullOrWhiteSpace(request.Account))
                return Results.Json(new { error = "请指定要断开的角色或账号" }, statusCode: 400);
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪" }, statusCode: 503);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var reply = await storage.CallAdminAsync(
                new("kick") { CharacterId = request.CharacterId, Account = request.Account },
                timeout.Token);
            audit.Append(new(DateTimeOffset.UtcNow, "Kick", reply.Status,
                request.Account ?? "", request.CharacterId, $"#{request.CharacterId}",
                Guid.NewGuid().ToString("D"), reply.Reason ?? reply.Status));
            return reply.Status == "Disconnected"
                ? Results.Json(new { success = true, status = reply.Status, message = reply.Reason })
                : Results.Json(new { success = false, status = reply.Status, error = reply.Reason ?? reply.Status }, statusCode: 409);
        });

        app.MapGet("/api/s9a1/audit", (HttpRequest request) =>
        {
            int Parse(string key, int fallback) => int.TryParse(request.Query[key], out int v) ? v : fallback;
            var (total, entries) = audit.Query(
                request.Query["account"].ToString(),
                request.Query["action"].ToString(),
                request.Query["q"].ToString(),
                Parse("offset", 0),
                Parse("limit", 50));
            return Results.Json(new { total, entries });
        });

        app.MapGet("/api/s9a1/audit/csv", (HttpRequest request) =>
        {
            byte[] csv = audit.ExportCsv(
                request.Query["account"].ToString(),
                request.Query["action"].ToString(),
                request.Query["q"].ToString());
            string filename = $"gm-audit-{DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd-HHmmss}.csv";
            return Results.File(csv, "text/csv; charset=utf-8", filename);
        });
    }
}
