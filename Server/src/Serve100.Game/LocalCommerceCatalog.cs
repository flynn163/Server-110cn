namespace Serve100.Game;

public sealed record LocalNpcMaterialCost(uint TemplateId,uint Count);
public sealed record LocalProfessionalDisassemblyQuote(bool ReplaceMachineProducts,IReadOnlyDictionary<uint,uint> Products);
public sealed record LocalNpcOffer(uint TemplateId,uint UnitPrice,bool Equipment)
{
    public LocalNpcPurchaseDefinition? Purchase {get;init;}
    public System.Collections.Immutable.ImmutableArray<LocalNpcMaterialCost> Materials { get; init; }=[];
    // 110CN 时空石商店：UnitPrice 是 C21 金币价，Materials 由 C21 buyKind 决定是否生效。
    public bool TradingSystem { get; init; }
}
public sealed record LocalCashBonus(uint TemplateId,uint Count);
public sealed record LocalCashOffer(uint Commodity,uint TemplateId,uint Count,uint Cera)
{
    public LocalCharacterSlotOffer? CharacterSlot {get;init;}
    public LocalSkillStyleOffer? SkillStyle {get;init;}
    public LocalBattlePassOffer? BattlePass { get; init; }
    public LocalFestivalPurchaseBonusDefinition? FestivalBonus {get;init;}
    public uint Gold { get; init; }
    public bool MileageOnly {get;init;}
    public uint MileagePrice {get;init;}
    public LocalPremiumOffer? Premium { get; init; }
    public bool NativeFreePointOnly { get; init; }
    public System.Collections.Immutable.ImmutableArray<LocalCashBonus> BonusItems { get; init; }=[];
    public bool AllowCouponBonusItems { get; init; }
    public uint OriginalCommodity { get; init; }
    public System.Collections.Immutable.ImmutableArray<LocalItemTemplate> RequiredCouponTemplates { get; init; }=[];
    public ushort TargetBagExpansion { get; init; }
    public ushort TargetPersonalCargoCapacity { get; init; }
    public ushort TargetExtendedPersonalCargoCapacity { get; init; }
    public ushort TargetAccountCargoCapacity { get; init; }
    public ushort TargetAvatarExpansion { get; init; }
    public LocalCashNameTagOffer? NameTag { get; init; }
    public bool RevivalCoins { get; init; }
    public LocalSpecialTemplate? PetTemplate { get; init; }
    public uint AccountRestriction { get; init; }
    public uint AccountLimit { get; init; }
    public LocalCashPurchasePeriod AccountPeriod { get; init; }=LocalCashPurchasePeriod.Weekly;
    public uint CharacterRestriction { get; init; }
    public uint CharacterDailyLimit { get; init; }
    public LocalCashPurchasePeriod CharacterPeriod { get; init; }=LocalCashPurchasePeriod.Daily;
    public System.Collections.Immutable.ImmutableArray<uint> OwnedItemExclusions { get; init; }=[];
}
public interface ILocalCommerceCatalog
{
    LocalEquipmentMaterialDefinition? FindEquipmentMaterial(uint template)=>null;
    bool IsClient110EquipmentMaterials=>false;
    bool AllowsClient110EquipmentMaterial(uint template,uint material,uint count)=>false;
    bool AllowsAccountCargoPurchaseMaterials=>false;
    bool IsDaphneQuota(uint product)=>false;
    uint ResolveShopOwnerNpc(uint shop)=>0;
    bool AllowsEquipmentOptionMaterial(ushort optionId,uint material,uint count)=>false;
    uint MileagePurchaseLimit=>0;
    uint PurchaseMileage(uint commodity,uint cera)=>0;
    LocalSeriaExchangeOffer? SeriaExchange=>null;
    LocalValorTraceTrade? ValorTraceTrade=>null;
    LocalTradingSystemTrade? TradingSystemTrade=>null;
    System.Collections.Immutable.ImmutableArray<LocalNpcOffer> DungeonPurchaseOffers(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc)
        =>throw new InvalidDataException("Dungeon purchase query is unavailable");
    System.Collections.Immutable.ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
        =>throw new InvalidDataException("NPC purchase query is unavailable");
    LocalDungeonRepairSource? DungeonRepairSource=>null;
    int QuickRepairPercent=>0;
    bool PaidQuickRepair=>false;
    uint PlacedRepairMerchant(LocalDungeonRoom room)=>0;
    void RequireDelilahRepair(LocalCharacter character,LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>RequireDungeonShop(character,definition,room,1000,1000);
    void RequireSummonedDelilah(LocalDungeonDefinition dungeon,LocalDungeonRoom room)
        =>throw new InvalidDataException("Summoned Delilah merchant is unavailable");
    LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint template)
        =>throw new InvalidDataException("Summoned Delilah product is unavailable");
    LocalAccountCargoDefinition? AccountCargo=>null;
    // Original row buy codes use N68 membership, independently of N851 period counters.
    IReadOnlySet<uint> AccountPurchaseCodes=>System.Collections.Immutable.ImmutableHashSet<uint>.Empty;
    IReadOnlyDictionary<uint,uint> CashPurchaseLimits=>System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty;
    IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies=>System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    IReadOnlyDictionary<uint,uint> CharacterCashPurchaseLimits=>System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty;
    IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CharacterCashPurchasePolicies=>System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    void RequireRepair(LocalCharacter character,uint npc)=>throw new InvalidDataException("NPC equipment repair is unavailable");
    LocalEquipmentRepairDefinition? FindRepair(uint template)=>null;
    LocalGiftBoxDefinition? FindGiftBox(uint template)=>null;
    // A single owned box/package row may be admitted after startup; catalogs that can
    // parse it override this. Pure fixtures keep the frozen snapshot behavior.
    LocalGiftBoxDefinition? EnsureGiftBox(uint template)=>FindGiftBox(template);
    LocalCashPackageOffer ResolvePackage(uint template)=>throw new InvalidDataException("Cash package opening is unavailable");
    LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template);
    LocalCashOffer ResolveCash(LocalCharacter character,uint commodity);
    LocalCashOffer ResolveCash(LocalCharacter character,uint commodity,uint couponTemplate)=>ResolveCash(character,commodity);
    uint SalePrice(uint template);
    uint SalePrice(LocalItemAsset item)=>SalePrice(item.Template.TemplateId);
    IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null);
    LocalProfessionalDisassemblyQuote QuoteProfessionalDisassembly(uint template,Random? random=null)
        =>new(false,DisassemblyRewards(template,random));
    IReadOnlyDictionary<uint,uint> NpcDisassemblyRewards(uint template,Random? random=null)=>DisassemblyRewards(template,random);
    IReadOnlyDictionary<uint,uint> PetArtifactDisassemblyRewards(LocalSpecialTemplate template)
        =>throw new InvalidDataException("Pet equipment disassembly recipe is unavailable");
    void RequireNpc(LocalCharacter character,uint npc);
    void RequireSale(LocalCharacter character,uint npc,uint shop)=>RequireNpc(character,npc);
    void RequireDisassembly(LocalCharacter character,uint npc)=>RequireNpc(character,npc);
    void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
        =>throw new InvalidDataException("Dungeon NPC shop is not supported");
    LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
        =>throw new InvalidDataException("Dungeon NPC product is not supported");
}
