using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Server-owned current facts and newly committed activity; no client supplied completion count.</summary>
public static class Client110ReturnMissionProof
{
    public static int Check(Client110ReturnMission mission, LocalAccountSnapshot account,
        LocalAssetsSnapshot assets, SessionSnapshot session, long started, long now,
        Func<LocalAccountSnapshot, LocalAssetsSnapshot, uint>? fame = null, int achievementPoints = 0)
    {
        if (started <= 0 || now < started || account.Selected is not { } character || character.Level < mission.Level ||
            assets.Owner != account.OwnerGuid || assets.Epoch != account.Epoch || assets.CharacterId != character.Id)
            return 0;
        bool fulfilled = mission.Type switch
        {
            "level up" => character.Level >= mission.Condition,
            "change growtype" => (character.Gameplay.Progression.GrowType >> 4) >= mission.Condition,
            "quest clear - index" => mission.Conditions.Any(id => id <= ushort.MaxValue &&
                character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)id) > 0),
            "join guild" => character.Gameplay.Guild is not null,
            "create account cargo" => assets.AccountCargoCapacity > 0,
            "equipment wear" => LocalItemRules.All(assets).Any(row => row.Location == 3 &&
                row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment && !LocalFixedExpirationPolicy.IsExpired(row, now)),
            "buff switching equipment" => LocalBuffRegistrationRules.Slots(character, assets, now, client110: true).Length > 0,
            "talisman wear" => Talismans(character, now).Any(),
            "rune wear" => Talismans(character, now).Any(talisman => CompleteSockets(character, talisman, now)),
            "buy auction item" => character.Gameplay.Mailbox.Mails.Any(mail =>
                mail.Created >= started && mail.Created <= now && AuctionItemPurchase(mail)),
            "achievements point" => achievementPoints >= mission.Condition,
            "achieve antievil" => fame is not null && fame(account, assets) >= mission.Condition,
            _ => false
        };
        return fulfilled ? mission.Count : 0;
    }

    private static IEnumerable<LocalSpecialAsset> Talismans(LocalCharacter character, long now)
        => character.Gameplay.SpecialAssets.Items.Where(row => row.Location == 3 && row.Slot is >= 34 and <= 36 &&
            row.Template.Kind == LocalSpecialItemKind.RuneTotem && row.Rune is not null &&
            (row.Attributes.ExpiresAt is null || row.Attributes.ExpiresAt > now));

    private static bool CompleteSockets(LocalCharacter character, LocalSpecialAsset talisman, long now)
    {
        int first = 320 + (talisman.Slot - 34) * 3;
        byte[] colors = [talisman.Rune!.First, talisman.Rune.Second, talisman.Rune.Third];
        for (int index = 0; index < 3; index++)
        {
            var stone = character.Gameplay.SpecialAssets.Items.SingleOrDefault(row => row.Location == 46 && row.Slot == first + index);
            if (stone?.Template.RuneStone is not { } definition || stone.Template.Kind != LocalSpecialItemKind.RuneStone ||
                stone.RuneStone is null || definition.Camp != colors[index] ||
                stone.Attributes.ExpiresAt is { } expiry && expiry <= now)
                return false;
        }
        return true;
    }

    // Invoke only within the transaction which already validated this gameplay delta.
    // Persist returned increments with that transaction; scanning old receipts on login is not progress.
    public static int Observe(Client110ReturnMission mission, LocalAccountSnapshot account,
        LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next,
        LocalInventoryAction? inventoryAction = null)
        => Observe(mission, account, before, nextCharacter, next, inventoryAction,
            NeedsReceipts(mission.Type) ? LocalReceiptChanges.NewReceipts(before, next) : ImmutableArray<LocalRewardReceipt>.Empty);

    public static int Observe(Client110ReturnMission mission, LocalAccountSnapshot account,
        LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next,
        LocalInventoryAction? inventoryAction, ImmutableArray<LocalRewardReceipt> newReceipts)
    {
        if (account.Selected is not { } previous || previous.Id != nextCharacter.Id ||
            before.CharacterId != previous.Id || next.CharacterId != previous.Id ||
            before.Owner != account.OwnerGuid || next.Owner != before.Owner ||
            before.Epoch != account.Epoch || next.Epoch != before.Epoch || nextCharacter.Level < mission.Level)
            return 0;
        int count = 0;
        if (mission.Type == "buy auction item")
        {
            var previousDeliveries = previous.Gameplay.Mailbox.DeliveryReceipts;
            count = nextCharacter.Gameplay.Mailbox.Mails.Count(mail => AuctionItemPurchase(mail) &&
                !previousDeliveries.ContainsKey(mail.DeliveryKey) &&
                nextCharacter.Gameplay.Mailbox.DeliveryReceipts.ContainsKey(mail.DeliveryKey));
        }
        if ((mission.Type == "equipment disjoint" && inventoryAction == LocalInventoryAction.Disassemble) ||
            (mission.Type == "equipment sell" && inventoryAction == LocalInventoryAction.Sell))
        {
            var retained = LocalItemRules.All(next).Select(row => row.InstanceId).ToHashSet();
            count = LocalItemRules.All(before).Count(row => row.Location == 0 &&
                row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment && !retained.Contains(row.InstanceId));
        }
        if (mission.Type == "skill setting" && previous.Gameplay.SkillStyles?.Active == nextCharacter.Gameplay.SkillStyles?.Active &&
            nextCharacter.Gameplay.Skills.Any(skill => skill.Level > (previous.Gameplay.Skills.FirstOrDefault(old => old.Id == skill.Id)?.Level ?? 0)))
        {
            var old = previous.Gameplay.Progression;
            var updated = nextCharacter.Gameplay.Progression;
            if (mission.Condition == 0 && updated.Sp < old.Sp || mission.Condition == 1 && updated.Tp < old.Tp)
                count = 1;
        }
        if (!newReceipts.IsDefaultOrEmpty && NeedsReceipts(mission.Type))
        {
            foreach (var receipt in newReceipts)
            {
                if (receipt.Revision != 0) continue;
                string suffix = $"{before.CharacterId}:{checked(before.Revision + 1)}";
                if (mission.Type == "equipment repair" && receipt.Key == "equipment-repair:" + suffix &&
                    Read<LocalEquipmentRepairInput>(receipt.Input) is { Items.IsDefaultOrEmpty: false } &&
                    Read<LocalEquipmentRepairResult>(receipt.Result) is not null)
                    count++;
                else if (mission.Type == "texture change" && receipt.Key == "equipment-craft:" + suffix &&
                    Read<LocalEquipmentCraftInput>(receipt.Input) is { Command.Method: LocalEquipmentCraftMethod.Texture } &&
                    Read<LocalEquipmentCraftResult>(receipt.Result) is { Succeeded: true })
                    count++;
                else if (mission.Type is "dungeon clear" or "proper dungeon clear - daily" &&
                    receipt.Key.StartsWith("dungeon-settlement:v1:", StringComparison.Ordinal) &&
                    receipt.Key.EndsWith(":result", StringComparison.Ordinal) &&
                    Read<LocalDungeonSettlementReceiptInput>(receipt.Input) is { } input &&
                    input.CharacterId == previous.Id && mission.Conditions.Contains(checked((int)input.Dungeon)) &&
                    receipt.Key == $"dungeon-settlement:v1:{input.Owner:N}:{input.Epoch}:{input.CharacterId}:{input.RunId:N}:result" &&
                    Read<LocalDungeonSettlementReceiptResult>(receipt.Result) is not null)
                    count++;
            }
        }
        return Math.Min(mission.Count, count);
    }

    private static bool NeedsReceipts(string missionType)
        => missionType is "equipment repair" or "texture change" or "dungeon clear" or "proper dungeon clear - daily";

    private static T? Read<T>(string value) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(value); }
        catch (JsonException) { return null; }
    }

    private static bool AuctionItemPurchase(LocalMail mail)
    {
        string[] parts = mail.DeliveryKey.Split(':');
        return parts.Length == 4 && parts[0] == "auction" && parts[3] == "buy" &&
            long.TryParse(parts[1], out long listing) && listing > 0 && long.TryParse(parts[2], out long revision) && revision >= 0 &&
            !mail.Attachments.IsDefaultOrEmpty;
    }
}
