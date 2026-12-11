using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventoryDiscardLine(uint Action,ushort Slot,uint Template,uint Count);
public sealed record LocalInventoryDiscardCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows) : LocalCommerceCommand(Seq)
{
    public bool AllowClient110Lists {get;init;}
}
public sealed record LocalInventoryDiscardDefinition(uint Template,string ResourceHash)
{
    public bool LegacyMainBagCompass {get;init;}
}
public interface ILocalInventoryDiscardCatalog
{LocalInventoryDiscardDefinition? GetDiscard(uint template);}

public static class LocalInventoryDiscardRules
{
    private static bool SameClient110EquipmentSource(LocalItemTemplate saved,LocalItemTemplate current)
    {
        if(saved.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon) || saved.Kind!=current.Kind
            || saved.TemplateId!=current.TemplateId || saved.ResourceHash!=current.ResourceHash)
            return false;

        // Acquisition markers and legacy title defaults can differ between two readings of the same PVF equipment.
        // Compare projected copies only. The exact saved row remains the transaction's debit identity.
        if(saved.PvfGiftItem && !current.PvfGiftItem)
            saved=saved with {PvfGiftItem=false};
        if(saved.CashPackageReward && !current.CashPackageReward)
            saved=saved with {CashPackageReward=false};
        if(saved.Kind==LocalItemKind.Equipment && saved.WeaponQualification.Equals(LocalWeaponQualification.Unknown)
            && current.WeaponQualification.Equals(LocalWeaponQualification.None))
            saved=saved with {WeaponQualification=current.WeaponQualification};
        if(saved is {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:13,MaximumDurability:45}
            && current is {WornSlotIsNative:true,WornSlot:13,MaximumDurability:0})
            saved=saved with {MaximumDurability=0};
        if(saved.UsableJobs==ushort.MaxValue && current.UsableJobs==ushort.MaxValue && saved.ArcherPermitted!=current.ArcherPermitted)
            saved=saved with {ArcherPermitted=current.ArcherPermitted};
        return saved==current;
    }

    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalInventoryDiscardCommand request,ILocalItemTemplates templates)
        =>PlanWithCharacter(account,before,request,templates,out _);

    public static LocalAssetsSnapshot PlanWithCharacter(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalInventoryDiscardCommand request,ILocalItemTemplates templates,out LocalCharacter nextCharacter)
    {
        nextCharacter=account.Selected??throw new InvalidDataException("Inventory discard requires a selected character");
        bool specialList=request.AllowClient110Lists && request.List is 1 or 7 or 46;
        if((request.List!=0 && !specialList) || request.State>1 || request.Rows.IsDefaultOrEmpty || request.Rows.Length>64
            || request.Rows.Any(r=>r is null || r.Action!=1 || r.Count==0 || r.Count>int.MaxValue)
            || request.Rows.Select(r=>r.Slot).Distinct().Count()!=request.Rows.Length)
            throw new InvalidDataException("Unsupported ordinary inventory discard request");
        if(request.List==0 && templates is not ILocalInventoryDiscardCatalog)
            throw new InvalidDataException("Inventory discard resource policy is unavailable");
        var catalog=templates as ILocalInventoryDiscardCatalog;
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var specialItems=nextCharacter.Gameplay.SpecialAssets.Items;
        bool specialChanged=false;
        foreach(var line in request.Rows)
        {
            if(request.List==0 || (request.List==7 && line.Slot is >=216 and <=271))
            {
                byte loc=(byte)request.List;
                var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==loc && r.Slot==line.Slot)
                    ??throw new InvalidDataException("Inventory discard source is absent");
                if(row.Template.TemplateId!=line.Template)
                    throw new InvalidDataException("Inventory discard source template changed");
                if(line.Count>row.Count || row.Template.Kind!=LocalItemKind.Stackable && line.Count!=1)
                    throw new InvalidDataException("Inventory discard quantity exceeds source");
                if(loc==0 && !LocalItemQuickSlots.OpenInventory(row,before))
                    throw new InvalidDataException("Inventory discard slot is not open");
                if(row.Template.FateCollection || row.Template.AccountCommonInventory)
                    throw new InvalidDataException("Inventory discard item type is unsupported");
                if(loc==0)
                {
                    if(catalog!.GetDiscard(line.Template) is not {} definition || definition.Template!=line.Template)
                        throw new InvalidDataException("Inventory discard permission is unavailable");
                    if(templates.Get(line.Template) is {} current)
                    {
                        if(definition.ResourceHash!=current.ResourceHash
                            || !LocalFatigueItemRules.SameSource(row.Template,current,
                                (templates as ILocalFatigueItemCatalog)?.GetFatigueItem(line.Template))
                                && !(request.AllowClient110Lists && SameClient110EquipmentSource(row.Template,current)))
                            throw new InvalidDataException("Inventory discard resource does not match the item");
                    }
                    else if(!definition.LegacyMainBagCompass || row.Template.Kind!=LocalItemKind.Stackable
                        || row.Template.FirstBagSlot!=65 || row.Template.LastBagSlot!=120
                        || row.Template.ResourceHash!=definition.ResourceHash || !row.Detail.IsEmpty)
                        throw new InvalidDataException("Inventory discard resource does not match the item");
                }
                else if(catalog is not null && catalog.GetDiscard(line.Template) is {} petDef && petDef.Template!=line.Template)
                {
                    throw new InvalidDataException("Inventory discard resource does not match the item");
                }
                debits.Add(new(row.InstanceId,line.Count,row));
            }
            else
            {
                // 110CN 特殊容器丢弃：List=7 宠物(0..159)/宠物装备(160..215)、List=1 装扮、List=46 护石/符文
                byte loc=(byte)request.List;
                var special=specialItems.SingleOrDefault(r=>r.Location==loc && r.Slot==line.Slot)
                    ??throw new InvalidDataException("Inventory discard source is absent");
                if(special.Template.TemplateId!=line.Template)
                    throw new InvalidDataException("Inventory discard source template changed");
                if(line.Count!=1)
                    throw new InvalidDataException("Inventory discard quantity exceeds source");
                if(special.Attributes.Locked)
                    throw new InvalidDataException("Locked item cannot be discarded");
                specialItems=specialItems.Remove(special);
                specialChanged=true;
            }
        }
        if(specialChanged)
        {
            var updatedSpecial=nextCharacter.Gameplay.SpecialAssets with {Items=specialItems};
            LocalSpecialAssetsRules.Validate(updatedSpecial);
            nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {SpecialAssets=updatedSpecial}};
        }
        // Existing primitive rechecks exact UID, frozen fields, quantity and lock.
        return LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(),nextCharacter:specialChanged?nextCharacter:null);
    }
}
