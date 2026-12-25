using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> GrantMailAsync(LocalGmMailGrantCommand intent, CancellationToken token)
    {
        var gate = accountMailGates.GetOrAdd(intent.Account ?? string.Empty, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        LocalGmOperatorReply? completed = null;
        try
        {
            var reply = await GrantMailCoreAsync(intent, token);
            completed = reply.ReadBack && reply.Status is ("Granted" or "Replay") ? reply : null;
            if (mailOutbox.Read(intent.OperationId) is { State: "Queued" } saved && saved.Intent == intent)
            {
                if (reply.ReadBack && reply.Status is ("Granted" or "Replay") && reply.MailGrant is not null)
                    mailOutbox.Complete(intent, "Delivered", JsonSerializer.Serialize(reply));
                else if (IsPermanentOperatorRejection(reply))
                    mailOutbox.Complete(intent, "Rejected", JsonSerializer.Serialize(reply));
            }
            return reply;
        }
        catch (Exception error) when (completed is not null && (error is InvalidDataException or JsonException))
        { return new("Unconfirmed", intent.OperationId, error.Message); }
        finally { gate.Release(); }
    }
    public async Task<LocalGmMailBatchReply> GrantMailBatchAsync(LocalGmMailBatchCommand batch, CancellationToken token)
    {
        if (batch.Items is null || batch.Items.Length is 0 or > 100)
            throw new InvalidDataException("Mail batch must contain between 1 and 100 intents");
        if (items is not null)
        {
            foreach (uint templateId in batch.Items.Where(x => x.Weiyang is null && !x.IsGoldOnly).Select(x => x.TemplateId).Distinct())
            {
                try { items.PrepareGm(templateId); }
                catch (Exception error) when (error is InvalidDataException or IOException) { }
            }
        }
        var replies = new LocalGmOperatorReply[batch.Items.Length];
        var groups = batch.Items
            .Select((intent, index) => (Intent: intent, Index: index))
            .GroupBy(row => row.Intent.Account ?? string.Empty, StringComparer.Ordinal)
            .ToArray();
        using var concurrency = new SemaphoreSlim(8, 8);
        var tasks = groups.Select(async group =>
        {
            await concurrency.WaitAsync(token);
            try
            {
                foreach (var item in group)
                {
                    token.ThrowIfCancellationRequested();
                    try { replies[item.Index] = await GrantMailAsync(item.Intent, token); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        string status = error is JsonException or InvalidDataException ? "Rejected" : "Unconfirmed";
                        string reason = error.Message.Length <= 512 ? error.Message : error.Message[..512];
                        replies[item.Index] = new(status, item.Intent.OperationId, reason);
                    }
                }
            }
            finally { concurrency.Release(); }
        });
        await Task.WhenAll(tasks);
        return new(replies);
    }
    private async Task<LocalGmOperatorReply> GrantMailCoreAsync(LocalGmMailGrantCommand intent, CancellationToken token)
    {
        if (!policy.CanOperate(intent.Account))
            return new("Forbidden", intent.OperationId, "Account is not authorized for operator mail grants");
        var pending = mailOutbox.Read(intent.OperationId);
        if (pending is not null)
        {
            if (pending.Intent != intent) return new("Rejected", intent.OperationId, "Mail operation conflicts with its saved intent");
            if (pending.State != "Queued") return QueuedReply(pending);
        }
        LocalGmOperatorReply Deferred(LocalGmOperatorReply reply) => pending is { State: "Queued" }
            && reply.Status != "Unconfirmed" && !IsPermanentOperatorRejection(reply) ? QueuedReply(pending) : reply;
        LocalItemTemplate? template = null;
        LocalGiftSpecialProduct? special = null;
        string resourceHash;
        try
        {
            if (intent.IsGoldOnly)
            {
                template = null;
                resourceHash = LocalGmOfflineGrantRules.GoldOnlyResourceHash;
            }
            else if (intent.Weiyang is not null)
            {
                if (weiyangMail is null) throw new InvalidDataException("此主服尚未启用辟邪玉和玉荣定制邮件");
                template = weiyangMail.Template(intent.TemplateId);
                resourceHash = weiyangMail.ResourceHash(intent);
            }
            else
            {
                if (items is null) throw new InvalidDataException("PVF item catalog is unavailable");
                items.PrepareGm(intent.TemplateId);
                template = items.GetGm(intent.TemplateId);
                if (template is not null)
                {
                    resourceHash = template.ResourceHash;
                }
                else
                {
                    special = commerce?.TryPrepareGmSpecial(intent.TemplateId);
                    if (special is null)
                        throw new InvalidDataException("PVF item or equipment ID is unknown or unsupported");
                    LocalGmOfflineGrantRules.ValidateSpecialMailIntent(intent, special);
                    resourceHash = special.Template.ResourceHash;
                }
            }
            if (pending is { } queued && queued.ResourceHash != resourceHash)
                return new("Rejected", intent.OperationId, "物品资源已变化，原离线投递未执行，请重新选择物品发送。");
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            return new("Rejected", intent.OperationId, error.Message);
        }
        if (policy.OperatorAllAccounts && offlineStore is not null && pending is null)
            pending = mailOutbox.Enqueue(intent, resourceHash);
        var owners = _sessions.Values.Select(session => (Session: session, Account: MailOwner(session)))
            .Where(row => row.Account?.Account == intent.Account)
            .OrderByDescending(row => row.Account!.Epoch).Take(2).ToArray();
        // A connection being replaced can retain its old snapshot until it closes.
        // Route only to the newest epoch. SQL still verifies the durable owner.
        if (owners.Length == 2 && owners[0].Account!.Epoch == owners[1].Account!.Epoch)
            return QueueMail(intent, resourceHash);
        var owner = owners.FirstOrDefault();
        bool eligible = owner.Account is { } account
            && (account.Selected is { Gameplay.Initialized: true } selected && selected.Id == intent.Character
                || policy.OperatorAllAccounts && account.Characters.Any(row => row.Id == intent.Character && row.Gameplay.Initialized));
        if (!eligible)
        {
            if (policy.OperatorAllAccounts && offlineStore is not null)
            {
                try
                {
                    var result = special is not null
                        ? await offlineStore.GrantSpecialMailAsync(intent, special, token)
                        : await offlineStore.GrantMailAsync(intent, template, token);
                    var reply = OfflineReply(result, intent.Account, intent.Character, intent.OperationId,
                        mail: intent, template: template, mailResourceHash: resourceHash, specialDirect: special is not null);
                    if (reply is not null) return reply;
                }
                catch (Exception error) when (error is InvalidDataException or JsonException)
                { return new("Unconfirmed", intent.OperationId, error.Message); }
            }
            return QueueMail(intent, resourceHash);
        }
        var session = owner.Session!;
        try
        {
        var first = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected mail owner result");
        if (first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return Deferred(new(first.Status, intent.OperationId, first.Reason));
        var read = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected mail readback result");
        if (read.Result != LocalGmStatus.Replay || read.Assets is not { } assets)
            return new("Unconfirmed", intent.OperationId, "Mail owner reported a completed grant but cold readback was not confirmed");
        if (!assets.Receipts.TryGetValue($"gm-mail:{intent.OperationId:N}", out var receipt))
            throw new InvalidDataException("Committed mail receipt is absent");
        var result = JsonSerializer.Deserialize<LocalGmMailAuditResult>(receipt.Result)
            ?? throw new InvalidDataException("Committed mail result is absent");
        if (first.Result == LocalGmStatus.Granted)
        {
            if (special is not null
                && read.Account.Selected is { } active && active.Id == intent.Character
                && findOnlineContext?.Invoke(session.Id) is { TrySendBatch: { } push } onlineContext)
            {
                push(BuildOnlineSpecialPushFrames(active, assets, special.Template.Kind, onlineContext.Client110Bridge, onlineContext.PetNames), () => true);
            }
            else if (special is null)
            {
                NotifyOnlineMailDelivered(intent.Character, first.Account);
            }
        }
        log.LogInformation("OperatorMailResult {OperationId} {Account} {Character} {TemplateId} {Count} {MailId} {Status}",
            intent.OperationId, intent.Account, intent.Character, intent.TemplateId, intent.Count, result.MailId, first.Status);
        return new(first.Status, intent.OperationId, CurrentCera: assets.Cera,
            CharacterRevision: assets.Revision, AccountRevision: assets.AccountRevision, ReadBack: true,
            CurrentGold: assets.Gold, MailGrant: result);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        { return new("Unconfirmed", intent.OperationId, error.Message); }
    }

    internal static byte[][] BuildOnlineSpecialPushFrames(
        LocalCharacter active,
        LocalAssetsSnapshot assets,
        LocalSpecialItemKind kind,
        bool client110Bridge,
        ILocalPetNameCatalog? petNames = null)
    {
        var state = active.Gameplay.SpecialAssets;
        if (kind == LocalSpecialItemKind.Avatar)
        {
            var avatars = state.Items.Where(r => r.Location == 1 && r.Avatar is not null)
                .Select(LocalSpecialAssetsModule.ItemView).ToArray();
            byte[] bag = client110Bridge
                ? Client110MallGiftPackets.AvatarBag188(avatars, state.AvatarExpansion)
                : LocalSpecialAssetsPackets.AvatarBag(avatars, state.AvatarExpansion);
            return [PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, 0, bag)];
        }
        if (kind is LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact)
        {
            var frames = new List<byte[]>(8);
            var petBagItems = state.Items.Where(r => r.Location == 7).Select(LocalSpecialAssetsModule.ItemView).ToArray();
            var supplies = assets.Items.Where(r => r.Location == 7 && r.Template.PetConsumable)
                .Select(LocalAssetsModule.ItemView).ToArray();
            byte[] petBag = client110Bridge
                ? Client110MallGiftPackets.PetBag188(petBagItems, supplies)
                : LocalSpecialAssetsPackets.PetBag(petBagItems, supplies);
            frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, 0, petBag));

            var allPets = state.Items.Where(r => r.Pet is not null).ToArray();
            if (allPets.Length > 0)
            {
                var creatures = allPets
                    .Select(r => LocalSpecialAssetsModule.CreatureView(r, state.TownDisplay, petNames))
                    .ToArray();
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110MallGiftPackets.CreaturesNoticeOpcode, 0, LocalSpecialAssetsPackets.Creatures(creatures)));
                if (client110Bridge && active.Id != 0)
                {
                    foreach (var petRow in allPets.OrderBy(r => r.Pet!.NativeSerial))
                    {
                        var p = petRow.Pet!;
                        if (p.NativeSerial != 0 && p.Satiety <= 100)
                        {
                            frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                                Client110MallGiftPackets.PetSatietyNoticeOpcode, 0,
                                Client110MallGiftPackets.PetSatiety10(p.NativeSerial, p.Satiety, active.Id)));
                        }
                    }
                }
            }
            return frames.ToArray();
        }
        return BuildOnlineRunePushFrames(active, client110Bridge);
    }

    internal static byte[][] BuildOnlineRunePushFrames(LocalCharacter active, bool client110Bridge)
    {
        byte[] runeBag = client110Bridge
            ? Client110MallGiftPackets.RuneBag188(active.Gameplay.SpecialAssets.Items
                .Where(r => r.Location == 46 && r.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone)
                .Select(LocalSpecialAssetsModule.ItemView).ToArray())
            : LocalSpecialAssetsModule.RuneBagPacket(active);
        byte[] runeWorn = client110Bridge
            ? Client110MallGiftPackets.RuneWorn188(active.Gameplay.SpecialAssets.Items
                .Where(r => r.Location == 3 && r.Template.Kind == LocalSpecialItemKind.RuneTotem)
                .Select(LocalSpecialAssetsModule.ItemView).ToArray())
            : LocalSpecialAssetsModule.RuneWornPacket(active);
        return
        [
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, 0, runeBag),
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 14, 0, runeWorn)
        ];
    }

    public static async Task<LocalGmOperatorReply> CallMailAsync(string root, LocalGmMailGrantCommand intent,
        CancellationToken token, Guid databaseId = default)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(root, databaseId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(1000, token); }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        { return new("NotConnected", intent.OperationId, "未连接到服务端；请求尚未发送。"); }
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(intent, Json), token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe, token), Json)
            ?? throw new InvalidDataException("Mail response is absent");
    }

    public static async Task<LocalGmMailBatchReply> CallMailBatchAsync(string root, LocalGmMailBatchCommand batch,
        CancellationToken token, Guid databaseId = default)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(root, databaseId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(2000, token); }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return new(batch.Items.Select(intent => new LocalGmOperatorReply("NotConnected", intent.OperationId, "未连接到服务端；请求尚未发送。")).ToArray());
        }
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(batch, Json), token);
        return JsonSerializer.Deserialize<LocalGmMailBatchReply>(await ReadFrameAsync(pipe, token), Json)
            ?? throw new InvalidDataException("Mail batch response is absent");
    }

    public static async Task<int> RunMailClientAsync(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int at = 0; at < args.Length; at += 2)
            if (at + 1 >= args.Length || args[at] is not ("--root" or "--database-id" or "--gm-mail" or "--template" or "--count" or "--account" or "--character" or "--reason" or "--jade")
                || !values.TryAdd(args[at], args[at + 1]))
                throw new ArgumentException("Mail arguments require --gm-mail <operation-id> --template --count --account --character --reason with optional --root, --database-id and --jade");
        string Value(string key) => values.TryGetValue(key, out var value) ? value : throw new ArgumentException("Missing " + key);
        if (!uint.TryParse(Value("--template"), NumberStyles.None, CultureInfo.InvariantCulture, out var template)
            || !uint.TryParse(Value("--count"), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || !ushort.TryParse(Value("--character"), NumberStyles.None, CultureInfo.InvariantCulture, out var character)
            || !Guid.TryParse(Value("--gm-mail"), out var operation)
            || template == 0 || count == 0 || character == 0)
            throw new ArgumentException("Invalid mail arguments");
        var intent = new LocalGmMailGrantCommand(Value("--account"), character, template, count, operation, Value("--reason"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string root = values.GetValueOrDefault("--root", Directory.GetCurrentDirectory());
        if (values.TryGetValue("--jade", out var options))
        {
            using var config = EffectiveConfiguration.Load(root);
            using var resources = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath, budgetPolicy: config.ResourceBudget);
            var catalog = new LocalWeiyangOddCatalog(resources);
            catalog.Prepare();
            intent = intent with { Weiyang = LocalGmWeiyangMailRules.ParseOptions(catalog, template, options) };
        }
        Guid target = MySqlRuntimeConfiguration.OperatorDatabaseId(root, values.GetValueOrDefault("--database-id"));
        var result = await CallMailAsync(root, intent, timeout.Token, target);
        if (result.Status == "NotConnected")
        {
            try { result = await QueueDisconnectedMailAsync(root, target, intent, timeout.Token); }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
            { result = new("NotSent", operation, "离线投递未保存：" + error.Message); }
        }
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay" or "Queued") && result.ReadBack ? 0 : 1;
    }
}
