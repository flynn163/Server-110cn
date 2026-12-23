using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Npc is the legacy serialized name of the native repair-item inventory source.
// Ordinary ItemShop repair uses FFFF; positive values are not NPC identities.
public sealed record LocalEquipmentRepairCommand(ushort Seq,byte List,ushort Slot,ushort Npc,ushort Mode,byte Quick)
    : LocalCommerceCommand(Seq)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OneClick {get;init;}
}
public sealed record LocalEquipmentRepairDefinition(uint TemplateId,string ResourceHash,int Grade,int RepairPrice,
    ushort MaximumDurability,float CostRate)
{
    public bool SupportsCrafted {get;init;}
}
public sealed record LocalEquipmentRepairLine(Guid InstanceId,ushort PreviousDurability,LocalEquipmentRepairDefinition Definition);
public sealed record LocalDungeonRepairSource(Guid RunId,uint Dungeon,ushort Mode,string AdmissionHash,string SceneHash,
    uint Generation,byte X,byte Y,uint Merchant,string RescueDeathKey);
public sealed record LocalEquipmentRepairInput(LocalEquipmentRepairCommand Request,ImmutableArray<LocalEquipmentRepairLine> Items)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonRepairSource? DungeonSource {get;init;}
}
public sealed record LocalEquipmentRepairResult(long GoldCost);

public static class LocalEquipmentRepairRules
{
    private const string Prefix="equipment-repair:";
    public static uint Cost(LocalEquipmentRepairDefinition definition,ushort current,int percent=100)
    {
        if(definition.TemplateId is 0 or uint.MaxValue || definition.ResourceHash is not {Length:64} || !definition.ResourceHash.All(Uri.IsHexDigit)
            || definition.Grade is <0 or >255 || definition.RepairPrice<0 || definition.MaximumDurability==0
            || current>definition.MaximumDurability || !float.IsFinite(definition.CostRate) || definition.CostRate is <=0 or >1)
            throw new InvalidDataException("Equipment repair resource fields are invalid");
        if(current==definition.MaximumDurability)return 0;
        // Native 0532AE90: integer division first; preserve each scalar-float
        // operation and the final +0.5/truncation, rather than decimal/ceiling.
        int value=checked(definition.RepairPrice*(definition.Grade+5))/10;
        float cost=value*definition.CostRate;
        cost/=definition.MaximumDurability;
        cost*=definition.MaximumDurability-current;
        if(percent<=0)throw new InvalidDataException("Quick repair rate is unavailable");
        cost*=percent/100f;
        cost+=0.5f;
        if(!float.IsFinite(cost) || cost>=int.MaxValue)throw new InvalidDataException("Equipment repair cost exceeds native range");
        return checked((uint)cost);
    }
    public static void RequireRequest(LocalEquipmentRepairCommand request)
    {
        if(request.List is not (0 or 3) || request.Npc!=ushort.MaxValue || request.Mode!=0 || request.Quick>1 || request.Quick==1 && (request.List!=0 || request.Slot!=ushort.MaxValue)
            || request.OneClick && (request.Slot!=ushort.MaxValue || request.Quick!=0)
            || request.Slot==ushort.MaxValue && request.List!=0)
            throw new InvalidDataException("Only ordinary NPC full-durability equipment repair is supported");
    }
    private static void RequirePriceMode(LocalEquipmentRepairCommand request,ILocalCommerceCatalog catalog)
    {
        if(catalog.DungeonRepairSource is {Merchant:0} && request.Quick==0 && !request.OneClick
            || (request.Quick==1)!=catalog.PaidQuickRepair || request.Quick==1&&catalog.QuickRepairPercent<=0)
            throw new InvalidDataException("Equipment repair price mode differs from the current service");
    }
    private static bool Ordinary(LocalItemAsset row)
    {
        // 穿戴绑定是已有装备的交易状态，并非未知装备核心。仅对校验副本去掉
        // 已验证的标记，实际修理和收据复核仍以原实例为准。
        if(row.Attributes.TradeState is {BoundByWear:true})
        {
            if(!LocalItemTradeRules.IsValidState(row))return false;
            row=row with {Attributes=row.Attributes with {TradeState=null}};
        }
        var withoutSeal=row with {Attributes=row.Attributes with {MagicSeal=null}};
        if(LocalItemRules.OrdinaryNew(withoutSeal) || LocalEquipmentCraftRules.Ordinary(withoutSeal,allowMythology:true,allowUnpurified:true))
            return true;
        // 110 级史诗/巴卡尔武器等在 raw119[114..118] 携带扩展词条/融合字节，
        // 修理仅恢复耐久不改动任何扩展字段，去壳后校验其余普通核心即可。
        if(withoutSeal.Raw119.Length==119 && (withoutSeal.Attributes.Epic110Options is not null
            || withoutSeal.Raw119[114]!=0 || withoutSeal.Raw119[115]!=0 || withoutSeal.Raw119[116]!=0
            || withoutSeal.Raw119[117]!=0 || withoutSeal.Raw119[118]!=0))
        {
            var raw=withoutSeal.Raw119.ToArray();
            raw.AsSpan(114,5).Clear();
            var stripped=withoutSeal with
            {
                Raw119=raw.ToImmutableArray(),
                Attributes=withoutSeal.Attributes with {Epic110Options=null}
            };
            return LocalItemRules.OrdinaryNew(stripped) || LocalEquipmentCraftRules.Ordinary(stripped,allowMythology:true,allowUnpurified:true);
        }
        return false;
    }
    private static void RequireSource(LocalItemAsset row,LocalAssetsSnapshot assets)
    {
        if(row.Template.Kind==LocalItemKind.Stackable || LocalItemRules.DurabilityFreeEquipment(row.Template) || row.Template.CharmEnergy || row.Location is not (0 or 3)
            || row.Location==0 && row.Slot>LocalItemRules.BagLastSlot(row,assets)
            || row.Attributes.Locked || row.Attributes.ExpiresAt is not null
                && !(row.Template.RentalWeapon&&row.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            || !Ordinary(row)&&!LocalWeaponRentalRules.SupportedNew(row))
            throw new InvalidDataException("Equipment repair requires a supported unlocked equipment instance");
    }
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentRepairCommand request,
        ILocalCommerceCatalog catalog)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        RequireCharacter(account,catalog);
        RequireRequest(request);RequirePriceMode(request,catalog);catalog.RequireRepair(account.Selected!,request.Npc);
        var candidates=LocalItemRules.All(before).Where(row=>row.Template.Kind!=LocalItemKind.Stackable
            && row.Location is 0 or 3 && (request.Slot==ushort.MaxValue || row.Location==request.List && row.Slot==request.Slot)).ToArray();
        if(request.Slot!=ushort.MaxValue && candidates.Length!=1)throw new InvalidDataException("Equipment repair slot is empty");
        var lines=ImmutableArray.CreateBuilder<LocalEquipmentRepairLine>();long total=0;
        foreach(var row in candidates.Where(row=>!LocalItemRules.DurabilityFreeEquipment(row.Template)&&!row.Template.CharmEnergy&&row.Template.MaximumDurability>0&&row.Attributes.Durability<row.Template.MaximumDurability))
        {
            RequireSource(row,before);
            var definition=catalog.FindRepair(row.Template.TemplateId)??throw new InvalidDataException("Equipment repair definition is unavailable");
            if(!Ordinary(row) && !definition.SupportsCrafted)
                throw new InvalidDataException("Modified equipment repair requires verified resource multipliers");
            if(definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash
                || definition.MaximumDurability!=row.Template.MaximumDurability)
                throw new InvalidDataException("Equipment repair resource differs from the saved instance");
            total=checked(total+Cost(definition,row.Attributes.Durability,request.Quick==1?catalog.QuickRepairPercent:100));
            lines.Add(new(row.InstanceId,row.Attributes.Durability,definition));
        }
        if(total>before.Gold)throw new InvalidDataException("Insufficient gold for equipment repair");
        if(lines.Count==0)return before;
        var ids=lines.Select(line=>line.InstanceId).ToHashSet();
        var next=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>ids.Contains(row.InstanceId)
            ?row with {Attributes=row.Attributes with {Durability=row.Template.MaximumDurability}}:row)) with {Gold=before.Gold-total};
        string key=Key(before);
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(new LocalEquipmentRepairInput(request,lines.ToImmutable())
            {DungeonSource=catalog.DungeonRepairSource}),
            JsonSerializer.Serialize(new LocalEquipmentRepairResult(total))));
        _=ValidateTransition(account,before,account.Selected!,next,catalog);return next;
    }
    private static string Key(LocalAssetsSnapshot before)=>$"{Prefix}{before.CharacterId}:{checked(before.Revision+1)}";
    private static void RequireCharacter(LocalAccountSnapshot account,ILocalCommerceCatalog? catalog)
    {
        bool ready=catalog is LocalSceneRepairCatalog scene?scene.Ready(account):account.Phase==LocalEntryPhase.TownReady;
        if(!ready || account.Selected is not {} character
            || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Equipment repair requires a living initialized ready character");
    }
    // A narrow exception to frozen attributes: every repaired UID and exact
    // debit is proved by a permanent receipt in the same asset transaction.
    public static ImmutableHashSet<Guid> ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,ILocalCommerceCatalog? catalog=null)
    {
        var additions=LocalReceiptChanges.NewReceipts(before,next).Where(receipt=>receipt.Key.StartsWith(Prefix,StringComparison.Ordinal))
            .Select(receipt=>new KeyValuePair<string,LocalRewardReceipt>(receipt.Key,receipt)).ToArray();
        if(additions.Length==0)return [];
        RequireCharacter(account,catalog);
        if(catalog is null)throw new InvalidDataException("Equipment repair requires the dedicated catalog-revalidated write entry");
        if(additions.Length!=1 || additions[0].Key!=Key(before) || additions[0].Value.Key!=additions[0].Key
            || additions[0].Value.Input.Length>65536 || additions[0].Value.Result.Length>65536)
            throw new InvalidDataException("Equipment repair receipt identity is invalid");
        LocalEquipmentRepairInput input;LocalEquipmentRepairResult result;
        try
        {
            input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(additions[0].Value.Input)
                ??throw new JsonException();
            result=JsonSerializer.Deserialize<LocalEquipmentRepairResult>(additions[0].Value.Result)
                ??throw new JsonException();
        }
        catch(JsonException error){throw new InvalidDataException("Equipment repair receipt payload is invalid",error);}
        if(input.Request is null)throw new InvalidDataException("Equipment repair receipt request is missing");
        RequireRequest(input.Request);RequirePriceMode(input.Request,catalog);catalog.RequireRepair(account.Selected!,input.Request.Npc);
        if(input.DungeonSource!=catalog.DungeonRepairSource)
            throw new InvalidDataException("Equipment repair receipt differs from its qualified dungeon scene");
        if(input.Items.IsDefaultOrEmpty || input.Items.Length>128 || input.Items.Any(line=>line is null || line.Definition is null)
            || input.Items.Select(line=>line.InstanceId).Distinct().Count()!=input.Items.Length)
            throw new InvalidDataException("Equipment repair receipt targets are invalid");
        var previous=LocalItemRules.All(before).ToDictionary(row=>row.InstanceId);var actual=LocalItemRules.All(next).ToDictionary(row=>row.InstanceId);
        if(input.Request.Slot==ushort.MaxValue && !previous.Values.Where(row=>row.Location is 0 or 3
                && row.Template.Kind!=LocalItemKind.Stackable && !LocalItemRules.DurabilityFreeEquipment(row.Template) && !row.Template.CharmEnergy && row.Template.MaximumDurability>0 && row.Attributes.Durability<row.Template.MaximumDurability)
                .Select(row=>row.InstanceId).ToHashSet().SetEquals(input.Items.Select(line=>line.InstanceId)))
            throw new InvalidDataException("Full equipment repair must cover the entire damaged inventory and worn set");
        long total=0;
        foreach(var line in input.Items)
        {
            if(!previous.TryGetValue(line.InstanceId,out var old) || !actual.TryGetValue(line.InstanceId,out var row))
                throw new InvalidDataException("Equipment repair cannot create or remove an instance");
            RequireSource(old,before);
            if(catalog.FindRepair(old.Template.TemplateId)!=line.Definition)
                throw new InvalidDataException("Equipment repair quote differs from the prepared resource catalog");
            if(!Ordinary(old) && !line.Definition.SupportsCrafted)
                throw new InvalidDataException("Modified equipment repair multipliers are unavailable");
            if(old.Attributes.Durability!=line.PreviousDurability || old.Attributes.Durability>=old.Template.MaximumDurability
                || line.Definition.TemplateId!=old.Template.TemplateId || line.Definition.ResourceHash!=old.Template.ResourceHash
                || line.Definition.MaximumDurability!=old.Template.MaximumDurability
                || input.Request.Slot!=ushort.MaxValue && (input.Items.Length!=1 || old.Location!=input.Request.List || old.Slot!=input.Request.Slot)
                || !LocalItemRules.Same(old,row with {Attributes=row.Attributes with {Durability=old.Attributes.Durability}})
                || row.Attributes.Durability!=old.Template.MaximumDurability)
                throw new InvalidDataException("Equipment repair changed an unrelated instance field");
            total=checked(total+Cost(line.Definition,line.PreviousDurability,input.Request.Quick==1?catalog.QuickRepairPercent:100));
        }
        var restored=LocalItemRules.WithItems(next,actual.Values.Select(row=>previous.TryGetValue(row.InstanceId,out var old)
            ?row with {Attributes=row.Attributes with {Durability=old.Attributes.Durability}}:row)) with
            {Gold=before.Gold,Receipts=next.Receipts.Remove(additions[0].Key)};
        if(total!=result.GoldCost || total>before.Gold || next.Gold!=before.Gold-total || character!=account.Selected
            || !LocalItemRules.SameAssets(before,restored))
            throw new InvalidDataException("Equipment repair must preserve all other assets and charge the exact frozen cost");
        return input.Items.Select(line=>line.InstanceId).ToImmutableHashSet();
    }
}
