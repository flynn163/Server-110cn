using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Both revisions are decimal strings on the web boundary to avoid rounding 64-bit values.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LocalGmItemEdit(Guid InstanceId, uint TemplateId,
    [property: JsonRequired] byte Location, [property: JsonRequired] ushort Slot,
    string Revision, string AccountRevision, string Action,
    uint? Count = null, byte? Reinforcement = null, byte? Forge = null, byte? AmplificationType = null,
    ushort? AmplificationValue = null, ushort? DestinationSlot = null, byte? Satiety = null)
{
    internal void Validate()
    {
        if (InstanceId == Guid.Empty || TemplateId == 0 || !RevisionNumber(Revision) || !RevisionNumber(AccountRevision))
            throw new InvalidDataException("缺少物品实例或资产版本，请刷新角色信息");
        bool noCraft = Reinforcement is null && Forge is null && AmplificationType is null && AmplificationValue is null;
        bool valid = Action switch
        {
            "Move" => noCraft && Count is null && Satiety is null && DestinationSlot.HasValue && DestinationSlot != Slot,
            "Count" => noCraft && DestinationSlot is null && Satiety is null && Count is > 0,
            "Satiety" => noCraft && DestinationSlot is null && Count is null && Satiety is <= 100,
            "Craft" => Count is null && DestinationSlot is null && Satiety is null && Reinforcement is <= 31
                && Forge is <= 8 && AmplificationType is <= 4
                && (AmplificationType == 0 ? AmplificationValue == 0 : AmplificationValue is > 0),
            _ => false
        };
        if (!valid) throw new InvalidDataException("编辑动作、数量或打造参数无效，请检查输入");

        static bool RevisionNumber(string value)
            => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
                && number.ToString(CultureInfo.InvariantCulture) == value;
    }

    internal (LocalCharacter Character, LocalAssetsSnapshot Assets, string Summary) Apply(
        LocalAccountSnapshot account, LocalAssetsSnapshot before, DateTimeOffset now)
    {
        if (account.OwnerGuid != Guid.Empty || account.Phase != LocalEntryPhase.Exited || account.Selected is not { } character)
            throw new InvalidDataException("请先让整个账号退出游戏，再刷新角色信息");
        if (Revision != before.Revision.ToString(CultureInfo.InvariantCulture)
            || AccountRevision != before.AccountRevision.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("角色或账号资产已变化，请刷新后重新选择物品");

        string label = $"#{TemplateId} {InstanceId:N} 位置 {Location}/{Slot}";
        long at = now.ToUnixTimeSeconds();
        var items = LocalItemRules.All(before);
        var special = character.Gameplay.SpecialAssets;
        var item = items.SingleOrDefault(r => r.InstanceId == InstanceId);
        var other = special.Items.SingleOrDefault(r => r.InstanceId == InstanceId);
        if (item is not null && other is null && item.Template.TemplateId == TemplateId
            && item.Location == Location && item.Slot == Slot)
        {
            if (Location is not (0 or 2 or 7 or 12 or LocalItemRules.ExtendedPersonalCargoLocation)
                || item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable)
                || item.Template.RentalWeapon || LocalSharedMaterialRules.IsShared(item)
                || Location == 0 && !LocalItemQuickSlots.OpenInventory(item, before)
                || item.Attributes.Locked || item.Attributes.UnlockAt is not null || LocalFixedExpirationPolicy.IsExpired(item, at))
                throw new InvalidDataException("物品已锁定、过期、穿戴或位于专用容器，无法编辑");

            LocalItemAsset edited;
            string change;
            switch (Action)
            {
                case "Count" when item.Template.Kind == LocalItemKind.Stackable && Count is { } count:
                    if (count == item.Count || count > LocalItemRules.StackCapacity(item.Template))
                        throw new InvalidDataException("数量未变化或超出当前物品堆叠上限");
                    edited = item with { Count = count };
                    change = $"数量 {item.Count} → {count}";
                    break;
                case "Craft" when item.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment:
                    var old = item.Attributes;
                    if (item.Template.Kind != LocalItemKind.Weapon && Forge != 0)
                        throw new InvalidDataException("只有武器允许锻造");
                    if (old.HasUnidentifiedAmplification || old.InitialAmplification || old.AmplificationType > 4)
                        throw new InvalidDataException("请先在游戏内解除装备的异界气息");
                    var attributes = old with
                    {
                        Reinforcement = Reinforcement!.Value, Forge = Forge!.Value,
                        AmplificationType = AmplificationType!.Value, AmplificationValue = AmplificationValue!.Value
                    };
                    if (attributes == old) throw new InvalidDataException("打造属性未变化");
                    var raw = item.Raw119.ToArray();
                    raw[10] = attributes.Reinforcement;
                    raw[0x57] = attributes.Forge;
                    raw[19] = attributes.AmplificationType;
                    BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20, 2), attributes.AmplificationValue);
                    edited = item with { Attributes = attributes, Raw119 = raw.ToImmutableArray() };
                    change = $"强化/锻造/增幅类型/数值 {Craft(old)} → {Craft(attributes)}";
                    break;
                case "Move" when DestinationSlot is { } slot:
                    if (item.Raw119[LocalInventorySortRules.Client110BagSortLockOffset] != 0
                        || items.Any(r => r.Location == Location && r.Slot == slot))
                        throw new InvalidDataException("物品已锁定整理或目标格已占用");
                    edited = item with { Slot = slot };
                    if (Location == 0 && !LocalItemQuickSlots.OpenInventory(edited, before)
                        || !LocalItemRules.Position(edited, before))
                        throw new InvalidDataException("目标格超出该类物品可用范围");
                    change = $"移动至 {slot}";
                    break;
                default:
                    throw new InvalidDataException("该物品不支持此操作");
            }
            LocalItemRules.Validate(edited, before);
            var result = LocalItemRules.WithItems(before, items.Replace(item, edited));
            LocalAssetCarryingRules.ValidateTransition(account, before, result, character);
            return (character, result, $"{label} {change}");
        }

        if (item is not null || other is null || other.Template.TemplateId != TemplateId || other.Location != Location
            || other.Slot != Slot || other.Template.Kind is not (LocalSpecialItemKind.Avatar or LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact))
            throw new InvalidDataException("所选物品与当前格子不匹配，请刷新后重试");
        var range = LocalSpecialAssetsRules.Bag(other.Template.Kind, special.AvatarExpansion);
        if (Location != range.List || other.Attributes.Locked || other.Attributes.UnlockAt is not null
            || LocalFixedExpirationPolicy.IsExpired(other, at))
            throw new InvalidDataException("请先卸下物品并确认未锁定、未过期");
        LocalSpecialAsset updated;
        string detail;
        switch (Action)
        {
            case "Move" when DestinationSlot is { } destination:
                if (other.Core153[LocalInventorySortRules.Client110BagSortLockOffset] != 0
                    || destination < range.First || destination > range.Last
                    || special.Items.Any(r => r.Location == Location && r.Slot == destination))
                    throw new InvalidDataException("物品已锁定整理、目标格已占用或超出范围");
                updated = other with { Slot = destination };
                detail = $"移动至 {destination}";
                break;
            case "Satiety" when other.Pet is { } pet && Satiety is { } value:
                if (pet.Satiety == value || pet.SatietyClock is { } clock && value > clock.Maximum)
                    throw new InvalidDataException("饱食度未变化或超过宠物上限");
                updated = other with { Pet = pet with { Satiety = value, SatietyMicros = 0, SatietyClock = null } };
                detail = $"饱食度 {pet.Satiety} → {value}";
                break;
            default:
                throw new InvalidDataException("该物品不支持此操作");
        }
        var state = special with { Items = special.Items.Replace(other, updated) };
        LocalSpecialAssetsRules.Validate(state);
        return (character with { Gameplay = character.Gameplay with { SpecialAssets = state } }, before, $"{label} {detail}");

        static string Craft(LocalItemAttributes row)
            => $"{row.Reinforcement}/{row.Forge}/{row.AmplificationType}/{row.AmplificationValue}";
    }
}
