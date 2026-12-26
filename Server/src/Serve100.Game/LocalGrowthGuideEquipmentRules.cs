namespace Serve100.Game;

internal static class LocalGrowthGuideEquipmentRules
{
    internal const string ConfirmedFact = "growth-guide-equipment:v1";

    internal static bool Supports(LocalQuestDefinition quest)
    {
        if (quest is not { Client110Verified: true, Grade: "110lv growth guide",
            Kind: LocalQuestKind.ClientAction, ObjectiveType: "new equipped item" }
            || quest.Data.IsDefaultOrEmpty)
            return false;

        var data = quest.Data.AsSpan();
        if (quest.Subtype == 4)
        {
            if (data.Length < 4 || data.Length % 3 != 1 || data[0] is < 1 or > 12)
                return false;
            for (int i = 1; i < data.Length; i += 3)
            {
                int maximumOptionLevel = data[i + 1] switch { 105 => 80, 110 => 40, _ => 0 };
                if (!OrdinarySlot(data[i]) || data[i + 2] < 1 || data[i + 2] > maximumOptionLevel)
                    return false;
            }
            return true;
        }
        if (quest.Subtype == 5)
            return data.Length == 4 && data[0] == 1 && OrdinarySlot(data[1]) && data[2] == 2 && data[3] > 0;
        if (quest.Subtype == 10)
            return data.Length >= 2 && data[0] == 1;
        if (quest.Subtype is 1 or 7)
        {
            bool validCount = data[0] is >= 1 and <= 12 || (quest.Subtype == 7 && data[0] == -1);
            if (data.Length < 3 || data.Length % 2 == 0 || !validCount)
                return false;
            for (int i = 1; i < data.Length; i += 2)
                if (!OrdinarySlot(data[i]) || data[i + 1] <= 0)
                    return false;
            return true;
        }

        // These original subtype 3 rows enable every quality at level 1.
        if (quest.Subtype != 3)
            return false;
        if (data.Length == 10)
            return data[0] == 1 && data[1] is 22 or 23 or 25 && data[2..].IndexOfAnyExcept(1) < 0;
        return data.Length == 28 && data[0] == 3
            && data[1] == 27 && data[2..10].IndexOfAnyExcept(1) < 0
            && data[10] == 28 && data[11..19].IndexOfAnyExcept(1) < 0
            && data[19] == 29 && data[20..].IndexOfAnyExcept(1) < 0;
    }

    private static bool OrdinarySlot(int slot) => slot is 12 or >= 14 and <= 23 or 25;

    internal static bool Complete(LocalCharacter character, LocalAssetsSnapshot assets,
        LocalQuestDefinition quest, LocalActiveQuest active, ILocalQuestCatalog catalog)
    {
        if (active.Receipts.Contains(ConfirmedFact))
            return true;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (quest.Subtype == 3 && quest.Data[0] == 3)
        {
            var special = character.Gameplay.SpecialAssets.Items;
            for (ushort slot = 27; slot <= 29; slot++)
                if (!special.Any(item => item.Location == 3 && item.Slot == slot
                    && item.Template.WornSlot == slot && item.Template.Kind == LocalSpecialItemKind.PetArtifact
                    && !LocalFixedExpirationPolicy.IsExpired(item, now)))
                    return false;
            return true;
        }

        int requiredCount = quest.Subtype == 7 && quest.Data[0] == -1 ? 1 : quest.Data[0];
        int matched = 0;
        foreach (var item in assets.Worn)
        {
            if (!LocalItemRules.WearSlot(item) || LocalFixedExpirationPolicy.IsExpired(item, now))
                continue;
            if (Matches(quest, item, assets, catalog) && ++matched >= requiredCount)
                return true;
        }
        return false;
    }

    private static bool Matches(LocalQuestDefinition quest, LocalItemAsset item, LocalAssetsSnapshot assets, ILocalQuestCatalog catalog)
    {
        var data = quest.Data.AsSpan();
        if (quest.Subtype == 5)
            return item.Slot == data[1] && catalog.ReadEquipmentGrowthGuideCraftFame(item, assets) >= data[3];
        if (quest.Subtype == 10)
            return item.Slot == 12 && item.Attributes.BakalWeaponEffectRegistered;
        if (quest.Subtype == 3)
            return item.Slot == data[1];
        if (quest.Subtype == 4)
        {
            for (int i = 1; i < data.Length; i += 3)
                if (item.Slot == data[i] && item.Template.MinimumLevel == data[i + 1]
                    && catalog.ReadEquipmentOptionLevel(item) >= data[i + 2])
                    return true;
            return false;
        }

        uint template = quest.Subtype == 7
            ? item.Attributes.Amalgamation?.SourceTemplateId ?? 0
            : item.Template.TemplateId;
        for (int i = 1; i < data.Length; i += 2)
            if (item.Slot == data[i] && template == (uint)data[i + 1])
                return true;
        return false;
    }
}
