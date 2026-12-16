namespace Serve100.Game;

/// <summary>The six native quick positions share list0 and the same real item UID.</summary>
public static class LocalItemQuickSlots
{
    internal static IEnumerable<int> Positions {get;}=Enumerable.Range(3,6);
    public static bool Slot(ushort slot)=>slot is >=3 and <=8;
    // 0369BCF0 maps UI index+3 into the same ordinary inventory. Placement
    // accepts ordinary categories; use has its own rules.
    public static bool Eligible(LocalItemTemplate template)
        =>!template.FateCollection&&!template.AccountCommonInventory&&!template.AccountMaterialInventory&&!template.PetConsumable
        &&template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable;
    public static bool PreferOnGrant(LocalItemTemplate template)=>Eligible(template)&&template.Kind==LocalItemKind.Stackable
        &&template.FirstBagSlot==65&&template.LastBagSlot==120;
    public static IEnumerable<int> AcquisitionSlots(LocalItemTemplate template,LocalAssetsSnapshot assets)
    {
        if(PreferOnGrant(template))
            foreach(var slot in Positions)yield return slot;
        for(int slot=template.FirstBagSlot;slot<=LocalItemRules.BagLastSlot(template,assets);slot++)yield return slot;
    }
    public static bool InventorySlot(LocalItemTemplate template,ushort slot)
        =>slot>=template.FirstBagSlot&&slot<=template.LastBagSlot || Slot(slot)&&Eligible(template);
    public static bool OpenInventory(LocalItemAsset row,LocalAssetsSnapshot assets)=>row.Location==0
        &&(Slot(row.Slot)&&Eligible(row.Template)
            ||row.Slot>=row.Template.FirstBagSlot&&row.Slot<=LocalItemRules.BagLastSlot(row,assets));
}
