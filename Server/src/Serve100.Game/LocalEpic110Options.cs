using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// 110CN 仙界合并词条与 188B 尾部 35 字节扩展状态（持久化于 LocalItemAttributes JSON，100 级装备为 null 零影响）。
/// 精确字节偏移经 110CN DNF.exe 0x144479160 / 0x14465abd0 实证：
/// - ItemRow[119] bit6 (0x40): IsMistGear（星辰百变装备标志）
/// - ItemRow[153] (0x99): UsedCount
/// - ItemRow[154..165] (0x9A..0xA5): Option0..Option5 (U16[6]，105/110 史诗使用前 4 槽)
/// - ItemRow[166] (0xA6): TransferredMask（6-bit 属性传送位掩码）
/// - ItemRow[167..174] (0xA7..0xAE): OptionExp（U64 仙界合并词条总成长经验）
/// - ItemRow[185] (0xB9): SpecialEquipMode
/// - ItemRow[186] (0xBA): TransformationFlag
/// - ItemRow[187] (0xBB): ExtraFlags（bit0 = 荣誉流光特效）
/// </summary>
public sealed record LocalEpic110OptionState(
    ulong OptionExp = 0,
    ushort Option0 = 0,
    ushort Option1 = 0,
    ushort Option2 = 0,
    ushort Option3 = 0,
    byte TransferredMask = 0,
    bool IsMistGear = false,
    byte ExtraFlags = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort Option4 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort Option5 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte UsedCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte SpecialEquipMode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte TransformationFlag { get; init; }

    public ushort GetOption(int slot) => slot switch
    {
        0 => Option0,
        1 => Option1,
        2 => Option2,
        3 => Option3,
        4 => Option4,
        5 => Option5,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    public LocalEpic110OptionState WithOption(int slot, ushort optionId) => slot switch
    {
        0 => this with { Option0 = optionId },
        1 => this with { Option1 = optionId },
        2 => this with { Option2 = optionId },
        3 => this with { Option3 = optionId },
        4 => this with { Option4 = optionId },
        5 => this with { Option5 = optionId },
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    [JsonIgnore]
    public bool HasCustomOptions => Option0 != 0 || Option1 != 0 || Option2 != 0 || Option3 != 0 || Option4 != 0 || Option5 != 0;

    [JsonIgnore]
    public bool IsDefault => OptionExp == 0 && !HasCustomOptions && TransferredMask == 0 && !IsMistGear
        && UsedCount == 0 && SpecialEquipMode == 0 && TransformationFlag == 0 && ExtraFlags == 0;
}

public sealed partial record LocalItemAttributes
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalEpic110OptionState? Epic110Options { get; init; }
}

public static class LocalEpic110OptionRules
{
    public static void Validate(LocalItemAsset item)
    {
        if (item.Attributes.Epic110Options is not { } state)
            return;
        if (item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException("110CN epic option state requires weapon or equipment");
        if ((state.TransferredMask & ~0x3F) != 0)
            throw new InvalidDataException("110CN transferred option mask exceeds 6 option slots");
    }
}

public static class LocalMistGearRules
{
    public const uint MistGearPartTemplateId = 10344903u;

    /// <summary>是否为 Group 19 朦胧星辰百变融合态（以 10344903 赋予在普通装备上，分离/提炼退 1 个 10344903）。</summary>
    public static bool IsHazyMistGearFusion(LocalItemAsset item)
        => item.Attributes.Amalgamation is { Group: 19 } or { SourceTemplateId: MistGearPartTemplateId }
            or { HasMistGearPart: true };

    /// <summary>是否为纯净的星辰百变装备（非 Group 19 融合态；允许 C1561 变换，分解按 etc/disjoint.etc [pure mist gear result] 返 1 个 10344903）。</summary>
    public static bool IsPureMistGear(LocalItemAsset item)
        => item.Attributes.Epic110Options is { IsMistGear: true } && !IsHazyMistGearFusion(item);

    // [output index] and [pure mist gear result] describe the same refund.
    // Normalize each source before summing a batch, without mutating a shared recipe.
    internal static IReadOnlyDictionary<uint,uint> DisassemblyProducts(LocalItemAsset source,
        IReadOnlyDictionary<uint,uint> recipe)
    {
        if (!IsPureMistGear(source) || recipe.GetValueOrDefault(MistGearPartTemplateId) == 1)
            return recipe;
        return new Dictionary<uint,uint>(recipe) { [MistGearPartTemplateId] = 1 };
    }
}
