using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalEquipmentCraftMethod { Reinforce,Amplify,Forge,Enchant,Ticket,Remodel,Texture,Selection,Amalgamation,AmalgamationReroll,AmalgamationSeparate,EpicExchange=20,Inheritance=21,MythologyTransform=22,RaidItemConvert=23 }
public enum LocalEquipmentTicketKind { Reinforce,Amplify,Book,Forge,Purify,PurifyClear }
public sealed record LocalEquipmentPortableDefinition(uint TemplateId,LocalEquipmentCraftMethod Method,
    int MinimumTargetLevel,int MaximumTargetLevel,string ResourceHash)
{
    public int MinimumUpgradeLevel {get;init;}
    public int MaximumUpgradeLevel {get;init;}=31;
    // Relative success-rate bonus in basis points (e.g. 3000 = +30% for [new portable upgrade/amplify]).
    public int RateBonusBasisPoints {get;init;}
}
public sealed record LocalEquipmentProtectionDefinition(uint TemplateId,LocalEquipmentCraftMethod Method,
    int MinimumUpgradeLevel,int MaximumUpgradeLevel,string ResourceHash)
{
    public bool PreserveLevelOnFailure {get;init;}
}
public sealed record LocalEquipmentTicketDefinition(uint TemplateId,LocalEquipmentTicketKind Kind,byte Level,
    ImmutableArray<(int Value,int Weight)> RandomValues,string ResourceHash)
{
    // Percent from the PVF ticket resource. Book and guaranteed tickets stay at 100.
    public int ChancePercent {get;init;}=100;
    public int MinimumTargetLevel {get;init;}=1;
    public int MaximumTargetLevel {get;init;}=255;
    public ImmutableArray<int> TargetRarities {get;init;}=[];
    // [enchant random] [er_slot]: 0=any, 1=weapon(12), 2=armor(14..18), 3=accessory/special(19..25).
    public int TargetSlotGroup {get;init;}
    // Amplification books are keyed by (action, item id) in etc/amplifyitem.etc.
    // A definition without a registration keeps the legacy random refresh action.
    public int BookAction {get;init;}=2;
    public int BookOption {get;init;}=5;
    public int BookMaterialCount {get;init;}=1;
    public int BookMaximumUpgradeLevel {get;init;}=99;
    public int BookMinimumLevel {get;init;}=55;
    public ImmutableArray<(int Value,int Weight)> BookTypeWeights {get;init;}=ImmutableArray<(int Value,int Weight)>.Empty;
}
public sealed record LocalEquipmentCraftEquipmentDefinition(uint TemplateId,string ResourceHash,string EquipmentType,
    short TargetEquipmentSlot,int MinimumLevel,int Grade,int Rarity)
{
    public int? ArmorMaterial {get;init;}
    public string? InheritanceCategory {get;init;}
    public bool SupportsSirocoScent {get;init;}
    public bool CanReinforce {get;init;}=true;
    public bool CanAmplify {get;init;}=true;
    public bool CanForge {get;init;}=true;
    // Wisdom-product remodelling is keyed by the equipment resource's remodel
    // group; zero means the item has no upgrade_remodel row.
    public bool CanRemodel {get;init;}
    public int RemodelGroup {get;init;}
}
public sealed record LocalEquipmentCraftQuote(long Gold,uint MaterialId,uint MaterialCount,int FailureWeight,int PenaltyType,
    int PenaltyLoss,ImmutableDictionary<uint,uint> DestroyRewards)
{
    public string ResourceHash {get;init;}="";
    // Remodelling has per-stage failure penalties instead of a single penalty.
    public ImmutableArray<(int Loss,int Weight)> RemodelPenalties {get;init;}=ImmutableArray<(int Loss,int Weight)>.Empty;
    // 110CN safe upgrade/amplify substitute material (e.g. 10327284 concentrated beryl / 10327285 shining harmonized crystal).
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint ReplaceMaterialId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int SafeBonusStep {get;init;}
}
public sealed record LocalPetAmplificationBonus(string ResourceHash,int RateBasisPoints,int GoldDiscountPercent);
public sealed record LocalEquipmentEnchantDefinition(uint BeadTemplateId,uint CardTemplateId,ImmutableArray<byte> UpgradeLevels,
    ImmutableArray<string> EquipmentTypes,ImmutableArray<uint> TargetTemplateIds,ImmutableArray<uint> LimitedTemplateIds,
    string ResourceHash,string CardResourceHash)
{
    public LocalRandomTitleEnchantDefinition? RandomTitle {get;init;}
    // Empty preserves unrestricted cards; supplied values come from frozen PVF restrictions.
    public ImmutableArray<int> TargetRarities {get;init;}=[];
}
public interface ILocalEquipmentCraftCatalog : ILocalEquipmentSelectionCatalog,ILocalAmalgamationCatalog
{
    LocalMythologyTransformDefinition? FindMythologyTransform(uint source)=>null;
    LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source,LocalEquipmentCraftEquipmentDefinition target)
        =>throw new InvalidDataException("Equipment inheritance rules are unavailable");
    LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source,LocalEquipmentCraftEquipmentDefinition target,int costOptionId)
        =>QuoteInheritance(source,target);
    ILocalEmblemCatalog? InheritanceEmblems=>null;
    LocalRaidConverterDefinition? FindRaidConverter(uint device)=>null;
    LocalEpicExchangeDefinition? FindEpicExchange()=>null;
    LocalEpicExchangeDefinition? FindEpicExchange(uint mode)=>mode==3?FindEpicExchange():null;
    LocalEquipmentTextureDefinition? FindTexture(uint template)=>null;
    LocalEquipmentTextureMythologyDefinition? FindTextureMythology(uint template)=>null;
    LocalEquipmentTextureCost QuoteTexture(byte texture)=>throw new InvalidDataException("Equipment texture costs are unavailable");
    LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template);
    LocalEquipmentEnchantDefinition? FindEnchant(uint template);
    LocalEquipmentTicketDefinition? FindEquipmentTicket(uint template)=>null;
    LocalEquipmentPortableDefinition? FindPortableDevice(uint template)=>null;
    LocalPetAmplificationBonus? FindPetAmplificationBonus(uint template)=>null;
    LocalEquipmentProtectionDefinition? FindProtectionTicket(uint template)=>null;
    LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method);
    LocalEquipmentCraftQuote QuoteSafeUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
        =>throw new InvalidDataException("Safe equipment upgrade rules are unavailable");
    ushort InitialAmplificationValue(LocalEquipmentCraftEquipmentDefinition equipment)=>0;
    LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel);
    void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command);
    ImmutableDictionary<uint,uint> DestructionRewards(LocalEquipmentCraftEquipmentDefinition equipment,int seed)
        =>ImmutableDictionary<uint,uint>.Empty;
    ImmutableArray<ImmutableDictionary<uint,uint>> DestructionCapacityOptions(LocalEquipmentCraftEquipmentDefinition equipment)
        =>[DestructionRewards(equipment,0)];
}
public sealed record LocalEquipmentCraftCommand(ushort Sequence,LocalEquipmentCraftMethod Method,byte List,ushort Slot,uint TemplateId,
    short MaterialSlot=-1,short ProtectionSlot=-1,short Npc=-1,short NpcMaterialSlot=-1,byte SourceList=0,ushort SourceSlot=65535,
    int Selection=-1,string DisplayName="",byte Mode=0) : SessionCommand
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<ushort> ConverterSlots {get;init;}
    public byte RawMethod {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint MaterialTemplateId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? NativeRequestPosition {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? NativeRequestIsNew {get;init;}
    // Native205 action: 0 invest, 1 reinvest (twist), 2 random upgrade. -1
    // marks a use that did not come from the amplification book packet.
    public int BookAction {get;init;}=-1;
    // C1538 carries a source template ID, not a bag slot. Keep the old JSON
    // property name so persisted ordinary (-1) craft receipts remain readable.
    [System.Text.Json.Serialization.JsonPropertyName("PortableSlot")]
    public int PortableTemplateId {get;init;}=-1;
    public byte SelectionOperation {get;init;}
    public LocalEquipmentSelectionRolls? SelectionRolls {get;init;}
    // 110CN 公会大厅强化机/锻造炉/工程师激活 Buff 提供的相对成功率加成（基点，100 = +1%）。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int GuildRateBonusBasisPoints {get;init;}
    public LocalEquipmentSelectionPending? SelectionPending {get;init;}
    public ImmutableArray<int> MythologyRolls {get;init;}=[];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SafeUpgrade {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseReplaceMaterial {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<uint> RequestedMaterialIds {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? CostOptionId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowClient110ForgeModes {get;init;}
}
public sealed record LocalEquipmentCraftInput(LocalEquipmentCraftCommand Command,Guid InstanceId,int Draw,
    LocalEquipmentCraftQuote Quote,string SourceHash,string EnchantHash)
{
    public int RewardSeed {get;init;}
}
public sealed record LocalEquipmentCraftResult(bool Succeeded,byte PreviousLevel,byte NewLevel,byte ResultCode,
    short MaterialSlot,uint MaterialRemaining,uint MaterialId,uint CardId=0,byte CardUpgrade=0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTitleEnchantState? TitleEnchant {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEquipmentSelectionResult? SelectionResult {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public short? ConsumedProtectionSlot {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ushort AmplificationValue {get;init;}
}
public sealed record LocalEquipmentCraftPlan(LocalAssetsSnapshot Assets,LocalEquipmentCraftResult Result);

public static partial class LocalEquipmentCraftRules
{
    internal const string NativeErrorKey="EquipmentCraftError";
    private static InvalidDataException CraftError(ushort code,string reason)
        =>new(reason){Data={[NativeErrorKey]=code}};

    private static bool UpgradeTicket(LocalEquipmentCraftCommand command,bool ticket)
        =>ticket && command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify;

    private const string Prefix="equipment-craft:";
    private static string Key(LocalAssetsSnapshot assets)=>$"{Prefix}{assets.CharacterId}:{checked(assets.Revision+1)}";
    public static void RequireTown(LocalAccountSnapshot account,LocalChannelTownScene? townScene=null)
    {
        if(!LocalChannelTownScene.ReadyTown(account,townScene) || account.Selected is not {} c || !c.Gameplay.Initialized
            || c.Gameplay.Progression.Hp==0)throw new InvalidDataException("Equipment crafting requires a living ready town character");
    }
    // Only the known ordinary equipment fields may vary. Unknown detail and opaque
    // cores remain under their existing owner; crafting cannot erase them.
    public static bool Ordinary(LocalItemAsset row)=>Ordinary(row,allowMythology:false);
    internal static bool Ordinary(LocalItemAsset row,bool allowMythology,bool allowUnpurified=false)
    {
        bool unpurified=allowUnpurified && (row.Attributes.AmplificationType is 0x80 or (>=0x81 and <=0x84));
        if(row.Template.Kind==LocalItemKind.Stackable || row.Raw119.Length!=119 || row.Detail.IsDefault || row.Attributes.MagicSeal is not null
            || row.Attributes.Locked || LocalFixedExpirationPolicy.EffectiveExpiry(row) is not null
            || !unpurified && row.Attributes.AmplificationType>4
            || row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue!=0
            || row.Attributes.Enchantment==0 && row.Attributes.EnchantUpgradeCount!=0
            || row.Attributes.Reinforcement>31 || row.Attributes.Forge>8)return false;
        LocalItemAsset baseline;
        try{baseline=LocalAmalgamationCore.WithoutState(LocalEquipmentSelectionCore.WithoutState(LocalTitleEnchantCore.WithoutState(row)));}
        catch(InvalidDataException){return false;}
        var raw=baseline.Raw119.ToArray();raw[10]=0;raw[19]=0;raw[20]=0;raw[21]=0;raw[0x57]=0;
        raw.AsSpan(14,5).Clear();
        // Native sockets belong to their owner: crafting only validates the
        // surrounding ordinary fields and never rewrites the socket block.
        raw.AsSpan(LocalEquipmentSocketRules.BlockOffset,LocalEquipmentSocketRules.BlockSize).Clear();
        var unsealedTemplate=baseline.Template.InitialSealed && baseline.Attributes.Binding==0 && raw[13]==0
            ?baseline.Template with {InitialSealed=false}:baseline.Template;
        var ordinary=baseline with {Template=unsealedTemplate,Raw119=raw.ToImmutableArray(),Attributes=baseline.Attributes with
            {Inherited=false,Reinforcement=0,Forge=0,AmplificationType=0,AmplificationValue=0,InitialAmplification=false,Enchantment=0,EnchantUpgradeCount=0}};
        // C272 writes only the card fields. Validate the stored mythology tail
        // independently and leave those bytes on the actual target.
        bool supported=allowMythology && (row.Template.MythologyHash is not null || row.Attributes.Mythology is not null)
            ?LocalMythologyRules.SupportedNew(ordinary):LocalItemRules.OrdinaryNew(ordinary);
        return row.Raw119[10]==row.Attributes.Reinforcement && row.Raw119[0x57]==row.Attributes.Forge
            && row.Raw119[19]==row.Attributes.VisibleAmplificationType
            && BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))==row.Attributes.VisibleAmplificationValue
            && BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))==row.Attributes.Enchantment
            && row.Raw119[18]==row.Attributes.EnchantUpgradeCount && supported;
    }
    // Wisdom products own an opaque five-byte custom-ability record in Detail.
    // Remodelling preserves it, so only its length is constrained here.
    public static bool Remodelable(LocalItemAsset row)
        =>(row.Detail.IsDefault || row.Detail.Length is 0 or 5)
            &&Ordinary(row with {Detail=ImmutableArray<byte>.Empty});
    private static bool CraftTarget(LocalItemAsset source,LocalEquipmentCraftMethod method,ILocalItemTemplates templates,bool allowUnpurified)
    {
        if(method==LocalEquipmentCraftMethod.Remodel)return Remodelable(source);
        // 穿戴绑定装备仍可在原实例上打造。先核对原始状态和该版本的穿戴规则，
        // 仅对核心校验副本移除交易标记，结算与收据复核继续使用原实例。
        if(source.Attributes.TradeState is {BoundByWear:true})
        {
            if(method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify
                or LocalEquipmentCraftMethod.Forge or LocalEquipmentCraftMethod.Enchant or LocalEquipmentCraftMethod.Ticket)
                ||!LocalItemTradeRules.IsValidState(source)||!templates.BindsOnWear(source.Template))return false;
            source=source with {Attributes=source.Attributes with {TradeState=null}};
        }
        return Ordinary(source,allowMythology:true,allowUnpurified:allowUnpurified);
    }
    public static LocalItemAsset WithAttributes(LocalItemAsset item,LocalItemAttributes attributes)
    {
        var raw=item.Raw119.ToArray();raw[10]=attributes.Reinforcement;raw[0x57]=attributes.Forge;
        raw[19]=attributes.VisibleAmplificationType;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),attributes.VisibleAmplificationValue);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),attributes.Enchantment);raw[18]=attributes.EnchantUpgradeCount;
        return item with {Attributes=attributes,Raw119=raw.ToImmutableArray()};
    }
    public static LocalEquipmentCraftPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentCraftCommand command,
        ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int draw,int rewardSeed=0,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();RequireTown(account,townScene);
        if(command.Method==LocalEquipmentCraftMethod.AmalgamationSeparate)return PlanAmalgamationSeparate(account,before,command,catalog,templates,rewardSeed,townScene);
        if(command.Method==LocalEquipmentCraftMethod.MythologyTransform)return PlanMythologyTransform(account,before,command,catalog,draw,rewardSeed);
        if(command.Method==LocalEquipmentCraftMethod.Amalgamation)return PlanAmalgamation(account,before,command,catalog,templates,draw,rewardSeed,townScene);
        if(command.Method==LocalEquipmentCraftMethod.AmalgamationReroll)return PlanAmalgamationReroll(account,before,command,catalog,templates,draw,rewardSeed,townScene);
        if(command.Method==LocalEquipmentCraftMethod.Selection)return PlanSelection(account,before,command,catalog,templates,draw,townScene);
        if(command.Method==LocalEquipmentCraftMethod.Inheritance)return PlanInheritance(account,before,command,catalog,templates,townScene);
        if(command.Method==LocalEquipmentCraftMethod.Texture)return PlanTexture(account,before,command,catalog,templates,townScene);
        if(command.Method==LocalEquipmentCraftMethod.RaidItemConvert)return PlanRaidConverter(account,before,command,catalog,draw,rewardSeed);
        if(command.Method==LocalEquipmentCraftMethod.EpicExchange)return PlanEpicExchange(account,before,command,catalog,templates,draw,townScene);
        bool ticket=command.Method==LocalEquipmentCraftMethod.Ticket||TicketMaterial(before,command,catalog);
        var ticketDef=ticket && command.MaterialSlot>=0
            ? LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot) is {} tkRow
                ? catalog.FindEquipmentTicket(tkRow.Template.TemplateId) : null
            : null;
        bool allowUnpurified=ticketDef?.Kind is LocalEquipmentTicketKind.Purify or LocalEquipmentTicketKind.PurifyClear;
        var portableSource=!ticket && command.MaterialSlot>=0
            ?LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==command.MaterialSlot):null;
        var portable=portableSource is null?null:catalog.FindPortableDevice(portableSource.Template.TemplateId);
        if(!ticket && portable is null)catalog.RequireAccess(TownCharacter(account,townScene),command);
        bool forgeTicket=ticket&&command.Method==LocalEquipmentCraftMethod.Forge
            &&(command.Mode==1
                || command.Mode==2 && (command.AllowClient110ForgeModes || ticketDef is {RandomValues.IsDefaultOrEmpty:false})
                || command.Mode==0 && command.AllowClient110ForgeModes);
        bool forgePortableMode=!ticket&&portable is {Method:LocalEquipmentCraftMethod.Forge}
            &&(command.Mode==2 || command.AllowClient110ForgeModes && command.Mode==1);
        bool safeUpgrade=!ticket&&portable is null&&command.SafeUpgrade;
        if(safeUpgrade && command.Method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify))
            throw new InvalidDataException("Safe equipment upgrade only supports reinforce or amplify");
        bool allowProtection=!ticket&&!safeUpgrade&&command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify;
        if(command.List is not (0 or 3) || !ticket && ((!allowProtection && command.ProtectionSlot!=-1) || command.NpcMaterialSlot!=-1)
            || command.Mode!=0&&!forgeTicket&&!forgePortableMode
            || !ticket && command.Selection is not (-1 or 0) || ticket && command.Selection is < -1 or > 6
            || !Enum.IsDefined(command.Method) || command.DisplayName is null || command.DisplayName.Length>256
            || command.MaterialSlot< -1 || command.ProtectionSlot< -1 || ticket && command.MaterialSlot<0)throw new InvalidDataException("Unsupported equipment crafting mode, ticket or context");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==command.List && row.Slot==command.Slot)
            ??throw new InvalidDataException("Crafting equipment slot is empty");
        // Mythic equipment keeps its five-byte variant tail through ordinary crafting;
        // the supported-new proof below validates both the core and that tail.
        if(!CraftTarget(source,command.Method,templates,allowUnpurified)
            || source.Location==0 && source.Slot>LocalItemRules.BagLastSlot(source,before)
            || command.TemplateId!=0 && command.TemplateId!=source.Template.TemplateId
            || !UpgradeTicket(command,ticket) && !allowUnpurified && !LocalItemRules.DurabilityFreeEquipment(source.Template)&&source.Attributes.Durability==0&&source.Template.MaximumDurability>0)
            throw new InvalidDataException("Crafting equipment is locked, broken, expired, unsupported or changed");
        var definition=catalog.FindEquipment(source.Template.TemplateId)??throw new InvalidDataException("Equipment crafting resource is unavailable");
        if(definition.TemplateId!=source.Template.TemplateId || definition.ResourceHash!=source.Template.ResourceHash)
            throw new InvalidDataException("Crafting equipment resource differs from the saved instance");
        if(ticket)return PlanTicket(account,before,command,source,definition,catalog,draw,rewardSeed);
        if(portable is not null)
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            byte portableCurrentLevel=portable.Method==LocalEquipmentCraftMethod.Forge?source.Attributes.Forge:source.Attributes.Reinforcement;
            if(portableSource is null || portable.TemplateId!=portableSource.Template.TemplateId
                || portable.ResourceHash!=portableSource.Template.ResourceHash
                || portable.Method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify or LocalEquipmentCraftMethod.Forge)
                || command.Method!=portable.Method || command.Npc!=-1 || command.BookAction!=-1
                || command.SourceList!=0 || command.SourceSlot!=ushort.MaxValue
                || portable.MinimumTargetLevel<1 || portable.MaximumTargetLevel>110
                || portable.MinimumTargetLevel>portable.MaximumTargetLevel
                || definition.MinimumLevel<portable.MinimumTargetLevel || definition.MinimumLevel>portable.MaximumTargetLevel
                || portableCurrentLevel<portable.MinimumUpgradeLevel || portableCurrentLevel>portable.MaximumUpgradeLevel
                || portableSource.Count==0 || portableSource.Template.Kind!=LocalItemKind.Stackable
                || portableSource.Raw119.Length!=119 || !portableSource.Detail.IsEmpty
                || portableSource.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(portableSource,now)
                || !LocalItemQuickSlots.OpenInventory(portableSource,before)
                || !LocalItemRules.OrdinaryNew(portableSource))
                throw new InvalidDataException("Portable equipment device or target is unavailable");
        }
        LocalEquipmentCraftQuote quote;LocalItemAsset? bead=null;LocalEquipmentEnchantDefinition? enchant=null;
        LocalTitleEnchantState? titleEnchant=null;
        ImmutableArray<ImmutableDictionary<uint,uint>> capacityOptions=[];
        byte old=command.Method==LocalEquipmentCraftMethod.Forge?source.Attributes.Forge:source.Attributes.Reinforcement;
        if(command.Method==LocalEquipmentCraftMethod.Enchant)
        {
            if(command.SourceList!=0 || command.SourceSlot==65535 || command.MaterialSlot!=-1)
                throw new InvalidDataException("Enchanting requires an ordinary inventory bead");
            bead=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.SourceSlot)
                ??throw new InvalidDataException("Enchanting bead slot is empty");
            enchant=catalog.FindEnchant(bead.Template.TemplateId)??throw new InvalidDataException("Enchanting bead resource is unavailable");
            LocalItemTradeRules.ValidateState(bead);
            if(bead.Raw119.Length!=119 || bead.Detail.IsDefault || bead.Count==0 || bead.Template.Kind!=LocalItemKind.Stackable || bead.Attributes.Locked
                || !LocalItemQuickSlots.OpenInventory(bead,before) || LocalFixedExpirationPolicy.IsExpired(bead,DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                || enchant.BeadTemplateId!=bead.Template.TemplateId || bead.Template.ResourceHash!=enchant.ResourceHash || !bead.Detail.IsEmpty
                || bead.Attributes.EnchantUpgradeCount!=bead.Raw119[18]
                || !LocalItemRules.OrdinaryCore(bead with {Attributes=bead.Attributes with {EnchantUpgradeCount=0},Raw119=bead.Raw119.SetItem(18,0)})
                || !enchant.UpgradeLevels.Contains(bead.Raw119[18]) || bead.InstanceId==source.InstanceId
                || !enchant.EquipmentTypes.Contains(definition.EquipmentType,StringComparer.OrdinalIgnoreCase)
                || !enchant.TargetRarities.IsEmpty && !enchant.TargetRarities.Contains(definition.Rarity)
                || !enchant.TargetTemplateIds.IsEmpty && !enchant.TargetTemplateIds.Contains(definition.TemplateId)
                || !enchant.LimitedTemplateIds.IsEmpty && !enchant.LimitedTemplateIds.Contains(definition.TemplateId))
                throw new InvalidDataException("Bead identity, upgrade or target equipment is not eligible");
            if(enchant.RandomTitle is {} title)
            {
                if(enchant.CardTemplateId!=0
                    || source.Template is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:13}
                    || definition.TargetEquipmentSlot!=13 || definition.EquipmentType!="[title name]")
                    throw new InvalidDataException("Random title enchanting requires a title and an open bead slot");
                var option=title.Select(draw);
                titleEnchant=new(title.TableId,option.Id,title.TableHash);
            }
            else if(enchant.CardTemplateId==0)throw new InvalidDataException("Ordinary enchanting requires its card identity");
            quote=new(0,bead.Template.TemplateId,1,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=enchant.ResourceHash};
        }
        else
        {
            if(command.Method==LocalEquipmentCraftMethod.Forge && old>=8
                || command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify && old>=31
                || command.Method==LocalEquipmentCraftMethod.Remodel && (old>=31 || source.Attributes.AmplificationType!=0)
                || command.Method==LocalEquipmentCraftMethod.Forge && (source.Template.Kind!=LocalItemKind.Weapon || !definition.CanForge)
                || command.Method==LocalEquipmentCraftMethod.Reinforce && !definition.CanReinforce
                || command.Method==LocalEquipmentCraftMethod.Amplify && !definition.CanAmplify
                || command.Method==LocalEquipmentCraftMethod.Remodel && !definition.CanRemodel
                || command.Method==LocalEquipmentCraftMethod.Reinforce && source.Attributes.AmplificationType!=0
                // The book owner legitimately writes zero here; eligibility is
                // established by the validated amplification type, not its value.
                || command.Method==LocalEquipmentCraftMethod.Amplify && source.Attributes.AmplificationType is <1 or >4)
                throw new InvalidDataException("Equipment is not eligible for this crafting method");
            quote=command.Method==LocalEquipmentCraftMethod.Forge
                ? catalog.QuoteForge(definition,old)
                : safeUpgrade
                    ? catalog.QuoteSafeUpgrade(definition,old,command.Method)
                    : catalog.QuoteUpgrade(definition,old,command.Method);
            if(command.Method==LocalEquipmentCraftMethod.Amplify && !safeUpgrade)
                quote=ApplyPetAmplification(account.Selected!,quote,catalog);
            if(command.GuildRateBonusBasisPoints>0 && portable is null
                && command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify or LocalEquipmentCraftMethod.Forge
                && quote.FailureWeight is >=0 and <=100000)
            {
                // 直接百分点加成（100 bps = +1% 成功率 = 1000/100000 权重），普通打造与安全强化/安全增幅均生效，上限 100%
                long boostedSuccess=(100000L-quote.FailureWeight)+command.GuildRateBonusBasisPoints*10L;
                quote=quote with {FailureWeight=(int)(100000L-Math.Min(boostedSuccess,100000L))};
            }
            if(portable is not null)
            {
                int failureWeight=quote.FailureWeight;
                if(portable.RateBonusBasisPoints>0 && failureWeight is >=0 and <=100000)
                {
                    long boostedSuccess=(100000L-failureWeight)*(10000+portable.RateBonusBasisPoints)/10000;
                    failureWeight=(int)(100000-Math.Min(boostedSuccess,100000));
                }
                quote=quote with {Gold=0,MaterialId=portable.TemplateId,MaterialCount=1,FailureWeight=failureWeight};
            }
            if(command.Method==LocalEquipmentCraftMethod.Remodel)
            {
                // A remodel stage may destroy the item; its group break bonus is the only return.
                foreach(var reward in quote.DestroyRewards)
                    if(reward.Value==0 || templates.Get(reward.Key) is not {Kind:LocalItemKind.Stackable})
                        throw new InvalidDataException("Remodel destruction return template is unavailable");
            }
            if(quote.PenaltyType==3)
            {
                // Freeze an independent destruction seed before the attempt. An
                // unsupported return recipe rejects both success/failure chances.
                var fixedReturns=quote.DestroyRewards;
                var options=catalog.DestructionCapacityOptions(definition);
                if(options.IsDefaultOrEmpty || options.Length>64)throw new InvalidDataException("Destruction capacity options are unavailable");
                capacityOptions=options.Select(option=>
                {
                    if(option is null || option.Count>32)throw new InvalidDataException("Destruction capacity option is invalid");
                    var merged=fixedReturns.ToBuilder();
                    foreach(var pair in option)merged[pair.Key]=checked(merged.GetValueOrDefault(pair.Key)+pair.Value);
                    return merged.ToImmutable();
                }).ToImmutableArray();
                var rewards=fixedReturns.ToBuilder();
                foreach(var reward in catalog.DestructionRewards(definition,rewardSeed))
                    rewards[reward.Key]=checked(rewards.GetValueOrDefault(reward.Key)+reward.Value);
                quote=quote with {DestroyRewards=rewards.ToImmutable()};
                foreach(var reward in quote.DestroyRewards)
                    if(reward.Value==0 || templates.Get(reward.Key) is not {Kind:LocalItemKind.Stackable})
                        throw new InvalidDataException("Destruction return template is unavailable");
            }
        }
        if(draw<0 || draw>=(enchant?.RandomTitle?.TotalWeight??100000) || quote.Gold<0 || quote.MaterialId is 0 or uint.MaxValue || quote.MaterialCount==0
            || quote.FailureWeight is <0 or >100000 || quote.PenaltyType is <1 or >3 || quote.PenaltyLoss<0
            || quote.RemodelPenalties.Length>8 || quote.ResourceHash is not {Length:64})
            throw new InvalidDataException("Crafting quote or random draw is invalid");
        if(command.Method==LocalEquipmentCraftMethod.Remodel)RemodelPenaltyLoss(quote.RemodelPenalties,0);
        if(before.Gold<quote.Gold)throw new InvalidDataException("Insufficient gold for equipment crafting");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        if(bead is not null)debits.Add(new(bead.InstanceId,1,bead));
        // The exact portable source has already passed its expiry and full-core
        // checks. Ordinary materials below intentionally require permanence.
        else if(portable is not null)debits.Add(new(portableSource!.InstanceId,1,portableSource));
        else
        {
            uint primaryId=safeUpgrade && command.UseReplaceMaterial && quote.ReplaceMaterialId!=0 ? quote.ReplaceMaterialId : quote.MaterialId;
            uint secondaryId=safeUpgrade && quote.ReplaceMaterialId!=0 ? (primaryId==quote.ReplaceMaterialId ? quote.MaterialId : quote.ReplaceMaterialId) : 0u;
            var materials=LocalItemRules.All(before).Where(row=>row.Location==0 && row.Template.Kind==LocalItemKind.Stackable
                && (row.Template.TemplateId==primaryId || secondaryId!=0 && row.Template.TemplateId==secondaryId)
                && row.InstanceId!=Guid.Empty && row.Count>0 && LocalFixedExpirationPolicy.EffectiveExpiry(row) is null
                && !row.Raw119.IsDefault && !row.Detail.IsDefault
                && (LocalSharedMaterialRules.IsShared(row) ? LocalSharedMaterialRules.Plain(row)
                    : LocalItemQuickSlots.OpenInventory(row,before) && LocalItemRules.OrdinaryUsable(row)))
                .OrderBy(row=>row.Slot==command.MaterialSlot?0:1)
                .ThenBy(row=>row.Template.TemplateId==primaryId?0:1)
                .ThenBy(row=>row.Slot).ToArray();
            if(command.MaterialSlot>=0 && !materials.Any(row=>row.Slot==command.MaterialSlot))
                throw new InvalidDataException("Requested crafting material slot differs from the resource cost");
            uint left=quote.MaterialCount;
            foreach(var row in materials){uint take=Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
            if(left!=0)throw new InvalidDataException("Insufficient equipment crafting materials");
        }
        LocalItemAsset? protectionRow=null;LocalEquipmentProtectionDefinition? protectionDef=null;
        if(allowProtection)
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            LocalEquipmentProtectionDefinition? ResolveProtection(LocalItemAsset row)
            {
                if(row.Location!=0 || row.Count==0 || row.Template.Kind!=LocalItemKind.Stackable
                    || row.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(row,now)
                    || row.InstanceId==source.InstanceId || portableSource is not null && row.InstanceId==portableSource.InstanceId)
                    return null;
                var prot=catalog.FindProtectionTicket(row.Template.TemplateId);
                return prot is not null && prot.TemplateId==row.Template.TemplateId && prot.ResourceHash==row.Template.ResourceHash
                    && prot.Method==command.Method && old>=prot.MinimumUpgradeLevel && old<=prot.MaximumUpgradeLevel?prot:null;
            }
            bool UsableProtection(LocalItemAsset row)=>row.InstanceId!=Guid.Empty && !row.Raw119.IsDefault && !row.Detail.IsDefault
                && LocalItemQuickSlots.OpenInventory(row,before) && LocalItemRules.OrdinaryUsable(row);
            (LocalItemAsset Row,LocalEquipmentProtectionDefinition Def)? BestProtection(bool preserveOnly)
            {
                var best=LocalItemRules.All(before)
                    .Select(row=>(Row:row,Def:ResolveProtection(row)))
                    .Where(item=>item.Def is not null && (!preserveOnly || item.Def.PreserveLevelOnFailure))
                    .Select(item=>(item.Row,item.Def,Usable:UsableProtection(item.Row)))
                    .OrderByDescending(item=>item.Usable)
                    .ThenByDescending(item=>item.Def!.PreserveLevelOnFailure)
                    .ThenBy(item=>LocalFixedExpirationPolicy.EffectiveExpiry(item.Row) ?? long.MaxValue)
                    .ThenBy(item=>item.Row.Slot)
                    .FirstOrDefault();
                if(best.Def is null)return null;
                if(best.Usable)return (best.Row,best.Def);
                // A valid explicit ticket can stand on its own. Never turn a formerly protected
                // attempt into an unprotected destruction because the only match cannot be spent.
                if(preserveOnly)return null;
                throw new InvalidDataException("No matching equipment protection ticket has an open slot and a valid core");
            }
            if(command.ProtectionSlot>=0)
            {
                var candidate=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.ProtectionSlot);
                if(candidate is null || ResolveProtection(candidate) is not {} candidateDef || !UsableProtection(candidate))
                    throw new InvalidDataException("Equipment protection ticket is unavailable or invalid");
                if(quote.PenaltyType==3 && !candidateDef.PreserveLevelOnFailure && BestProtection(preserveOnly:true) is {} preferred)
                {protectionRow=preferred.Row;protectionDef=preferred.Def;}
                else {protectionRow=candidate;protectionDef=candidateDef;}
            }
            else if(quote.PenaltyType==3 && BestProtection(preserveOnly:false) is {} automatic)
            {protectionRow=automatic.Row;protectionDef=automatic.Def;}
        }
        ImmutableArray<LocalAssetGrant> ReturnGrants(IReadOnlyDictionary<uint,uint> returns)
            =>returns.OrderBy(pair=>pair.Key).Select(pair=>
            {
                var template=templates.Get(pair.Key)??throw new InvalidDataException("Craft destruction return template is unavailable");
                if(template.Kind!=LocalItemKind.Stackable || pair.Value==0)throw new InvalidDataException("Craft destruction return is not a material");
                return new LocalAssetGrant(template,pair.Value,new(0,0));
            }).ToImmutableArray();
        if(protectionRow is null)
        foreach(var option in capacityOptions)
        {
            // Validate every reachable return family before accepting either
            // chance result. A full bag cannot filter out paid failures.
            var hypothetical=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable().Add(new(source.InstanceId,1,source)),
                ReturnGrants(option),new(Gold:-quote.Gold));
            var rows=LocalItemRules.All(hypothetical);
            if(rows.Select(row=>(row.Location,row.Slot)).Distinct().Count()!=rows.Length)
                throw new InvalidDataException("Destruction return would duplicate a fixed material position");
            foreach(var row in rows)LocalItemRules.Validate(row,hypothetical,pending:row.InstanceId==Guid.Empty);
            LocalAssetCarryingRules.ValidateTransition(account,before,hypothetical);
        }
        bool success=draw>=quote.FailureWeight;byte level;byte code;bool destroyed;short? consumedProtectionSlot=null;
        if(success){level=checked((byte)(old+1));code=0;destroyed=false;}
        else if(command.Method==LocalEquipmentCraftMethod.Remodel)
        {
            // Remodel failures pick one weighted penalty (-1 destroys, 0 keeps, otherwise loses stages).
            int loss=RemodelPenaltyLoss(quote.RemodelPenalties,rewardSeed);
            destroyed=loss<0;level=destroyed?(byte)0:checked((byte)Math.Max(0,old-loss));code=destroyed?(byte)3:loss==0?(byte)1:(byte)2;
        }
        else if(quote.PenaltyType==3 && protectionRow is not null)
        {
            bool preserve=protectionDef!.PreserveLevelOnFailure;
            level=preserve?old:(byte)0;destroyed=false;code=preserve?(byte)1:(byte)2;
            consumedProtectionSlot=checked((short)protectionRow.Slot);
            debits.Add(new(protectionRow.InstanceId,1,protectionRow));
        }
        else
        {
            level=quote.PenaltyType==2?checked((byte)Math.Max(0,old-quote.PenaltyLoss)):quote.PenaltyType==3?(byte)0:old;
            destroyed=quote.PenaltyType==3;code=destroyed?(byte)3:quote.PenaltyType==2?(byte)2:(byte)1;
        }
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        if(destroyed)
        {
            debits.Add(new(source.InstanceId,1,source));
            foreach(var reward in quote.DestroyRewards.OrderBy(pair=>pair.Key))
            {
                var template=templates.Get(reward.Key)??throw new InvalidDataException("Craft destruction reward template is unavailable");
                if(template.Kind!=LocalItemKind.Stackable || reward.Value==0)throw new InvalidDataException("Craft destruction reward is not a material");
                grants.Add(new(template,reward.Value,new(0,0)));
            }
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),new(Gold:-quote.Gold));
        if(!destroyed)
        {
            // User-selected server policy: card and random skill enchants replace
            // each other. Strip only a validated typed pair, never legacy opaque data.
            var target=command.Method==LocalEquipmentCraftMethod.Enchant?LocalTitleEnchantCore.WithoutState(source):source;
            var attributes=command.Method switch
            {
                LocalEquipmentCraftMethod.Enchant=>target.Attributes with {Enchantment=enchant!.CardTemplateId,
                    EnchantUpgradeCount=titleEnchant is null?bead!.Raw119[18]:(byte)0},
                LocalEquipmentCraftMethod.Forge=>target.Attributes with {Forge=level},
                _=>target.Attributes with {Reinforcement=level}
            };
            var changed=WithAttributes(target,attributes);
            if(titleEnchant is not null)changed=LocalTitleEnchantCore.WithState(changed,titleEnchant);
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?changed:row));
        }
        var material=debits[0].Expected!;short materialSlot=checked((short)material.Slot);
        uint remaining=LocalItemRules.All(next).SingleOrDefault(row=>row.InstanceId==material.InstanceId)?.Count??0;
        var result=new LocalEquipmentCraftResult(success,old,command.Method==LocalEquipmentCraftMethod.Enchant?old:level,
            command.Method==LocalEquipmentCraftMethod.Enchant?(success?(byte)0:(byte)1):code,materialSlot,remaining,material.Template.TemplateId,
            enchant?.CardTemplateId??0,titleEnchant is null?bead?.Raw119[18]??0:(byte)0){TitleEnchant=titleEnchant,ConsumedProtectionSlot=consumedProtectionSlot};
        string key=Key(before);var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,
            enchant?.RandomTitle?.TableHash??enchant?.CardResourceHash??""){RewardSeed=rewardSeed};
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)));
        return new(next,result);
    }
    private static LocalEquipmentCraftQuote ApplyPetAmplification(LocalCharacter character,LocalEquipmentCraftQuote quote,ILocalEquipmentCraftCatalog catalog)
    {
        var pet=character.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==26);
        if(pet?.Pet is null || pet.Template.Kind!=LocalSpecialItemKind.Pet ||
            catalog.FindPetAmplificationBonus(pet.Template.TemplateId) is not {} bonus ||
            pet.Template.ResourceHash!=bonus.ResourceHash)return quote;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(LocalFixedExpirationPolicy.IsExpired(pet,now))return quote;

        if(quote.FailureWeight is <0 or >100000 || quote.Gold<0 || bonus.RateBasisPoints is <0 or >10000 || bonus.GoldDiscountPercent is <0 or >100)
            throw new InvalidDataException("Amplification quote or pet effect is invalid");
        // The second compound-rate column scales the base success weight in basis points.
        long success=(100000L-quote.FailureWeight)*(10000+bonus.RateBasisPoints)/10000;
        long gold=checked(quote.Gold*(100-bonus.GoldDiscountPercent)+50)/100;
        return quote with {Gold=gold,FailureWeight=(int)(100000-Math.Min(success,100000))};
    }
    // Native ticket use shares the upgrade opcode but carries the ticket in the
    // material slot instead of an NPC quote.
    private static bool TicketMaterial(LocalAssetsSnapshot before,LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog)
    {
        if(command.MaterialSlot<0)return false;
        var row=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot);
        return row is not null && catalog.FindEquipmentTicket(row.Template.TemplateId) is not null;
    }
    private static LocalEquipmentCraftPlan PlanTicket(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,LocalItemAsset source,LocalEquipmentCraftEquipmentDefinition definition,
        ILocalEquipmentCraftCatalog catalog,int draw,int rewardSeed)
    {
        if(draw is <0 or >=100000)throw new InvalidDataException("Equipment ticket random draw is invalid");
        var ticketRow=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot)
            ??throw new InvalidDataException("Equipment ticket slot is empty");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // A stored slot may be closed. A valid ticket may already have exhausted its trade count.
        if(ticketRow.InstanceId==Guid.Empty || ticketRow.InstanceId==source.InstanceId || ticketRow.Count==0
            || ticketRow.Template.Kind!=LocalItemKind.Stackable || ticketRow.Raw119.IsDefault || ticketRow.Detail.IsDefault
            || !LocalItemQuickSlots.OpenInventory(ticketRow,before) || LocalFixedExpirationPolicy.IsExpired(ticketRow,now)
            || !LocalItemRules.OrdinaryUsable(ticketRow))
            throw new InvalidDataException("Equipment ticket instance is locked, expired or unsupported");
        var ticket=catalog.FindEquipmentTicket(ticketRow.Template.TemplateId)
            ??throw new InvalidDataException("Equipment ticket resource is unavailable");
        if(ticket.MinimumTargetLevel<1 || ticket.MaximumTargetLevel>255 || ticket.MinimumTargetLevel>ticket.MaximumTargetLevel
            || definition.MinimumLevel<ticket.MinimumTargetLevel || definition.MinimumLevel>ticket.MaximumTargetLevel)
            throw new InvalidDataException("Equipment target level is outside the ticket resource limits");
        if(!ticket.TargetRarities.IsDefaultOrEmpty&&!ticket.TargetRarities.Contains(definition.Rarity))
            throw new InvalidDataException("Equipment target rarity is outside the ticket resource limits");
        if(ticket.TargetSlotGroup!=0 && !MatchesSlotGroup(ticket.TargetSlotGroup,definition.TargetEquipmentSlot))
            throw new InvalidDataException("Equipment target slot is outside the ticket resource limits");
        if(ticket.TemplateId!=ticketRow.Template.TemplateId || ticket.ResourceHash!=ticketRow.Template.ResourceHash)
            throw new InvalidDataException("Equipment ticket resource differs from the saved instance");
        bool isRandomTicket=!ticket.RandomValues.IsDefaultOrEmpty;
        bool validForgeMode=command.AllowClient110ForgeModes
            ? command.Mode is 0 or 1 or 2
            : (isRandomTicket?command.Mode is 1 or 2:command.Mode==1);
        if(ticket.Kind==LocalEquipmentTicketKind.Forge
            ?command.Method!=LocalEquipmentCraftMethod.Forge||!validForgeMode
                ||(isRandomTicket?ticket.RandomValues.Any(v=>v.Value is <1 or >8):ticket.Level is <1 or >8)
                ||ticket.ChancePercent is <1 or >100
                ||command.ProtectionSlot!=-1||command.NpcMaterialSlot!=-1||command.BookAction!=-1||command.Selection!=-1
                ||(!isRandomTicket && (ticketRow.Template.FirstBagSlot!=65||ticketRow.Template.LastBagSlot!=120))
                ||account.Selected!.Level<ticketRow.Template.MinimumLevel||(account.Selected.Job<=15?(ticketRow.Template.UsableJobs&(1<<account.Selected.Job))==0:account.Selected.Job!=16||ticketRow.Template.UsableJobs!=ushort.MaxValue)
            :command.Method==LocalEquipmentCraftMethod.Forge)
            throw new InvalidDataException("Forge ticket requires its exact native430 mode and complete source");
        if(ticket.Kind==LocalEquipmentTicketKind.Reinforce && command.Method==LocalEquipmentCraftMethod.Amplify
            || ticket.Kind==LocalEquipmentTicketKind.Amplify && command.Method==LocalEquipmentCraftMethod.Reinforce)
            throw new InvalidDataException("Equipment ticket kind differs from the crafting method");
        bool isBookOrPurify=ticket.Kind is LocalEquipmentTicketKind.Book or LocalEquipmentTicketKind.Purify or LocalEquipmentTicketKind.PurifyClear;
        if(!isBookOrPurify && !LocalItemRules.DurabilityFreeEquipment(source.Template)&&source.Attributes.Durability!=source.Template.MaximumDurability)
        {
            const string reason="Equipment target durability is not full";
            // ACK80 error 7 selects the native unrepaired-equipment message.
            if(command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)throw CraftError(7,reason);
            throw new InvalidDataException(reason);
        }
        byte old=ticket.Kind==LocalEquipmentTicketKind.Forge?source.Attributes.Forge:source.Attributes.Reinforcement,newLevel,newType=source.Attributes.AmplificationType;
        ushort newAmpValue=source.Attributes.AmplificationValue;
        bool clearInitialAmplification=false;
        // Probability tickets roll here; a failed roll keeps the current level,
        // consumes the ticket and reports result code 1 like the reference server.
        bool succeeded=isBookOrPurify || draw<ticket.ChancePercent*1000;
        switch(ticket.Kind)
        {
            case LocalEquipmentTicketKind.Forge:
                if(source.Template.Kind!=LocalItemKind.Weapon||!definition.CanForge)
                    throw new InvalidDataException("Forge ticket requires a forgeable weapon");
                if(isRandomTicket)
                {
                    int maxForge=ticket.RandomValues.Max(v=>v.Value);
                    if(old>=maxForge)throw new InvalidDataException("Weapon forge level already reaches random forge ticket maximum");
                    newLevel=succeeded?BookLevel(ticket,draw):old;
                }
                else
                {
                    if(old>=ticket.Level)throw new InvalidDataException("Forge ticket requires a forgeable weapon below its fixed level");
                    newLevel=succeeded?ticket.Level:old;
                }
                break;
            case LocalEquipmentTicketKind.Reinforce:
                if(!definition.CanReinforce || source.Attributes.AmplificationType!=0)
                    throw new InvalidDataException("Equipment target cannot receive a reinforcement ticket");
                newLevel=succeeded?(isRandomTicket?BookLevel(ticket,draw):ticket.Level):old;newType=0;break;
            case LocalEquipmentTicketKind.Amplify:
                if(!definition.CanAmplify || source.Attributes.AmplificationType is <1 or >4)
                    throw new InvalidDataException("Equipment target cannot receive an amplification ticket");
                newLevel=succeeded?(isRandomTicket?BookLevel(ticket,draw):ticket.Level):old;break;
            case LocalEquipmentTicketKind.Book:
                // The registered action decides whether the book cleans, twists or
                // rewrites an existing amplification. Level stays untouched unless
                // the random upgrade action supplies its own weighted levels.
                if(!definition.CanAmplify || definition.MinimumLevel<ticket.BookMinimumLevel
                    || definition.Rarity is <2 or >7 || definition.TargetEquipmentSlot is <12 or >25 or 13)
                    throw new InvalidDataException("Equipment target is not eligible for the amplification book");
                int action=command.BookAction>=0?command.BookAction:ticket.BookAction;
                if(ticket.BookAction<0)
                    throw new InvalidDataException("Amplification book registration is unavailable");
                if(action is <0 or >2 || action!=ticket.BookAction)
                    throw new InvalidDataException("Amplification book action differs from its registration");
                if(action==0 && (source.Attributes.AmplificationType!=0 || source.Attributes.Reinforcement!=0)
                    || action==1 && (source.Attributes.AmplificationType is <1 or >4
                        || source.Attributes.Reinforcement>ticket.BookMaximumUpgradeLevel))
                    throw new InvalidDataException("Equipment target cannot receive this amplification book");
                newType=BookType(ticket,command,source,rewardSeed);
                newLevel=action==2?BookLevel(ticket,draw):source.Attributes.Reinforcement;
                ushort bookInitialAmp=catalog.InitialAmplificationValue(definition);
                newAmpValue=source.Attributes.AmplificationValue>0
                    ? source.Attributes.AmplificationValue
                    : bookInitialAmp;
                break;
            case LocalEquipmentTicketKind.Purify:
                if(!definition.CanAmplify || definition.MinimumLevel<ticket.BookMinimumLevel
                    || definition.Rarity is <2 or >7 || definition.TargetEquipmentSlot is <12 or >25 or 13)
                    throw new InvalidDataException("Equipment target is not eligible for purification");
                if(source.Attributes.AmplificationType is not (0x80 or (>=0x81 and <=0x84)))
                    throw new InvalidDataException("Purification requires unpurified otherworld energy");
                newType=source.Attributes.AmplificationType is >=0x81 and <=0x84
                    ? (byte)(source.Attributes.AmplificationType & 0x7F)
                    : PickPurifyType(ticket,rewardSeed);
                newAmpValue=source.Attributes.AmplificationValue>0
                    ? source.Attributes.AmplificationValue
                    : Math.Max((ushort)1,catalog.InitialAmplificationValue(definition));
                newLevel=source.Attributes.Reinforcement;
                clearInitialAmplification=true;
                break;
            case LocalEquipmentTicketKind.PurifyClear:
                if(source.Attributes.AmplificationType==0)
                    throw new InvalidDataException("Purify clear scroll requires amplified or polluted equipment");
                newType=0;
                newAmpValue=0;
                newLevel=0;
                clearInitialAmplification=true;
                break;
            default:throw new InvalidDataException("Unsupported equipment ticket kind");
        }
        uint consumed=checked((uint)ticket.BookMaterialCount);
        if(consumed==0 || ticketRow.Count<consumed)
            throw new InvalidDataException("Equipment ticket stack cannot cover its material count");
        var debits=ImmutableArray.Create(new LocalAssetDebit(ticketRow.InstanceId,consumed,ticketRow));
        var next=LocalAssetMutations.PlanChange(account,before,debits,ImmutableArray<LocalAssetGrant>.Empty,new(Gold:0));
        var attributes=ticket.Kind switch
        {
            LocalEquipmentTicketKind.Forge=>source.Attributes with {Forge=newLevel},
            LocalEquipmentTicketKind.Book=>source.Attributes with {Reinforcement=newLevel,AmplificationType=newType,AmplificationValue=newAmpValue},
            LocalEquipmentTicketKind.Purify=>source.Attributes with {Reinforcement=newLevel,AmplificationType=newType,AmplificationValue=newAmpValue,InitialAmplification=clearInitialAmplification?false:source.Attributes.InitialAmplification},
            LocalEquipmentTicketKind.PurifyClear=>source.Attributes with {Reinforcement=0,AmplificationType=0,AmplificationValue=0,InitialAmplification=false},
            _=>source.Attributes with {Reinforcement=newLevel,AmplificationType=newType}
        };
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?WithAttributes(row,attributes):row));
        uint remaining=LocalItemRules.All(next).SingleOrDefault(row=>row.InstanceId==ticketRow.InstanceId)?.Count??0;
        var result=new LocalEquipmentCraftResult(succeeded,old,newLevel,checked((byte)(succeeded?0:1)),
            checked((short)ticketRow.Slot),remaining,ticketRow.Template.TemplateId)
        {
            AmplificationValue=ticket.Kind is LocalEquipmentTicketKind.Book or LocalEquipmentTicketKind.Purify or LocalEquipmentTicketKind.PurifyClear?newAmpValue:(ushort)0
        };
        var quote=new LocalEquipmentCraftQuote(0,ticketRow.Template.TemplateId,consumed,0,1,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=ticket.ResourceHash};
        string key=Key(before);
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,""){RewardSeed=rewardSeed};
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)));
        return new(next,result);
    }
    // The registration names the attribute option. Option 5 lets the client name
    // one of the four attributes; option 6 draws from the archive's global weights;
    // options 1..4 are fixed. A twist or upgrade may never keep the existing one.
    private static byte BookType(LocalEquipmentTicketDefinition ticket,LocalEquipmentCraftCommand command,LocalItemAsset source,int rewardSeed)
    {
        byte old=source.Attributes.AmplificationType;
        int selected=command.Selection;
        if(ticket.BookOption==6)
        {
            if(selected!=6)throw new InvalidDataException("Random amplification book requires the random option");
            long total=0;foreach(var pair in ticket.BookTypeWeights)total+=pair.Weight;
            if(total<=0)throw new InvalidDataException("Amplification book random attributes are unavailable");
            long target=(long)(unchecked((uint)rewardSeed)&int.MaxValue)%total;long cumulative=0;
            foreach(var pair in ticket.BookTypeWeights){cumulative+=pair.Weight;if(target<cumulative)return checked((byte)pair.Value);}
            return checked((byte)ticket.BookTypeWeights[^1].Value);
        }
        int type=ticket.BookOption==5?selected:ticket.BookOption;
        if(type is not (1 or 2 or 3 or 4))
        {
            if(ticket.BookOption!=5 || selected is not (-1 or 0))
                throw new InvalidDataException("Amplification book option is invalid");
            // Legacy ticket use without a client selection still picks another attribute.
            Span<byte> candidates=stackalloc byte[4];int count=0;
            for(byte candidate=1;candidate<=4;candidate++)if(candidate!=old)candidates[count++]=candidate;
            return candidates[(int)(unchecked((uint)rewardSeed)&int.MaxValue)%count];
        }
        if(ticket.BookOption!=5 && selected!=0 && selected!=type)
            throw new InvalidDataException("Amplification book option differs from its resource");
        if(old==type)throw new InvalidDataException("Amplification book cannot select the existing attribute");
        return checked((byte)type);
    }
    private static byte BookLevel(LocalEquipmentTicketDefinition ticket,int draw)
    {
        long total=0;foreach(var pair in ticket.RandomValues)total+=pair.Weight;
        if(total<=0)throw new InvalidDataException("Equipment ticket random values are unavailable");
        long target=(long)draw*total/100000;long cumulative=0;
        foreach(var pair in ticket.RandomValues){cumulative+=pair.Weight;if(target<cumulative)return checked((byte)pair.Value);}
        return checked((byte)ticket.RandomValues[^1].Value);
    }
    private static bool MatchesSlotGroup(int group,short slot)=>group switch
    {
        0=>true,
        1=>slot==12,
        2=>slot is >=14 and <=18,
        3=>slot is >=19 and <=25,
        _=>false
    };
    private static byte PickPurifyType(LocalEquipmentTicketDefinition ticket,int rewardSeed)
    {
        if(!ticket.BookTypeWeights.IsDefaultOrEmpty)
        {
            long total=0;foreach(var pair in ticket.BookTypeWeights)total+=pair.Weight;
            if(total>0)
            {
                long target=(long)(unchecked((uint)rewardSeed)&int.MaxValue)%total;long cumulative=0;
                foreach(var pair in ticket.BookTypeWeights){cumulative+=pair.Weight;if(target<cumulative)return checked((byte)pair.Value);}
                return checked((byte)ticket.BookTypeWeights[^1].Value);
            }
        }
        return checked((byte)(1+(int)((unchecked((uint)rewardSeed)&int.MaxValue)%4)));
    }
    private static int RemodelPenaltyLoss(ImmutableArray<(int Loss,int Weight)> penalties,int seed)
    {
        if(penalties.IsDefaultOrEmpty)return 0;
        long total=0;
        foreach(var penalty in penalties)
        {
            if(penalty.Loss is < -1 or >31 || penalty.Weight is <=0 or >100000)
                throw new InvalidDataException("Remodel penalty is invalid");
            total+=penalty.Weight;
        }
        if(total!=100000)throw new InvalidDataException("Remodel penalty weights are incomplete");
        long target=(long)(unchecked((uint)seed)&int.MaxValue)%total,cumulative=0;
        foreach(var penalty in penalties){cumulative+=penalty.Weight;if(target<cumulative)return penalty.Loss;}
        return penalties[^1].Loss;
    }
    private static LocalCharacter TownCharacter(LocalAccountSnapshot account,LocalChannelTownScene? townScene)
        =>townScene?.TownCharacter(account)??account.Selected!;
    public static ImmutableHashSet<Guid> ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog? catalog,ILocalItemTemplates? templates,LocalChannelTownScene? townScene=null)
    {
        var added=LocalReceiptChanges.NewReceipts(before,next).Where(receipt=>receipt.Key.StartsWith(Prefix,StringComparison.Ordinal))
            .Select(receipt=>new KeyValuePair<string,LocalRewardReceipt>(receipt.Key,receipt)).ToArray();
        if(added.Length==0)return [];
        if(catalog is null || templates is null || added.Length!=1 || added[0].Key!=Key(before)
            || added[0].Value.Input.Length>65536 || added[0].Value.Result.Length>65536 || character!=account.Selected)
            throw new InvalidDataException("Equipment crafting requires its dedicated frozen catalog transaction");
        LocalEquipmentCraftInput input;
        try{input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(added[0].Value.Input)??throw new JsonException();}
        catch(JsonException ex){throw new InvalidDataException("Crafting receipt is invalid",ex);}
        if(input.Command is null || input.Quote is null)throw new InvalidDataException("Crafting receipt omitted its frozen operation");
        var plan=Plan(account,before,input.Command,catalog,templates,input.Draw,input.RewardSeed,townScene);
        if(!LocalItemRules.SameAssets(plan.Assets,next))throw new InvalidDataException("Crafting result differs from the exact frozen cost, outcome or resources");
        if(input.Command.Method==LocalEquipmentCraftMethod.Inheritance)
            return ImmutableHashSet.Create(input.InstanceId,LocalItemRules.All(before).Single(row=>row.Location==input.Command.SourceList&&row.Slot==input.Command.SourceSlot).InstanceId);
        return plan.Result.SelectionResult is {TargetInstanceId:var target} selection && target!=Guid.Empty
            ?ImmutableHashSet.Create(selection.InstanceId,target):ImmutableHashSet.Create(input.InstanceId);
    }
}
