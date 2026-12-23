using System.Collections.Immutable;
namespace Serve100.Game;
public sealed record LocalExpertJobExtractionOperation(LocalAssetDebit Debit,ImmutableArray<LocalExpertJobMaterial> Products,uint Experience);
public static class LocalExpertJobExtractionOperations
{
    public static LocalExpertJobExtractionOperation Plan(LocalAssetsSnapshot before,LocalExpertJobState state,short sourceSlot,short toolSlot,
        ILocalExpertJobExtractionCatalog catalog,ILocalCommerceCatalog commerce,Random random,long now)
    {
        if(state.Job is not (1 or 2 or 4)||now<0||sourceSlot==toolSlot)throw new InvalidDataException("Invalid extraction profession or source");
        var source=LocalExpertJobDisassemblyOperations.EquipmentSource(before,sourceSlot,now);
        var tool=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==0&&item.Slot==toolSlot)
            ??throw new InvalidDataException("Extractor item is absent");
        if(tool.InstanceId==Guid.Empty||tool.Template.Kind!=LocalItemKind.Stackable||tool.Template.StackLimit!=1||tool.Count!=1
            ||tool.Raw119.Length!=119||tool.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(tool,before)
            ||LocalFixedExpirationPolicy.IsExpired(tool,now))
            throw new InvalidDataException("Extractor is locked, expired or unavailable");
        var definition=catalog.FindExtractor(tool.Template.TemplateId)??throw new InvalidDataException("Extractor definition is unavailable");
        if(definition.Job!=state.Job||definition.RequiredLevel>state.Level)throw new InvalidDataException("Extractor requires its profession and level");
        byte equipmentState=source.Attributes.HasUnidentifiedAmplification?(byte)1:(byte)0;
        var quote=catalog.QuoteExtraction(state.Job,tool.Template.TemplateId,source.Template.TemplateId,commerce.SalePrice(source.Template.TemplateId),equipmentState,random)
            ??throw new InvalidDataException("Extraction rules are not prepared");
        if(quote.Materials.IsDefaultOrEmpty||quote.Materials.Any(row=>row.ItemId==0||row.Count==0))throw new InvalidDataException("Extraction products are invalid");
        // The commerce owner validates event/fixed source rules. Extraction keeps
        // only its profession's products, never the NPC's fixed recipe or souls.
        _=commerce.QuoteProfessionalDisassembly(source.Template.TemplateId,random);
        return new(new(source.InstanceId,1,source),quote.Materials,quote.Experience);
    }
}
