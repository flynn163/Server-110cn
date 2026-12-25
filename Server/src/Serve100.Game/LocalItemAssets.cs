using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalItemKind { Weapon, Equipment, Stackable, WeiyangOdd, WeiyangCompass }
public sealed partial record LocalItemTemplate(uint TemplateId,LocalItemKind Kind,ushort FirstBagSlot,ushort LastBagSlot,
    ushort WornSlot,[property: System.Text.Json.Serialization.JsonPropertyName("StackLimit")] uint NativeStackLimit,ushort MaximumDurability,byte MinimumLevel,ushort UsableJobs,string ResourceHash)
{
    // Keep the native cap in saved templates/receipt JSON. Old singleton books and newly granted
    // copies then compare equal without changing the identity of frozen asset or reward records.
    [System.Text.Json.Serialization.JsonIgnore]
    public uint StackLimit
    {
        get=>NativeStackLimit==1&&Kind==LocalItemKind.Stackable&&LocalGoldenAmplificationBooks.Contains(TemplateId)?1000:NativeStackLimit;
        init=>NativeStackLimit=value;
    }

    // Existing first-wave Equipment rows used unverified internal slots. Never reinterpret them on load.
    private readonly bool _wornSlotIsNative;
    public bool WornSlotIsNative
    {
        get=>_wornSlotIsNative;
        // Weapon slot12 has its own confirmed rule; this flag only distinguishes Equipment history.
        init=>_wornSlotIsNative=Kind==LocalItemKind.Weapon?false:value;
    }
    // Acquisition of an intact PVF account-bound cash box; opening is a separate operation.
    public bool CashPackage { get; init; }
    public bool CashPackageReward { get; init; }
    // Explicit plain PVF gift/consumable acquisition; use effects have their own commands.
    public bool PvfGiftItem { get; init; }
    public bool RentalWeapon {get;init;}
    // Matched PVF [trade limit] 1 [account]. Only fresh, never-traded creation is supported.
    public bool AccountAfterFirstTrade { get; init; }
    // PVF monster-card stackables use the ordinary material-expert-job bag
    // core, but their acquisition is driven by independent-drop-card.etc.
    public bool MonsterCard { get; init; }
    public bool InitialSealed { get; init; }
    public long? ResourceExpiration { get; init; }
    // Event collection44 and account common inventory45 are fixed, nonordinary containers.
    public bool FateCollection { get; init; }
    public bool AccountCommonInventory { get; init; }
    // Frozen receipts compare exact JSON. Releases wrote both an absent flag and explicit false.
    // Preserve the input shape, while both forms describe the same ordinary inventory item.
    private readonly AccountMaterialFlag _accountMaterial;
    [JsonIgnore]
    public bool AccountMaterialInventory { get=>_accountMaterial.Stored is true; init=>_accountMaterial=new(value); }
    [JsonInclude,JsonPropertyName(nameof(AccountMaterialInventory)),JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    private bool? StoredAccountMaterialInventory
    {
        get=>_accountMaterial.Stored;
        init=>_accountMaterial=new(value??throw new JsonException("Account inventory flag must be boolean"));
    }
    private readonly struct AccountMaterialFlag(bool? stored):IEquatable<AccountMaterialFlag>
    {
        public bool? Stored {get;}=stored;
        public bool Equals(AccountMaterialFlag other)=>Stored.GetValueOrDefault()==other.Stored.GetValueOrDefault();
        public override bool Equals(object? obj)=>obj is AccountMaterialFlag other&&Equals(other);
        public override int GetHashCode()=>Stored.GetValueOrDefault().GetHashCode();
    }
    public bool PetConsumable { get; init; }
    // Energy items must never be repaired as ordinary equipment.
    public bool CharmEnergy { get; init; }
    public LocalWeaponQualification WeaponQualification { get; init; } = LocalWeaponQualification.Unknown;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MythologyHash {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte MythologyOptions {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalOzmaFilmVariants? OzmaFilmVariants {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool GuardianGem {get;init;}
    public uint RelativeLifetimeSeconds { get; init; }
    public bool DailyDeletion { get; init; }
    public byte? WeeklyDeletionDay { get; init; }
    public bool FatigueTimeMonthlyDeletion { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArcherPermitted { get; init; }
}
public sealed record LocalTitleEnchantState(ushort TableId,ushort OptionId,string TableHash);
public sealed partial record LocalItemAttributes(uint QualitySeed,ushort Durability,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte Reinforcement=0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte Forge=0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte AmplificationType=0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ushort AmplificationValue=0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] uint Enchantment=0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte Binding=0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? ExpiresAt=null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Locked=false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte EnchantUpgradeCount {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BakalWeaponEffectRegistered { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CompoundEmblemDeadline {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EpicExchangeInstance {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisjointRestricted {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? UnlockAt {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BanTransportStone {get;init;}
    // Opt in only complete new acquisition. Existing opaque attributes may
    // share these bits and must not be reinterpreted or rewritten on load.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool InitialAmplification {get;init;}
    // Hidden ability type/value are saved facts. Native inventory/ground
    // getters expose only the unidentified sentinel, never the hidden roll.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUnidentifiedAmplification=>AmplificationType==0x80||InitialAmplification&&(AmplificationType&0x80)!=0;
    [System.Text.Json.Serialization.JsonIgnore]
    public byte VisibleAmplificationType=>InitialAmplification?LocalItemAmplificationRules.VisibleType(AmplificationType):AmplificationType;
    [System.Text.Json.Serialization.JsonIgnore]
    public ushort VisibleAmplificationValue=>InitialAmplification?LocalItemAmplificationRules.VisibleValue(AmplificationType,AmplificationValue):AmplificationValue;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMagicSealState? MagicSeal { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMythologyState? Mythology {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTitleEnchantState? TitleEnchant {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEquipmentSelectionState? Selection {get;init;}
}
public sealed record LocalItemAsset(Guid InstanceId,LocalItemTemplate Template,uint Count,byte Location,ushort Slot,
    LocalItemAttributes Attributes,ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);
public static class LocalTitleEnchantCore
{
    public const int TableOffset=97,OptionOffset=99,PairLength=4;
    // Missing typed metadata leaves legacy opaque bytes under their old owner.
    public static void Validate(LocalItemAsset row)
    {
        if(row.Attributes.TitleEnchant is not {} state)return;
        if(row.Template.Kind!=LocalItemKind.Equipment || !row.Template.WornSlotIsNative || row.Template.WornSlot!=13
            || state.TableId==0 || state.OptionId==0 || state.TableHash is not {Length:64} || !state.TableHash.All(Uri.IsHexDigit)
            || row.Raw119.Length!=119
            || BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(TableOffset,2))!=state.TableId
            || BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(OptionOffset,2))!=state.OptionId)
            throw new InvalidDataException("Title enchant typed state differs from its title template or native core");
    }
    public static LocalItemAsset WithState(LocalItemAsset row,LocalTitleEnchantState state)
    {
        Validate(row);
        if(state is null || row.Raw119.Length!=119)throw new InvalidDataException("Title enchant requires a complete item core and saved pair");
        var raw=row.Raw119.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(TableOffset,2),state.TableId);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(OptionOffset,2),state.OptionId);
        var changed=row with {Attributes=row.Attributes with {TitleEnchant=state},Raw119=raw.ToImmutableArray()};
        Validate(changed);return changed;
    }
    public static LocalItemAsset WithoutState(LocalItemAsset row)
    {
        if(row.Attributes.TitleEnchant is null)return row;
        Validate(row);var raw=row.Raw119.ToArray();raw.AsSpan(TableOffset,PairLength).Clear();
        return row with {Attributes=row.Attributes with {TitleEnchant=null},Raw119=raw.ToImmutableArray()};
    }
}
public sealed record LocalAssetGrant(LocalItemTemplate Template,uint Count,LocalItemAttributes Attributes,
    ImmutableArray<byte> Raw119=default,ImmutableArray<byte> Detail=default,Guid PreserveIdentity=default);
public sealed record LocalAssetDebit(Guid InstanceId,uint Count,LocalItemAsset? Expected=null);
public sealed record LocalWalletChange(long Gold=0,long Coin=0,long Cera=0);
// Each business supplies its own stable source identity and full input/result, never a frame sequence.
public sealed record LocalRewardReceipt(string Key,string Input,string Result,long Revision=0)
{
    public ImmutableArray<LocalAssetGrantResult> Grants { get; init; } = [];
    // A batch retains each object's share; the durable Grants receive actual UIDs.
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<LocalAssetGrantResult> PlannedGrants {get;init;}
    // Metadata receipts attest to an already persisted fact. They must never
    // inherit the asset grants of the gameplay receipt committed alongside
    // them. This property is intentionally ignored by JSON serialization.
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool NoAssetGrants {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MetadataOnly => NoAssetGrants||Result=="observed"
        && Key.StartsWith("dungeon-first-hunt:v1:",StringComparison.Ordinal)
        ||Result=="admitted"&&Key.StartsWith("guild-dungeon-entry:v1:",StringComparison.Ordinal)
        ||Result=="cleared"&&Key.StartsWith("guild-dungeon-clear:v1:",StringComparison.Ordinal);
    // Opt-in complete special acquisition proof. Pending identities are replaced
    // only by the shared asset transaction; old receipts retain their JSON shape.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalSpecialAsset> SpecialGrants {get;init;}
}
public sealed record LocalAssetGrantResult(Guid InstanceId,uint TemplateId,byte Location,ushort Slot,uint Granted);

public static class LocalItemRules
{
    public static bool PermitsJob(ushort usableJobs,byte job)=>job<16?(usableJobs&(1<<job))!=0:job==16&&usableJobs==ushort.MaxValue;
    public static bool PermitsJob(LocalItemTemplate template,byte job)=>job==16?(template.UsableJobs==ushort.MaxValue||template.ArcherPermitted):PermitsJob(template.UsableJobs,job);
    public static bool DurabilityFreeEquipment(LocalItemTemplate template)=>template is
        {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:13 or 19 or 20 or 21 or 22 or 23 or 25};
    public const byte PetConsumableLocation=7;
    public const ushort FirstPetConsumableSlot=216,LastPetConsumableSlot=271;
    public static byte BagLocation(LocalItemTemplate template)=>template.AccountMaterialInventory?LocalAccountMaterialInventory.Location:LocalWeiyangAssetRules.IsWeiyang(template)?LocalWeiyangAssetRules.Inventory(template):LocalMedalInventory.Owns(template)?LocalMedalInventory.Location:template.PetConsumable?PetConsumableLocation:(byte)0;
    public static ushort BagFirstSlot(LocalItemTemplate template)=>template.AccountMaterialInventory?LocalAccountMaterialInventory.FirstSlot:LocalMedalInventory.IsGuardianGem(template)?LocalMedalInventory.FirstGemSlot:LocalMedalInventory.IsMedal(template)?LocalMedalInventory.FirstSlot:template.FirstBagSlot;
    public const byte CommonInventoryLocation=45;
    internal static byte GrantLocation(LocalItemTemplate template)
        =>template.AccountCommonInventory?CommonInventoryLocation:BagLocation(template);
    public const byte ExtendedPersonalCargoLocation=0x31;
    public const ushort ExtendedPersonalCargoCapacity=8;
    public const ushort CommonInventorySlotCount=50;
    public const uint CommonInventoryMaximumCount=int.MaxValue;
    public static bool SharedLocation(byte location)=>location is 12 or 44 or CommonInventoryLocation or LocalWeiyangAssetRules.CompassInventory;
    public static uint StackCapacity(LocalItemTemplate template)=>template.AccountCommonInventory||template.AccountMaterialInventory
        ?Math.Min(template.StackLimit,CommonInventoryMaximumCount):template.StackLimit;
    public static ushort BagLastSlot(LocalItemTemplate template,LocalAssetsSnapshot assets)
        =>template.AccountMaterialInventory?LocalAccountMaterialInventory.LastSlot:LocalWeiyangAssetRules.IsWeiyang(template)?LocalWeiyangAssetRules.LastBagSlot(template):LocalMedalInventory.IsGuardianGem(template)?LocalMedalInventory.LastGemSlot:LocalMedalInventory.IsMedal(template)?LocalMedalInventory.LastSlot:template.PetConsumable?LastPetConsumableSlot:LocalEmblemRules.IsEmblem(template)?(ushort)360:checked((ushort)Math.Min(template.LastBagSlot,template.FirstBagSlot+31+assets.BagExpansion));
    public static ushort BagLastSlot(LocalItemAsset row,LocalAssetsSnapshot assets)=>LocalSharedMaterialRules.IsShared(row)?row.Slot:BagLastSlot(row.Template,assets);
    public static readonly ImmutableArray<ushort> OrdinaryWearSlots=[12,13,14,15,16,17,18,19,20,21,22,23,25,32];
    public static bool WearSlot(LocalItemAsset item)=>item.Template.Kind==LocalItemKind.Weapon
        ?item.Slot==12||item.Slot==LocalOffhandWeaponRules.Slot&&LocalOffhandWeaponRules.LightSword(item.Template):
        item.Template.Kind==LocalItemKind.Equipment && item.Template.WornSlotIsNative && item.Slot==item.Template.WornSlot
            && item.Slot!=12 && OrdinaryWearSlots.Contains(item.Slot);
    private static bool IsHexHash64(string? hash)
    {
        if(hash is not {Length:64})return false;
        for(int i=0;i<64;i++)if(!Uri.IsHexDigit(hash[i]))return false;
        return true;
    }
    public static bool ValidTemplate(LocalItemTemplate t)=>LocalWeiyangAssetRules.IsWeiyang(t)?LocalWeiyangAssetRules.ValidTemplate(t):t.Weiyang is null&&t.TemplateId is >0 and <uint.MaxValue
        && Enum.IsDefined(t.Kind) && t.FirstBagSlot<=t.LastBagSlot && t.FirstBagSlot>=3 && (t.LastBagSlot<=344||LocalEmblemRules.IsEmblem(t))
        && t.StackLimit>0 && t.MinimumLevel>0 && (t.UsableJobs>0 || t.ArcherPermitted) && IsHexHash64(t.ResourceHash)
        && (!(t.CashPackage || t.CashPackageReward) || t.Kind==LocalItemKind.Stackable && t.ResourceExpiration is null or (>0 and <=int.MaxValue))
        && (!t.PvfGiftItem || t.ResourceExpiration is null or >0 and <=int.MaxValue)
        && (!t.RentalWeapon || t.PvfGiftItem&&t.Kind==LocalItemKind.Weapon&&t.RelativeLifetimeSeconds==86400&&t.ResourceExpiration is null)
        && (!t.AccountAfterFirstTrade || t.PvfGiftItem) && LocalItemTradeRules.ValidPolicy(t)
        && (!t.InitialSealed || t.PvfGiftItem)
        && (t.RelativeLifetimeSeconds==0 || t.PvfGiftItem && t.RelativeLifetimeSeconds<=int.MaxValue)
        && (!t.DailyDeletion || t.PvfGiftItem)
        && (!t.FatigueTimeMonthlyDeletion || t.PvfGiftItem && t.Kind==LocalItemKind.Stackable && !t.DailyDeletion && t.WeeklyDeletionDay is null)
        && (t.WeeklyDeletionDay is null || t.PvfGiftItem && t.WeeklyDeletionDay<=6)
        && (t.CashPackage || t.CashPackageReward || t.PvfGiftItem || t.ResourceExpiration is null)
        && t.WeaponQualification is {Valid:true} && (t.Kind==LocalItemKind.Weapon || t.WeaponQualification.Jobs.IsEmpty)
        && (t.MythologyHash is null?t.MythologyOptions==0:t.Kind==LocalItemKind.Equipment&&t.MinimumLevel is >=100 and <=110
            &&t.MythologyOptions is 3 or 4&&t.MythologyHash.Length==64&&t.MythologyHash.All(Uri.IsHexDigit))
        && (t.OzmaFilmVariants is not {} film || t.Kind==LocalItemKind.Equipment&&t.WornSlotIsNative&&t.MinimumLevel==100
            &&LocalOzmaFilmVariants.SupportsSlot(t.WornSlot)&&t.MythologyHash is null&&t.MythologyOptions==0&&film.Valid)
        && (t.Kind!=LocalItemKind.Weapon || !t.WornSlotIsNative)
        && (!t.FateCollection || t.Kind==LocalItemKind.Stackable && t.StackLimit==1)
        && (!t.AccountCommonInventory || t.Kind==LocalItemKind.Stackable && !t.FateCollection)
        && (!t.AccountMaterialInventory || LocalAccountMaterialInventory.Valid(t))
        && (!t.GuardianGem || LocalMedalInventory.ValidGuardianGem(t))
        && (!t.PetConsumable || t.Kind==LocalItemKind.Stackable && !t.AccountCommonInventory && !t.FateCollection
            && t.FirstBagSlot==FirstPetConsumableSlot && t.LastBagSlot==LastPetConsumableSlot)
        && (t.Kind==LocalItemKind.Stackable ? t.WornSlot==ushort.MaxValue && t.MaximumDurability==0
            : t.StackLimit==1 && (t.MaximumDurability>0 || DurabilityFreeEquipment(t) || t.Kind==LocalItemKind.Weapon || t is {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:32})
                && t.WornSlot is >=12 and <=32);
    public static bool Position(LocalItemAsset item,LocalAssetsSnapshot assets)=>item.Template.AccountMaterialInventory
        ?item.Location==LocalAccountMaterialInventory.Location&&item.Slot is >=LocalAccountMaterialInventory.FirstSlot and <=LocalAccountMaterialInventory.LastSlot&&item.Count<=LocalAccountMaterialInventory.MaximumCount
        :LocalWeiyangAssetRules.IsWeiyang(item.Template)?LocalWeiyangAssetRules.Position(item):item.Template.FateCollection
        ?item.Location==44 && item.Slot<24 && item.Count==1
        :item.Template.AccountCommonInventory
        ?item.Location==CommonInventoryLocation && item.Slot<CommonInventorySlotCount && item.Count<=CommonInventoryMaximumCount
        :item.Template.PetConsumable
        ?item.Location==PetConsumableLocation && item.Slot is >=FirstPetConsumableSlot and <=LastPetConsumableSlot
        :item.Location switch
    {
        0=>!item.Template.GuardianGem&&(LocalSharedMaterialRules.IsShared(item)?item.Template.Kind==LocalItemKind.Stackable:LocalItemQuickSlots.InventorySlot(item.Template,item.Slot)),
        2=>item.Slot<assets.PersonalCargoCapacity,
        ExtendedPersonalCargoLocation=>item.Slot<assets.ExtendedPersonalCargoCapacity,
        12=>item.Slot<assets.AccountCargoCapacity&&item.Attributes.TradeState is not {BoundByWear:true},
        3=>WearSlot(item),
        LocalMedalInventory.Location=>LocalMedalInventory.Slot(item.Template,item.Slot),
        _=>false
    };
    // Old stackable JSON predates weapon-only qualification metadata. Match
    // only Unknown -> verified empty; preserve every other frozen template field.
    // This neither rewrites saved facts nor authorizes an unknown weapon.
    public static bool SameBoxSourceTemplate(LocalItemTemplate saved,LocalItemTemplate prepared)
    {
        if(saved==prepared)return true;
        if(saved.Kind!=LocalItemKind.Stackable||prepared.Kind!=LocalItemKind.Stackable)return false;
        // This comparison only proves an existing source for a use operation.
        // It never rewrites the old template or initializes its absent trade state.
        if(saved.TradePolicy is null&&prepared.TradePolicy is not null&&saved.ResourceHash==prepared.ResourceHash
            &&LocalItemTradeRules.ValidPolicy(prepared))saved=saved with {TradePolicy=prepared.TradePolicy};
        // Legacy parsing mapped resource weekday0 to Thursday. Only compare a
        // normalized copy of the same resource; the saved core/deadline stays intact.
        if(SameAcquisitionWeekday(saved,prepared))saved=saved with {WeeklyDeletionDay=prepared.WeeklyDeletionDay};
        if((LocalWeaponQualification.Unknown.Equals(saved.WeaponQualification)
            && LocalWeaponQualification.None.Equals(prepared.WeaponQualification))
            || (LocalWeaponQualification.None.Equals(saved.WeaponQualification)
            && LocalWeaponQualification.Unknown.Equals(prepared.WeaponQualification)))
            saved=saved with {WeaponQualification=prepared.WeaponQualification};
        // 兼容旧版 110CN 点券大礼包 fallback 将缺省 stack limit 写成 1000 而 GM/标准解析为 uint.MaxValue 的同源模板。
        if(saved.CashPackage&&prepared.CashPackage&&saved.ResourceHash==prepared.ResourceHash
            &&((saved.StackLimit==1000u&&prepared.StackLimit==uint.MaxValue)
                ||(saved.StackLimit==uint.MaxValue&&prepared.StackLimit==1000u)))
            saved=saved with {StackLimit=prepared.StackLimit};
        // 兼容去固定期限后（运行期开关或离线 PVF 补丁）打开旧存档中曾带有固定日期/月删期限的源物品。
        if((saved.ResourceExpiration is not null||saved.FatigueTimeMonthlyDeletion)
            &&prepared.ResourceExpiration is null&&!prepared.FatigueTimeMonthlyDeletion
            &&(LocalFixedExpirationPolicy.DisableFixedExpirations||saved.ResourceHash==prepared.ResourceHash))
            saved=saved with
            {
                ResourceExpiration=null,
                FatigueTimeMonthlyDeletion=false,
                ResourceHash=prepared.ResourceHash,
                TradePolicy=saved.TradePolicy is {} tp&&prepared.TradePolicy is not null?tp with {ResourceHash=prepared.ResourceHash}:saved.TradePolicy
            };
        // 从点券大礼包开出的同一 PVF 道具（如 110CN 升级支援礼包内的成长胶囊）携带 CashPackageReward=true，与普通获取模板同源。
        if(saved.CashPackageReward&&!prepared.CashPackageReward&&saved.ResourceHash==prepared.ResourceHash)
            saved=saved with {CashPackageReward=false};
        // 110CN 多职业含 [archer] 道具补齐 ArcherPermitted=true 后，兼容旧存档里 ArcherPermitted=false 以及全职业旧存档误标 ArcherPermitted=true 的同源模板。
        if(saved.ArcherPermitted!=prepared.ArcherPermitted&&saved.ResourceHash==prepared.ResourceHash
            &&(!saved.ArcherPermitted&&prepared.ArcherPermitted
                ||saved.ArcherPermitted&&!prepared.ArcherPermitted&&saved.UsableJobs==ushort.MaxValue&&prepared.UsableJobs==ushort.MaxValue))
            saved=saved with {ArcherPermitted=prepared.ArcherPermitted};
        return saved==prepared;
    }
    public static bool SameAcquisitionWeekday(LocalItemTemplate saved,LocalItemTemplate prepared)
        =>saved.WeeklyDeletionDay==prepared.WeeklyDeletionDay
            ||saved.WeeklyDeletionDay==4&&prepared.WeeklyDeletionDay==0
                &&saved.PvfGiftItem&&prepared.PvfGiftItem&&saved.Kind==LocalItemKind.Stackable&&prepared.Kind==LocalItemKind.Stackable
                &&saved.TemplateId==prepared.TemplateId&&saved.ResourceHash==prepared.ResourceHash
                &&saved.ResourceHash is {Length:64};
    public static bool Same(LocalItemAsset a,LocalItemAsset b)=>a.InstanceId==b.InstanceId && a.Template==b.Template
        && a.Count==b.Count && a.Location==b.Location && a.Slot==b.Slot && a.Attributes==b.Attributes
        && Bytes(a.Raw119,b.Raw119) && Bytes(a.Detail,b.Detail);
    public static bool Stack(LocalItemAsset a,LocalItemAsset b)=>a.Template.Kind==LocalItemKind.Stackable && a.Attributes==b.Attributes
        && (LocalSharedMaterialRules.TrySlot(a.Template.TemplateId,out _)?LocalSharedMaterialRules.Stack(a,b)
            :a.Template==b.Template && a.Raw119.Length==119 && b.Raw119.Length==119
                && a.Raw119.AsSpan()[10..].SequenceEqual(b.Raw119.AsSpan()[10..]) && Bytes(a.Detail,b.Detail));
    // Acquisition/mail stacking may merge an unlocked incoming stack into an
    // existing stack that carries an item security lock or bag sort lock,
    // preserving the target slot's existing lock state.
    public static bool CanReceiveStack(LocalItemAsset existing,LocalItemAsset incoming)
    {
        if(existing.Template.Kind!=LocalItemKind.Stackable||incoming.Template.Kind!=LocalItemKind.Stackable)return false;
        if(Stack(existing,incoming))return true;
        if(incoming.Attributes.Locked||incoming.Attributes.UnlockAt is not null)return false;
        if(incoming.Raw119.Length==119&&incoming.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]!=0)return false;
        return Stack(LocalInventorySortRules.WithoutBagSortLock(LocalItemLockRules.WithoutItemLock(existing)),incoming);
    }
    public static bool Bytes(ImmutableArray<byte> a,ImmutableArray<byte> b)=>(a.IsDefault?[]:a).AsSpan().SequenceEqual((b.IsDefault?[]:b).AsSpan());
    public static void Validate(LocalItemAsset item,LocalAssetsSnapshot assets,bool pending=false)
    {
        LocalItemTradeRules.ValidateState(item);
        if(item.Attributes.CompoundEmblemDeadline && (!LocalEmblemRules.IsEmblem(item.Template) || !item.Template.PvfGiftItem
            || item.Attributes.ExpiresAt is not (>0 and <=int.MaxValue) || item.Template.ResourceExpiration is {} maxEnd && item.Attributes.ExpiresAt>maxEnd
            || item.Raw119.IsDefault || item.Raw119.Length!=119 || BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(56,4))!=item.Attributes.ExpiresAt))
            throw new InvalidDataException("Compound emblem deadline does not match its resource and native core");
        if(item.Attributes.Inherited&&item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException("Inheritance marker requires ordinary equipment");
        LocalTitleEnchantCore.Validate(item);
        LocalEquipmentSelectionCore.Validate(item);
        LocalAmalgamationCore.Validate(item);
        LocalWeiyangAssetRules.ValidateState(item);
        LocalMythologyRules.Validate(item);
        LocalMagicSealRules.ValidateState(item);
        LocalEpic110OptionRules.Validate(item);
        // Legacy visible-only 0x80 cores remain untouched. A complete hidden
        // result introduced by acquisition must agree with its visible core.
        if(item.Attributes.InitialAmplification
            &&(item.Attributes.AmplificationType==0||!LocalItemAmplificationRules.Complete(item.Attributes.AmplificationType,item.Attributes.AmplificationValue)
                ||item.Template.Kind==LocalItemKind.Stackable||item.Raw119.IsDefault||item.Raw119.Length!=119
                ||item.Raw119[19]!=item.Attributes.VisibleAmplificationType
                ||BinaryPrimitives.ReadUInt16LittleEndian(item.Raw119.AsSpan(20,2))!=item.Attributes.VisibleAmplificationValue))
            throw new InvalidDataException("Hidden amplification lacks its complete saved result or visible sentinel");
        if((!pending && item.InstanceId==Guid.Empty) || !ValidTemplate(item.Template) || item.Count==0 || item.Count>StackCapacity(item.Template)
            || !Position(item,assets) || item.Raw119.IsDefault || item.Raw119.Length!=119 || item.Detail.IsDefault
            || item.Detail.Length>65536 || item.Attributes.Durability>item.Template.MaximumDurability
            || item.Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.WeiyangCompass) && (item.Count!=1 || item.Attributes.QualitySeed is 0 or >=999999999))
            throw new InvalidDataException("Invalid asset identity, core, detail, quantity or container");
    }
    private static LocalItemTemplate CanonicalWeaponTemplate(LocalEquippedWeapon weapon)=>new(weapon.TemplateId,LocalItemKind.Weapon,
        9,64,12,1,weapon.MaximumDurability,weapon.MinimumLevel,weapon.UsableJobs,weapon.ResourceHash){WeaponQualification=weapon.Qualification};
    public static LocalItemAsset FromWeapon(LocalWeaponAsset row)
    {
        var template=row.FrozenTemplate??CanonicalWeaponTemplate(row.Weapon);
        if(row.FrozenTemplate is not null && (!ValidTemplate(template) || template.Kind!=LocalItemKind.Weapon
            || template.TemplateId!=row.Weapon.TemplateId || template.FirstBagSlot!=9 || template.LastBagSlot!=64
            || template.WornSlot!=12 || template.StackLimit!=1 || template.MaximumDurability!=row.Weapon.MaximumDurability
            || template.MinimumLevel!=row.Weapon.MinimumLevel || template.UsableJobs!=row.Weapon.UsableJobs
            || template.ResourceHash!=row.Weapon.ResourceHash || !template.WeaponQualification.Equals(row.Weapon.Qualification)))
            throw new InvalidDataException("Frozen weapon template conflicts with saved weapon columns");
        return new(row.Weapon.InstanceId,template,
        1,row.Location,row.Slot,row.Attributes??new(row.Weapon.QualitySeed,row.Weapon.Durability,
            row.Raw119.Length==119?row.Raw119[10]:(byte)0,row.Raw119.Length==119?row.Raw119[0x57]:(byte)0,
            row.Raw119.Length==119?row.Raw119[19]:(byte)0,row.Raw119.Length==119?BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2)):(ushort)0,
            Binding:row.Raw119.Length==119?row.Raw119[13]:(byte)0),row.Raw119,row.Detail.IsDefault?[]:row.Detail);
    }
    public static LocalWeaponAsset ToWeapon(LocalItemAsset row)
    {
        var weapon=new LocalEquippedWeapon(row.InstanceId,row.Template.TemplateId,row.Attributes.QualitySeed,row.Attributes.Durability,
            row.Template.MaximumDurability,row.Template.MinimumLevel,row.Template.UsableJobs,row.Template.ResourceHash){Qualification=row.Template.WeaponQualification};
        var result=new LocalWeaponAsset(weapon,row.Location,row.Slot,row.Raw119,row.Attributes,row.Detail)
            {FrozenTemplate=row.Template==CanonicalWeaponTemplate(weapon)?null:row.Template};
        // The redundant typed columns remain an invariant of the legacy weapon table.
        _=FromWeapon(result);return result;
    }
    public static ImmutableArray<LocalItemAsset> All(LocalAssetsSnapshot assets)=>assets.Weapons.Select(FromWeapon).Concat(assets.Items).ToImmutableArray();
    public static LocalAssetsSnapshot WithItems(LocalAssetsSnapshot assets,IEnumerable<LocalItemAsset> rows)
    {
        var all=rows.ToArray();return assets with {Weapons=all.Where(x=>x.Template.Kind==LocalItemKind.Weapon).Select(ToWeapon).ToImmutableArray(),
            Items=all.Where(x=>x.Template.Kind!=LocalItemKind.Weapon).ToImmutableArray(),LastMove=null};
    }
    public static bool SameAssets(LocalAssetsSnapshot a,LocalAssetsSnapshot b)
    {
        if(!(a.UniqueAvatarGauge==b.UniqueAvatarGauge && a.Gold==b.Gold && a.AccountCargoGold==b.AccountCargoGold && a.Coin==b.Coin && a.Cera==b.Cera && a.Mileage==b.Mileage && a.Summer2021==b.Summer2021 && LocalBackgroundRules.Same(a.Backgrounds,b.Backgrounds)
        && SameCashPurchases(a,b) && LocalEpicBookRules.Same(a,b) && LocalOculusGuideBindingRules.Same(a,b) && a.Premium==b.Premium && a.TreasureGauge==b.TreasureGauge && a.RentalPoints==b.RentalPoints
        && LocalFateExchangeRules.Same(a.Exchange,b.Exchange) && a.PendingExchange==b.PendingExchange
        && a.AccountRevision==b.AccountRevision && a.PersonalCargoCapacity==b.PersonalCargoCapacity && a.ExtendedPersonalCargoCapacity==b.ExtendedPersonalCargoCapacity && a.AccountCargoCapacity==b.AccountCargoCapacity
        && a.BagExpansion==b.BagExpansion
        && (ReferenceEquals(a.Receipts,b.Receipts) || a.Receipts.Count==b.Receipts.Count && a.Receipts.All(p=>b.Receipts.TryGetValue(p.Key,out var r)&&SameReceipt(p.Value,r)))
        ))return false;
        if(a.Weapons==b.Weapons&&a.Items==b.Items)return true;
        // Normalize each immutable snapshot once. Recreating all weapon rows
        // for each candidate pair amplifies every death's complete-fact checks.
        var left=All(a);var right=All(b);
        if(left.Length!=right.Length)return false;
        int index=0;
        while(index<left.Length && Same(left[index],right[index]))index++;
        if(index==left.Length)return true;

        // Plans and database reads can enumerate the same slots in different orders.
        // Membership also permits repeated pending rows, just like the original search.
        var candidates=new HashSet<LocalItemAsset>(right,CompleteItemComparer);
        for(;index<left.Length;index++)
            if(!candidates.Contains(left[index]))return false;
        return true;
    }
    private static readonly IEqualityComparer<LocalItemAsset> CompleteItemComparer=EqualityComparer<LocalItemAsset>.Create(
        (left,right)=>Same(left!,right!), row=>HashCode.Combine(row.InstanceId,row.Location,row.Slot));
    public static bool SameSharedAssets(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(before.Weapons==next.Weapons&&before.Items==next.Items)return true;
        static bool Shared(LocalItemAsset item)=>SharedLocation(item.Location)||LocalSharedMaterialRules.IsShared(item);
        var original=All(before).Where(Shared).ToArray();
        var updated=All(next).Where(Shared).ToArray();
        if(original.Length!=updated.Length)return false;
        int index=0;
        while(index<original.Length&&Same(original[index],updated[index]))index++;
        if(index==original.Length)return true;
        var bySlot=new Dictionary<(byte Location,ushort Slot),LocalItemAsset>(updated.Length-index);
        for(int i=index;i<updated.Length;i++)
            if(!bySlot.TryAdd((updated[i].Location,updated[i].Slot),updated[i]))
                return original.All(item=>updated.Any(other=>Same(item,other)));
        for(int i=index;i<original.Length;i++)
            if(!bySlot.TryGetValue((original[i].Location,original[i].Slot),out var other)||!Same(original[i],other))
                return false;
        return true;
    }
    public static bool SameCashPurchases(LocalAssetsSnapshot a,LocalAssetsSnapshot b)=>a.CashPurchases.Count==b.CashPurchases.Count
        && a.CashPurchases.All(pair=>b.CashPurchases.TryGetValue(pair.Key,out var count)&&count==pair.Value);
    public static bool SameReceipt(LocalRewardReceipt a,LocalRewardReceipt b)=>ReferenceEquals(a,b) || a.Key==b.Key && a.Input==b.Input
        && a.Result==b.Result && a.Revision==b.Revision && a.Grants.SequenceEqual(b.Grants)
        && LocalSpecialReceiptRules.Same(a.SpecialGrants,b.SpecialGrants);
    public static bool SameProfile(LocalGameplayProfile a,LocalGameplayProfile b)
        =>LocalGameplayJsonEquality.Same(a,b);
    public static bool SameQuantities(LocalAssetsSnapshot a,LocalAssetsSnapshot b)
    {
        static bool CanElide(LocalItemAsset row)=>!row.Raw119.IsDefault&&!row.Detail.IsDefault
            &&row.Template is {} template&&template.WeaponQualification?.Jobs.IsDefault!=true;
        static Dictionary<string,long> Totals(IEnumerable<LocalItemAsset> rows)=>rows.GroupBy(row=>JsonSerializer.Serialize(new
            {row.Template,row.Attributes,Raw119=row.Template.Kind==LocalItemKind.Stackable?row.Raw119.Skip(10).ToImmutableArray():row.Raw119,row.Detail}))
            .ToDictionary(group=>group.Key,group=>group.Sum(row=>(long)row.Count));
        var original=All(a);var final=All(b);
        var targets=new Dictionary<Guid,LocalItemAsset>(final.Length);
        var identities=new HashSet<Guid>();
        bool unique=true;
        foreach(var row in final)
            if(!targets.TryAdd(row.InstanceId,row)){unique=false;break;}
        if(unique)foreach(var row in original)
            if(!identities.Add(row.InstanceId)){unique=false;break;}
        IEnumerable<LocalItemAsset> remainingOriginal=original,remainingFinal=final;
        if(unique)
        {
            var changed=new List<LocalItemAsset>();
            foreach(var row in original)
            {
                // Same() normalizes default byte arrays; the JSON contract does
                // not. Leave those shapes on the original serialization path.
                if(CanElide(row)&&targets.TryGetValue(row.InstanceId,out var other)&&CanElide(other)&&Same(row,other))
                    targets.Remove(row.InstanceId);
                else changed.Add(row);
            }
            remainingOriginal=changed;remainingFinal=targets.Values;
        }
        // This helper compares frozen totals, not UID uniqueness. Repeated UIDs,
        // including pending Guid.Empty splits, retain the original JSON semantics.
        var left=Totals(remainingOriginal);var right=Totals(remainingFinal);
        return left.Count==right.Count&&left.All(pair=>right.TryGetValue(pair.Key,out long count)&&count==pair.Value);
    }
    // The native core packs the upgrade into the low five bits of byte10.
    // Complete ordinary weapon/native-equipment and existing PVF gift cores
    // may carry this frozen generated attribute; every other field retains
    // the ordinary-new restrictions, including unsupported detail rejection.
    public static bool SupportedNew(LocalItemAsset row)=>LocalWeiyangAssetRules.SupportedNew(row)||OrdinaryNew(row) || ReinforcedOrdinaryNew(row)
        ||AmplifiedOrdinaryNew(row)||CraftedOrdinaryNew(row)||FinishedOrdinaryNew(row)||LocalMythologyRules.SupportedNew(row)||LocalWeaponRentalRules.SupportedNew(row);
    // GM 毕业成品：同一新实例可同时携带强化/增幅/附魔、贴膜融合态与已镶嵌的装备徽章孔。
    private static bool FinishedOrdinaryNew(LocalItemAsset row)
    {
        if(row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||row.Raw119.Length!=119)return false;
        var a=row.Attributes;
        if(a.Reinforcement>31||a.Forge>8||row.Template.Kind!=LocalItemKind.Weapon&&a.Forge!=0
            ||a.AmplificationType>4||(a.AmplificationType==0?a.AmplificationValue!=0:a.AmplificationValue==0)
            ||a.EnchantUpgradeCount>2||(a.Enchantment==0&&a.EnchantUpgradeCount!=0)
            ||row.Raw119[10]!=a.Reinforcement||row.Raw119[0x57]!=a.Forge
            ||BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))!=a.Enchantment||row.Raw119[18]!=a.EnchantUpgradeCount
            ||row.Raw119[19]!=a.AmplificationType
            ||BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))!=a.AmplificationValue)return false;
        int sockets=row.Raw119[60];
        if(sockets is <0 or >2)return false;
        if(sockets>0)
        {
            if(row.Template.Kind!=LocalItemKind.Equipment)return false;
            for(int i=0;i<sockets;i++)
                if(BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(61+i*4,4))<=0)return false;
            for(int i=1+sockets*4;i<9;i++)
                if(row.Raw119[60+i]!=0)return false;
        }
        else if(row.Raw119.AsSpan(61,8).IndexOfAnyExcept((byte)0)>=0)return false;
        if(a.Amalgamation is {} fusion)
        {
            try{LocalAmalgamationCore.Validate(row);}catch(InvalidDataException){return false;}
            if(fusion.Group is not (5 or 6 or 7 or 8 or 15 or 16 or 18))return false;
            if(fusion.Group!=7&&row.Raw119.AsSpan(0x72,5).IndexOfAnyExcept((byte)0)>=0)return false;
        }
        else if(row.Raw119.AsSpan(0x72,5).IndexOfAnyExcept((byte)0)>=0)return false;
        var raw=row.Raw119.ToArray();
        raw[10]=0;raw[0x57]=0;raw.AsSpan(14,8).Clear();
        raw.AsSpan(60,9).Clear();raw.AsSpan(0x72,5).Clear();
        var plain=row with
        {
            Attributes=a with
            {
                Reinforcement=0,Forge=0,AmplificationType=0,AmplificationValue=0,
                Enchantment=0,EnchantUpgradeCount=0,Amalgamation=null,BanTransportStone=false
            },
            Raw119=raw.ToImmutableArray()
        };
        return OrdinaryNew(plain);
    }
    private static bool CraftedOrdinaryNew(LocalItemAsset row)
    {
        if(row.Attributes.InitialAmplification||row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||row.Raw119.Length!=119||row.Attributes.Reinforcement>31||row.Attributes.Forge>8
            ||row.Template.Kind!=LocalItemKind.Weapon&&row.Attributes.Forge!=0
            ||row.Attributes.AmplificationType>4
            ||(row.Attributes.AmplificationType==0?row.Attributes.AmplificationValue!=0:row.Attributes.AmplificationValue==0)
            ||row.Attributes.Reinforcement==0&&row.Attributes.Forge==0&&row.Attributes.AmplificationType==0&&row.Attributes.Enchantment==0
            ||row.Raw119[10]!=row.Attributes.Reinforcement||row.Raw119[0x57]!=row.Attributes.Forge
            ||BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))!=row.Attributes.Enchantment
            ||row.Raw119[19]!=row.Attributes.AmplificationType
            ||BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))!=row.Attributes.AmplificationValue)
            return false;
        var raw=row.Raw119.ToArray();
        raw[10]=0;raw[0x57]=0;raw[14]=0;raw[15]=0;raw[16]=0;raw[17]=0;raw[19]=0;raw[20]=0;raw[21]=0;
        var plain=row with {Attributes=row.Attributes with {Reinforcement=0,Forge=0,Enchantment=0,AmplificationType=0,AmplificationValue=0},Raw119=raw.ToImmutableArray()};
        return OrdinaryNew(plain)||LocalMythologyRules.SupportedNew(plain);
    }
    private static bool AmplifiedOrdinaryNew(LocalItemAsset row)
    {
        if((!row.Template.PvfGiftItem&&row.Template.Kind!=LocalItemKind.Weapon&&!row.Template.WornSlotIsNative)
            ||row.Template.Kind==LocalItemKind.Stackable||!row.Attributes.InitialAmplification||row.Attributes.AmplificationType==0
            ||!LocalItemAmplificationRules.Complete(row.Attributes.AmplificationType,row.Attributes.AmplificationValue)
            ||row.Raw119.Length!=119||row.Raw119[19]!=row.Attributes.VisibleAmplificationType
            ||BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))!=row.Attributes.VisibleAmplificationValue)return false;
        var raw=row.Raw119.ToArray();Array.Clear(raw,19,3);
        var plain=row with {Attributes=row.Attributes with {AmplificationType=0,AmplificationValue=0,InitialAmplification=false},Raw119=raw.ToImmutableArray()};
        return OrdinaryNew(plain)||LocalMythologyRules.SupportedNew(plain);
    }
    private static bool ReinforcedOrdinaryNew(LocalItemAsset row)=>(row.Template.PvfGiftItem
        ||row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative)
        && row.Template.Kind!=LocalItemKind.Stackable && row.Attributes.Reinforcement is >0 and <=31
        && row.Raw119.Length==119 && row.Raw119[10]==row.Attributes.Reinforcement
        && OrdinaryNew(row with {Attributes=row.Attributes with {Reinforcement=0},Raw119=row.Raw119.SetItem(10,0)});
    public static bool OrdinaryNew(LocalItemAsset row)=>LocalItemTradeRules.InitialOrAbsent(row)&&OrdinaryCore(row);
    // Sealed drops keep reinforcement, forge, enchantment or amplification. Those fields are not an unknown core.
    public static bool MagicSealSource(LocalItemAsset row)
        =>OrdinaryNew(row)||CraftedOrdinaryNew(row)||AmplifiedOrdinaryNew(row);
    // Allows legitimately traded items (e.g. TradeState.Completed >= 1, account-bound after first trade) to be opened/consumed.
    public static bool OrdinaryUsable(LocalItemAsset row)=>LocalItemTradeRules.IsValidState(row)&&OrdinaryCore(row);
    internal static bool OrdinaryCore(LocalItemAsset row)=>!LocalWeiyangAssetRules.IsWeiyang(row.Template)
        && row.Template.Weiyang is null && row.Attributes.WeiyangOdd is null && row.Attributes.WeiyangCompass is null
        && !row.Attributes.Inherited && !row.Attributes.InitialAmplification && row.Attributes.MagicSeal is null && row.Attributes.Mythology is null
        && row.Attributes.TitleEnchant is null && row.Attributes.Amalgamation is null && row.Attributes.Selection is null && row.Detail.IsEmpty && row.Attributes.Reinforcement==0
        && (!row.Attributes.EpicExchangeInstance || row.Template.Kind!=LocalItemKind.Stackable)
        && (!(row.Attributes.DisjointRestricted||row.Attributes.BanTransportStone)||row.Template.Kind!=LocalItemKind.Stackable)
        && row.Attributes.Forge==0 && row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue==0
        && row.Attributes.Enchantment==0 && row.Attributes.EnchantUpgradeCount==0 && row.Attributes.Binding==(row.Template.InitialSealed?1:0) && !row.Attributes.Locked
        && row.Raw119.Length==119 && row.Raw119[13]==row.Attributes.Binding
        && (row.Template.CashPackage || row.Template.CashPackageReward || row.Template.PvfGiftItem
            ? (row.Template.RelativeLifetimeSeconds>0 || row.Template.DailyDeletion || row.Template.WeeklyDeletionDay is not null || row.Attributes.CompoundEmblemDeadline && LocalEmblemRules.IsEmblem(row.Template)
                ? row.Attributes.ExpiresAt is >0 and <=int.MaxValue && (row.Template.ResourceExpiration is null || LocalFixedExpirationPolicy.DisableFixedExpirations || row.Attributes.ExpiresAt<=row.Template.ResourceExpiration)
                : row.Template.FatigueTimeMonthlyDeletion
                    ? row.Attributes.ExpiresAt is >0 and <=int.MaxValue && (row.Template.ResourceExpiration is null || row.Attributes.ExpiresAt<=row.Template.ResourceExpiration)
                        || LocalFixedExpirationPolicy.DisableFixedExpirations && row.Attributes.ExpiresAt is null
                    : row.Attributes.ExpiresAt==row.Template.ResourceExpiration
                        || LocalFixedExpirationPolicy.DisableFixedExpirations && row.Attributes.ExpiresAt is null)
                && (row.Template.ResourceExpiration is null or (>0 and <=int.MaxValue))
                && BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))==(row.Attributes.ExpiresAt??0)
                && row.Raw119.Where((value,index)=>index is not (>=0 and <=9) and not (11 or 12 or 13) and not (>=56 and <=59)
                    && !(index==114&&row.Template.OzmaFilmVariants?.Contains(value)==true)
                    && !(index==LocalInventorySortRules.Client110BagSortLockOffset&&row.InstanceId!=Guid.Empty&&value<=1)).All(value=>value==0)
            : row.Attributes.ExpiresAt is null && row.Raw119.Where((value,index)=>index is not (>=0 and <=9) and not (11 or 12)
                && !(index==114&&row.Template.OzmaFilmVariants?.Contains(value)==true)
                && !(index==LocalInventorySortRules.Client110BagSortLockOffset&&row.InstanceId!=Guid.Empty&&value<=1)).All(value=>value==0));
}

public sealed record LocalAssetDestinationCapacity(byte Location,ushort FirstSlot,ushort LastSlot);

public static class LocalAssetMutations
{
    internal const string DestinationFullReason="Asset destination category is full";
    public static (LocalAssetsSnapshot Assets,ImmutableArray<LocalMailTransferTarget> Targets) PlanMailTransfer(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalItemAsset source)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var reserved=account.Selected!.Gameplay.ReservedAssets().SingleOrDefault(a=>a.InstanceId==source.InstanceId);
        if(reserved is null || !LocalItemRules.Same(reserved,source) || source.InstanceId==Guid.Empty
            || source.Attributes.Locked || LocalFixedExpirationPolicy.EffectiveExpiry(source) is {} end && end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            throw new InvalidDataException("Mail transfer requires an exact unlocked, unexpired committed escrow instance");
        var rows=LocalItemRules.All(before).ToList();
        if(rows.Any(a=>a.InstanceId==source.InstanceId))throw new InvalidDataException("Mail source is already present in inventory");
        bool shared=LocalSharedMaterialRules.TrySlot(source.Template.TemplateId,out ushort sharedSlot);
        bool common=source.Template.AccountCommonInventory;
        byte destination=common?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(source.Template);
        ushort firstSlot=common?(ushort)0:LocalItemRules.BagFirstSlot(source.Template);
        ushort lastSlot=common?(ushort)(LocalItemRules.CommonInventorySlotCount-1):LocalItemRules.BagLastSlot(source.Template,before);
        uint capacity=LocalItemRules.StackCapacity(source.Template);
        if(shared&&!LocalSharedMaterialRules.Plain(source))throw new InvalidDataException("Shared mail material requires a plain frozen instance");
        var targets=ImmutableArray.CreateBuilder<LocalMailTransferTarget>();uint left=source.Count;
        if(source.Template.Kind==LocalItemKind.Stackable)
            foreach(var row in rows.Where(a=>a.Location==destination && (shared?LocalSharedMaterialRules.IsShared(a):a.Slot<=lastSlot) && LocalItemRules.CanReceiveStack(a,source) && a.Count<capacity).OrderBy(a=>a.Slot).ToArray())
            {
                uint take=Math.Min(left,capacity-row.Count);
                rows[rows.IndexOf(row)]=row with {Count=checked(row.Count+take)};
                targets.Add(new(row.InstanceId,row.Slot,take));left-=take;if(left==0)break;
            }
        if(left>0)
        {
            IEnumerable<int> slots=shared?[sharedSlot]
                :destination==0&&LocalItemQuickSlots.PreferOnGrant(source.Template)
                    ?LocalItemQuickSlots.AcquisitionSlots(source.Template,before)
                    :Enumerable.Range(firstSlot,lastSlot-firstSlot+1);
            int slot=slots.FirstOrDefault(n=>rows.All(a=>a.Location!=destination || a.Slot!=n),-1);
            if(slot<0)throw new InvalidDataException(DestinationFullReason);
            rows.Add(source with {Location=destination,Slot=checked((ushort)slot),Count=left});
            targets.Add(new(source.InstanceId,checked((ushort)slot),left));
        }
        var next=LocalItemRules.WithItems(before,rows);LocalAssetCarryingRules.ValidateTransition(account,before,next);
        return(next,targets.ToImmutable());
    }
    public static LocalGameplayProfile PlanSpecialGrant(LocalGameplayProfile before,params LocalSpecialAssetGrant[] grants)
        =>LocalSpecialAssetsRules.PlanGrant(before,grants.ToImmutableArray());
    private enum Placement { Ordinary, CanonicalBag, Purchase }
    internal static LocalAssetsSnapshot PlanPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalCharacter? nextCharacter=null)
        =>PlanChangeCore(account,before,debits,grants,wallet,null,nextCharacter,Placement.Purchase,null,null);
    public static LocalAssetsSnapshot PlanChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalRewardReceipt? receipt=null,LocalCharacter? nextCharacter=null,bool preferQuickSlots=true,DateTimeOffset? debitTime=null,ImmutableHashSet<uint>? expertJobBeads=null)
        =>PlanChangeCore(account,before,debits,grants,wallet,receipt,nextCharacter,
            preferQuickSlots?Placement.Ordinary:Placement.CanonicalBag,debitTime,expertJobBeads);
    private static LocalAssetsSnapshot PlanChangeCore(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalRewardReceipt? receipt,LocalCharacter? nextCharacter,Placement placement,DateTimeOffset? debitTime,ImmutableHashSet<uint>? expertJobBeads)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        if(receipt is not null && before.Receipts.TryGetValue(receipt.Key,out var prior))
        {
            if(prior.Input!=receipt.Input || prior.Result!=receipt.Result)throw new InvalidDataException("Reward receipt conflicts with its original frozen input or result");
            return before;
        }
        // A ground-drop receipt freezes entitlement; it does not put an item
        // in the bag. Keep the existing immutable inventory until acquisition.
        if(debits.IsEmpty&&grants.IsEmpty)return Complete(before with {LastMove=null});
        var items=LocalItemRules.All(before).ToList();
        foreach(var debit in debits)
        {
            var row=items.SingleOrDefault(x=>x.InstanceId==debit.InstanceId)??throw new InvalidDataException("Asset source is absent");
            if(debit.Count==0 || debit.Count>row.Count || row.Attributes.Locked || LocalFixedExpirationPolicy.EffectiveExpiry(row) is {} end && end<=(debitTime??DateTimeOffset.UtcNow).ToUnixTimeSeconds()
                || debit.Expected is {} expected && !LocalItemRules.Same(row,expected))throw new InvalidDataException("Asset source quantity, lock, expiry or identity changed");
            items.Remove(row);if(debit.Count<row.Count)items.Add(row with {Count=row.Count-debit.Count});
        }
        foreach(var grant in grants)
        {
            var raw=grant.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):grant.Raw119;
            // Only a newly created, resource-qualified film gains an initial
            // option. Transfers and already selected variants remain frozen.
            if(grant.PreserveIdentity==Guid.Empty&&grant.Template.OzmaFilmVariants is {} film&&raw.Length==119&&raw[114]==0)
                raw=raw.SetItem(114,film.Option(grant.Attributes.QualitySeed));
            byte destination=LocalItemRules.GrantLocation(grant.Template);
            ushort first=grant.Template.AccountCommonInventory?(ushort)0:LocalItemRules.BagFirstSlot(grant.Template);
            ushort last=grant.Template.AccountCommonInventory?(ushort)(LocalItemRules.CommonInventorySlotCount-1):LocalItemRules.BagLastSlot(grant.Template,before);
            uint capacity=LocalItemRules.StackCapacity(grant.Template);
            var sample=new LocalItemAsset(grant.PreserveIdentity,grant.Template,1,destination,first,grant.Attributes,raw,grant.Detail.IsDefault?[]:grant.Detail);
            bool shared=LocalSharedMaterialRules.TrySlot(grant.Template.TemplateId,out ushort sharedSlot);
            if(shared){if(!LocalSharedMaterialRules.Plain(sample))throw new InvalidDataException("Shared material requires an ordinary frozen core");sample=sample with {Location=0,Slot=sharedSlot};}
            if(!LocalItemRules.ValidTemplate(grant.Template) || grant.Count==0
                || (grant.Template.AccountCommonInventory||grant.Template.AccountMaterialInventory) && grant.Count>LocalItemRules.CommonInventoryMaximumCount
                || grant.PreserveIdentity==Guid.Empty && !LocalItemRules.SupportedNew(sample)&&!LocalExpertJobProductRules.SupportedBead(sample,expertJobBeads))
                throw new InvalidDataException("New asset has unsupported special attributes, opaque core or detail");
            if(grant.PreserveIdentity!=Guid.Empty)
            {
                var original=account.Selected!.Gameplay.ReservedAssets().SingleOrDefault(x=>x.InstanceId==grant.PreserveIdentity);
                if(original is null || !LocalItemRules.Same(original,sample with {Count=grant.Count,Location=original.Location,Slot=original.Slot}))
                    throw new InvalidDataException("Identity-preserving grant must transfer an exact committed reserved asset");
            }
            LocalItemRules.Validate(sample,before,pending:true);uint left=grant.Count;
            if(placement==Placement.CanonicalBag&&grant.Template.Kind==LocalItemKind.Stackable
                &&!grant.Template.AccountCommonInventory&&!shared&&LocalItemQuickSlots.Eligible(grant.Template))
            {
                // A ground pickup uses the canonical ordinary bag range. If
                // an earlier grant put the same stack in a quick position,
                // relocate that committed stack before applying the pickup so
                // the durable row and the native pickup packets agree.
                var quick=items.Where(x=>x.Location==destination&&LocalItemQuickSlots.Slot(x.Slot)
                    &&!x.Attributes.Locked&&(x.Raw119.Length!=119||x.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]==0)
                    &&LocalItemRules.Stack(x,sample)).OrderBy(x=>x.Slot).FirstOrDefault();
                if(quick is not null)
                {
                    int canonical=Enumerable.Range(first,last-first+1)
                        .FirstOrDefault(n=>items.All(x=>x.InstanceId==quick.InstanceId||x.Location!=destination||x.Slot!=n),-1);
                    if(canonical>=0)
                    {
                        items.Remove(quick);
                        items.Add(quick with {Slot=checked((ushort)canonical)});
                    }
                }
            }
            // Purchases finish ordinary bag merges and new stacks before touching
            // quick positions. Never move an existing quick stack on checkout.
            bool bagFirst=placement==Placement.Purchase&&destination==0&&!shared
                &&grant.Template.Kind==LocalItemKind.Stackable&&LocalItemQuickSlots.Eligible(grant.Template);
            for(int pass=0;pass<(bagFirst?2:1)&&left>0;pass++)
            {
                bool quickOnly=pass==1;
                if(grant.Template.Kind==LocalItemKind.Stackable && grant.PreserveIdentity==Guid.Empty)
                    foreach(var row in items.Where(x=>x.Location==destination
                        && (!bagFirst||LocalItemQuickSlots.Slot(x.Slot)==quickOnly)
                        && (grant.Template.AccountCommonInventory ? x.Slot<LocalItemRules.CommonInventorySlotCount
                            : shared ? LocalSharedMaterialRules.IsShared(x) : x.Slot<=LocalItemRules.BagLastSlot(x,before))
                        && LocalItemRules.CanReceiveStack(x,sample) && x.Count<capacity).OrderBy(x=>x.Slot).ToArray())
                    {uint take=Math.Min(left,capacity-row.Count);items[items.IndexOf(row)]=row with {Count=checked(row.Count+take)};left-=take;if(left==0)break;}
                if(left==0)break;
                // Only consumables may open new quick stacks. Specialized inventories
                // and ground pickups continue to use their own canonical ranges.
                IEnumerable<int> slots;
                if(shared)slots=[sharedSlot];
                else if(quickOnly)slots=LocalItemQuickSlots.PreferOnGrant(grant.Template)?LocalItemQuickSlots.Positions:[];
                else if(placement==Placement.Ordinary&&!grant.Template.AccountCommonInventory
                    &&!grant.Template.AccountMaterialInventory&&!LocalMedalInventory.Owns(grant.Template))
                    slots=LocalItemQuickSlots.AcquisitionSlots(grant.Template,before);
                else slots=Enumerable.Range(first,last-first+1);
                while(left>0)
                {
                    int slot=slots.FirstOrDefault(n=>items.All(x=>x.Location!=destination||x.Slot!=n),-1);
                    if(slot<0)break;
                    uint take=Math.Min(left,capacity);
                    if(grant.PreserveIdentity!=Guid.Empty && (left!=grant.Count || take!=grant.Count || items.Any(x=>x.InstanceId==grant.PreserveIdentity)))
                        throw new InvalidDataException("Identity-preserving transfer must retain one complete instance");
                    items.Add(sample with {Slot=checked((ushort)slot),Count=take});left-=take;
                }
            }
            if(left>0)
            {
                var failure=new InvalidDataException(DestinationFullReason);
                failure.Data[typeof(LocalAssetDestinationCapacity)]=shared
                    ?new LocalAssetDestinationCapacity(destination,sharedSlot,sharedSlot)
                    :new LocalAssetDestinationCapacity(destination,first,last);
                throw failure;
            }
        }
        return Complete(LocalItemRules.WithItems(before,items));

        LocalAssetsSnapshot Complete(LocalAssetsSnapshot next)
        {
            static long Balance(long value,long delta,long maximum){long next=checked(value+delta);return next>=0&&next<=maximum?next:throw new InvalidDataException("Wallet funds are insufficient or overflow");}
            next=next with {Gold=Balance(before.Gold,wallet.Gold,uint.MaxValue),Coin=Balance(before.Coin,wallet.Coin,uint.MaxValue),Cera=Balance(before.Cera,wallet.Cera,int.MaxValue)};
            if(receipt is not null)
            {
                if(string.IsNullOrWhiteSpace(receipt.Key)||receipt.Key.Length>256||!LocalRewardReceiptRules.BoundedInput(receipt.Key,receipt.Input)||receipt.Result.Length>65536)
                    throw new InvalidDataException("Reward receipt identity or payload exceeds capacity");
                next=LocalReceiptChanges.Add(next,receipt);
            }
            LocalAssetCarryingRules.ValidateTransition(account,before,next,nextCharacter);return next;
        }
    }
    public static LocalAssetsSnapshot PlanGrant(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetGrant[] grants)
        =>PlanChange(account,before,[],grants.ToImmutableArray(),new());
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetDebit[] debits)
        =>PlanChange(account,before,debits.ToImmutableArray(),[],new());
    public static ImmutableArray<LocalAssetGrantResult> Granted(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var previous=LocalItemRules.All(before).ToDictionary(x=>x.InstanceId);
        return LocalItemRules.All(after).OrderBy(row=>row.Location).ThenBy(row=>row.Slot).Select(row=>new LocalAssetGrantResult(row.InstanceId,row.Template.TemplateId,row.Location,row.Slot,
            previous.TryGetValue(row.InstanceId,out var old)?row.Count>old.Count?row.Count-old.Count:0:row.Count))
            .Where(x=>x.Granted>0).ToImmutableArray();
    }
}
