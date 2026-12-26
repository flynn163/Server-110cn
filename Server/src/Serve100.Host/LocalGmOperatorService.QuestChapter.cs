using System.IO.Pipes;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> ApplyQuestChapterAsync(LocalGmQuestChapterCommand intent, CancellationToken token)
    {
        if (!policy.CanOperate(intent.Account))
            return new("Forbidden", intent.OperationId, "Account has no operator permission");
        var chapter = LocalPastQuestsRules.FindClient110Chapter(intent.ChapterKey);
        if (chapter is null)
            return new("Rejected", intent.OperationId, "未知的 110 级主线章节键名");
        var candidates = _sessions.Values
            .Where(session => session.Snapshot.Active
                && session.Snapshot.Get<LocalAccountSnapshot>() is { } account
                && LocalEntryRules.Owns(account, session.Id)
                && account.Account == intent.Account
                && account.Selected?.Id == intent.Character)
            .OrderByDescending(session => session.Snapshot.Get<LocalAccountSnapshot>()!.Epoch)
            .ToArray();
        if (candidates.Length == 0)
            return new("Rejected", intent.OperationId, "请先用该角色登录并进入城镇后再执行主线章节定位");
        if (candidates.Length > 1
            && candidates[0].Snapshot.Get<LocalAccountSnapshot>()!.Epoch == candidates[1].Snapshot.Get<LocalAccountSnapshot>()!.Epoch)
        {
            return new("Rejected", intent.OperationId, "角色当前在线归属不唯一，请稍后重试");
        }

        var session = candidates[0];
        var priorAssets = session.Snapshot.Get<LocalAssetsSnapshot>();
        var outcome = (await session.SubmitAsync(intent, token)).Outcome as LocalGameplayOutcome
            ?? throw new InvalidDataException("Unexpected quest chapter owner result");
        if (outcome.Result is not (LocalGameplayStatus.Completed or LocalGameplayStatus.Unchanged))
            return new(outcome.Result.ToString(), intent.OperationId, outcome.Reason);

        var updated = outcome.Account.Selected;
        int clearedCount = updated?.Gameplay.Quests.Cleared.Count ?? 0;
        ushort[]? preserved = chapter.Key.Equals("complete_active",StringComparison.OrdinalIgnoreCase)
            ? updated?.Gameplay.Quests.Active.Keys.Order().ToArray()
            : null;
        if (updated is not null && findOnlineContext?.Invoke(session.Id) is { Client110Bridge: true } onlineContext)
        {
            try
            {
                await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(
                    onlineContext, 0, updated, quests, outcome.Assets, token, unlockSpecialChannelQuests);
                if (outcome.Assets is { } afterAssets
                    && (priorAssets is null || !LocalItemRules.SameAssets(priorAssets, afterAssets)))
                {
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(
                        onlineContext, 0, priorAssets, afterAssets, token);
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // 持久化已完成，客户端下次切图或重登会自动同步最新任务状态。
            }
        }

        string status = outcome.Result == LocalGameplayStatus.Completed ? "Granted" : "Unchanged";
        return new(status, intent.OperationId, Reason: chapter.Label,
            CharacterRevision: updated?.Revision ?? 0,
            AccountRevision: outcome.Assets?.AccountRevision ?? 0,
            ReadBack: true,
            ClearedQuests: clearedCount,
            PreservedQuests: preserved);
    }

    public static async Task<LocalGmOperatorReply> CallQuestChapterAsync(
        string root,
        LocalGmQuestChapterCommand intent,
        CancellationToken token,
        Guid databaseId = default)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(root, databaseId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000, token);
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(intent, Json), token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe, token), Json)
            ?? throw new InvalidDataException("Quest chapter response is absent");
    }
}
