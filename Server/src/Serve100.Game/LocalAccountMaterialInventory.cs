namespace Serve100.Game;

/// <summary>Verified 110CN account materials share native inventory44 without occupying Fate slots0..23.</summary>
public static class LocalAccountMaterialInventory
{
    public const byte Location=44;
    public const ushort FirstSlot=24, LastSlot=63;
    public const uint MaximumCount=int.MaxValue;
    public static bool Supports(uint template)=>template is 10341835 or 10341836;
    public static bool Valid(LocalItemTemplate template)=>Supports(template.TemplateId)
        &&template.Kind==LocalItemKind.Stackable&&!template.FateCollection&&!template.AccountCommonInventory
        &&!template.PetConsumable&&template.FirstBagSlot==121&&template.LastBagSlot==176;
}
