using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed record GmWebCreditRequest(ushort CharacterId, long Amount, Guid RequestId, string SourceIdentity);
public sealed record GmWebCreditBatchRequest(GmWebCreditRequest[] Requests);

public static partial class GmWebCommand
{
    public static bool ValidCredit(GmWebCreditRequest request)
    {
        Span<byte> identity = stackalloc byte[16];
        request.RequestId.TryWriteBytes(identity);
        return request.CharacterId != 0 && request.Amount is > 0 and <= int.MaxValue
            && BinaryPrimitives.ReadUInt16LittleEndian(identity) == request.CharacterId
            && identity[2] == 0x57 && identity[3] == 0x31;
    }

    public static void FreezeCredit(string root, GmWebCreditRequest request) => FreezeCreditCore(root, request, flushToDisk: true);

    private static void FreezeCreditCore(string root, GmWebCreditRequest request, bool flushToDisk)
    {
        string folder = Path.Combine(root, "runtime", "gm-web", "requests");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, request.RequestId.ToString("N") + ".json");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new { Operation = "Credit", Request = request });
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("请求编号已绑定其他目标或充值参数，请重试原请求");
            return;
        }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        if (flushToDisk) file.Flush(true);
    }

    private static void MapCredit(WebApplication app, string root,
        GmBackend? storage, string? source, string pvfHash, LocalGmPolicy policy, SemaphoreSlim grants, GmWebAuditLog? audit = null)
    {
        app.MapPost("/api/s9a1/credit", async (GmWebCreditRequest request, HttpContext context) =>
        {
            if (!ValidCredit(request))
                return Results.Json(new { error = "角色、点券金额或角色绑定请求编号无效", status = "Rejected" }, statusCode: 400);
            if (storage is null) return DatabaseUnavailable();
            if (request.SourceIdentity != source)
                return Results.Json(new { error = "数据源已变化，请保留原请求并回到原服务端核对" }, statusCode: 409);
            var roles = await storage.ReadAsync(context.RequestAborted, request.CharacterId);
            if (roles.Status != CharacterDirectoryStatus.Ready) return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(row => row.CharacterId == request.CharacterId);
            if (target is null)
                return Results.Json(new { error = "角色不属于当前存档", status = "Rejected" }, statusCode: 400);
            if (!policy.CanOperate(target.Account))
                return Results.Json(new { error = "此账号未授权运营充值", status = "Forbidden" }, statusCode: 403);
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪，请保留原请求" }, statusCode: 503);
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条发放，请稍后重试原请求" }, statusCode: 409);
            try
            {
                FreezeCredit(root, request);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var intent = new LocalGmWalletGrantCommand(target.Account, request.CharacterId, request.Amount, 0,
                    request.RequestId, "DNF100 云服 GM 点券充值");
                var reply = await storage.CallWalletAsync(intent, timeout.Token);
                bool confirmed = (reply.Status is "Granted" or "Replay") && reply.ReadBack && reply.WalletGrant is not null;
                bool queued = reply.Status == "Queued" && reply.ReadBack;
                audit?.Append(new(DateTimeOffset.UtcNow, "Credit", reply.Status, target.Account, target.CharacterId, target.Name,
                    request.RequestId.ToString("D"), $"点券 +{request.Amount:N0}",
                    confirmed ? $"余额 {reply.CurrentCera:N0}" : reply.Reason));
                return confirmed || queued
                    ? Results.Json(new { success = true, queued, readBack = true, requestId = request.RequestId,
                        status = reply.Status, currentCera = reply.CurrentCera, account = target.Account, amount = request.Amount })
                    : Results.Json(new { success = false, error = Explain(reply.Reason ?? reply.Status),
                        status = reply.Status, requestId = request.RequestId }, statusCode: 409);
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            {
                return Results.Json(new { success = false, error = "充值结果未确认：" + error.Message + "。请保留并重试原请求。",
                    requestId = request.RequestId }, statusCode: 503);
            }
            finally { grants.Release(); }
        });

        app.MapPost("/api/s9a1/credit-batch", async (GmWebCreditBatchRequest batch, HttpContext context) =>
        {
            if (batch?.Requests is null || batch.Requests.Length is 0 or > 100)
                return Results.Json(new { error = "每批点券充值请求数量必须为 1–100 条" }, statusCode: 400);
            if (storage is null) return DatabaseUnavailable();
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪，请保留原请求" }, statusCode: 503);
            var roles = await storage.ReadAsync(context.RequestAborted);
            if (roles.Status != CharacterDirectoryStatus.Ready) return DatabaseUnavailable();
            var roleById = roles.Characters.ToDictionary(row => row.CharacterId);
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一批发放，请稍后重试" }, statusCode: 409);
            try
            {
                var results = new object?[batch.Requests.Length];
                var pending = new List<(int Index, GmWebCreditRequest Request, LocalCharacterDirectoryEntry Target, LocalGmWalletGrantCommand Intent)>();
                var seenIds = new HashSet<Guid>();
                for (int i = 0; i < batch.Requests.Length; i++)
                {
                    var req = batch.Requests[i];
                    if (req is null || !ValidCredit(req))
                    { results[i] = new { success = false, error = "角色、点券金额或请求编号无效", status = "Rejected", requestId = req?.RequestId ?? Guid.Empty }; continue; }
                    if (!seenIds.Add(req.RequestId))
                    { results[i] = new { success = false, error = "同一批次包含重复请求编号", status = "Rejected", requestId = req.RequestId }; continue; }
                    if (req.SourceIdentity != source)
                    { results[i] = new { success = false, error = "数据源已变化，请刷新页面后重试", status = "SourceMismatch", requestId = req.RequestId }; continue; }
                    if (!roleById.TryGetValue(req.CharacterId, out var target))
                    { results[i] = new { success = false, error = "角色不属于当前存档", status = "Rejected", requestId = req.RequestId }; continue; }
                    if (!policy.CanOperate(target.Account))
                    { results[i] = new { success = false, error = "此账号未授权运营充值", status = "Forbidden", requestId = req.RequestId }; continue; }
                    try { FreezeCreditCore(root, req, flushToDisk: false); }
                    catch (InvalidDataException error)
                    { results[i] = new { success = false, error = error.Message, status = "Rejected", requestId = req.RequestId }; continue; }
                    var intent = new LocalGmWalletGrantCommand(target.Account, req.CharacterId, req.Amount, 0,
                        req.RequestId, "DNF100 云服 GM 批量点券充值");
                    pending.Add((i, req, target, intent));
                }
                if (pending.Count > 0)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                    timeout.CancelAfter(TimeSpan.FromSeconds(120));
                    var batchReply = await storage.CallWalletBatchAsync(
                        new(pending.Select(p => p.Intent).ToArray()), timeout.Token);
                    if (batchReply.Replies is null || batchReply.Replies.Length != pending.Count)
                        throw new IOException("批量点券充值回执数量与请求不一致");
                    for (int k = 0; k < pending.Count; k++)
                    {
                        var (index, req, target, _) = pending[k];
                        var reply = batchReply.Replies[k];
                        bool confirmed = (reply.Status is "Granted" or "Replay") && reply.ReadBack && reply.WalletGrant is not null;
                        bool queued = reply.Status == "Queued" && reply.ReadBack;
                        audit?.Append(new(DateTimeOffset.UtcNow, "Credit", reply.Status, target.Account, target.CharacterId, target.Name,
                            req.RequestId.ToString("D"), $"点券 +{req.Amount:N0}",
                            confirmed ? $"余额 {reply.CurrentCera:N0}" : reply.Reason));
                        results[index] = confirmed || queued
                            ? new { success = true, queued, readBack = true, requestId = req.RequestId, status = reply.Status,
                                currentCera = reply.CurrentCera, account = target.Account, amount = req.Amount }
                            : new { success = false, error = Explain(reply.Reason ?? reply.Status), status = reply.Status, requestId = req.RequestId };
                    }
                }
                return Results.Json(new { results });
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            { return Results.Json(new { error = "批量充值未确认：" + error.Message + "。请确认服务端和管理页已连接，然后核对原请求。" }, statusCode: 503); }
            finally { grants.Release(); }
        });
    }
}
