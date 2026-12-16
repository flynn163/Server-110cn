namespace DNF110.Danjin;

// The launcher echoes a snapshot digest. It never determines the account, item identities or rewards.
internal sealed record JarAction(string Action, Guid Operation = default, string? Preview = null, int Count = 0,
    ushort[]? Slots = null)
{
    public bool Valid() => (Slots is null || Action == "salvage") && Action switch
    {
        "list" or "salvageList" => Operation == Guid.Empty && Preview is null && Count == 0,
        "receipt" or "salvageReceipt" => Operation != Guid.Empty && Preview is null && Count == 0,
        "salvage" => Operation != Guid.Empty && Preview is { Length: 64 } && Preview.All(char.IsAsciiHexDigit)
            && Slots is {Length: >=1 and <=56} && Count == Slots.Length
            && Slots.All(n=>n is >=9 and <=64) && Slots.Distinct().Count()==Count,
        "open" => Operation != Guid.Empty && Preview is { Length: 64 } && Preview.All(char.IsAsciiHexDigit)
            && Count is >= 1 and <= 1000,
        _ => false
    };
}

internal sealed record JarStack(ushort Slot, uint Template, uint Count, string Preview)
{
    public override string ToString() => $"土罐的袖珍罐  ·  格 {Slot}  ·  {Count:N0} 个  (#{Template})";
}

internal sealed record JarReward(uint Template, string Name, long Count, bool Activated);
internal sealed record SalvageItem(ushort Slot, uint Template, string Name, int Rarity, byte Level, string? Note=null);
internal sealed record ProtectedGear(ushort Slot, string Name, string Reason);
internal sealed record JarReply(string State, string Message, string? Character = null, JarStack[]? Stacks = null,
    Guid Operation = default, int Debited = 0, uint Remaining = 0, JarReward[]? Rewards = null,
    SalvageItem[]? Equipment = null, string? Preview = null,
    SalvageItem[]? AdditionalEquipment = null, ProtectedGear[]? Protected = null);
