using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using System.Text.Json;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> accountMailGates = new(StringComparer.Ordinal);
    private readonly LocalGmMailOutbox mailOutbox = new(root, databaseId);
    private Guid? mailPumpAfter;

    private static LocalAccountSnapshot? MailOwner(GameSession session)
    {
        var snapshot = session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        return snapshot.Active && account is not null && LocalEntryRules.Owns(account, session.Id) ? account : null;
    }

    private async Task PumpMailAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            try { await PumpWalletAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error) { log.LogWarning(error, "OperatorWalletOutboxRetry"); }
            try
            {
                var targets = _sessions.Values.Select(MailOwner).OfType<LocalAccountSnapshot>()
                    .Where(account => account.Selected is { Gameplay.Initialized: true })
                    .Select(account => (account.Account, account.Selected!.Id)).ToHashSet();
                var pending = mailOutbox.Pending().Where(e => policy.OperatorAllAccounts && offlineStore is not null
                    || targets.Contains((e.Intent.Account, e.Intent.Character)));
                foreach (var entry in PendingWindow(pending, e => e.Intent.OperationId, mailPumpAfter))
                {
                    token.ThrowIfCancellationRequested();
                    mailPumpAfter = entry.Intent.OperationId;
                    await GrantMailAsync(entry.Intent, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error) { log.LogWarning(error, "OperatorMailOutboxRetry"); }
        }
    }
    private static bool IsPermanentOperatorRejection(LocalGmOperatorReply reply) => reply.Status == "Forbidden"
        || reply.Status == "Rejected" && reply.Reason is not ("Operator wallet grants require a ready town owner"
            or "GM mail grants require a ready town owner" or "Operator target is not available on the current account owner")
        && !(reply.Reason?.StartsWith("Operator target is not the currently selected", StringComparison.Ordinal) ?? false);
    private LocalGmOperatorReply QueueMail(LocalGmMailGrantCommand intent, string resourceHash)
    {
        var entry = mailOutbox.Enqueue(intent, resourceHash);
        return QueuedReply(entry);
    }
    private static async Task<LocalGmOperatorReply> QueueDisconnectedMailAsync(
        string root, Guid expectedDatabaseId, LocalGmMailGrantCommand intent, CancellationToken token)
    {
        using var effective = EffectiveConfiguration.Load(root);
        LocalFixedExpirationPolicy.DisableFixedExpirations = effective.Settings.GetValue<bool>("Gameplay:DisableFixedExpirations");
        LocalFixedExpirationPolicy.DisableAllItemExpirations = effective.ResourceBudget.IsClient110 && LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = effective.ResourceBudget.IsClient110
            || effective.Settings.GetValue<bool>("Server:Client110BridgeEnabled");
        var policy = new LocalGmPolicy(effective.Settings.GetSection("Gameplay:GmAccounts").Get<string[]>() ?? [],
            effective.Settings.GetValue<bool>("Gameplay:OperatorGmEnabled"));
        if (!policy.CanOperate(intent.Account)) return new("Forbidden", intent.OperationId, "目标账号未授权 GM。");
        var storage = MySqlRuntimeConfiguration.Load(effective.Settings);
        if (storage.DatabaseId != expectedDatabaseId)
            return new("NotSent", intent.OperationId, "逻辑库身份已变化，离线请求未保存。");
        var outbox = new LocalGmMailOutbox(root, storage.DatabaseId);
        if (outbox.Read(intent.OperationId) is { } saved)
        {
            if (saved.Intent != intent) return new("Rejected", intent.OperationId, "Mail operation conflicts with its saved intent");
            if (saved.State != "Queued") return QueuedReply(saved);
        }
        var roles = await new MySqlCharacterDirectory(storage.Factory, storage.DatabaseId).ReadAsync(token, intent.Character);
        if (roles.Status != CharacterDirectoryStatus.Ready)
            return new("NotSent", intent.OperationId, "角色目录当前不可用，离线请求未保存。");
        if (!roles.Characters.Any(role => role.CharacterId == intent.Character && role.Account == intent.Account))
            return new("Rejected", intent.OperationId, "角色不属于当前 S9A1 存档。");
        if (intent.IsGoldOnly)
        {
            LocalGmOfflineGrantRules.ValidateMailIntent(intent, null);
            token.ThrowIfCancellationRequested();
            return QueuedReply(outbox.Enqueue(intent, LocalGmOfflineGrantRules.GoldOnlyResourceHash));
        }
        using var resources = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath, budgetPolicy: effective.ResourceBudget);
        if (intent.Weiyang is not null)
        {
            var odd = new LocalWeiyangOddCatalog(resources);
            var assets = new LocalWeiyangAssetCatalog(resources, odd, new LocalWeiyangDungeonCatalog(resources));
            assets.Prepare();
            var rules = new LocalGmWeiyangMailRules(odd, assets);
            string resourceHash = rules.ResourceHash(intent);
            token.ThrowIfCancellationRequested();
            return QueuedReply(outbox.Enqueue(intent, resourceHash));
        }
        var items = new LocalPvfItemTemplates(resources); items.PrepareGm(intent.TemplateId);
        var template = items.GetGm(intent.TemplateId);
        if (template is null)
        {
            var special = new LocalCommerceCatalog(resources).TryPrepareGmSpecial(intent.TemplateId);
            if (special is null)
                return new("Rejected", intent.OperationId, "物品不支持普通邮件附件，或数量超过 PVF 上限。");
            LocalGmOfflineGrantRules.ValidateSpecialMailIntent(intent, special);
            token.ThrowIfCancellationRequested();
            return QueuedReply(outbox.Enqueue(intent, special.Template.ResourceHash));
        }
        if (intent.Count == 0 || intent.Count > template.StackLimit || template.Kind != LocalItemKind.Stackable && intent.Count != 1)
            return new("Rejected", intent.OperationId, "物品不支持普通邮件附件，或数量超过 PVF 上限。");
        token.ThrowIfCancellationRequested();
        return QueuedReply(outbox.Enqueue(intent, template.ResourceHash));
    }

    private static LocalGmOperatorReply QueuedReply(LocalGmMailOutbox.Entry entry)
    {
        var reply = entry.Result is null
            ? new LocalGmOperatorReply("Queued", entry.Intent.OperationId, "投递请求已保存，正在等待安全发放或核对回执；到账尚未确认。", ReadBack: true)
            : JsonSerializer.Deserialize<LocalGmOperatorReply>(entry.Result)
                ?? throw new InvalidDataException("Mail intent result is absent.");
        if (entry.State == "Delivered" && (reply.OperationId != entry.Intent.OperationId || !reply.ReadBack
            || reply.Status is not ("Granted" or "Replay") || reply.MailGrant is null))
            throw new InvalidDataException("Mail terminal confirmation is invalid.");
        return entry.State == "Delivered" ? reply with { Status = "Replay" } : reply;
    }
}
