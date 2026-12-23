using System.Collections.Immutable;
namespace Serve100.Game;
public sealed record LocalExpertJobDisassemblyOperation(LocalAssetDebit Debit,ImmutableArray<LocalExpertJobMaterial> Products,ushort DurabilityLoss,uint Experience);
public static class LocalExpertJobDisassemblyOperations
{
    /// <summary>Pure planning: the caller commits the exact debit, rewards and expert state together.</summary>
    public static LocalExpertJobDisassemblyOperation Plan(LocalAssetsSnapshot before,LocalExpertJobState state,short sourceSlot,
        ILocalExpertJobCatalog expert,ILocalCommerceCatalog commerce,Random random,long now,bool selfService=true)
    {
        if(state.Job!=3||state.MachineLevel==0||state.MachineLevel>state.Level||sourceSlot is <9 or >64||now<0)
            throw new InvalidDataException("Personal disassembly profession, machine or source is invalid");
        var source=EquipmentSource(before,sourceSlot,now);
        byte equipmentState=source.Attributes.HasUnidentifiedAmplification?(byte)1:OrdinaryState(source.Template.TemplateId,state.MachineLevel,expert);
        var quote=expert.QuoteDisassembly(source.Template.TemplateId,state.MachineLevel,commerce.SalePrice(source.Template.TemplateId),equipmentState,random,selfService)
            ??throw new InvalidDataException("Expert disassembly equipment rules are not prepared");
        if(quote.DurabilityLoss==0||quote.DurabilityLoss>state.Durability||quote.Materials.IsDefaultOrEmpty)
            throw new InvalidDataException("Expert machine has insufficient durability or invalid products");
        var products=LocalMistGearRules.DisassemblyProducts(source,Products(source,commerce,quote,random));
        return new(new(source.InstanceId,1,source),products.OrderBy(p=>p.Key).Select(p=>new LocalExpertJobMaterial(p.Key,p.Value)).ToImmutableArray(),quote.DurabilityLoss,quote.Experience);
    }
    internal static IReadOnlyDictionary<uint,uint> AssistantProducts(LocalItemAsset source,ILocalExpertJobCatalog? expert,
        ILocalCommerceCatalog commerce,Random random,long now)
    {
        RequireSource(source,now);
        uint id=source.Template.TemplateId;
        if(!source.Attributes.HasUnidentifiedAmplification || expert is null || !LocalSalvageSelection.SupportsUnidentified(expert,id))
            throw new InvalidDataException("No prepared assistant machine rule for unidentified equipment");
        var quote=expert.QuoteDisassembly(id,LocalSalvageSelection.MachineLevel,commerce.SalePrice(id),1,random,selfService:false);
        if(quote is null || quote.Materials.IsDefaultOrEmpty)
            throw new InvalidDataException("Assistant machine products are unavailable");
        return Products(source,commerce,quote,random);
    }
    private static Dictionary<uint,uint> Products(LocalItemAsset source,ILocalCommerceCatalog commerce,
        LocalExpertJobDisassemblyQuote quote,Random random)
    {
        // A fixed independent recipe replaces all ordinary machine materials.
        // Normal equipment keeps the machine table plus only the six shared souls.
        var ordinary=commerce.QuoteProfessionalDisassembly(source.Template.TemplateId,random);var products=new Dictionary<uint,uint>();
        void Add(uint id,uint count)
        {if(id==0||count==0)throw new InvalidDataException("Disassembly output identity or quantity is invalid");products[id]=checked(products.GetValueOrDefault(id)+count);}
        if(ordinary.ReplaceMachineProducts)
            foreach(var material in ordinary.Products)Add(material.Key,material.Value);
        else
        {
            foreach(var material in quote.Materials)Add(material.ItemId,material.Count);
            foreach(uint soul in LocalSharedMaterialRules.Templates.Skip(6))if(ordinary.Products.TryGetValue(soul,out uint count))Add(soul,count);
        }
        return products;
    }
    private static byte OrdinaryState(uint template,byte machine,ILocalExpertJobCatalog expert)
    {
        if(expert.FindDisassemblyEquipment(template) is not {BossDrop:true,Rarity:3,MinimumLevel:>=60,ResourceGrade:>=60} equipment
            ||expert.FindJob(3)?.Disassembly is not {} rules)return 0;
        var ordinary=rules.Rows.SingleOrDefault(row=>row.MachineIndex==machine-1&&row.Rarity==3&&row.State==0);
        var special=rules.Rows.SingleOrDefault(row=>row.MachineIndex==machine-1&&row.Rarity==3&&row.State==2);
        if(ordinary is null||special is null)return 0;
        var gold=rules.Additional.Where(row=>row.Group==special.AdditionalGroup
            &&equipment.Grade>=row.MinimumGrade&&equipment.Grade<=row.MaximumGrade).ToArray();
        // Cross-checked compatibility scope only: the current gold-only band
        // differs from the ordinary upper-element pool. No old meteor table.
        return gold.Length!=0&&gold.All(row=>row.ItemId==3262)&&gold.Sum(row=>(long)row.Weight)==10000
            &&rules.Additional.Any(row=>row.Group==ordinary.AdditionalGroup&&row.ItemId==3167
                &&equipment.Grade>=row.MinimumGrade&&equipment.Grade<=row.MaximumGrade)?(byte)2:(byte)0;
    }
    internal static LocalItemAsset EquipmentSource(LocalAssetsSnapshot before,short sourceSlot,long now)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==0&&item.Slot==sourceSlot)
            ??throw new InvalidDataException("Disassembly or extraction source is absent");
        if(!LocalItemQuickSlots.OpenInventory(source,before))
            throw new InvalidDataException("Disassembly or extraction equipment slot is not open");
        RequireSource(source,now);
        return source;
    }
    public static void RequireSource(LocalItemAsset source,long now)
    {
        if(source.InstanceId==Guid.Empty||source.Location!=0||source.Slot is <9 or >64||source.Count!=1
            ||source.Template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)||source.Raw119.Length!=119
            ||source.Attributes.Locked||source.Attributes.DisjointRestricted||source.Attributes.Amalgamation is not null
            ||LocalFixedExpirationPolicy.IsExpired(source,now))
            throw new InvalidDataException("Disassembly source is locked, expired, fused, restricted or outside ordinary equipment inventory");
        if(!MatchesUpgrade(source))
            throw new InvalidDataException("Disassembly equipment upgrade state or native core is inconsistent");
    }
    internal static bool MatchesUpgrade(LocalItemAsset source)
    {
        var upgrade=LocalDisassemblySource.From(source);
        var attributes=source.Attributes;
        // A complete hidden roll is a saved type/value plus the native visible
        // 0x80/0 core. Never infer that roll from an old sentinel-only instance.
        return upgrade.Reinforcement<=31 && upgrade.Forge<=8
            && (upgrade.AmplificationType<=4 || attributes.InitialAmplification)
            && (!attributes.InitialAmplification || upgrade.AmplificationType!=0)
            && LocalItemAmplificationRules.Complete(upgrade.AmplificationType,upgrade.AmplificationValue)
            && upgrade.CoreReinforcement==upgrade.Reinforcement && upgrade.CoreForge==upgrade.Forge
            && upgrade.CoreAmplificationType==attributes.VisibleAmplificationType && upgrade.CoreAmplificationValue==attributes.VisibleAmplificationValue;
    }
}
