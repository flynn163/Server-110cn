using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalAmalgamationState(uint SourceTemplateId)
{
    // 0 = 100-cap legacy (Siroco Group 1/2, Ozma Group 4); 110CN stores native PVF amalgamation group (5/6/7/8/15/16/18/19).
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte Group {get;init;}
    // 单独赋予仍用原来的 Group 19。与普通贴膜共存时，由贴膜记录携带这一个部件。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasMistGearPart {get;init;}

    internal static bool SupportsMistGearPart(byte group) => group is 5 or 6 or 8 or 15 or 16 or 18;
}

public sealed partial record LocalItemAttributes
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAmalgamationState? Amalgamation {get;init;}
}

public static class LocalAmalgamationCore
{
    public const uint ScentTemplateId=10316033;
    private const int AbilityOffset=0x72,AbilityLength=5;

    public static LocalItemAsset RestoreOzmaFilm(LocalItemAsset row, ILocalAmalgamationCatalog? catalog)
    {
        if (catalog is null || row.Attributes.Amalgamation is not {} fusion || row.InstanceId == Guid.Empty
            || row.Template.Kind != LocalItemKind.Equipment || !row.Template.WornSlotIsNative
            || !LocalOzmaFilmVariants.SupportsSlot(row.Template.WornSlot)
            || row.Template.MythologyHash is not null || row.Attributes.Mythology is not null
            || row.Raw119.IsDefault || row.Raw119.Length != 119
            || row.Raw119.AsSpan(AbilityOffset, AbilityLength).IndexOfAnyExcept((byte)0) >= 0
            || LocalOzmaFilmVariants.From(catalog.OzmaFilmOptions(fusion.SourceTemplateId)) is not {} variants)
            return row;
        try
        {
            if (catalog.QuoteAmalgamation(fusion.SourceTemplateId, row.Template.TemplateId).Group != 4) return row;
        }
        catch (InvalidDataException)
        {
            // An old or edited item without a matching current recipe keeps its original data.
            return row;
        }
        // A previously empty film has no recorded roll. Its stable instance identity
        // supplies the same local choice across cold reads, equipment changes and retries.
        Span<byte> identity = stackalloc byte[16];
        row.InstanceId.TryWriteBytes(identity);
        byte option = variants.Option(BinaryPrimitives.ReadUInt32LittleEndian(identity));
        return row with { Raw119 = row.Raw119.SetItem(AbilityOffset, option) };
    }

    internal static LocalOzmaFilmVariants RequireOzmaVariants(ILocalAmalgamationCatalog catalog, uint source) =>
        LocalOzmaFilmVariants.From(catalog.OzmaFilmOptions(source))
        ?? throw new InvalidDataException("The Ozma film has no supported resource option list");

    internal static LocalItemAsset PrepareOzmaDonor(LocalItemAsset donor, ILocalAmalgamationCatalog catalog)
    {
        var variants = RequireOzmaVariants(catalog, donor.Template.TemplateId);
        byte saved = donor.Raw119[AbilityOffset];
        if (donor.Raw119.AsSpan(AbilityOffset + 1, AbilityLength - 1).IndexOfAnyExcept((byte)0) >= 0
            || saved != 0 && !variants.Contains(saved))
            throw new InvalidDataException("The Ozma material carries an unknown option");
        return saved != 0 ? donor : donor with { Raw119 = donor.Raw119.SetItem(AbilityOffset, variants.Option(donor.Attributes.QualitySeed)) };
    }

    internal static LocalAssetGrant ReturnedOzmaFilm(LocalItemAsset target, LocalAssetGrant grant, ILocalAmalgamationCatalog catalog)
    {
        var variants = RequireOzmaVariants(catalog, grant.Template.TemplateId);
        var abilities = RestoreOzmaFilm(target, catalog).Raw119.AsSpan(AbilityOffset, AbilityLength);
        if (!variants.Contains(abilities[0]) || abilities[1..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("The separated Ozma film has no recoverable option");
        var raw = new byte[119];
        abilities.CopyTo(raw.AsSpan(AbilityOffset));
        return grant with { Template = grant.Template with { OzmaFilmVariants = variants }, Raw119 = [..raw] };
    }

    public static LocalItemAsset RerollScent(LocalItemAsset weapon,byte first,byte second)
    {
        Validate(weapon);
        if(weapon.Attributes.Amalgamation?.SourceTemplateId!=ScentTemplateId||first==0||second==0)
            throw new InvalidDataException("Only a scent-fused weapon can change its two abilities");
        var raw=weapon.Raw119.ToArray();
        raw[AbilityOffset]=first;
        raw[AbilityOffset+1]=second;
        return weapon with {Raw119=raw.ToImmutableArray()};
    }

    public static void Validate(LocalItemAsset row)
    {
        if(row.Attributes.Amalgamation is not {} state)return;
        if(state.HasMistGearPart && (!LocalAmalgamationState.SupportsMistGearPart(state.Group)
            || state.SourceTemplateId==LocalMistGearRules.MistGearPartTemplateId
            || row.Attributes.Epic110Options is not { IsMistGear:true }))
            throw new InvalidDataException("Invalid equipment film with MistGear part");
        bool weapon=row.Template.Kind==LocalItemKind.Weapon;
        if(state.SourceTemplateId is 0 or >int.MaxValue || row.Raw119.IsDefault || row.Raw119.Length!=119
            ||row.Template.TemplateId==state.SourceTemplateId || row.Attributes.Mythology is not null)
            throw new InvalidDataException("Invalid equipment amalgamation source or ability lanes");
        if(state.Group==0)
        {
            if(weapon!=(state.SourceTemplateId==ScentTemplateId)
                ||!weapon&&(row.Template.Kind!=LocalItemKind.Equipment||!row.Template.WornSlotIsNative)
                ||weapon&&(row.Raw119[AbilityOffset]==0||row.Raw119[AbilityOffset+1]==0))
                throw new InvalidDataException("Invalid equipment amalgamation source or ability lanes");
            return;
        }
        switch(state.Group)
        {
            case 7: // 110CN Bakal fusion weapon on weapon
                if(!weapon||row.Raw119[AbilityOffset]==0||row.Raw119[AbilityOffset+1]==0)
                    throw new InvalidDataException("Invalid 110CN Bakal weapon amalgamation state");
                return;
            case 19: // 110CN MistGear fusion part (10344903) on weapon or equipment
                if(!weapon&&(row.Template.Kind!=LocalItemKind.Equipment||!row.Template.WornSlotIsNative))
                    throw new InvalidDataException("Invalid 110CN MistGear amalgamation target");
                return;
            case 5 or 6 or 8 or 15 or 16 or 18: // 110CN Ispins/BakalArmor/DimensionCloister/Seon/DuskyIsland
                if(weapon||row.Template.Kind!=LocalItemKind.Equipment||!row.Template.WornSlotIsNative)
                    throw new InvalidDataException("Invalid 110CN equipment amalgamation target");
                return;
            default:
                throw new InvalidDataException("Unsupported equipment amalgamation group");
        }
    }

    // Produces the ordinary comparison used to validate other crafting rules.
    // The real target and its persisted fusion are never changed by this check.
    public static LocalItemAsset WithoutState(LocalItemAsset row)
    {
        Validate(row);
        if(row.Attributes.Amalgamation is null)return row;
        var raw=row.Raw119.ToArray();
        raw.AsSpan(AbilityOffset,AbilityLength).Clear();
        return row with {Raw119=raw.ToImmutableArray(),Attributes=row.Attributes with {Amalgamation=null}};
    }

    // In the native preview the target keeps its existing instance. Gear copies
    // the donor's five custom-ability lanes; scent rolls the weapon's two lanes.
    public static LocalItemAsset Apply(LocalItemAsset target,LocalItemAsset donor,byte firstOption=0,byte secondOption=0)
    {
        bool weapon=target.Template.Kind==LocalItemKind.Weapon;
        if(target.InstanceId==donor.InstanceId || target.Attributes.Amalgamation is not null
            ||donor.Attributes.Amalgamation is not null || target.Attributes.Mythology is not null
            ||target.Raw119.IsDefault||target.Raw119.Length!=119||donor.Raw119.IsDefault||donor.Raw119.Length!=119
            ||target.Raw119.AsSpan(AbilityOffset,AbilityLength).IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Equipment amalgamation needs distinct unfused items and available ability lanes");
        byte[] raw=target.Raw119.ToArray();
        if(weapon)
        {
            if(donor.Template.Kind!=LocalItemKind.Stackable||donor.Template.TemplateId!=ScentTemplateId
                ||firstOption==0||secondOption==0)throw new InvalidDataException("Weapon scent needs its material and both rolled options");
            raw[AbilityOffset]=firstOption;
            raw[AbilityOffset+1]=secondOption;
        }
        else
        {
            if(target.Template.Kind!=LocalItemKind.Equipment||donor.Template.Kind!=LocalItemKind.Equipment
                ||!donor.Template.WornSlotIsNative||donor.Template.WornSlot!=target.Template.WornSlot
                ||(firstOption|secondOption)!=0)throw new InvalidDataException("Equipment amalgamation needs a matching donor slot");
            donor.Raw119.AsSpan(AbilityOffset,AbilityLength).CopyTo(raw.AsSpan(AbilityOffset));
        }
        var changed=target with {Raw119=raw.ToImmutableArray(),
            Attributes=target.Attributes with {Amalgamation=new(donor.Template.TemplateId)}};
        Validate(changed);
        return changed;
    }
}
