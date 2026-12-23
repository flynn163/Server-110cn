namespace Serve100.Game;

public sealed record LocalClient110BakalWeaponEffectCommand(
    ushort Sequence, byte TargetList, ushort TargetSlot, ushort TicketSlot) : SessionCommand;

public static partial class LocalClient110GrowthRules
{
    public const uint BakalWeaponEffectTicketTemplate = 10351956;

    public static bool HasBakalWeaponEffectOptions(LocalItemAsset row)
        => row.Template.Kind == LocalItemKind.Weapon && row.Raw119.Length == 119
            && row.Raw119[FusionOptionOffset] != 0 && row.Raw119[FusionOptionOffset + 1] != 0
            && row.Raw119[FusionOptionOffset + 2] != 0;

    private static LocalClient110GrowthPlan PlanBakalWeaponEffect(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110BakalWeaponEffectCommand command,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (account.Phase != LocalEntryPhase.TownReady || character.Town != 38 || character.Area != 1)
            throw new InvalidDataException("Bakal weapon effect registration requires the Seria room");
        if (command.TargetList == 3 ? command.TargetSlot != 12
            : command.TargetList != 0 || command.TargetSlot is < 9 or > 64)
            throw new InvalidDataException("Bakal weapon effect requires an ordinary bag or worn weapon slot");
        if (command.TicketSlot is < 65 or > 120)
            throw new InvalidDataException("Bakal weapon effect requires an ordinary consumable slot");

        var rows = LocalItemRules.All(before);
        var ticket = rows.SingleOrDefault(row => row.Location == 0 && row.Slot == command.TicketSlot)
            ?? throw new InvalidDataException("Bakal weapon effect ticket is absent");
        RequireUsableTicket(ticket, before, now);
        if (ticket.Template.TemplateId != BakalWeaponEffectTicketTemplate
            || catalog.InspectStackable(ticket.Template.TemplateId) is not { Kind: Client110GrowthItemKind.BakalWeaponEffectRegistration }
            || catalog.PrepareStackableTemplate(ticket.Template.TemplateId) is not { } definition
            || definition.ResourceHash != ticket.Template.ResourceHash)
            throw new InvalidDataException("The held item does not authorize Bakal weapon effect registration");

        var target = rows.SingleOrDefault(row => row.Location == command.TargetList && row.Slot == command.TargetSlot)
            ?? throw new InvalidDataException("Bakal weapon effect target is absent");
        var rules = catalog.GetBakalWeaponRules();
        if (rules is null || !IsBakalWeaponTarget(target, rules)
            || target.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(target, now)
            || !HasBakalWeaponEffectOptions(target) || !rules.UpgradeOptionPool.Contains(target.Raw119[FusionOptionOffset + 2]))
            throw new InvalidDataException("Bakal weapon effect requires a weapon with three active fusion options");
        if (target.Attributes.BakalWeaponEffectRegistered)
            throw new InvalidDataException("The weapon effect has already been registered");

        // The PVF ticket is reusable. Change only the target instance and keep all ticket facts.
        var updated = target with { Attributes = target.Attributes with { BakalWeaponEffectRegistered = true } };
        var next = LocalItemRules.WithItems(before, rows.Select(row => row.InstanceId == target.InstanceId ? updated : row));
        ValidatePlannedAssets(account, character, next);
        return new(command, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: target.Template.TemplateId, ResultSlot: target.Slot)
            { ResultList = target.Location }, catalog);
    }
}
