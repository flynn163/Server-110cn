using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalClient110RecipeDefinition(uint TemplateId, int MinimumLevel,
    ImmutableArray<(uint TemplateId, uint Count)> Materials, LocalItemTemplate Product, uint ProductCount);
public sealed record LocalClient110RecipeCommand(ushort Sequence, ushort Slot, ushort Count,
    LocalItemAsset Source, LocalClient110RecipeDefinition Definition, uint QualitySeed = 1) : SessionCommand;
public sealed record LocalClient110PortableEnchantCommand(ushort Sequence, LocalItemAsset Card, LocalItemAsset Target,
    LocalItemAsset Device, LocalEquipmentEnchantDefinition Enchant, LocalEquipmentCraftEquipmentDefinition Equipment) : SessionCommand;
public sealed record LocalClient110WorkshopPlan(SessionCommand Request, LocalAssetsSnapshot Assets, DateTimeOffset Time,
    LocalChannelTownScene? TownScene);

public sealed record LocalClient110WorkshopReplay(SessionCommand Request, long Revision, long AccountRevision,
    ushort CharacterId) : IModuleState;
public sealed record LocalClient110WorkshopOutcome(string Status, LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalAssetDebit> Debits = default, uint ProductId = 0, LocalClient110WorkshopReplay? Replay = null,
    string? Reason = null) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges => Status == "Used" && Assets is not null && Replay is not null
        ? [Account, Assets, Replay] : [];
}

public sealed class LocalClient110RecipeEnchantExecutor(ILocalAssetsStore store, ICommandExecutor inner) : ICommandExecutor
{
    public static (LocalAssetsSnapshot Assets, ImmutableArray<LocalAssetDebit> Debits) PlanRecipe(
        LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalClient110RecipeCommand request, DateTimeOffset now)
    {
        var definition = request.Definition;
        var rows = LocalItemRules.All(before);
        var source = RequireCurrent(rows, request.Source, now);
        if (source.Location != 0 || source.Slot != request.Slot || source.Template.Kind != LocalItemKind.Stackable
            || source.Template.TemplateId != definition.TemplateId || account.Selected!.Level < definition.MinimumLevel
            || request.Count == 0 || source.Count < request.Count)
            throw new InvalidDataException("Recipe design or count is not eligible");
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new(source.InstanceId, request.Count, source));
        foreach (var material in definition.Materials)
        {
            uint left = checked(material.Count * request.Count);
            foreach (var row in rows.Where(row => row.Location == 0 && row.InstanceId != source.InstanceId
                         && row.Template.TemplateId == material.TemplateId && row.Template.Kind == LocalItemKind.Stackable
                         && IsUsable(row, now)).OrderBy(row => row.Slot))
            {
                uint take = Math.Min(left, row.Count);
                debits.Add(new(row.InstanceId, take, row));
                left -= take;
                if (left == 0) break;
            }
            if (left != 0) throw new InvalidDataException("Required recipe materials are missing");
        }
        var frozenDebits = debits.ToImmutable();
        var grant = LocalGiftBoxRules.Grant(definition.Product, checked(definition.ProductCount * request.Count),
            now, request.QualitySeed);
        return (LocalAssetMutations.PlanChange(account, before, frozenDebits, [grant], new(),
            preferQuickSlots: false, debitTime: now), frozenDebits);
    }

    public static (LocalAssetsSnapshot Assets, ImmutableArray<LocalAssetDebit> Debits) PlanEnchant(
        LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalClient110PortableEnchantCommand request, DateTimeOffset now)
    {
        var rows = LocalItemRules.All(before);
        var card = RequireCurrent(rows, request.Card, now);
        var target = RequireCurrent(rows, request.Target, now);
        var device = RequireCurrent(rows, request.Device, now);
        var enchant = request.Enchant;
        var equipment = request.Equipment;
        byte stage = card.Attributes.EnchantUpgradeCount;
        if (card.Location != 0 || device.Location != 0 || card.InstanceId == device.InstanceId
            || card.Template.Kind != LocalItemKind.Stackable || device.Template.Kind != LocalItemKind.Stackable
            // 便携附魔与宝珠附魔一样仅替换卡片字段。神话装备须匹配当前装备定义，
            // 并由打造规则校验原有词条档案与五字节尾部，不能直接丢弃尾部再判断。
            || target.Location is not (0 or 3) || !LocalEquipmentCraftRules.Ordinary(target, allowMythology: true)
            || target.Attributes.Mythology is not null && (equipment.Rarity != 7
                || equipment.ResourceHash != target.Template.ResourceHash || equipment.TargetEquipmentSlot != target.Template.WornSlot)
            || enchant.CardTemplateId != card.Template.TemplateId || equipment.TemplateId != target.Template.TemplateId
            || card.Raw119[18] != stage || !enchant.UpgradeLevels.Contains(stage)
            || !enchant.EquipmentTypes.Contains(equipment.EquipmentType, StringComparer.OrdinalIgnoreCase)
            || !enchant.TargetRarities.IsEmpty && !enchant.TargetRarities.Contains(equipment.Rarity)
            || !enchant.TargetTemplateIds.IsEmpty && !enchant.TargetTemplateIds.Contains(equipment.TemplateId)
            || !enchant.LimitedTemplateIds.IsEmpty && !enchant.LimitedTemplateIds.Contains(equipment.TemplateId))
            throw new InvalidDataException("Portable enchant card or equipment is not eligible");
        ImmutableArray<LocalAssetDebit> debits = [new(card.InstanceId, 1, card), new(device.InstanceId, 1, device)];
        var debited = LocalAssetMutations.PlanChange(account, before, debits, [], new(), debitTime: now);
        var changed = LocalTitleEnchantCore.WithoutState(target);
        changed = LocalEquipmentCraftRules.WithAttributes(changed,
            changed.Attributes with { Enchantment = card.Template.TemplateId, EnchantUpgradeCount = stage });
        return (LocalItemRules.WithItems(debited, LocalItemRules.All(debited)
            .Select(row => row.InstanceId == target.InstanceId ? changed : row)), debits);
    }

    public static void ValidatePlan(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalClient110WorkshopPlan plan)
    {
        var expected = plan.Request switch
        {
            LocalClient110RecipeCommand recipe => PlanRecipe(account, before, recipe, plan.Time).Assets,
            LocalClient110PortableEnchantCommand enchant => PlanEnchant(account, before, enchant, plan.Time).Assets,
            _ => throw new InvalidDataException("Invalid recipe or portable enchant write proof")
        };
        if (!LocalItemRules.SameAssets(expected, plan.Assets))
            throw new InvalidDataException("Recipe or portable enchant assets differ from their frozen plan");
    }

    public static LocalAssetsSnapshot RestoreEnchantTarget(LocalAssetsSnapshot before, LocalAssetsSnapshot next,
        LocalClient110WorkshopPlan plan)
    {
        if (plan.Request is not LocalClient110PortableEnchantCommand enchant) return next;
        var original = LocalItemRules.All(before).Single(row => row.InstanceId == enchant.Target.InstanceId);
        return LocalItemRules.WithItems(next, LocalItemRules.All(next)
            .Select(row => row.InstanceId == original.InstanceId ? original : row));
    }

    private static LocalItemAsset RequireCurrent(ImmutableArray<LocalItemAsset> rows, LocalItemAsset expected, DateTimeOffset now)
        => rows.SingleOrDefault(row => row.Location == expected.Location && row.Slot == expected.Slot
            && LocalItemRules.Same(row, expected) && IsUsable(row, now))
            ?? throw new InvalidDataException("Recipe or enchant item changed, is locked, or expired");

    private static bool IsUsable(LocalItemAsset row, DateTimeOffset now)
        => !row.Attributes.Locked && row.Count > 0
            && !LocalFixedExpirationPolicy.IsExpired(row, now.ToUnixTimeSeconds());

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (LocalClient110RecipeCommand or LocalClient110PortableEnchantCommand))
            return await inner.ExecuteAsync(command, context, token);
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var before = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string status, string? reason = null)
            => new("Client110RecipeEnchant", new LocalClient110WorkshopOutcome(status, account, before, Reason: reason));
        if (!LocalEntryRules.Owns(account, context.SessionId)) return Reject("LeaseLost");
        var townScene = LocalChannelTownScene.CaptureTown(context, account);
        if ((LocalChannelTownScene.RequiresScene(context) && townScene is null)
            || !LocalAssetsRules.CanMove(account, context.Snapshot.Get<LocalDungeonState>(),
                context.Snapshot.Get<LocalTownRecovery>(), townScene))
            return Reject("Rejected", "Recipe and portable enchant require a confirmed living channel town");
        try
        {
            before = await store.ReadAssetsAsync(account, before, token);
            LocalAssetsRules.Validate(before, account);
            if (context.Snapshot.Get<LocalClient110WorkshopReplay>() is { } replay && replay.Request == command
                && replay.Revision == before.Revision && replay.AccountRevision == before.AccountRevision
                && replay.CharacterId == before.CharacterId)
                return Reject("Replay");
            LocalEquipmentCraftRules.RequireTown(account, townScene);
            var now = DateTimeOffset.UtcNow;
            var plan = command is LocalClient110RecipeCommand recipe ? PlanRecipe(account, before, recipe, now)
                : PlanEnchant(account, before, (LocalClient110PortableEnchantCommand)command, now);
            if (plan.Debits.Length > byte.MaxValue)
                return Reject("Rejected", "Too many recipe material slots");
            var character = account.Selected!;
            var write = await store.PrepareClient110WorkshopAsync(account, before, new(command, plan.Assets, now, townScene), token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, character, plan.Assets);
                var saved = write.ProposedAssets;
                var nextReplay = new LocalClient110WorkshopReplay(command, saved.Revision, saved.AccountRevision, saved.CharacterId);
                var success = new CommandEffect("Client110RecipeEnchant", new LocalClient110WorkshopOutcome("Used",
                    write.ProposedAccount, saved, plan.Debits,
                    command is LocalClient110RecipeCommand used ? used.Definition.Product.TemplateId : 0, nextReplay));
                return new("Client110RecipeEnchant", Prepared: new LocalDungeonPreparedEffect(write, success,
                    Reject("PersistenceFailure", "Commit rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Reject("LeaseLost"); }
        catch (LocalEntryPersistenceException ex) { return Reject("PersistenceFailure", ex.Phase); }
        catch (InvalidDataException ex) { return Reject("Rejected", ex.Message); }
        catch (OverflowException) { return Reject("Rejected", "Recipe quantity exceeds supported limits"); }
    }
}
