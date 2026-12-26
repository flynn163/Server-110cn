using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed record GmWebQuestChapterRequest(ushort CharacterId, string ChapterKey, Guid RequestId, string SourceIdentity);

public static partial class GmWebCommand
{
    private static void MapQuestChapters(
        WebApplication app,
        bool client110,
        GmBackend? storage,
        string? source,
        string pvfHash,
        LocalGmPolicy policy,
        SemaphoreSlim grants,
        GmWebAuditLog? audit = null)
    {
        app.MapGet("/api/s9a1/quest-chapters", () => Results.Json(new
        {
            enabled = client110,
            chapters = client110
                ? LocalPastQuestsRules.Client110MainlineChapters.Select(c => new
                {
                    key = c.Key,
                    label = c.Label,
                    stopAtQuestId = c.StopAtQuestId,
                    nextStartQuestId = c.NextStartQuestId,
                    summary = c.Summary
                }).ToArray()
                : []
        }));

        app.MapPost("/api/s9a1/quest-chapter", async (GmWebQuestChapterRequest request, HttpContext context) =>
        {
            if (!client110)
                return Results.Json(new { error = "当前不是 110 级服务端模式，不支持 110 主线章节定位" }, statusCode: 400);
            var chapter = LocalPastQuestsRules.FindClient110Chapter(request?.ChapterKey);
            if (request is null || request.CharacterId == 0 || request.RequestId == Guid.Empty || chapter is null)
                return Results.Json(new { error = "角色、章节选项或请求编号无效", status = "Rejected" }, statusCode: 400);
            if (storage is null)
                return DatabaseUnavailable();
            if (request.SourceIdentity != source)
                return Results.Json(new { error = "数据源已变化，请刷新页面后重试" }, statusCode: 409);
            var roles = await storage.ReadAsync(context.RequestAborted, request.CharacterId);
            if (roles.Status != CharacterDirectoryStatus.Ready)
                return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(row => row.CharacterId == request.CharacterId);
            if (target is null)
                return Results.Json(new { error = "角色不属于当前存档", status = "Rejected" }, statusCode: 400);
            if (!policy.CanOperate(target.Account))
                return Results.Json(new { error = "此账号未授权运营操作", status = "Forbidden" }, statusCode: 403);
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪，请稍后重试" }, statusCode: 503);
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条 GM 操作，请稍后重试" }, statusCode: 409);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var intent = new LocalGmQuestChapterCommand(target.Account, request.CharacterId, chapter.Key,
                    request.RequestId, "110CN GM Web 主线章节定位");
                var reply = await storage.CallQuestChapterAsync(intent, timeout.Token);
                bool ok = reply.Status is "Granted" or "Unchanged" && reply.ReadBack;
                ushort[] preserved = reply.PreservedQuests ?? [];
                string detail = ok
                    ? $"清理前置任务 {reply.ClearedQuests} 条" + (preserved.Length > 0 ? $"，保留未清理任务 {preserved.Length} 条" : "")
                    : reply.Reason ?? reply.Status;
                audit?.Append(new(DateTimeOffset.UtcNow, "QuestChapter", reply.Status, target.Account, target.CharacterId, target.Name,
                    request.RequestId.ToString("D"), $"110主线章节：{chapter.Label}", detail));
                return ok
                    ? Results.Json(new
                    {
                        success = true,
                        status = reply.Status,
                        characterId = request.CharacterId,
                        characterName = target.Name,
                        chapterKey = chapter.Key,
                        chapterLabel = chapter.Label,
                        clearedQuests = reply.ClearedQuests,
                        preservedQuests = preserved
                    })
                    : Results.Json(new
                    {
                        success = false,
                        error = Explain(reply.Reason ?? reply.Status),
                        status = reply.Status
                    }, statusCode: 409);
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            {
                return Results.Json(new
                {
                    success = false,
                    error = "主线章节定位未确认：" + error.Message
                }, statusCode: 503);
            }
            finally { grants.Release(); }
        });
    }
}
