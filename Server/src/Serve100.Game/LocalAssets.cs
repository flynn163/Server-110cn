using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>A complete ordinary weapon instance in a bag, cargo, or native main/offhand worn slot.</summary>
public sealed record LocalWeaponAsset(LocalEquippedWeapon Weapon, byte Location, ushort Slot, ImmutableArray<byte> Raw119,
    LocalItemAttributes? Attributes=null, ImmutableArray<byte> Detail=default)
{
    // New acquisition rules retain their full template; legacy weapons use the canonical columns.
    public LocalItemTemplate? FrozenTemplate { get; init; }
}
public sealed record LocalAssetMove(ushort Sequence, byte SourceList, ushort SourceSlot, uint SourceTemplate, uint Count,
    byte DestinationList, ushort DestinationSlot, uint DestinationTemplate, uint DestinationStack,
    uint ActorIndex, byte State0, byte State1)
{
    public bool Client110ImplicitDestination { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110WearMove { get; init; }

    // An omitted destination template is inferred from the occupied slot. The slot can contain
    // a different item after the move, while the retransmitted client input is identical.
    public bool MatchesRequest(LocalAssetMove incoming) => this == incoming ||
        (Client110ImplicitDestination && incoming.Client110ImplicitDestination &&
         this == (incoming with { DestinationTemplate = DestinationTemplate }));
}
public sealed record LocalAssetMoveResult(byte SourceList, ushort SourceSlot, uint Count, byte DestinationList, ushort DestinationSlot);
public sealed record LocalAssetMoveReceipt(LocalAssetMove Request, LocalAssetMoveResult Result, long Revision);
public sealed record LocalCashPurchaseCount(long PeriodStart,uint Count);
public sealed partial record LocalAssetsSnapshot(Guid Owner, long Epoch, ushort CharacterId, long Revision,
    ImmutableArray<LocalWeaponAsset> Weapons, LocalAssetMoveReceipt? LastMove=null) : IModuleState
{
    public ImmutableArray<LocalItemAsset> Items { get; init; } = [];
    public long Gold { get; init; }
    public long AccountCargoGold { get; init; }
    public long Coin { get; init; }
    public long Cera { get; init; }
    public LocalAccountPremium Premium { get; init; } = LocalAccountPremium.Empty;
    public long AccountRevision { get; init; }
    public int UniqueAvatarGauge { get; init; }
    public ImmutableArray<LocalOculusGuideBinding> OculusGuideBindings {get;init;}=[];
    // Account-scoped native units; the PVF currently uses 10 units per displayed 1%.
    public uint TreasureGauge { get; init; }
    public uint RentalPoints { get; init; }
    public ImmutableDictionary<uint,LocalCashPurchaseCount> CashPurchases { get; init; } = ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty;
    public ushort PersonalCargoCapacity { get; init; } = 152;
    public ushort ExtendedPersonalCargoCapacity { get; init; } = LocalItemRules.ExtendedPersonalCargoCapacity;
    public ushort AccountCargoCapacity { get; init; }
    public ushort BagExpansion { get; init; } = 24;
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalAssetCarryLimits? CarryLimits { get; init; }
    public ImmutableDictionary<string,LocalRewardReceipt> Receipts { get; init; } = ImmutableDictionary<string,LocalRewardReceipt>.Empty;
    public LocalFateExchangeState Exchange { get; init; } = LocalFateExchangeState.Empty;
    public LocalFateExchangeInput? PendingExchange { get; init; }
    public bool BelongsTo(LocalAccountSnapshot account)=>account.Selected is {} character
        && Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==character.Id;
    public bool Current(LocalAccountSnapshot account)=>BelongsTo(account)&&Revision==account.Selected!.Revision;
    public LocalEquippedWeapon? Equipped=>Weapons.SingleOrDefault(w=>w.Location==3&&w.Slot==12)?.Weapon;
    public ImmutableArray<LocalItemAsset> Worn=>LocalItemRules.All(this).Where(row=>row.Location==3).OrderBy(row=>row.Slot).ToImmutableArray();
}
public enum LocalAssetsStatus { Projected, Moved, Replayed, Rejected, LeaseLost, PersistenceFailure, Sorted }
public enum LocalInventoryAction { Move, Sort, Discard, Sell, Disassemble, Expire }
public sealed record LocalAssetsOutcome(LocalAssetsStatus Result, LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets,
    LocalAssetMoveResult? Move=null, bool Apply=false, bool ApplyAccount=false, string? Reason=null) : IModuleOutcome
{
    public bool ReassertMoveSlots {get;init;}
    public long? ItemUnlockAt {get;init;}
    public bool ItemImmediatelyUnlocked {get;init;}
    public ImmutableArray<(byte List, ushort Slot)> UnlockedItemSlots {get;init;}=[];
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null ? [] : ApplyAccount ? [Account,Assets] : [Assets];
}
public sealed record LocalAssetsReadCommand : SessionCommand;
public sealed record LocalAssetsMoveCommand(LocalAssetMove Move) : SessionCommand;
public interface IPreparedLocalAssetsWrite : IDisposable
{
    LocalBattlePassGameplayProgress? BattlePassProgress=>null;
    LocalAccountSnapshot ProposedAccount { get; }
    LocalAssetsSnapshot ProposedAssets { get; }
    // LocalEntryPersistenceException means a proved rollback; every uncertain commit must retain its original exception.
    void Commit();
}
public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110WorkshopAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalClient110WorkshopPlan plan, CancellationToken token)
        =>throw new NotSupportedException("Recipe and portable enchant require an exact atomic asset plan");
    ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Tutorial completion requires an atomic durable store");
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeaponRentalAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeaponRentalPlan plan,ILocalWeaponRentalCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Weapon rental needs its atomic account payment proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareNpcPurchaseAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalNpcTradeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("NPC purchase requires catalog-revalidated storage");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSeriaExchangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Seria exchange requires catalog-revalidated account purchase storage");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated avatar compound transactions");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAbsoluteAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support PVF-revalidated absolute avatar compound transactions");
    ValueTask<IPreparedLocalAssetsWrite> PrepareUniqueAvatarAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Unique avatar storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDrillAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDrillPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar drill storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar emblem storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentEmblemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Equipment emblem storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentSocketAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentSocketPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Equipment socket storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCardUpgradeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCardUpgradePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Card upgrade storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemUpgradePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Emblem upgrade storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarConversionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarConversionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar conversion storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar disassembly storage unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Emblem compound storage unavailable");
    Task<ImmutableArray<LocalAbaddonHistory>> ReadAbaddonHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>throw new NotSupportedException("Abaddon requires account-wide admission history");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAncientHeroLuckyBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns,CancellationToken token)
        =>throw new NotSupportedException("Lucky-box rewards and account gauge require one atomic transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Skill material consumption requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalEquipmentMaterialConsumePlan plan,ILocalItemTemplates templates,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Equipment material consumption requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalCycleAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCrystalCyclePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Crystal cycle consumption requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,CancellationToken token)
        =>PrepareBattlePassCombatAsync(expected,before,character,next,proof,null,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass combat progress requires the same death transaction and frozen run proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassExperienceItemAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassExperienceItemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass experience items require the complete atomic source and account proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassMissionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassMissionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass missions require a frozen account transaction proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassClaimAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassPlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass requires its complete account and reward proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,CancellationToken token)
        =>throw new NotSupportedException("Premium cart requires its complete atomic commerce implementation");
    ValueTask<IPreparedLocalAssetsWrite> PreparePremiumAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Premium requires its dedicated account transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMasterExpiryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalSkillMasterExpiry expiry,ILocalSkillCatalog skills,CancellationToken token)
        =>throw new NotSupportedException("Contract expiry requires exact skill refund proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticAwakeningRecoveryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAutomaticAwakeningRecovery recovery,ILocalSkillCatalog skills,CancellationToken token)
        =>throw new NotSupportedException("Automatic awakening recovery requires its exact skill restoration proof");

    ValueTask<IPreparedLocalAssetsWrite> PrepareCharacterRenameGrantAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacterRenameGrantPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Character rename requires its dedicated atomic entitlement proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support verified pet care transactions");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPetGrowthPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Pet growth requires its same-death atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetRenameAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetRenamePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated pet rename transactions");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetEnchantAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetEnchantPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated pet enchant transactions");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetHatchAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetHatchPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated pet hatching");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetEvolutionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetEvolutionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated pet evolution");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAutomaticRepairPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Automatic repair requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareHpMpRecoveryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalHpMpRecoveryPlan plan,CancellationToken token)
        =>throw new NotSupportedException("HP/MP recovery writer unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCrystalSelectionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Crystal selection requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSevenBuffAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalSevenBuffPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Seven buffs require exact character usage proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDyePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated avatar dye transactions");
    ValueTask<IPreparedLocalAssetsWrite> PrepareRuneSynthesisAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalRuneSynthesisPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Rune synthesis requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareRuneReconfigurationAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalRuneReconfigurationPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support atomic talisman reconfiguration");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCommunicatorAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCommunicatorPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support the dedicated communicator transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareContainerCouponAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalContainerCouponPlan plan,CancellationToken token)
        =>throw new NotSupportedException("ContainerCoupon requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCargoStageGiftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCargoStageGiftPlan plan,CancellationToken token)
        =>throw new NotSupportedException("CargoStageGift requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareQualityBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalQualityBoxPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Quality box requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalClient110GrowthPlan plan,CancellationToken token)
        =>throw new NotSupportedException("110CN equipment growth requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ExchangePaymentItemAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,Client110ExchangePaymentItemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("110CN exchange payment item requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalTeleportPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support the teleport transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarAbilityChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar ability requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDurabilityAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEquipmentDurabilityPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Durability requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAuraSkinAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraSkinPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Aura skin unlock requires its dedicated ticket transaction");
    Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token);
    Task<bool> AreDungeonCountReceiptsCurrentAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot previous,CancellationToken token)
        => Task.FromResult(false);
    Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot? previous,CancellationToken token)
        =>ReadAssetsAsync(expected,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonRentalRewardAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalDungeonState run,
        ILocalWeaponRentalCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Dungeon rental points require a complete settlement proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>throw new NotSupportedException("This store does not support shared gameplay commits");
    ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalInventoryAction action,
        LocalChannelTownScene? scene,CancellationToken token)
        =>scene is null?PrepareGameplayChangeAsync(expected,before,character,next,token)
            :PrepareTownSceneGameplayChangeAsync(expected,before,character,next,scene,token);
    /// <summary>Same durable pickup transaction; stores may narrow reads for ordinary bag/gold grants.</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonPickupAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonDeathAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token);
    /// <summary>礼包开出的契约道具折算账号特权：带专用证明，只放行这一次特权递增。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof proof,CancellationToken token)
        =>throw new NotSupportedException("This store does not support contract grants");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCloneMoveAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Clone appearance changes require an exact move proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSkillStyleCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ILocalSkillCatalog skills,CancellationToken token)
        =>throw new NotSupportedException("Skill style requires its complete atomic purchase proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareFreeCashPurchaseAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalCashFreePurchaseProof proof,
        ILocalCommerceCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated free cash purchases");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Account cargo gold requires its exact shared wallet transfer proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>townScene is null?PrepareAccountCargoGoldAsync(expected,before,next,command,catalog,token)
            :throw new NotSupportedException("Channel account cargo gold requires its frozen town scene and dedicated proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("This store does not support account cargo opening and resource-paid upgrades");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>townScene is null?PrepareAccountCargoUpgradeAsync(expected,before,next,open,catalog,token)
            :throw new NotSupportedException("Channel account cargo upgrade requires its frozen town scene and dedicated proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated equipment repair");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>townScene is null?PrepareEquipmentRepairAsync(expected,before,next,catalog,token)
            :throw new NotSupportedException("Channel equipment repair requires its frozen town scene and dedicated proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated equipment crafting");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>townScene is null?PrepareEquipmentCraftAsync(expected,before,next,catalog,templates,token)
            :throw new NotSupportedException("Channel equipment crafting requires its frozen town scene and dedicated proof");
}

public static partial class LocalAssetsRules
{
    public const ushort FirstBagSlot=9,LastBagSlot=64,WeaponSlot=12;
    public static bool CanProject(LocalAccountSnapshot account)=>account.Selected is not null
        && account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;
    public static bool CanMove(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery=null,LocalChannelTownScene? townScene=null)=>!(recovery is {SelectorOnly:false} pending && pending.Current(account)) && account.Selected is not null
        && LocalChannelTownScene.ReadyTown(account,townScene)
        && (run is null || !run.Current(account) || run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting);
    public static bool CanMoveEquipment(LocalAccountSnapshot account,LocalDungeonState? run,LocalAssetMove move,LocalTownRecovery? recovery=null,
        LocalChannelTownScene? townScene=null,bool allowDungeonCargo=false,LocalDungeonSettlementState? settlement=null)
    {
        if(CanMove(account,run,recovery,townScene))return true;
        // Loaded rooms permit ordinary bag rearrangement and equipment exchange;
        // owl-authorized living rooms also permit personal/extended/account cargo transfers.
        bool equipmentMove=(move.SourceList==0 && move.DestinationList is 0 or 3) || (move.SourceList==3 && move.DestinationList==0);
        bool cargoMove=allowDungeonCargo
            && move.SourceList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
            && move.DestinationList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
            && (move.SourceList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                || move.DestinationList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation);
        if(!(equipmentMove || cargoMove)
            || !LocalEntryRules.Owns(account,account.OwnerGuid) || recovery?.Current(account)==true
            || run is null || !run.Current(account) || run.Phase!=LocalDungeonPhase.Ready || run.RunId==Guid.Empty
            || run.InCinematicLayer || run.Death is not null || !account.Selected!.Gameplay.Initialized
            || account.Selected.Gameplay.Progression.Hp==0 || run.Definition is not {} definition
            || string.IsNullOrWhiteSpace(definition.ResourceHash) || run.Room is not {} room
            || !run.InitializedRooms.Contains((room.X,room.Y)))return false;
        if(cargoMove && (run.DungeonCleared || settlement?.Current(account,run)==true)
            && !LocalDungeonOwlSummons.IsResultCargoMove(account,run,settlement,move))return false;
        return LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y)==room;
    }
    public static void Validate(LocalAssetsSnapshot assets,LocalAccountSnapshot account)
        =>Validate(assets,account,validatedSameInventory:null,validatedSameCharacter:null);

    public static void Validate(LocalAssetsSnapshot assets,LocalAccountSnapshot account,
        LocalAssetsSnapshot? validatedSameInventory,LocalCharacter? validatedSameCharacter)
    {
        LocalFateExchangeRules.ValidateState(account.Exchange,account.AssetRevision);
        LocalOculusGuideBindingRules.Validate(assets.OculusGuideBindings);
        if(assets.EpicPieces.Any(piece=>piece.Key is 0 or >int.MaxValue||piece.Value<=0))
            throw new InvalidDataException("Invalid epic book piece balance");
        LocalPremiumRules.Validate(account.Premium);
        LocalBackgroundRules.ValidateState(account.Backgrounds);LocalBackgroundRules.ValidateState(assets.Backgrounds);
        if(!LocalBackgroundRules.Same(assets.Backgrounds,account.Backgrounds))throw new InvalidDataException("Assets and account background directory disagree");
        if(assets.Premium!=account.Premium)throw new InvalidDataException("Assets and account activity state disagree");
        if(assets.PendingExchange is not null || !LocalFateExchangeRules.Same(assets.Exchange,account.Exchange))
            throw new InvalidDataException("Assets and account exchange facts disagree");
        if(!assets.Current(account) || assets.Weapons.IsDefault || assets.Weapons.Length>721)
            throw new LocalEntryLeaseException();
        var selected=account.Selected!;
        LocalSkillBuilds.Validate(selected.Gameplay);
        LocalCrystalContractRules.Validate(selected.Gameplay);
        LocalCollectBoxRules.ValidateState(selected.Gameplay.CollectBox);
        LocalCharacterServiceRules.Validate(account.Premium.Services,selected.Gameplay.CharacterServices);
        LocalGoldExpansionRules.Validate(selected.Gameplay.GoldExpansion);
        bool skipUnchangedItems=validatedSameInventory is not null
            &&validatedSameCharacter is not null
            &&assets.Weapons==validatedSameInventory.Weapons
            &&assets.Items==validatedSameInventory.Items
            &&assets.PersonalCargoCapacity==validatedSameInventory.PersonalCargoCapacity
            &&assets.ExtendedPersonalCargoCapacity==validatedSameInventory.ExtendedPersonalCargoCapacity
            &&assets.AccountCargoCapacity==validatedSameInventory.AccountCargoCapacity
            &&assets.BagExpansion==validatedSameInventory.BagExpansion
            &&selected.Job==validatedSameCharacter.Job
            &&selected.Gameplay.Progression.GrowType==validatedSameCharacter.Gameplay.Progression.GrowType
            &&selected.Gameplay.Skills==validatedSameCharacter.Gameplay.Skills;
        if(!skipUnchangedItems)
        {
            var instances=new HashSet<Guid>();var positions=new HashSet<(byte,ushort)>();
            foreach(var row in assets.Weapons)
            {
                LocalItemRules.Validate(LocalItemRules.FromWeapon(row),assets);
                if(!LocalItemRules.Position(LocalItemRules.FromWeapon(row),assets) || !Enumerable.Range(0,17).Any(job=>row.Weapon.IsValidFor((byte)job,byte.MaxValue))
                    || row.Raw119.IsDefault || row.Raw119.Length!=119 || !instances.Add(row.Weapon.InstanceId)
                    || !positions.Add((row.Location,row.Slot))
                    || row.Attributes is {} attributes && (attributes.QualitySeed!=row.Weapon.QualitySeed || attributes.Durability!=row.Weapon.Durability)
                    || row.Location==3 && !row.Weapon.IsValidFor(selected.Job,byte.MaxValue))
                    throw new InvalidDataException("Invalid ordinary weapon instance or position");
                if(row.Location==3&&row.Slot==LocalOffhandWeaponRules.Slot
                    &&!LocalOffhandWeaponRules.Allows(selected,LocalItemRules.FromWeapon(row).Template))
                    throw new InvalidDataException("Saved offhand weapon is incompatible with its wearer");
            }
            foreach(var row in assets.Items)
            {
                LocalItemRules.Validate(row,assets);
                if(row.Location==3 && (selected.Job>16 || !LocalItemRules.PermitsJob(row.Template,selected.Job) && !(selected.Job==16 && row.Template.UsableJobs!=0)))
                    throw new InvalidDataException("Saved ordinary equipment is incompatible with its character");
                if(!instances.Add(row.InstanceId)||!positions.Add((row.Location,row.Slot)))throw new InvalidDataException("Asset identity or position is duplicated");
            }
        }
        if(assets.UniqueAvatarGauge is <0 or >1000 || assets.Gold is <0 or >uint.MaxValue || assets.Coin is <0 or >uint.MaxValue || assets.Cera is <0 or >int.MaxValue
            || assets.AccountCargoGold is <0 or >int.MaxValue || assets.AccountCargoGold!=account.AccountCargoGold
            || assets.Cera!=account.Cera || assets.Mileage!=account.Mileage || assets.Summer2021!=account.Summer2021 || assets.AccountRevision!=account.AssetRevision || assets.PersonalCargoCapacity>264 || assets.ExtendedPersonalCargoCapacity is <8 or >264
            || assets.AccountCargoCapacity>256 || assets.BagExpansion is not (0 or 8 or 16 or 24)
            || assets.RentalPoints>400 || assets.TreasureGauge>int.MaxValue || assets.Items.IsDefault)throw new InvalidDataException("Asset wallet, gauge or capacity is invalid");
        if(assets.Equipped!=selected.Weapon)throw new InvalidDataException("Actor weapon and asset position disagree");
        LocalMileageRules.Validate(assets.Mileage);
        LocalMidsummer2021Rules.ValidateState(assets.Summer2021);
        if(!selected.Worn.IsDefaultOrEmpty && (selected.Worn.Length!=assets.Worn.Length
            || selected.Worn.Any(row=>!assets.Worn.Any(other=>LocalItemRules.Same(row,other)))))
            throw new InvalidDataException("Actor ordinary wear and complete asset positions disagree");
    }
    public static LocalAccountSnapshot ProposedAccount(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        Validate(before,account);
        if(account.Phase!=LocalEntryPhase.TownReady || !next.Current(account with {Selected=account.Selected! with {Revision=next.Revision}})
            || next.Weapons.IsDefault || next.Revision!=checked(before.Revision+1) || before.Weapons.Length!=next.Weapons.Length
            || !before.Weapons.All(row=>next.Weapons.Any(other=>row.Weapon==other.Weapon
                && row.Raw119.AsSpan().SequenceEqual(other.Raw119.AsSpan()))))
            throw new InvalidDataException("Asset movement must preserve the owner, every instance and every opaque byte");
        var selected=account.Selected! with {Revision=next.Revision,Weapon=next.Equipped,Worn=next.Worn};
        if(account.Characters.Count(c=>c.Id==selected.Id)!=1)throw new InvalidDataException("Selected character is absent from the roster");
        var proposed=account with {Selected=selected,Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
        Validate(next,proposed);return proposed;
    }
    public static bool SameWeapons(LocalAssetsSnapshot left,LocalAssetsSnapshot right)=>left.Weapons.Length==right.Weapons.Length
        && left.Weapons.All(row=>right.Weapons.Any(other=>row.Weapon==other.Weapon && row.Location==other.Location
            && row.Slot==other.Slot && row.Raw119.AsSpan().SequenceEqual(other.Raw119.AsSpan())));
    public static bool SameAccountFacts(LocalAccountSnapshot left,LocalAccountSnapshot right)
    {
        if((left with {Characters=right.Characters,Selected=right.Selected,Exchange=right.Exchange,GameOptions=right.GameOptions,Client110GameOptions=right.Client110GameOptions,Hotkeys=right.Hotkeys,KeyProfiles110=right.KeyProfiles110,QuickChat=right.QuickChat,Backgrounds=right.Backgrounds,Adventure=right.Adventure})!=right
            || !left.Adventure.Same(right.Adventure)
            || !LocalQuickChatRules.Same(left.QuickChat,right.QuickChat)
            || !LocalBackgroundRules.Same(left.Backgrounds,right.Backgrounds)
            || !left.GameOptions.AsSpan().SequenceEqual(right.GameOptions.AsSpan())
            || !left.Client110GameOptions.AsSpan().SequenceEqual(right.Client110GameOptions.AsSpan())
            || !left.KeyProfiles110.Same(right.KeyProfiles110)
            || !left.Hotkeys.AsSpan().SequenceEqual(right.Hotkeys.AsSpan())
            || !LocalFateExchangeRules.Same(left.Exchange,right.Exchange) || left.Characters.Length!=right.Characters.Length
            || (left.Selected is null)!=(right.Selected is null))return false;
        if(left.Selected is {} selected && !SameCharacter(selected,right.Selected!))return false;
        return left.Characters.Zip(right.Characters).All(pair=>
            // The exact selected objects were already compared above. Keep
            // comparing separately materialized roster entries, even with the
            // same ID, so an inconsistent selected/roster pair still rejects.
            ReferenceEquals(pair.First,left.Selected)&&ReferenceEquals(pair.Second,right.Selected)
                ||SameCharacter(pair.First,pair.Second));
        static bool SameCharacter(LocalCharacter left,LocalCharacter right)=>(left with {Stats=right.Stats,Gameplay=right.Gameplay,Worn=right.Worn})==right
            && left.Stats.HasSameValues(right.Stats)
            && LocalItemRules.SameProfile(left.Gameplay,right.Gameplay) && left.Worn.Length==right.Worn.Length
            && left.Worn.All(row=>right.Worn.Any(other=>LocalItemRules.Same(row,other)));
    }
    public static (LocalAssetsSnapshot Next,LocalAssetMoveResult Result) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetMove move)
        =>PlanContainerMove(account,before,move);
}

/// <summary>110CN 公会大厅个人福利/训练官解锁/制作扣费命令：原子校验并扣除背包公会硬币(490011648)与金币。</summary>
public sealed record LocalGuildHallPaymentCommand(uint GuildCoinCost,uint GoldCost) : SessionCommand;
/// <summary>110CN 公会庆典活动使用券原子扣除命令（跳舞券 490015900 / 石头剪刀布券 490015909 / 地下城券 490015901）。</summary>
public sealed record LocalGuildCelebrationTicketConsumeCommand(ushort Slot,uint ExpectedTemplateId,byte List=0) : SessionCommand;

/// <summary>Assets use the existing session queue and account lease. No independent owner or writer.</summary>
public sealed class LocalAssetsExecutor(ILocalAssetsStore store,ICommandExecutor inner,ILocalItemTemplates? templates=null,ILocalInventorySortCatalog? sortCatalog=null,
    ILocalWeaponRentalCatalog? rentalCatalog=null,Func<uint,LocalGiftSpecialProduct?>? legacyRuneResolver=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalAssetsReadCommand or LocalAssetsMoveCommand or LocalInventorySortCommand or LocalClient110PermutationSortCommand or LocalClient110BagSortLockCommand or LocalClient110ItemLockCommand or LocalClient110ItemLockExpireCommand or LocalSharedMaterialImportCommand or LocalLegacyRuneImportCommand or LocalInventoryExpiryCommand or LocalGuildHallPaymentCommand or LocalGuildCelebrationTicketConsumeCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var previous=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalAssetsStatus status,string? reason=null)=>new("LocalAssets",new LocalAssetsOutcome(status,account,previous,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalAssetsStatus.LeaseLost);
        LocalChannelTownScene? townScene=null;
        if(account.Phase==LocalEntryPhase.Selected)
        {
            if(command is LocalAssetsMoveCommand move&&!LocalWeiyangMoveRules.Handles(move.Move))
            {
                var captured=LocalChannelTownScene.CaptureTown(context,account);
                bool cargo=move.Move.SourceList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                    ||move.Move.DestinationList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation;
                if(captured is not null&&(!cargo||captured.IsSeriaRoom||captured.IsClient110Scene
                    ||captured is {Kind:LocalChannelKind.SpecialLobby,ChannelId:69}
                        &&move.Move.SourceList is 0 or 2 or LocalItemRules.ExtendedPersonalCargoLocation
                        &&move.Move.DestinationList is 0 or 2 or LocalItemRules.ExtendedPersonalCargoLocation))
                    townScene=captured;
            }
            else if(command is LocalInventorySortCommand sortingCommand)
            {
                var captured=LocalChannelTownScene.CaptureTown(context,account);
                bool cargo=sortingCommand.List is 2 or 12;
                if(captured is not null&&(!cargo||captured.IsSeriaRoom||captured.IsClient110Scene
                    ||sortingCommand.List==2&&captured is {Kind:LocalChannelKind.SpecialLobby,ChannelId:69}))
                    townScene=captured;
            }
            else if(command is LocalInventoryExpiryCommand {ValorTracesOnly:true}
                && LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby)
                townScene=lobby;
            else if(command is LocalClient110PermutationSortCommand or LocalClient110BagSortLockCommand or LocalClient110ItemLockCommand or LocalClient110ItemLockExpireCommand)
            {
                var captured=LocalChannelTownScene.CaptureTown(context,account);
                if(captured is not null)
                    townScene=captured;
            }
        }
        var dungeon=context.Snapshot.Get<LocalDungeonState>();
        if(command is LocalInventoryExpiryCommand {ValorTracesOnly:true}
            && !LocalAssetsRules.CanMove(account,dungeon,context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Result(LocalAssetsStatus.Rejected,"Weekly trace cleanup requires a ready town or lobby");
        long nowUnixSeconds=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var cargoRequest=(command as LocalAssetsMoveCommand)?.Move;
        bool preDungeonOwlCargo=townScene is null
            &&LocalDungeonOwlSummons.PreAuthorizedRoom(context.Snapshot,account,dungeon,previous,nowUnixSeconds,cargoRequest) is not null;
        bool dungeonMove=account.Phase==LocalEntryPhase.Selected&&townScene is null&&command is LocalAssetsMoveCommand dm
            &&dungeon is not null&&(dungeon.SharedPartyGeneration==Guid.Empty||dungeon.CurrentSharedRoom(account,context.Snapshot))
            &&LocalAssetsRules.CanMoveEquipment(account,dungeon,dm.Move,context.Snapshot.Get<LocalTownRecovery>(),
                allowDungeonCargo:preDungeonOwlCargo,settlement:context.Snapshot.Get<LocalDungeonSettlementState>());
        bool dungeonCargoSort=account.Phase==LocalEntryPhase.Selected&&preDungeonOwlCargo
            &&(command is LocalClient110PermutationSortCommand {List:2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation}
                or LocalInventorySortCommand {List:2 or 12});
        var channelState=context.Snapshot.Get<LocalChannelState>();
        if(!LocalAssetsRules.CanProject(account)
            &&townScene is null&&!dungeonMove&&!dungeonCargoSort
            &&!(command is LocalAssetsReadCommand
                &&(LocalSpecialChannelRules.CanProjectAssets(account,channelState)
                    ||account.Phase==LocalEntryPhase.Selected&&channelState is {Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel})))
            return Result(LocalAssetsStatus.Rejected,"Selected character is not loaded");
        try
        {
            var candidate=previous?.BelongsTo(account)==true?previous:null;
            // New moves use this owner's published facts for planning. The original
            // prepared transaction still rereads and fences the complete mutation.
            // Retransmissions recover durable state before replaying their receipt.
            bool newMove=command is LocalAssetsMoveCommand moving && previous?.Current(account)==true
                &&previous.AccountRevision==account.AssetRevision
                &&!(previous.LastMove is {} last&&last.Request.MatchesRequest(moving.Move)&&last.Revision==previous.Revision);
            var before=newMove?previous!:await store.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            if(!newMove && (account.Phase==LocalEntryPhase.TownReady||townScene is not null||dungeonMove)
                && previous is not null && previous.Current(account) && LocalItemRules.SameAssets(previous,before))
                before=before with {LastMove=previous.LastMove};
            if(command is LocalAssetsReadCommand)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
            if(command is LocalGuildHallPaymentCommand guildPay)
            {
                if(guildPay.GuildCoinCost==0&&guildPay.GoldCost==0)
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                if(before.Gold<guildPay.GoldCost)
                    return Result(LocalAssetsStatus.Rejected,"insufficient_gold");
                var debits=new List<LocalAssetDebit>();
                if(guildPay.GuildCoinCost>0)
                {
                    ulong remaining=guildPay.GuildCoinCost;
                    foreach(var stack in before.Items
                        .Where(i=>i.Location==0&&!i.Attributes.Locked&&i.Template.TemplateId==Client110GuildRules.GuildCoinItemId&&i.Count>0)
                        .OrderBy(i=>i.Slot))
                    {
                        uint take=(uint)Math.Min(remaining,stack.Count);
                        if(take>0)
                        {
                            debits.Add(new(stack.InstanceId,take,stack));
                            remaining-=take;
                            if(remaining==0)break;
                        }
                    }
                    if(remaining>0)
                        return Result(LocalAssetsStatus.Rejected,"insufficient_guild_coin");
                }
                var next=LocalAssetMutations.PlanChange(account,before,[.. debits],[],new(Gold:-checked((long)guildPay.GoldCost)));
                var payWrite=townScene is null
                    ?await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token)
                    :await store.PrepareTownSceneGameplayChangeAsync(account,before,account.Selected!,next,townScene,token);
                try{return new("LocalAssets",Prepared:new Prepared(payWrite,account,before,next,null,LocalAssetsStatus.Projected));}
                catch{payWrite.Dispose();throw;}
            }
            if(command is LocalGuildCelebrationTicketConsumeCommand ticketConsume)
            {
                var stack=before.Items.SingleOrDefault(i=>i.Location==ticketConsume.List&&i.Slot==ticketConsume.Slot&&i.Template.TemplateId==ticketConsume.ExpectedTemplateId&&i.Count>0)
                    ??before.Items.Where(i=>i.Location==ticketConsume.List&&!i.Attributes.Locked&&i.Template.TemplateId==ticketConsume.ExpectedTemplateId&&i.Count>0).OrderBy(i=>i.Slot).FirstOrDefault();
                if(stack is null)
                    return Result(LocalAssetsStatus.Rejected,"ticket_not_found");
                if(stack.Attributes.Locked)
                    return Result(LocalAssetsStatus.Rejected,"ticket_locked");
                var next=LocalAssetMutations.PlanChange(account,before,[new LocalAssetDebit(stack.InstanceId,1u,stack)],[],new(Gold:0));
                var ticketWrite=townScene is null
                    ?await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token)
                    :await store.PrepareTownSceneGameplayChangeAsync(account,before,account.Selected!,next,townScene,token);
                try{return new("LocalAssets",Prepared:new Prepared(ticketWrite,account,before,next,null,LocalAssetsStatus.Projected));}
                catch{ticketWrite.Dispose();throw;}
            }
            if(command is LocalClient110BagSortLockCommand sortLock)
            {
                if(LocalInventorySortRules.IsSpecialBagSortLockContainer(sortLock.List,sortLock.Slot))
                {
                    var character=LocalInventorySortRules.PlanClient110SpecialBagSortLock(account,before,sortLock);
                    if(ReferenceEquals(character,account.Selected))
                        return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                    var specialSortLockWrite=townScene is null
                        ?await store.PrepareGameplayChangeAsync(account,before,character,before,token)
                        :await store.PrepareTownSceneGameplayChangeAsync(account,before,character,before,townScene,token);
                    try{return new("LocalAssets",Prepared:new ImportPrepared(specialSortLockWrite,account,before,character,before,LocalAssetsStatus.Projected));}
                    catch{specialSortLockWrite.Dispose();throw;}
                }
                var planned=LocalInventorySortRules.PlanClient110BagSortLock(before,sortLock);
                if(ReferenceEquals(planned,before))
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var sortLockWrite=sortLock.List is 47 or 48
                    ?await store.PrepareWeiyangSortAsync(account,before,planned,sortLock,townScene,token)
                    :townScene is null
                    ?await store.PrepareAssetsAsync(account,before,planned,token)
                    :await store.PrepareTownSceneGameplayChangeAsync(account,before,account.Selected!,planned,townScene,token);
                try{return new("LocalAssets",Prepared:new Prepared(sortLockWrite,account,before,planned,null,LocalAssetsStatus.Projected));}
                catch{sortLockWrite.Dispose();throw;}
            }
            if(command is LocalClient110ItemLockCommand itemLock)
            {
                if(LocalItemLockRules.IsSpecialLockTarget(account.Selected!,itemLock.List,itemLock.Slot))
                {
                    var (nextChar,unlockAt,immediate)=LocalItemLockRules.PlanSpecial(account,before,itemLock);
                    var specialLockWrite=townScene is null
                        ?await store.PrepareGameplayChangeAsync(account,before,nextChar,before,token)
                        :await store.PrepareTownSceneGameplayChangeAsync(account,before,nextChar,before,townScene,token);
                    try{return new("LocalAssets",Prepared:new ImportPrepared(specialLockWrite,account,before,nextChar,before,LocalAssetsStatus.Projected,unlockAt,immediate));}
                    catch{specialLockWrite.Dispose();throw;}
                }
                var (nextAssets,ordUnlockAt,ordImmediate)=LocalItemLockRules.PlanOrdinary(account,before,itemLock);
                var lockWrite=townScene is null
                    ?await store.PrepareAssetsAsync(account,before,nextAssets,token)
                    :await store.PrepareTownSceneGameplayChangeAsync(account,before,account.Selected!,nextAssets,townScene,token);
                try{return new("LocalAssets",Prepared:new Prepared(lockWrite,account,before,nextAssets,null,LocalAssetsStatus.Projected,ordUnlockAt,ordImmediate));}
                catch{lockWrite.Dispose();throw;}
            }
            if(command is LocalClient110ItemLockExpireCommand itemLockExpire)
            {
                var (nextChar,nextAssets,unlockedSlots)=LocalItemLockRules.PlanExpire(account,before,itemLockExpire.NowUnix);
                if(unlockedSlots.IsDefaultOrEmpty)
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var expireWrite=townScene is null
                    ?await store.PrepareGameplayChangeAsync(account,before,nextChar,nextAssets,token)
                    :await store.PrepareTownSceneGameplayChangeAsync(account,before,nextChar,nextAssets,townScene,token);
                try{return new("LocalAssets",Prepared:new ImportPrepared(expireWrite,account,before,nextChar,nextAssets,LocalAssetsStatus.Projected,unlockedItemSlots:unlockedSlots));}
                catch{expireWrite.Dispose();throw;}
            }
            if(command is LocalInventoryExpiryCommand expiry)
            {
                var next=templates is null?before:LocalInventoryExpiryRules.Plan(account,before,templates,DateTimeOffset.UtcNow,rentalCatalog,expiry.ValorTracesOnly);
                if(ReferenceEquals(next,before))return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var expiryCharacter=account.Selected! with {Weapon=next.Equipped,Worn=next.Worn};
                var expiryWrite=await store.PrepareInventoryChangeAsync(account,before,expiryCharacter,next,LocalInventoryAction.Expire,townScene,token);
                try{return new("LocalAssets",Prepared:new ImportPrepared(expiryWrite,account,before,expiryCharacter,next));}
                catch{expiryWrite.Dispose();throw;}
            }
            if(command is LocalSharedMaterialImportCommand)
            {
                if(account.Phase!=LocalEntryPhase.TownLoading
                    &&context.Snapshot.Get<LocalInitialTownArrival>()?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true)
                    return Result(LocalAssetsStatus.Rejected,"Shared material import belongs to initial town projection");
                var imported=LocalSharedMaterialRules.Import(account,before);
                if(ReferenceEquals(imported.Assets,before))return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var migration=await store.PrepareGameplayChangeAsync(account,before,imported.Character,imported.Assets,token);
                try{return new("LocalAssets",Prepared:new ImportPrepared(migration,account,before,imported.Character,imported.Assets));}
                catch{migration.Dispose();throw;}
            }
            if(command is LocalLegacyRuneImportCommand)
            {
                if(account.Phase!=LocalEntryPhase.TownLoading
                    &&context.Snapshot.Get<LocalInitialTownArrival>()?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true)
                    return Result(LocalAssetsStatus.Rejected,"Legacy rune import belongs to initial town projection");
                if(legacyRuneResolver is null)
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var imported=LocalLegacyRuneImportRules.Import(account,before,legacyRuneResolver,DateTimeOffset.UtcNow);
                if(ReferenceEquals(imported.Assets,before))
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var migration=await store.PrepareGameplayChangeAsync(account,before,imported.Character,imported.Assets,token);
                try
                {
                    LocalCommerceExecutor.ValidatePrepared(account,before,imported.Character,imported.Assets,
                        migration.ProposedAccount,migration.ProposedAssets);
                    var success=new CommandEffect("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,
                        migration.ProposedAccount,migration.ProposedAssets,Apply:true,ApplyAccount:true));
                    return new("LocalAssets",Prepared:new LocalDungeonPreparedEffect(migration,success,
                        Result(LocalAssetsStatus.PersistenceFailure,"LegacyRuneImportCommit")));
                }
                catch{migration.Dispose();throw;}
            }
            bool dungeonOwlCargo=townScene is null
                &&LocalDungeonOwlSummons.AuthorizedRoom(context.Snapshot,account,dungeon,before,nowUnixSeconds,cargoRequest) is not null;
            if(command is LocalClient110PermutationSortCommand permSort)
            {
                if(!(permSort.List is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation && dungeonOwlCargo)
                    &&!LocalAssetsRules.CanMove(account,dungeon,context.Snapshot.Get<LocalTownRecovery>(),townScene))
                    return Result(LocalAssetsStatus.Rejected,"Inventory sorting requires a ready town");
                if(permSort.List is 1 or 7 or 46)
                {
                    var character=LocalInventorySortRules.PlanClient110SpecialPermutation(account,before,permSort);
                    if(ReferenceEquals(character,account.Selected))
                        return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Sorted,account,before,Apply:true));
                    var specialWrite=townScene is null?await store.PrepareGameplayChangeAsync(account,before,character,before,token)
                        :await store.PrepareTownSceneGameplayChangeAsync(account,before,character,before,townScene,token);
                    try{return new("LocalAssets",Prepared:new ImportPrepared(specialWrite,account,before,character,before,LocalAssetsStatus.Sorted));}
                    catch{specialWrite.Dispose();throw;}
                }
                var sorted=LocalInventorySortRules.PlanClient110Permutation(account,before,permSort);
                if(ReferenceEquals(sorted,before))
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Sorted,account,before,Apply:true));
                var sorting=permSort.List==LocalWeiyangAssetRules.OddInventory
                    ?await store.PrepareWeiyangSortAsync(account,before,sorted,permSort,townScene,token)
                    :townScene is null?await store.PrepareAssetsAsync(account,before,sorted,token)
                    :await store.PrepareInventoryChangeAsync(account,before,account.Selected!,sorted,LocalInventoryAction.Sort,townScene,token);
                try{return new("LocalAssets",Prepared:new Prepared(sorting,account,before,sorted,null,LocalAssetsStatus.Sorted));}
                catch{sorting.Dispose();throw;}
            }
            if(command is LocalInventorySortCommand sort)
            {
                if(!(sort.List is 2 or 12 && dungeonOwlCargo)
                    &&!LocalAssetsRules.CanMove(account,dungeon,context.Snapshot.Get<LocalTownRecovery>(),townScene))
                    return Result(LocalAssetsStatus.Rejected,"Inventory sorting requires a ready town");
                if(sort.List is 1 or 7 or 46)
                {
                    var character=LocalInventorySortRules.PlanSpecial(account,before,sort,sortCatalog);
                    if(ReferenceEquals(character,account.Selected))
                        return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Sorted,account,before,Apply:true));
                    var specialWrite=townScene is null?await store.PrepareGameplayChangeAsync(account,before,character,before,token)
                        :await store.PrepareTownSceneGameplayChangeAsync(account,before,character,before,townScene,token);
                    try{return new("LocalAssets",Prepared:new ImportPrepared(specialWrite,account,before,character,before,LocalAssetsStatus.Sorted));}
                    catch{specialWrite.Dispose();throw;}
                }
                var sorted=LocalInventorySortRules.Plan(account,before,sort,sortCatalog);
                if(ReferenceEquals(sorted,before))
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Sorted,account,before,Apply:true));
                var sorting=townScene is null?await store.PrepareAssetsAsync(account,before,sorted,token)
                    :await store.PrepareInventoryChangeAsync(account,before,account.Selected!,sorted,LocalInventoryAction.Sort,townScene,token);
                try{return new("LocalAssets",Prepared:new Prepared(sorting,account,before,sorted,null,LocalAssetsStatus.Sorted));}
                catch{sorting.Dispose();throw;}
            }
            var request=((LocalAssetsMoveCommand)command).Move;
            if(!LocalAssetsRules.CanMoveEquipment(account,dungeon,request,context.Snapshot.Get<LocalTownRecovery>(),townScene,
                allowDungeonCargo:dungeonOwlCargo,settlement:context.Snapshot.Get<LocalDungeonSettlementState>()))
                return Result(LocalAssetsStatus.Rejected,"Moves require a ready town or ordinary bag/equipment movement in a loaded dungeon room");
            // This module's bounded immediate retransmission policy: same sequence,
            // exact body and unchanged post-commit revision only. New sequences are new moves.
            if(before.LastMove is {} receipt && receipt.Request.MatchesRequest(request) && receipt.Revision==before.Revision)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Replayed,account,before,receipt.Result,Apply:true));
            (LocalAssetsSnapshot Next,LocalAssetMoveResult Result) plan;
            try
            {
                plan=LocalAssetsRules.PlanContainerMove(account,before,request,
                    !LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>()),templates);
            }
            catch(InvalidDataException ex) when(ex.Message==LocalAssetsRules.MoveSnapshotMismatch
                &&request is {SourceList:0 or 1 or 2 or 3 or 7 or 12 or 46 or 47 or 48 or LocalItemRules.ExtendedPersonalCargoLocation,
                    DestinationList:0 or 1 or 2 or 3 or 7 or 12 or 46 or 47 or 48 or LocalItemRules.ExtendedPersonalCargoLocation})
            {
                // Rejected moves can have planned against the cached owner snapshot without
                // starting a write. Fence it before correcting either client endpoint.
                var current=newMove?await store.ReadAssetsAsync(account,before,token):before;
                LocalAssetsRules.Validate(current,account);
                if(newMove&&before.LastMove is not null&&LocalItemRules.SameAssets(before,current))
                    current=current with {LastMove=before.LastMove};
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Rejected,account,current,Apply:true,Reason:ex.Message)
                    {ReassertMoveSlots=true});
            }
            if(rentalCatalog is not null&&context.Snapshot.Get<LocalDungeonState>() is {Definition:{} definition} run
                &&run.Current(account)&&rentalCatalog.ExcludedDungeons.Contains(definition.Id)
                &&LocalItemRules.All(plan.Next).Any(i=>i.Location==3&&i.Template.RentalWeapon))
                throw new InvalidDataException("该副本不能穿戴租赁武器");
            var write=townScene is null?await store.PrepareAssetsAsync(account,before,plan.Next,token)
                :await store.PrepareInventoryChangeAsync(account,before,account.Selected!,plan.Next,LocalInventoryAction.Move,townScene,token);
            try{return new("LocalAssets",Prepared:new Prepared(write,account,before,plan.Next,plan.Result));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalAssetsStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalAssetsStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalAssetsStatus.Rejected,ex.Message);}
    }
    private sealed class ImportPrepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public ImportPrepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot planned,
            LocalAssetsStatus status=LocalAssetsStatus.Projected,long? itemUnlockAt=null,bool immediatelyUnlocked=false,ImmutableArray<(byte List,ushort Slot)> unlockedItemSlots=default)
        {
            _write=write;var assets=write.ProposedAssets;var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,character,assets);
            if(!LocalAssetsRules.MatchesMaterialization(before,planned,assets)||!LocalAssetsRules.SameAccountFacts(expected,write.ProposedAccount))
                throw new InvalidDataException("Prepared gameplay asset change differs from its complete source facts");
            LocalAssetsRules.Validate(assets,write.ProposedAccount);
            Success=new("LocalAssets",new LocalAssetsOutcome(status,write.ProposedAccount,assets,Apply:true,ApplyAccount:true)
            {
                ItemUnlockAt=itemUnlockAt,
                ItemImmediatelyUnlocked=immediatelyUnlocked,
                UnlockedItemSlots=unlockedItemSlots.IsDefault?[]:unlockedItemSlots
            });
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,account,before,Reason:"ImportCommit"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;
        private readonly CommandEffect _failure;
        private int _disposed;
        public CommandEffect Success { get; }
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot before,LocalAssetsSnapshot assets,
            LocalAssetsSnapshot planned,LocalAssetMoveResult? move,LocalAssetsStatus status=LocalAssetsStatus.Moved,
            long? itemUnlockAt=null,bool immediatelyUnlocked=false)
        {
            _write=write;
            // Read and validate every proposed value before the owner may COMMIT.
            var proposedAccount=write.ProposedAccount;var proposedAssets=write.ProposedAssets;
            var expected=LocalAssetsRules.ProposedGameplayAccount(before,assets,before.Selected!,proposedAssets);
            LocalAssetsRules.Validate(proposedAssets,proposedAccount);
            if(!LocalAssetsRules.SameAccountFacts(proposedAccount,expected)
                || !proposedAssets.Current(expected) || !LocalAssetsRules.MatchesMaterialization(assets,planned,proposedAssets))
                throw new InvalidDataException("Prepared assets differ from the authorized complete container move");
            Success=new("LocalAssets",new LocalAssetsOutcome(status,proposedAccount,proposedAssets,move,true,true)
            {
                ItemUnlockAt=itemUnlockAt,
                ItemImmediatelyUnlocked=immediatelyUnlocked
            });
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,before,assets,Reason:"Commit"));
        }
        public CommandEffect? Commit()
        {try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
