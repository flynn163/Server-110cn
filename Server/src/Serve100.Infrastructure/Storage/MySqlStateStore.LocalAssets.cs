using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalAssetsStore, ILocalMedalGemStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
    {
        if(next.AccountCargoGold!=before.AccountCargoGold||next.Gold!=before.Gold||next.Coin!=before.Coin||next.Cera!=before.Cera||next.Mileage!=before.Mileage||next.Summer2021!=before.Summer2021||!LocalBackgroundRules.Same(next.Backgrounds,before.Backgrounds)||next.Receipts!=before.Receipts||!LocalItemRules.SameCashPurchases(before,next)
            ||!LocalOculusGuideBindingRules.Same(before,next))
            throw new InvalidDataException("Inventory move cannot change a wallet or receipt");
        if(next.PersonalCargoCapacity!=before.PersonalCargoCapacity || next.ExtendedPersonalCargoCapacity!=before.ExtendedPersonalCargoCapacity || next.AccountCargoCapacity!=before.AccountCargoCapacity || next.BagExpansion!=before.BagExpansion)
            throw new InvalidDataException("Inventory move must preserve container capacity");
        if(next.LastMove is {} movement&&LocalWeiyangMoveRules.Handles(movement.Request))
        {
            var plan=new LocalWeiyangMovePlan(movement.Request,next,movement.Result);
            LocalWeiyangMoveRules.Validate(expected,before,plan);
            return PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,weiyangMove:plan);
        }
        if(!LocalAssetsRules.ConservesMoveQuantities(expected,before,next,_weaponTemplates))throw new InvalidDataException("Inventory move must conserve every frozen asset quantity");
        var action=next.LastMove is null?LocalInventoryAction.Sort:LocalInventoryAction.Move;
        var character=expected.Selected! with {Weapon=next.Equipped};
        return PrepareGameplayChangeCore(expected,before,character,next,null,token,
            inventoryAction:action,pickupScope:OrdinaryMoveScope(expected,before,character,next));
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalInventoryAction action,
        LocalChannelTownScene? scene,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,townScene:scene,inventoryAction:action,
            pickupScope:action is LocalInventoryAction.Move or LocalInventoryAction.Sort
                ?OrdinaryMoveScope(expected,before,character,next,scene is not null):ScopedAssetRead.Full);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110WorkshopAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalClient110WorkshopPlan plan, CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,
            townScene:plan.TownScene,workshop110:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAncientHeroLuckyBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,luckyBox:plan,luckyBoxTowns:towns,contractGrant:plan.ContractGrant,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petCare:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalPetGrowthPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petGrowth:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetRenameAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetRenamePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,rename:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetEnchantAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetEnchantPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petEnchant:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetHatchAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetHatchPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,before,null,token,hatch:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetEvolutionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetEvolutionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petEvolution:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAutomaticRepairPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,automaticRepair:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareHpMpRecoveryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalHpMpRecoveryPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,hpMpRecovery:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSevenBuffAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalSevenBuffPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,sevenBuff:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDyePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,dye:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRuneSynthesisAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalRuneSynthesisPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,runeSynthesis:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRuneReconfigurationAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalRuneReconfigurationPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,runeReconfiguration:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,skillMaterial:plan,skillMaterialTemplates:templates);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalEquipmentMaterialConsumePlan plan,ILocalItemTemplates templates,ILocalCommerceCatalog catalog,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,equipmentMaterial:plan,equipmentMaterialTemplates:templates,equipmentMaterialCatalog:catalog);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalCycleAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCrystalCyclePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,crystalCycle:plan,crystalCycleTemplates:templates);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token,
            deathScope:DeathReadScope.Full);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEpicBookMutationAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEpicBookMutationProof proof,CancellationToken token,LocalChannelTownScene? scene=null)
        =>PrepareGameplayChangeCore(expected,before,proof.Character,proof.Assets,null,token,epicBookMutation:proof,townScene:scene,
            inventoryAction:proof.InventoryAction);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEpicBookSelectionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalEpicBookSelection selection,
        ILocalCommerceCatalog catalog,LocalChannelTownScene? scene,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,epicBook:selection,epicBookCatalog:catalog,townScene:scene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCargoTransportAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCargoTransportPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,cargoTransport:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof proof,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token,contractGrant:proof);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCloneMoveAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,before,null,token,cloneMove:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareNpcPurchaseAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalNpcTradeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,next,null,token,npcPurchase:proof,npcCatalog:catalog);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSeriaExchangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,seriaPurchase:proof,seriaCatalog:catalog);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareFreeCashPurchaseAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalCashFreePurchaseProof proof,
        ILocalCommerceCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,freePurchase:proof,freeCatalog:catalog,freeTemplates:templates);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token)
        =>PrepareAccountCargoGoldAsync(expected,before,next,command,catalog,token,null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,accountCargoGold:command,accountCargoCatalog:catalog,townScene:townScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token)
        =>PrepareAccountCargoUpgradeAsync(expected,before,next,open,catalog,token,null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,accountCargoOpen:open,accountCargoCatalog:catalog,townScene:townScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token)
        =>PrepareEquipmentRepairAsync(expected,before,next,catalog,token,null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,repairCatalog:catalog,townScene:townScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareEquipmentCraftAsync(expected,before,next,catalog,templates,token,null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,craftCatalog:catalog,craftTemplates:templates,townScene:townScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCollectBoxAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCollectBoxPlan plan,ILocalCollectBoxes boxes,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,collection:plan,collectionCatalog:boxes,townScene:plan.Scene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCrystalSelectionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,crystalSelection:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareContainerCouponAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalContainerCouponPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,containerCoupon:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCargoStageGiftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCargoStageGiftPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,cargoStageGift:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareQualityBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalQualityBoxPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,qualityBox:plan,townScene:plan.TownScene);
    private Client110ExchangePaymentItemCatalog? _exchangePaymentItemCatalog;
    internal void SetClient110ExchangePaymentItemCatalog(Client110ExchangePaymentItemCatalog? catalog)
        => _exchangePaymentItemCatalog = catalog;

    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalClient110GrowthPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,client110Growth:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ExchangePaymentItemAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,Client110ExchangePaymentItemPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,client110ExchangePaymentItem:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarAbilityChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarAbility:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSkillStyleCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ILocalSkillCatalog skills,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,skillStyle:purchase,premiumCatalog:catalog,
            freeTemplates:templates,premiumAvatars:avatars,skillCatalog:skills);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDurabilityAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEquipmentDurabilityPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,durability:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,compound:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAbsoluteAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,absoluteCompound:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareUniqueAvatarAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,uniqueAvatar:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDrillAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDrillPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,drill:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblem:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentEmblemPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,equipmentEmblem:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentSocketAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentSocketPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,equipmentSocket:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMedalGemEquipAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalMedalGemEquipPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,medalGem:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCardUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCardUpgradePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,cardUpgrade:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemUpgradePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblemUpgrade:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarConversionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarConversionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,conversion:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblemCompound:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarDisassembly:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAuraSkinAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraSkinPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,auraSkin:plan,townScene:plan.TownScene);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,tutorial:plan);
    private async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeCore(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalPlayerMailPlan? playerMail,CancellationToken token,LocalCommunicatorPlan? communicator=null,
        ILocalCommerceCatalog? repairCatalog=null,ILocalEquipmentCraftCatalog? craftCatalog=null,ILocalItemTemplates? craftTemplates=null,LocalAvatarDyePlan? dye=null,LocalRuneReconfigurationPlan? runeReconfiguration=null,LocalRuneSynthesisPlan? runeSynthesis=null,
        LocalCashFreePurchaseProof? freePurchase=null,ILocalCommerceCatalog? freeCatalog=null,ILocalItemTemplates? freeTemplates=null,LocalPetHatchPlan? hatch=null,LocalCharacterRenameGrantPlan? characterRename=null,LocalPetCarePlan? petCare=null,LocalPetGrowthPlan? petGrowth=null,LocalPetRenamePlan? rename=null,LocalPetEnchantPlan? petEnchant=null,
        LocalPremiumPurchase? premium=null,ILocalCommerceCatalog? premiumCatalog=null,ILocalCashAvatarCatalog? premiumAvatars=null,
        LocalBattlePassPlan? battlePass=null,ILocalItemTemplates? battlePassTemplates=null,
        LocalBattlePassExperienceItemPlan? battlePassExperienceItem=null,LocalBattlePassMissionPlan? battlePassMission=null,LocalBattlePassCombatProof? battlePassCombat=null,LocalSkillMaterialConsumePlan? skillMaterial=null,ILocalItemTemplates? skillMaterialTemplates=null,
        LocalEquipmentMaterialConsumePlan? equipmentMaterial=null,ILocalItemTemplates? equipmentMaterialTemplates=null,ILocalCommerceCatalog? equipmentMaterialCatalog=null,
        LocalCrystalCyclePlan? crystalCycle=null,ILocalItemTemplates? crystalCycleTemplates=null,
        LocalAncientHeroLuckyBoxPlan? luckyBox=null,ILocalTownRoutes? luckyBoxTowns=null,bool? accountCargoOpen=null,ILocalCommerceCatalog? accountCargoCatalog=null,
        ILocalSkillCatalog? skillCatalog=null,LocalSkillMasterExpiry? skillMasterExpiry=null,LocalAutomaticAwakeningRecovery? awakeningRecovery=null,
        LocalAutomaticRepairPlan? automaticRepair=null,LocalSevenBuffPlan? sevenBuff=null,LocalHpMpRecoveryPlan? hpMpRecovery=null,
        LocalCollectBoxPlan? collection=null,ILocalCollectBoxes? collectionCatalog=null,LocalCrystalSelectionPlan? crystalSelection=null,LocalEquipmentDurabilityPlan? durability=null,LocalSkillStylePurchase? skillStyle=null,LocalTeleportPlan? teleport=null,LocalAvatarAbilityChangePlan? avatarAbility=null,
        LocalAvatarCompoundPlan? compound=null,LocalAbsoluteAvatarPlan? absoluteCompound=null,LocalUniqueAvatarPlan? uniqueAvatar=null,
        LocalAvatarDrillPlan? drill=null,LocalAvatarConversionPlan? conversion=null,LocalAvatarDisassemblyPlan? avatarDisassembly=null,LocalEmblemCompoundPlan? emblemCompound=null,LocalAuraSkinPlan? auraSkin=null,
        LocalQualityBoxPlan? qualityBox=null,LocalClient110GrowthPlan? client110Growth=null,Client110ExchangePaymentItemPlan? client110ExchangePaymentItem=null,LocalContainerCouponPlan? containerCoupon=null,LocalCargoStageGiftPlan? cargoStageGift=null,LocalSeriaExchangeProof? seriaPurchase=null,ILocalCommerceCatalog? seriaCatalog=null,LocalNpcTradeProof? npcPurchase=null,ILocalCommerceCatalog? npcCatalog=null,LocalAvatarCloneMovePlan? cloneMove=null,LocalAccountCargoGoldCommand? accountCargoGold=null,
        LocalEmblemPlan? emblem=null,LocalEquipmentEmblemPlan? equipmentEmblem=null,LocalEquipmentSocketPlan? equipmentSocket=null,LocalEmblemUpgradePlan? emblemUpgrade=null,
        LocalContractGrantProof? contractGrant=null,LocalTutorialCompletionPlan? tutorial=null,LocalMileageItemPlan? mileageItem=null,LocalMidsummer2021Plan? midsummer=null,LocalDamageFontPlan? damageFont=null,LocalEpicDesignPlan? epicDesign=null,LocalClient110WorkshopPlan? workshop110=null,LocalAuraEmblemMovePlan? auraEmblemMove=null,LocalBackgroundUnlockPlan? backgroundUnlock=null,
        MySqlWriteTransaction? sharedWrite=null,LocalWeiyangMovePlan? weiyangMove=null,Action<LocalAccountSnapshot,LocalAssetsSnapshot>? weiyangProof=null,
        ScopedAssetRead pickupScope=default,DeathReadScope deathScope=DeathReadScope.Full,
        LocalCargoTransportPlan? cargoTransport=null,LocalAuctionPlan? auction=null,ILocalAuctionPolicy? auctionPolicy=null,LocalGuildCreatePlan? guildCreate=null,
        LocalPetEvolutionPlan? petEvolution=null,
        GmGrantProof? gmGrant=null,LocalWeaponRentalPlan? rental=null,
        ILocalWeaponRentalCatalog? rentalCatalog=null,LocalDungeonState? rentalClear=null,LocalChannelTownScene? townScene=null,LocalExpertJobPlan? expertJob=null,
        LocalAdventurePurchasePlan? adventurePurchase=null,LocalAdventurePurchaseRules? adventurePurchaseRules=null,LocalAradMutation? arad=null,
        LocalAccountStoryPlan? accountStory=null,LocalAccountQuestCompletionPlan? accountQuest=null,LocalAccountQuestSyncPlan? accountQuestSync=null,LocalEpicBookSelection? epicBook=null,ILocalCommerceCatalog? epicBookCatalog=null,LocalCardUpgradePlan? cardUpgrade=null,
        LocalInventoryAction? inventoryAction=null,LocalMedalGemEquipPlan? medalGem=null,
        LocalClient110AccountFlagPlan? accountFlag=null,Client110AccountFlagCatalog? accountFlagCatalog=null,
        bool allowAccountCargoUpgrade=false,bool allowBattlePassUpdate=false,LocalEpicBookMutationProof? epicBookMutation=null)
    {
        try
        {
        LocalAssetsRules.Validate(before,expected);
        if(accountStory is not null)LocalAccountStoryRules.ValidatePlan(expected,before,accountStory);
        if(accountQuest is not null)LocalAccountQuestRules.ValidateCompletionPlan(expected,before,accountQuest);
        if(accountQuestSync is not null)LocalAccountQuestRules.ValidateSyncPlan(expected,before,accountQuestSync);
        if(epicBook is not null)LocalEpicBookRules.Verify(expected,before,nextCharacter,next,epicBook,epicBookCatalog!);
        if(epicBookMutation is not null)
        {
            if(epicBook is not null||!ReferenceEquals(next,epicBookMutation.Assets)||!ReferenceEquals(nextCharacter,epicBookMutation.Character))
                throw new InvalidDataException("Epic book mutation must be an exclusive source-bound plan");
            epicBookMutation.Verify(expected,before);
        }
        arad?.Validate(expected,before);
        gmGrant?.Validate(expected,before,nextCharacter,next);
        if(adventurePurchase is not null)adventurePurchaseRules!.Validate(expected,before,adventurePurchase);
        if(accountFlag is not null)LocalClient110AccountFlagRules.ValidatePlan(expected,before,accountFlag,accountFlagCatalog!);
        if(rentalClear is not null)LocalDungeonRentalRewardRules.Validate(expected,before,next,rentalClear,rentalCatalog!);
        if(rental is not null)LocalWeaponRentalRules.ValidatePlan(expected,before,rental,rentalCatalog!);
        if(auction is null)LocalAuctionRules.RequireUnchanged(expected.Selected!.Gameplay,nextCharacter.Gameplay);
        if(guildCreate is not null)
        {
            LocalGuildRules.Validate(expected,before,guildCreate);
            if(!LocalItemRules.SameAssets(next,guildCreate.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with{Selected=nextCharacter},expected with{Selected=guildCreate.Character}))
                throw new InvalidDataException("Guild creation writer differs from its complete frozen plan");
        }
        if(auction is not null)
        {
            LocalAuctionRules.ValidatePlan(expected,before,auction,auctionPolicy??throw new InvalidDataException("Auction policy is absent"));
            if(!LocalItemRules.SameAssets(next,auction.Assets)||!LocalAuctionRules.SamePlannedCharacter(nextCharacter,auction.Character))
                throw new InvalidDataException("Auction writer differs from its exact frozen plan");
        }
        var cargoRecipient=cargoTransport?.Recipient;
        if(cargoTransport is not null)
        {
            LocalCargoTransportRules.ValidatePlan(expected,before,cargoTransport);
            if(!LocalItemRules.SameAssets(next,cargoTransport.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=cargoTransport.Character}))
                throw new InvalidDataException("Cargo transport writer differs from its complete frozen proof");
        }
        if(weiyangMove is not null)LocalWeiyangMoveRules.Validate(expected,before,weiyangMove);
        townScene?.RequireTown(expected);
        weiyangProof?.Invoke(expected,before);
        if(backgroundUnlock is not null)
        {
            LocalBackgroundRules.ValidatePlan(expected,before,backgroundUnlock);
            if(!LocalItemRules.SameAssets(next,backgroundUnlock.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with{Selected=nextCharacter},expected with{Selected=backgroundUnlock.Character}))
                throw new InvalidDataException("Background writer differs from its complete frozen unlock proof");
        }
        if(!LocalBackgroundRules.Same(next.Backgrounds,before.Backgrounds)&&backgroundUnlock is null)
            throw new InvalidDataException("Background account directory requires its exact token debit proof");
        if(auraEmblemMove is not null)
        {
            LocalAuraEmblemMoveRules.ValidatePlan(expected,before,auraEmblemMove);
            if(!LocalItemRules.SameAssets(next,auraEmblemMove.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=auraEmblemMove.Character}))
                throw new InvalidDataException("Aura transfer writer differs from its complete frozen proof");
        }
        if(workshop110 is not null)LocalClient110RecipeEnchantExecutor.ValidatePlan(expected,before,workshop110);
        if(epicDesign is not null)
        {
            LocalEpicDesignRules.ValidatePlan(expected,before,epicDesign);
            if(!LocalItemRules.SameAssets(next,epicDesign.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=epicDesign.Character}))
                throw new InvalidDataException("Epic-design writer differs from its complete frozen proof");
        }
        if(damageFont is not null)
        {
            LocalDamageFontRules.ValidatePlan(expected,before,damageFont);
            if(!LocalItemRules.SameAssets(next,damageFont.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=damageFont.Character}))
                throw new InvalidDataException("Damage-font writer differs from its frozen character and asset proof");
        }
        if(mileageItem is not null)
        {
            LocalMileageItemRules.ValidatePlan(expected,before,mileageItem);
            if(!LocalItemRules.SameAssets(next,mileageItem.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=mileageItem.Character}))
                throw new InvalidDataException("Mileage writer differs from its complete frozen plan");
        }
        if(midsummer is not null)
        {
            LocalMidsummer2021Rules.ValidatePlan(expected,before,midsummer);
            if(!LocalItemRules.SameAssets(next,midsummer.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=midsummer.Character}))
                throw new InvalidDataException("Midsummer writer differs from its complete frozen plan");
        }
        if(LocalMidsummer2021Rules.HasNewStage2023Receipt(before,next)
            &&midsummer?.Catalog.Get().IsClient110Stage2023!=true)
            throw new InvalidDataException("2023 summer stage receipt requires the matched transaction");
        if(next.Summer2021!=before.Summer2021&&midsummer is null)
            throw new InvalidDataException("Midsummer account state requires its exact draw or claim proof");
        if(next.Mileage!=before.Mileage&&mileageItem is null&&premium is null&&skillStyle is null)
            throw new InvalidDataException("Mileage wallet changes require the exact item or checkout proof");
        if(tutorial is not null)LocalTutorialRules.Validate(expected,before,tutorial);
        else if(nextCharacter.Gameplay.Tutorial!=expected.Selected!.Gameplay.Tutorial)
            throw new InvalidDataException("Tutorial progress requires its dedicated durable proof");
        if(cloneMove is not null)
        {
            LocalAvatarCloneMoveRules.ValidatePlan(expected,before,cloneMove);
            if(!LocalAssetsRules.SameAccountFacts(expected with {Selected=cloneMove.Character},expected with {Selected=nextCharacter})
                ||!LocalItemRules.SameAssets(before,next))throw new InvalidDataException("Clone move storage proof differs from the complete proposed change");
        }
        if(collection is not null)LocalCollectBoxRules.ValidatePlan(expected,before,collection,collectionCatalog!);
        if(crystalSelection is not null)LocalCrystalContractRules.ValidatePlan(expected,before,crystalSelection);
        if(next.Owner!=before.Owner||next.Epoch!=before.Epoch||next.CharacterId!=before.CharacterId||nextCharacter.Id!=before.CharacterId)
            throw new InvalidDataException("Gameplay plan changes the owner identity");
        if(accountCargoGold is not null)LocalAccountCargoGoldRules.Validate(expected,before,next,accountCargoGold,accountCargoCatalog!);
        if(accountCargoOpen is {} opening)LocalAccountCargoUpgradeRules.Validate(expected,before,next,opening,accountCargoCatalog!);
        if(luckyBox is not null)LocalAncientHeroLuckyBoxRules.ValidatePlan(expected,before,luckyBox,luckyBoxTowns!);
        if(skillMaterial is not null)LocalSkillMaterialConsumeRules.ValidatePlan(expected,before,skillMaterial,skillMaterialTemplates!);
        if(equipmentMaterial is not null)LocalEquipmentMaterialConsumeRules.ValidatePlan(expected,before,equipmentMaterial,equipmentMaterialTemplates!,equipmentMaterialCatalog!);
        if(crystalCycle is not null)LocalCrystalCycleRules.ValidatePlan(expected,before,crystalCycle,crystalCycleTemplates!);
        if(communicator is not null)LocalCommunicatorRules.ValidatePlan(expected,before,communicator);
        if(automaticRepair is not null)LocalAutomaticRepairRules.ValidatePlan(expected,before,automaticRepair);
        if(sevenBuff is not null)LocalSevenBuffRules.ValidatePlan(expected,before,sevenBuff);
        if(hpMpRecovery is not null)LocalHpMpRecoveryRules.ValidatePlan(expected,before,hpMpRecovery);
        if(containerCoupon is not null)LocalContainerCouponRules.ValidatePlan(expected,before,containerCoupon);
        if(cargoStageGift is not null)LocalCargoStageGiftRules.ValidatePlan(expected,before,cargoStageGift);
        if(qualityBox is not null)LocalQualityBoxRules.ValidatePlan(expected,before,qualityBox);
        if(client110Growth is not null)LocalClient110GrowthRules.ValidatePlan(expected,before,client110Growth);
        if(client110ExchangePaymentItem is not null)
        {
            if(_exchangePaymentItemCatalog is not {} exchangeCatalog)throw new InvalidDataException("Exchange payment item catalog is unavailable");
            Client110ExchangePaymentItemRules.ValidatePlan(expected,before,client110ExchangePaymentItem,exchangeCatalog);
        }
        if(teleport is not null)LocalTeleportRules.Validate(expected,before,teleport);
        if(avatarAbility is not null)LocalAvatarAbilityChangeRules.ValidatePlan(expected,before,avatarAbility);
        if(durability is not null)LocalEquipmentDurabilityRules.ValidatePlan(expected,before,durability);
        if(auraSkin is not null)LocalAuraSkinRules.ValidatePlan(expected,before,auraSkin);
        if(dye is not null)LocalAvatarDyeRules.ValidatePlan(expected,before,dye);
        if(runeReconfiguration is not null)LocalRuneReconfigurationRules.ValidatePlan(expected,before,runeReconfiguration);
        if(runeSynthesis is not null)LocalRuneSynthesisRules.ValidatePlan(expected,before,runeSynthesis);
        if(hatch is not null)LocalPetHatchRules.ValidatePlan(expected,before,hatch);
        if(petEvolution is not null)LocalPetEvolutionRules.ValidatePlan(expected,before,petEvolution);
        if(characterRename is not null)LocalCharacterRenameRules.ValidatePlan(expected,before,characterRename);
        if(petCare is not null)LocalPetCareRules.ValidatePlan(expected,before,petCare);
        if(petGrowth is not null)LocalPetGrowthRules.ValidatePlan(expected,before,petGrowth);
        if(rename is not null)LocalPetRenameRules.ValidatePlan(expected,before,rename);
        if(petEnchant is not null)LocalPetEnchantRules.ValidatePlan(expected,before,petEnchant);
        if(expertJob is not null)LocalExpertJobOperations.ValidatePlan(expected,before,expertJob);
        if(premium is not null)LocalPremiumRules.ValidatePlan(expected,before,nextCharacter,next,premium,premiumCatalog??throw new InvalidDataException("Premium catalog is absent"),premiumAvatars,freeTemplates);
        if(skillMasterExpiry is not null)LocalSkillMasterRules.ValidatePlan(expected,nextCharacter,skillMasterExpiry,skillCatalog!);
        if(awakeningRecovery is not null)LocalAutomaticAwakeningRules.ValidatePlan(expected,nextCharacter,awakeningRecovery,skillCatalog!);
        if(compound is not null)LocalAvatarCompoundRules.ValidatePlan(expected,before,compound);
        if(absoluteCompound is not null)LocalAbsoluteAvatarRules.ValidatePlan(expected,before,absoluteCompound);
        if(uniqueAvatar is not null)LocalUniqueAvatarRules.ValidatePlan(expected,before,uniqueAvatar);
        if(drill is not null)LocalAvatarDrillRules.ValidatePlan(expected,before,drill);
        if(emblem is not null)LocalEmblemRules.ValidatePlan(expected,before,emblem);
        if(equipmentEmblem is not null)LocalEquipmentEmblemRules.ValidatePlan(expected,before,equipmentEmblem);
        if(equipmentSocket is not null)LocalEquipmentSocketRules.ValidatePlan(expected,before,equipmentSocket);
        if(medalGem is not null)LocalMedalGemRules.ValidatePlan(expected,before,medalGem);
        if(cardUpgrade is not null)LocalCardUpgradeRules.ValidatePlan(expected,before,cardUpgrade);
        if(emblemUpgrade is not null)LocalEmblemUpgradeRules.ValidatePlan(expected,before,emblemUpgrade);
        if(conversion is not null)LocalAvatarConversionRules.ValidatePlan(expected,before,conversion);
        if(avatarDisassembly is not null)LocalAvatarDisassemblyRules.ValidatePlan(expected,before,avatarDisassembly);
        if(emblemCompound is not null)LocalEmblemCompoundRules.ValidatePlan(expected,before,emblemCompound);
        if(skillStyle is not null)LocalSkillStyles.ValidatePurchase(expected,before,nextCharacter,next,skillStyle,premiumCatalog!,freeTemplates!,premiumAvatars,skillCatalog!);
        var verifiedCharacter=communicator is null?nextCharacter:LocalCommunicatorRules.RestoreOrigin(nextCharacter,expected.Selected!);
        if(crystalSelection is not null)verifiedCharacter=LocalCrystalContractRules.RestoreSelection(verifiedCharacter,expected.Selected!);
        if(dye is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(runeReconfiguration is not null||runeSynthesis is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(cloneMove is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(hatch is not null)verifiedCharacter=LocalPetHatchRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(petEvolution is not null)verifiedCharacter=LocalPetEvolutionRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(skillMasterExpiry is not null||awakeningRecovery is not null)verifiedCharacter=verifiedCharacter with {Gameplay=expected.Selected!.Gameplay};
        if(automaticRepair is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(sevenBuff is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(teleport is not null)verifiedCharacter=LocalTeleportRules.RestoreOrigin(nextCharacter,expected.Selected!);
        if(avatarAbility is not null)verifiedCharacter=LocalAvatarAbilityChangeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(characterRename is not null)verifiedCharacter=LocalCharacterRenameRules.Restore(verifiedCharacter,expected.Selected!);
        if(guildCreate is not null)verifiedCharacter=verifiedCharacter with{Gameplay=verifiedCharacter.Gameplay with{Guild=expected.Selected!.Gameplay.Guild}};
        if(petCare is not null)verifiedCharacter=LocalPetCareRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(petGrowth is not null)verifiedCharacter=LocalPetGrowthRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(rename is not null)verifiedCharacter=LocalPetRenameRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(petEnchant is not null)verifiedCharacter=LocalPetEnchantRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(battlePass is not null)LocalBattlePassRules.ValidatePlan(expected,before,battlePass,battlePassTemplates!);
        if(battlePassExperienceItem is not null)
        {
            if(_battlePassDefinition is null||battlePassExperienceItem.Season!=_battlePassDefinition)
                throw new InvalidDataException("Battle Pass experience proof differs from the active frozen season");
            _battlePassDefinition.Schedule.RequireActive(_battlePassClock());
            LocalBattlePassExperienceItemRules.ValidatePlan(expected,before,battlePassExperienceItem);
            if(!LocalItemRules.SameAssets(next,battlePassExperienceItem.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=battlePassExperienceItem.Character}))
                throw new InvalidDataException("Battle Pass experience writer differs from its complete frozen plan");
        }
        if(battlePassMission is not null)LocalBattlePassMissionRules.ValidatePlan(expected,before,battlePassMission);
        if(auraSkin is not null)verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with
            {AuraSkinUnlocked=expected.Selected!.Gameplay.AuraSkinUnlocked,PetSkinUnlocked=expected.Selected.Gameplay.PetSkinUnlocked}};
        if(damageFont is not null)verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with {DamageFonts=expected.Selected!.Gameplay.DamageFonts}};
        if(skillStyle is not null)verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with {SkillStyles=expected.Selected!.Gameplay.SkillStyles}};
        if(tutorial is not null)verifiedCharacter=LocalTutorialRules.Restore(verifiedCharacter,expected.Selected!);
        if(cargoTransport is not null)verifiedCharacter=LocalCargoTransportRules.RestoreUsage(expected.Selected!,verifiedCharacter);
        var verifiedAssets=skillStyle is null&&premium is null&&battlePass is null&&battlePassMission is null&&battlePassExperienceItem is null&&!allowBattlePassUpdate?next:next with {Premium=before.Premium};
        if(mileageItem is not null||premium is not null||skillStyle is not null)verifiedAssets=verifiedAssets with {Mileage=before.Mileage};
        if(premium is not null||skillStyle is not null)verifiedAssets=verifiedAssets with {CashPurchases=before.CashPurchases};
        if(midsummer is not null)verifiedAssets=verifiedAssets with {Summer2021=before.Summer2021};
        if(backgroundUnlock is not null)verifiedAssets=verifiedAssets with {Backgrounds=before.Backgrounds};
        if(epicBook is not null||epicBookMutation is not null)verifiedAssets=verifiedAssets with {EpicPieces=before.EpicPieces};
        if(rental is not null||rentalClear is not null)verifiedAssets=verifiedAssets with {RentalPoints=before.RentalPoints};
        if(luckyBox is not null)verifiedAssets=verifiedAssets with {TreasureGauge=before.TreasureGauge};
        if(automaticRepair is not null)verifiedAssets=LocalAutomaticRepairRules.RestoreTargets(before,verifiedAssets,automaticRepair);
        if(containerCoupon is not null)verifiedAssets=LocalContainerCouponRules.RestoreCapacity(before,verifiedAssets);
        if(cargoStageGift is not null)verifiedAssets=verifiedAssets with {PersonalCargoCapacity=before.PersonalCargoCapacity};
        if(qualityBox is not null)verifiedAssets=LocalQualityBoxRules.RestoreTarget(before,verifiedAssets,qualityBox);
        if(epicDesign is not null)verifiedAssets=LocalEpicDesignRules.RestoreTarget(before,verifiedAssets,epicDesign);
        if(workshop110 is not null)verifiedAssets=LocalClient110RecipeEnchantExecutor.RestoreEnchantTarget(before,verifiedAssets,workshop110);
        if(durability is not null)verifiedAssets=LocalEquipmentDurabilityRules.RestoreTarget(before,verifiedAssets,durability);
        if(accountCargoGold is not null)verifiedAssets=verifiedAssets with {AccountCargoGold=before.AccountCargoGold};
        if(accountCargoOpen is not null||allowAccountCargoUpgrade)verifiedAssets=verifiedAssets with {AccountCargoCapacity=before.AccountCargoCapacity};
        if(compound is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(absoluteCompound is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(uniqueAvatar is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(drill is not null)verifiedCharacter=LocalAvatarDrillRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(conversion is not null)verifiedCharacter=LocalAvatarConversionRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(auraEmblemMove is not null)verifiedCharacter=LocalAuraEmblemMoveRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(avatarDisassembly is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(uniqueAvatar is not null)verifiedAssets=verifiedAssets with {UniqueAvatarGauge=before.UniqueAvatarGauge};
        if(weiyangMove is not null||weiyangProof is not null||playerMail is not null)verifiedAssets=LocalWeiyangAssetRules.Restore(before,verifiedAssets);
        if(auction is not null||collection is not null||client110Growth is not null||client110ExchangePaymentItem is not null||accountFlag is not null){verifiedCharacter=expected.Selected!;verifiedAssets=before;}
        ImmutableHashSet<Guid>? socketedItems=null;
        if(equipmentEmblem is not null)socketedItems=LocalEquipmentEmblemRules.SocketedItems(equipmentEmblem);
        if(equipmentSocket is not null)socketedItems=(socketedItems??ImmutableHashSet<Guid>.Empty).Union(LocalEquipmentSocketRules.SocketedItems(equipmentSocket));
        if(emblemUpgrade is not null)socketedItems=(socketedItems??ImmutableHashSet<Guid>.Empty).Union(LocalEmblemUpgradeRules.SocketedItems(emblemUpgrade));
        if(medalGem is not null)socketedItems=(socketedItems??ImmutableHashSet<Guid>.Empty).Add(medalGem.MedalInstanceId);
        if(expertJob is not null)verifiedAssets=LocalExpertJobOperations.RestoreEnchant(before,expertJob);
        if(cardUpgrade is not null)verifiedAssets=cardUpgrade.Debited;
        // The frozen offline GM proof recomputes and compares the complete plan above and under the
        // transaction lock. Normalize only its dedicated changes for ordinary gameplay validation.
        if(gmGrant is { OnlineOwner:null, Maintenance.Kind:LocalGmMaintenanceKind.EditItem })
        {
            if(gmGrant.Maintenance.ItemEdit?.Action=="Craft")
                verifiedAssets=verifiedAssets with {Items=before.Items,Weapons=before.Weapons};
            if(gmGrant.Maintenance.ItemEdit?.Action=="Satiety")
                verifiedCharacter=LocalPetCareRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        }
        var luckyBoxBeads=luckyBox is null?null:LocalAncientHeroLuckyBoxRules.UpgradedBeadProducts(luckyBox);
        LocalAssetsRules.ValidateGameplayPlan(expected,before,verifiedCharacter,verifiedAssets,repairCatalog,craftCatalog,craftTemplates,freePurchase,freeCatalog,freeTemplates,seriaPurchase,seriaCatalog,npcPurchase,npcCatalog,
            emblem is null?null:LocalEmblemRules.SocketedAvatars(emblem),socketedItems,contractGrant,rental is not null,expertJobOperation:expertJob is not null||luckyBoxBeads is not null,
            expertJobBeads:expertJob is not null?LocalExpertJobOperations.BeadProducts(before,expertJob):luckyBoxBeads,townScene:townScene,
            allowSpecialRemoval:inventoryAction is LocalInventoryAction.Sell or LocalInventoryAction.Discard,
            allowPetArtifactDisassembly:inventoryAction==LocalInventoryAction.Disassemble,
            moveTemplates:inventoryAction==LocalInventoryAction.Move?_weaponTemplates:null);
        LocalMythologyRules.ValidateNewWear(before,next,_weaponTemplates);
        LocalAssetCarryingRules.ValidateTransition(expected,before,next,nextCharacter);
        if(playerMail is not null)LocalPlayerMailValidation.ValidatePlan(expected,before,playerMail);
        if(battlePassCombat is not null)_=battlePassCombat.Events(expected,before,next);
        ImmutableArray<LocalBattlePassMissionEvent> extraBattlePassEvents=[];
        if(inventoryAction==LocalInventoryAction.Disassemble)
        {
            var remainingIds=LocalItemRules.All(next).Select(row=>row.InstanceId).ToHashSet();
            int disassembledCount=LocalItemRules.All(before)
                .Count(row=>row.Location==0&&row.Template.Kind!=LocalItemKind.Stackable&&!remainingIds.Contains(row.InstanceId));
            if(disassembledCount>0)
                extraBattlePassEvents=[new(17,disassembledCount)];
        }
        else if(client110Growth?.Request is LocalClient110OptionGrowthCommand)
            extraBattlePassEvents=[new(75)];
        else if(client110Growth?.Request is LocalClient110OptionTransmitCommand)
            extraBattlePassEvents=[new(76)];
        LocalBattlePassGameplayProgress? progressProof=gmGrant is null&&_battlePassDefinition is {} passDefinition&&playerMail is null&&cargoRecipient is null
            ?new(passDefinition,_battlePassClock(),battlePassCombat,skillMaterial,extraBattlePassEvents):null;
        var progressed=progressProof?.Apply(expected,before,nextCharacter,next)??next;
        if(progressed.Premium==next.Premium)progressProof=null;
        // A pickup that also changes another module still validates that module's complete facts.
        if(progressProof is not null)pickupScope=ScopedAssetRead.Full;
        if(progressProof is not null||petGrowth is not null)deathScope=DeathReadScope.Full;
        bool pickupCheckpointChanged=pickupScope.IsScoped
            &&expected.Selected!.Gameplay.DungeonCheckpoint!=nextCharacter.Gameplay.DungeonCheckpoint;
        bool unchanged=accountStory is null&&accountQuest is null&&accountQuestSync is null&&adventurePurchase is null&&accountFlag is null&&(arad is null||expected.Adventure.Same(arad.Adventure))
            &&LocalItemRules.SameAssets(before,next) && nextCharacter.Level==expected.Selected!.Level && nextCharacter.State==expected.Selected.State
            && nextCharacter.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(expected.Selected.Stats.Values.OrderBy(p=>p.Key))
            && LocalItemRules.SameProfile(nextCharacter.Gameplay,expected.Selected.Gameplay) && playerMail is null&&cargoRecipient is null
            && LocalTownRules.Point(nextCharacter)==LocalTownRules.Point(expected.Selected)&&progressProof is null;
        MySqlWriteTransaction? write = null;
        try
        {
            // A no-op still checks its frozen facts and writer generation, but
            // must not wait for an unrelated in-flight account mutation.
            write = sharedWrite ?? (unchanged
                ? await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead)
                : await BeginLocalAccountWriteAsync(token, expected.Account));
            write.StageMetrics.Active = true;
            write.StageMetrics.CharacterId = expected.Selected?.Id ?? 0;
            write.StageMetrics.BeginDone = Stopwatch.GetTimestamp();
            if (unchanged)
                write.StageMetrics.Flags |= MySqlWriteTransaction.WriteStageMetrics.FlagUnchanged;
            if (!unchanged && sharedWrite is null)
            {
                if(accountStory is not null||accountQuest is not null||accountQuestSync is not null)
                    foreach(ushort id in expected.Characters.Select(c=>c.Id).Order())await LockAssetCharactersAsync(write,id,null,token);
                else await LockAssetCharactersAsync(write, expected.Selected!.Id, playerMail?.Recipient.Id??cargoRecipient?.Id, token);
            }
            write.StageMetrics.LockDone = Stopwatch.GetTimestamp();
            var db = write.Connection;
            var transaction = write.Transaction;
            // Mail changes a second character. Preserve the complete account
            // roster projection for pet acquisitions and other multi-profile plans.
            bool needsPetSerial = NeedsNewPetSerial(nextCharacter);
            bool selectedCharacterOnly=accountStory is null&&accountQuest is null&&accountQuestSync is null&&arad is null&&collection?.Definition.Enabled!=true&&gmGrant is null&&playerMail is null&&cargoRecipient is null&&!needsPetSerial;
            if (selectedCharacterOnly)
                write.StageMetrics.Flags |= MySqlWriteTransaction.WriteStageMetrics.FlagSelectedOnly;
            if (pickupScope.IsScoped)
                write.StageMetrics.Flags |= MySqlWriteTransaction.WriteStageMetrics.FlagScopedPickup;
            if (deathScope != DeathReadScope.Full)
                write.StageMetrics.Flags |= MySqlWriteTransaction.WriteStageMetrics.FlagScopedDeath;
            var fastReused = selectedCharacterOnly
                ? await TryReuseLockedSnapshotAsync(db, transaction, expected, before, token)
                : null;
            if (fastReused is not null)
                write.StageMetrics.Flags |= MySqlWriteTransaction.WriteStageMetrics.FlagFastReused;
            var (current,actual,receiptBefore)=fastReused ?? (gmGrant is null
                ?await ReadGameplaySnapshot(db,transaction,expected,false,token,
                    fenceBeforeAssets:true,selectedCharacterOnly:selectedCharacterOnly,pickupScope:pickupScope,pickupAssets:before,deathScope:deathScope,
                    pickupCheckpointChanged:pickupCheckpointChanged)
                :await ReadGmTargetSnapshot(db,transaction,expected.Account,before.CharacterId,token,onlineOwner:gmGrant.OnlineOwner));
            write.StageMetrics.ReadDone = Stopwatch.GetTimestamp();
            // When fastReused verified the locked DB row matches the exact immutable
            // (expected, before) instances already validated above, skip repeating the
            // pure deterministic plan checks and run only wall-clock / unrun guards.
            if(fastReused is not null&&ReferenceEquals(current,expected)&&ReferenceEquals(actual,before))
            {
                if(collection is not null)LocalCollectBoxRules.ValidatePlan(current,actual,collection,collectionCatalog!,DateTimeOffset.UtcNow);
                if(auction is not null)LocalAuctionRules.ValidatePlan(current,actual,auction,auctionPolicy!,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                LocalOculusGuideBindingRules.ValidateTransition(actual,next);
                if(battlePassExperienceItem is not null)
                {
                    _battlePassDefinition!.Schedule.RequireActive(_battlePassClock());
                    LocalBattlePassExperienceItemRules.ValidatePlan(current,actual,battlePassExperienceItem);
                }
                if(progressProof is not null)next=progressed;
            }
            else
            {
            gmGrant?.Validate(current,actual,nextCharacter,next);
            if(mileageItem is not null)LocalMileageItemRules.ValidatePlan(current,before,mileageItem);
            if(backgroundUnlock is not null)LocalBackgroundRules.ValidatePlan(current,before,backgroundUnlock);
            if(!ReferenceEquals(current,expected)&&!SameGameplayAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected,selectedCharacterOnly))
                throw new LocalEntryLeaseException();
            if(damageFont is not null)LocalDamageFontRules.ValidatePlan(current,actual,damageFont);
            if(cargoTransport is not null)LocalCargoTransportRules.ValidatePlan(current,actual,cargoTransport);
            if(epicDesign is not null)LocalEpicDesignRules.ValidatePlan(current,actual,epicDesign);
            if(workshop110 is not null)LocalClient110RecipeEnchantExecutor.ValidatePlan(current,actual,workshop110);
            if(auraEmblemMove is not null)LocalAuraEmblemMoveRules.ValidatePlan(current,actual,auraEmblemMove);
            if(tutorial is not null)LocalTutorialRules.Validate(current,actual,tutorial);
            else if(nextCharacter.Gameplay.Tutorial!=current.Selected!.Gameplay.Tutorial)
                throw new InvalidDataException("Tutorial progress changed during preparation");
            if(cloneMove is not null)LocalAvatarCloneMoveRules.ValidatePlan(current,actual,cloneMove);
            if(collection is not null)LocalCollectBoxRules.ValidatePlan(current,actual,collection,collectionCatalog!,DateTimeOffset.UtcNow);
            if(crystalSelection is not null)LocalCrystalContractRules.ValidatePlan(current,actual,crystalSelection);
            if(!ReferenceEquals(actual,before)&&!LocalItemRules.SameAssets(actual,before))throw new LocalEntryLeaseException();
            if(midsummer is not null)LocalMidsummer2021Rules.ValidatePlan(current,actual,midsummer);
            if(accountStory is not null)LocalAccountStoryRules.ValidatePlan(current,actual,accountStory);
            if(accountQuest is not null)LocalAccountQuestRules.ValidateCompletionPlan(current,actual,accountQuest);
            if(accountQuestSync is not null)LocalAccountQuestRules.ValidateSyncPlan(current,actual,accountQuestSync);
            if(guildCreate is not null)LocalGuildRules.Validate(current,actual,guildCreate);
            if(weiyangMove is not null)LocalWeiyangMoveRules.Validate(current,actual,weiyangMove);
            townScene?.RequireTown(current);
            weiyangProof?.Invoke(current,actual);
            if(auction is not null)LocalAuctionRules.ValidatePlan(current,actual,auction,auctionPolicy!,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            LocalMythologyRules.ValidateNewWear(actual,next,_weaponTemplates);
            LocalOculusGuideBindingRules.ValidateTransition(actual,next);
            if(accountCargoGold is not null)LocalAccountCargoGoldRules.Validate(current,actual,next,accountCargoGold,accountCargoCatalog!);
            if(luckyBox is not null)LocalAncientHeroLuckyBoxRules.ValidatePlan(current,actual,luckyBox,luckyBoxTowns!);
            if(repairCatalog is not null)_=LocalEquipmentRepairRules.ValidateTransition(current,actual,current.Selected!,next,repairCatalog);
            if(craftCatalog is not null)_=LocalEquipmentCraftRules.ValidateTransition(current,actual,current.Selected!,next,craftCatalog,craftTemplates,townScene);
            LocalAssetCarryingRules.ValidateTransition(current,actual,next,nextCharacter);
            if(playerMail is not null)RevalidatePlayerMail(current,actual,playerMail);
            if(skillMaterial is not null)LocalSkillMaterialConsumeRules.ValidatePlan(current,actual,skillMaterial,skillMaterialTemplates!);
            if(equipmentMaterial is not null)LocalEquipmentMaterialConsumeRules.ValidatePlan(current,actual,equipmentMaterial,equipmentMaterialTemplates!,equipmentMaterialCatalog!);
            if(crystalCycle is not null)LocalCrystalCycleRules.ValidatePlan(current,actual,crystalCycle,crystalCycleTemplates!);
            if(communicator is not null)LocalCommunicatorRules.ValidatePlan(current,actual,communicator);
            if(automaticRepair is not null)LocalAutomaticRepairRules.ValidatePlan(current,actual,automaticRepair);
            if(sevenBuff is not null)LocalSevenBuffRules.ValidatePlan(current,actual,sevenBuff);
            if(hpMpRecovery is not null)LocalHpMpRecoveryRules.ValidatePlan(current,actual,hpMpRecovery);
            if(containerCoupon is not null)LocalContainerCouponRules.ValidatePlan(current,actual,containerCoupon);
            if(cargoStageGift is not null)LocalCargoStageGiftRules.ValidatePlan(current,actual,cargoStageGift);
            if(qualityBox is not null)LocalQualityBoxRules.ValidatePlan(current,actual,qualityBox);
            if(client110Growth is not null)LocalClient110GrowthRules.ValidatePlan(current,actual,client110Growth);
            if(client110ExchangePaymentItem is not null)
            {
                if(_exchangePaymentItemCatalog is not {} exchangeCatalog)throw new InvalidDataException("Exchange payment item catalog is unavailable");
                Client110ExchangePaymentItemRules.ValidatePlan(current,actual,client110ExchangePaymentItem,exchangeCatalog);
            }
            if(teleport is not null)LocalTeleportRules.Validate(current,actual,teleport);
            if(avatarAbility is not null)LocalAvatarAbilityChangeRules.ValidatePlan(current,actual,avatarAbility);
            if(durability is not null)LocalEquipmentDurabilityRules.ValidatePlan(current,actual,durability);
            if(dye is not null)LocalAvatarDyeRules.ValidatePlan(current,actual,dye);
            if(runeReconfiguration is not null)LocalRuneReconfigurationRules.ValidatePlan(current,actual,runeReconfiguration);
            if(runeSynthesis is not null)LocalRuneSynthesisRules.ValidatePlan(current,actual,runeSynthesis);
            if(hatch is not null)LocalPetHatchRules.ValidatePlan(current,actual,hatch);
            if(petEvolution is not null)LocalPetEvolutionRules.ValidatePlan(current,actual,petEvolution);
            if(characterRename is not null)LocalCharacterRenameRules.ValidatePlan(current,actual,characterRename);
            if(petCare is not null)LocalPetCareRules.ValidatePlan(current,actual,petCare);
            if(petGrowth is not null)LocalPetGrowthRules.ValidatePlan(current,actual,petGrowth);
            if(rename is not null)LocalPetRenameRules.ValidatePlan(current,actual,rename);
            if(petEnchant is not null)LocalPetEnchantRules.ValidatePlan(current,actual,petEnchant);
            if(expertJob is not null)LocalExpertJobOperations.ValidatePlan(current,actual,expertJob);
            if(adventurePurchase is not null)adventurePurchaseRules!.Validate(current,actual,adventurePurchase);
            if(accountFlag is not null)LocalClient110AccountFlagRules.ValidatePlan(current,actual,accountFlag,accountFlagCatalog!);
            if(auraSkin is not null)LocalAuraSkinRules.ValidatePlan(current,actual,auraSkin);
            if(compound is not null)LocalAvatarCompoundRules.ValidatePlan(current,actual,compound);
            if(absoluteCompound is not null)LocalAbsoluteAvatarRules.ValidatePlan(current,actual,absoluteCompound);
            if(uniqueAvatar is not null)LocalUniqueAvatarRules.ValidatePlan(current,actual,uniqueAvatar);
            if(drill is not null)LocalAvatarDrillRules.ValidatePlan(current,actual,drill);
            if(emblem is not null)LocalEmblemRules.ValidatePlan(current,actual,emblem);
            if(equipmentEmblem is not null)LocalEquipmentEmblemRules.ValidatePlan(current,actual,equipmentEmblem);
            if(equipmentSocket is not null)LocalEquipmentSocketRules.ValidatePlan(current,actual,equipmentSocket);
            if(medalGem is not null)LocalMedalGemRules.ValidatePlan(current,actual,medalGem);
            if(conversion is not null)LocalAvatarConversionRules.ValidatePlan(current,actual,conversion);
            if(avatarDisassembly is not null)LocalAvatarDisassemblyRules.ValidatePlan(current,actual,avatarDisassembly);
            if(emblemCompound is not null)LocalEmblemCompoundRules.ValidatePlan(current,actual,emblemCompound);
            if(premium is not null)LocalPremiumRules.ValidatePlan(current,actual,nextCharacter,next,premium,premiumCatalog!,premiumAvatars,freeTemplates);
            if(skillMasterExpiry is not null)LocalSkillMasterRules.ValidatePlan(current,nextCharacter,skillMasterExpiry,skillCatalog!);
            arad?.Validate(current,actual);
            if(awakeningRecovery is not null)LocalAutomaticAwakeningRules.ValidatePlan(current,nextCharacter,awakeningRecovery,skillCatalog!);
            if(skillStyle is not null)LocalSkillStyles.ValidatePurchase(current,actual,nextCharacter,next,skillStyle,premiumCatalog!,freeTemplates!,premiumAvatars,skillCatalog!);
            if(battlePass is not null)LocalBattlePassRules.ValidatePlan(current,actual,battlePass,battlePassTemplates!);
            if(battlePassExperienceItem is not null)
            {
                _battlePassDefinition!.Schedule.RequireActive(_battlePassClock());
                LocalBattlePassExperienceItemRules.ValidatePlan(current,actual,battlePassExperienceItem);
            }
            if(battlePassMission is not null)LocalBattlePassMissionRules.ValidatePlan(current,actual,battlePassMission);
            if(battlePassCombat is not null)_=battlePassCombat.Events(current,actual,next);
            LocalPremiumRules.ValidateNewWear(current,actual,nextCharacter,next);
            if(npcPurchase is not null)LocalNpcPurchaseRules.Validate(current,actual,nextCharacter,next,npcPurchase,npcCatalog!);
            if(seriaPurchase is not null)LocalSeriaExchangeRules.Validate(current,actual,nextCharacter,next,seriaPurchase,seriaCatalog!);
            if(freePurchase is not null)LocalCashFreePurchaseRules.Validate(current,actual,nextCharacter,premium is null?next:next with {Premium=before.Premium},freePurchase,freeCatalog!,freeTemplates!);
            if(progressProof is not null)
            {
                var revalidated=progressProof.Apply(current,actual,nextCharacter,next);
                if(!LocalItemRules.SameAssets(progressed,revalidated))throw new InvalidDataException("Battle Pass gameplay progress changed during preparation");
                next=progressed;
            }
            }
            if(unchanged)
            {token.ThrowIfCancellationRequested();return new AssetsWrite(write,expected,before);}
            // The registry's unique INSERT reserves fresh GUIDs in this transaction.
            var allocated = new HashSet<Guid>();
            Guid Allocate()
            {
                Guid id;
                do { id = Guid.NewGuid(); } while (!allocated.Add(id));
                return id;
            }

            long? petStart = null;
            long nextPet = 0;
            if (needsPetSerial)
            {
                (petStart, nextPet) = await LockPetSequenceAsync(write, token);
            }

            uint AllocatePetSerial()
            {
                if (petStart is null || nextPet > uint.MaxValue)
                    throw new InvalidDataException("Native pet serial allocator is exhausted or absent");
                return checked((uint)nextPet++);
            }

            // Ordinary consumables keep or remove existing rows. Preserve the
            // immutable arrays so unchanged inventory stays cheap to validate.
            var materialized=deathScope!=DeathReadScope.Full
                ||next.Weapons.All(row=>row.Weapon.InstanceId!=Guid.Empty)
                    &&next.Items.All(row=>row.InstanceId!=Guid.Empty&&row.Template.Kind!=LocalItemKind.Weapon)
                ?next
                :LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==Guid.Empty?x with {InstanceId=Allocate()}:x));
            long revision=checked(before.Revision+1);
            bool shared=LocalMidsummer2021Rules.HasNewStage2023Receipt(before,next)||!LocalEpicBookRules.Same(next,before)||next.RentalPoints!=before.RentalPoints||next.AccountCargoGold!=before.AccountCargoGold||next.UniqueAvatarGauge!=before.UniqueAvatarGauge||next.Cera!=before.Cera||next.Mileage!=before.Mileage||next.Summer2021!=before.Summer2021||!LocalBackgroundRules.Same(next.Backgrounds,before.Backgrounds)||next.Premium!=before.Premium||next.TreasureGauge!=before.TreasureGauge||next.AccountCargoCapacity!=before.AccountCargoCapacity||!LocalItemRules.SameSharedAssets(before,next)||!LocalItemRules.SameCashPurchases(before,next)||!LocalOculusGuideBindingRules.Same(before,next);
            materialized=materialized with {Revision=revision,LastMove=next.LastMove,
                AccountRevision=shared?checked(before.AccountRevision+1):before.AccountRevision};
            var plannedReceipts=LocalReceiptChanges.NewReceipts(before,next);
            if(!plannedReceipts.IsEmpty)
            {
                var completeGrants=LocalAssetMutations.Granted(before,materialized);
                materialized=LocalReceiptChanges.MapNewReceipts(before,materialized,receipt=>receipt with
                    {Revision=revision,Grants=LocalReceiptChanges.MaterializedGrants(receipt,materialized,completeGrants),PlannedGrants=default});
                LocalReceiptChanges.ValidatePickupGrantTotals(plannedReceipts,materialized,completeGrants);
            }
            materialized=materialized with {Exchange=LocalFateExchangeRules.Materialize(before,next,materialized),PendingExchange=null};
            battlePassCombat?.ValidateMaterialized(current,actual,materialized);
            var character=nextCharacter with {Revision=revision,Gameplay=nextCharacter.Gameplay.MaterializePendingAssets(Allocate)
                .MaterializeSpecialAssets(Allocate,AllocatePetSerial)};
            if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(nextCharacter.Gameplay,character.Gameplay))
                throw new InvalidDataException("Prepared special assets differ from their complete frozen plan");
            materialized=LocalReceiptChanges.MapNewReceipts(before,materialized,receipt=>receipt.SpecialGrants.IsDefault?receipt:receipt with
                {SpecialGrants=LocalSpecialReceiptRules.Materialize(receipt.SpecialGrants,nextCharacter.Gameplay,character.Gameplay)});
            var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,materialized);
            if(accountStory is not null)proposed=LocalAccountStoryRules.Proposed(expected,before,character,materialized,accountStory.Quest);
            if(accountQuest is not null)proposed=LocalAccountQuestRules.ProposedCompletion(expected,before,character,materialized,accountQuest.Quest);
            if(accountQuestSync is not null)proposed=LocalAccountQuestRules.ProposedSync(expected,before,character,materialized,accountQuestSync.QuestIds);
            if(adventurePurchase is not null)proposed=proposed with {Adventure=adventurePurchase.State};
            if(accountFlag is not null)proposed=proposed with {Adventure=accountFlag.Adventure};
            if(arad is not null)proposed=proposed with {Adventure=arad.Adventure};
            LocalCharacter? mailRecipient=null;
            var plannedRecipient=playerMail?.Recipient??cargoRecipient;
            if(plannedRecipient is not null)
            {
                mailRecipient=plannedRecipient with {Revision=checked(plannedRecipient.Revision+1),
                    Gameplay=plannedRecipient.Gameplay.MaterializePendingAssets(Allocate)};
                proposed=proposed with {Characters=proposed.Characters.Select(c=>c.Id==mailRecipient.Id?mailRecipient:c).ToImmutableArray()};
                if(playerMail is not null)LocalPlayerMailValidation.ValidatePrepared(expected,before,playerMail,proposed,materialized);
                else LocalNpcCargoTransportRules.ValidatePrepared(expected,before,cargoTransport!,proposed,materialized);
            }
            if(deathScope==DeathReadScope.Full)materialized=BindPickupCarrySnapshot(proposed,materialized,pickupScope);
            LocalAssetsRules.Validate(materialized,proposed,validatedSameInventory:before,validatedSameCharacter:expected.Selected);
            var reserved=proposed.Selected!.Gameplay.ReservedAssets();
            if(reserved.Length>0)
            {
                var materializedIds=new HashSet<Guid>(materialized.Weapons.Length+materialized.Items.Length);
                foreach(var w in materialized.Weapons)materializedIds.Add(w.Weapon.InstanceId);
                foreach(var it in materialized.Items)materializedIds.Add(it.InstanceId);
                var reservedIds=new HashSet<Guid>(reserved.Length);
                foreach(var x in reserved)
                    if(x.InstanceId==Guid.Empty||!reservedIds.Add(x.InstanceId)||materializedIds.Contains(x.InstanceId))
                        throw new InvalidDataException("Reserved assets duplicate an inventory identity");
            }
            write.StageMetrics.AssetPlanDone = Stopwatch.GetTimestamp();
            if (petStart is long firstPet)
                await AdvancePetSequenceAsync(write, firstPet, nextPet, token);
            await RegisterAssetUidsAsync(write, allocated, token);
            var identities=ChangedAssetIdentities(actual,materialized,current.Selected!.Gameplay,character.Gameplay,_fastRuntimePath);
            if(mailRecipient is not null)
            {
                // Partial attachments have no UID in the plan. Compare the persisted
                // recipient with the materialized recipient, after allocation.
                var priorRecipient=current.Characters.Single(c=>c.Id==mailRecipient.Id);
                identities.Include(ChangedAssetIdentities(null,null,priorRecipient.Gameplay,mailRecipient.Gameplay));
            }
            // Do not turn a corrupt duplicated source into gold, a merge or a
            // retired item before checking it. Fresh allocations need only the
            // final business-row check and the registry reservation above.
            await ValidateRelatedAssetIdentitiesAsync(db,transaction,current,
                new(identities.Identities.Except(allocated).ToHashSet(),identities.Serials),token);
            write.StageMetrics.AssetIdentityDone = Stopwatch.GetTimestamp();
            if (before.Weapons != materialized.Weapons || before.Items != materialized.Items)
                await UpdateAssetPositionsAsync(write, before, materialized, token, expected.Account);
            write.StageMetrics.ValidateDone = Stopwatch.GetTimestamp();
            var materializedReceipts = LocalReceiptChanges.NewReceipts(before, materialized);
            write.StageMetrics.ReceiptCount = materialized.Receipts.Count;
            write.StageMetrics.NewReceipts = materializedReceipts.Length;
            var expectedReceipts=await SaveReceiptJsonAsync(db, transaction, character.Id, materialized.Receipts, receiptBefore, token,
                validatedAdditions:materializedReceipts,
                receiptGenerationLocked:fastReused is not null);
            write.StageMetrics.ReceiptDone = Stopwatch.GetTimestamp();
            using(var update=db.CreateCommand())
            {
                // Compare against the facts read under the account/character locks,
                // not a previous session memo. Inventory-only rewards must not
                // serialize and rewrite unrelated profile/stat documents.
                byte[]? writtenGameplay=pickupScope.IsScoped?null:
                    await PrepareProfileDocuments(db,transaction,character.Id,current.Selected!.Gameplay,character.Gameplay,token);
                if(!pickupScope.IsScoped)write.StageMetrics.ProfileWriteDone=Stopwatch.GetTimestamp();
                if (writtenGameplay is not null)
                    write.StageMetrics.GameplayBytes = writtenGameplay.Length;
                bool gameplayChanged=writtenGameplay is not null;
                bool statsChanged=!current.Selected.Stats.Values.OrderBy(p=>p.Key)
                    .SequenceEqual(character.Stats.Values.OrderBy(p=>p.Key));
                string documentColumns=(statsChanged?",stats_json=@stats":"")+
                    (gameplayChanged?",gameplay_json=@gameplay":"");
                string positionColumns=communicator is null&&teleport is null?"":",town=@town,area=@area,x=@x,y=@y,direction=@direction";
                string ownerPredicate=gmGrant is { OnlineOwner: null }?"owner IS NULL":"owner=@owner";
                string selectedPredicate=gmGrant is null?"selected_id=@id":
                    gmGrant.OnlineOwner is null?"selected_id IS NULL":"selected_id <=> @onlineSelection";
                if (gmGrant?.OnlineOwner is { } onlineOwner)
                    update.Parameters.AddWithValue("@onlineSelection", onlineOwner.Selected is { } online ? (object)online.Id : DBNull.Value);
                if(teleport is not null)positionColumns+=",return_town=@returnTown,return_area=@returnArea,return_x=@returnX,return_y=@returnY,return_direction=@returnDirection";
                update.Transaction=transaction;update.CommandText=$"""
                    UPDATE local_entry_characters SET revision=@nextRevision,level=@level{documentColumns},
                        gold=@gold,coin=@coin,personal_capacity_100=@capacity,extended_cargo_capacity=@extendedCapacity,state=@state,bag_expansion=@bagExpansion{positionColumns}
                    WHERE id=@id AND account=@account AND revision=@revision
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND {ownerPredicate} AND epoch=@epoch
                        AND phase=@phase AND {selectedPredicate} AND asset_revision=@assetRevision AND cera=@oldCera);
                    """;
                if(pickupScope.IsScoped)
                {
                    // The narrow read verifies the old checkpoint; change only that
                    // member so the rest of the stored profile stays outside this write.
                    string checkpointColumn="";
                    if(pickupCheckpointChanged)
                    {
                        if(character.Gameplay.DungeonCheckpoint is {} checkpoint)
                        {
                            checkpointColumn=",gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.DungeonCheckpoint',JSON_EXTRACT(@checkpoint,'$'))";
                            update.Parameters.AddWithValue("@checkpoint",JsonSerializer.Serialize(checkpoint));
                        }
                        else checkpointColumn=",gameplay_json=JSON_REMOVE(CONVERT(gameplay_json USING utf8mb4),'$.DungeonCheckpoint')";
                    }
                    update.CommandText=$"""
                        UPDATE local_entry_characters SET revision=@nextRevision{(pickupScope.WritesGold?",gold=@gold":"")}{checkpointColumn}
                        WHERE id=@id AND account=@account AND revision=@revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner AND epoch=@epoch
                            AND phase=@phase AND selected_id=@id AND asset_revision=@assetRevision);
                        """;
                }
                else if(deathScope!=DeathReadScope.Full)
                    update.CommandText=$"""
                        UPDATE local_entry_characters SET revision=@nextRevision{(gameplayChanged?",gameplay_json=@gameplay":"")}
                        WHERE id=@id AND account=@account AND revision=@revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner AND epoch=@epoch
                            AND phase=@phase AND selected_id=@id AND asset_revision=@assetRevision);
                        """;
                update.Parameters.AddWithValue("@id",character.Id);update.Parameters.AddWithValue("@revision",before.Revision);
                update.Parameters.AddWithValue("@nextRevision",revision);update.Parameters.AddWithValue("@level",character.Level);
                update.Parameters.AddWithValue("@state",character.State);
                if(communicator is not null||teleport is not null)
                {
                    update.Parameters.AddWithValue("@town",character.Town);update.Parameters.AddWithValue("@area",character.Area);
                    update.Parameters.AddWithValue("@x",character.X);update.Parameters.AddWithValue("@y",character.Y);update.Parameters.AddWithValue("@direction",character.Direction);
                }
                if(teleport is not null)
                {
                    update.Parameters.AddWithValue("@returnTown",character.RoomReturnPoint is {} r1?(object)r1.Town:DBNull.Value);
                    update.Parameters.AddWithValue("@returnArea",character.RoomReturnPoint is {} r2?(object)r2.Area:DBNull.Value);
                    update.Parameters.AddWithValue("@returnX",character.RoomReturnPoint is {} r3?(object)r3.X:DBNull.Value);
                    update.Parameters.AddWithValue("@returnY",character.RoomReturnPoint is {} r4?(object)r4.Y:DBNull.Value);
                    update.Parameters.AddWithValue("@returnDirection",character.RoomReturnPoint is {} r5?(object)r5.Direction:DBNull.Value);
                }
                if(statsChanged)
                {
                    var statsBytes=JsonSerializer.SerializeToUtf8Bytes(character.Stats);
                    RememberStatsBlobDigest(character.Stats,statsBytes);
                    update.Parameters.AddWithValue("@stats",statsBytes);
                }
                else CarryStatsBlobDigest(current.Selected!.Stats,character.Stats);
                if(writtenGameplay is not null)
                {
                    // Physical profiles of normalized mailboxes omit their row-owned contents.
                    bool writtenRowMailbox=writtenGameplay.AsSpan().IndexOf("\"RowsVersion\":1"u8)>=0;
                    CacheWrittenGameplayJson(writtenGameplay,
                        writtenRowMailbox ? character.Gameplay with { Mailbox = LocalMailboxState.Empty } : character.Gameplay,
                        partial:writtenRowMailbox);
                    RememberGameplayBlobDigest(character.Gameplay,
                        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(writtenGameplay)),
                        writtenRowMailbox,
                        HasNoUnknownRootFields(character.Gameplay));
                    update.Parameters.AddWithValue("@gameplay",writtenGameplay);
                }
                else if(!pickupCheckpointChanged)
                    CarryGameplayBlobDigest(current.Selected!.Gameplay,character.Gameplay);
                update.Parameters.AddWithValue("@gold",materialized.Gold);update.Parameters.AddWithValue("@coin",materialized.Coin);
                update.Parameters.AddWithValue("@capacity",materialized.PersonalCargoCapacity);
                update.Parameters.AddWithValue("@extendedCapacity",materialized.ExtendedPersonalCargoCapacity);
                update.Parameters.AddWithValue("@bagExpansion",materialized.BagExpansion);
                update.Parameters.AddWithValue("@assetRevision",before.AccountRevision);update.Parameters.AddWithValue("@oldCera",before.Cera);AddLocalExpected(update,expected);
                if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            if(mailRecipient is not null)
                await SavePlayerMailRecipient(db,transaction,expected,playerMail?.Recipient.Revision??cargoRecipient!.Revision,mailRecipient,token);
            if(accountStory is not null||accountQuest is not null||accountQuestSync is not null)
                foreach(var peer in proposed.Characters.Where(c=>c.Id!=character.Id&&c.Revision!=current.Characters.Single(old=>old.Id==c.Id).Revision))
                    await SavePlayerMailRecipient(db,transaction,expected,current.Characters.Single(old=>old.Id==peer.Id).Revision,peer,token);
            if(shared)
            {
                using var wallet=db.CreateCommand();wallet.Transaction=transaction;wallet.Parameters.AddWithValue("@account",expected.Account);wallet.CommandText=$"""
                    UPDATE local_entry_accounts SET cera=@cera,mileage=@mileage,mileage_by_cashshop=@mileageCash,today_mileage=@mileageToday,summer2021_mask=@summerMask,summer2021_chance=@summerChance,summer2021_claimed=@summerClaimed,backgrounds_json=@Backgrounds,background_group=@BackgroundGroup,background_id=@BackgroundId,cargo_gold=@cargoGold,asset_revision=@next,cargo_capacity=@capacity,treasure_gauge=@gauge,unique_avatar_gauge=@uniqueGauge,oculus_guide_bindings_json=@oculusBindings
                    WHERE account=@account AND {(gmGrant is { OnlineOwner: null }?"owner IS NULL":"owner=@owner")} AND epoch=@epoch AND asset_revision=@old AND cera=@before AND mileage=@oldMileage AND mileage_by_cashshop=@oldMileageCash AND today_mileage=@oldMileageToday AND summer2021_mask=@oldSummerMask AND summer2021_chance=@oldSummerChance AND summer2021_claimed=@oldSummerClaimed AND backgrounds_json=@oldBackgrounds AND background_group=@oldBackgroundGroup AND background_id=@oldBackgroundId AND cargo_gold=@oldCargoGold AND treasure_gauge=@oldGauge;
                    """;
                wallet.Parameters.AddWithValue("@uniqueGauge",materialized.UniqueAvatarGauge);
                AddBackgroundParameters(wallet,materialized.Backgrounds,"");AddBackgroundParameters(wallet,before.Backgrounds,"old");
                wallet.Parameters.AddWithValue("@mileage",materialized.Mileage.Balance);wallet.Parameters.AddWithValue("@mileageCash",materialized.Mileage.ByCashshop);wallet.Parameters.AddWithValue("@mileageToday",materialized.Mileage.Today);
                wallet.Parameters.AddWithValue("@oldMileage",before.Mileage.Balance);wallet.Parameters.AddWithValue("@oldMileageCash",before.Mileage.ByCashshop);wallet.Parameters.AddWithValue("@oldMileageToday",before.Mileage.Today);
                wallet.Parameters.AddWithValue("@summerMask",materialized.Summer2021.ClaimedMask);wallet.Parameters.AddWithValue("@summerChance",materialized.Summer2021.Chance);wallet.Parameters.AddWithValue("@summerClaimed",materialized.Summer2021.CompleteClaimed);
                wallet.Parameters.AddWithValue("@oldSummerMask",before.Summer2021.ClaimedMask);wallet.Parameters.AddWithValue("@oldSummerChance",before.Summer2021.Chance);wallet.Parameters.AddWithValue("@oldSummerClaimed",before.Summer2021.CompleteClaimed);
                wallet.Parameters.AddWithValue("@cargoGold",materialized.AccountCargoGold);wallet.Parameters.AddWithValue("@oldCargoGold",before.AccountCargoGold);
                wallet.Parameters.AddWithValue("@cera",materialized.Cera);wallet.Parameters.AddWithValue("@next",materialized.AccountRevision);
                wallet.Parameters.AddWithValue("@capacity",materialized.AccountCargoCapacity);wallet.Parameters.AddWithValue("@old",before.AccountRevision);
                wallet.Parameters.AddWithValue("@oculusBindings",JsonSerializer.SerializeToUtf8Bytes(materialized.OculusGuideBindings));
                wallet.Parameters.AddWithValue("@gauge",(long)materialized.TreasureGauge);wallet.Parameters.AddWithValue("@oldGauge",(long)before.TreasureGauge);
                wallet.Parameters.AddWithValue("@before",before.Cera);wallet.Parameters.AddWithValue("@owner",OwnerBytes(expected.OwnerGuid));wallet.Parameters.AddWithValue("@epoch",expected.Epoch);
                if(await wallet.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            foreach(var purchase in materialized.CashPurchases.Where(p=>before.CashPurchases.GetValueOrDefault(p.Key)!=p.Value))
            {
                using var history=db.CreateCommand();history.Transaction=transaction;history.Parameters.AddWithValue("@account",expected.Account);
                history.CommandText="INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES(@account,@id,@period,@count) ON DUPLICATE KEY UPDATE count=@count";
                history.Parameters.AddWithValue("@id",(long)purchase.Key);history.Parameters.AddWithValue("@period",purchase.Value.PeriodStart);history.Parameters.AddWithValue("@count",(long)(purchase.Value.Count==0&&LocalNpcPurchaseRules.IsCounter(purchase.Key)?EmptyNpcQuota:purchase.Value.Count));
                await history.ExecuteNonQueryAsync(token);
            }
            if(before.Weapons!=materialized.Weapons||before.Items!=materialized.Items)
            {
                write.StageMetrics.AssetRowsStarted=Stopwatch.GetTimestamp();
                await SaveAssetRows(db,transaction,before,materialized,token,expected.Account);
                if(inventoryAction is {} action)
                    await RecordInventoryAuditAsync(db,transaction,expected.Account,before,materialized,action,_clock.GetUtcNow().ToUnixTimeSeconds(),token);
                write.StageMetrics.AssetRowsDone=Stopwatch.GetTimestamp();
            }
            if(epicBook is not null||epicBookMutation is not null)
            {
                byte[] key=StrictUtf8.GetBytes("epic-book:v1:"+expected.Account);
                var value=new FoundationValue(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key)),key,
                    JsonSerializer.SerializeToUtf8Bytes(materialized.EpicPieces));
                await WriteFoundationBucketAsync(write,value.Hash,[value],token);
            }
            if(before.RentalPoints!=materialized.RentalPoints)
            {
                using var balance=db.CreateCommand();balance.Transaction=transaction;
                balance.CommandText="""
                    INSERT INTO local_rental_balance(account,points) VALUES(@account,@points)
                    ON DUPLICATE KEY UPDATE points=@points
                    """;
                balance.Parameters.AddWithValue("@account",expected.Account);
                balance.Parameters.AddWithValue("@points",materialized.RentalPoints);
                await balance.ExecuteNonQueryAsync(token);
            }
            if(!ReferenceEquals(proposed.Adventure,expected.Adventure))
                await SaveAdventureAsync(write,expected.Account,proposed.Adventure,token);
            await SavePremium(db,transaction,before,materialized,token,expected.Account);
            await AppendFateExchange(db,transaction,before,next,materialized,token,expected.Account);
            write.StageMetrics.WriteDone = Stopwatch.GetTimestamp();
            await ObserveClient110ReturnAsync(write,current,actual,nextCharacter,next,inventoryAction,token);
            await RefillDumplingsForSettlementAsync(write,current,nextCharacter,actual,next,token);
            await ObserveClient110AchievementsAsync(write, current, nextCharacter, actual, next, token);
            Action? mainMissionCommitted = await ObserveClient110MainMissionAsync(write,current,proposed,actual,next,materialized,inventoryAction,battlePassCombat,token);
            write.StageMetrics.ObserveDone = Stopwatch.GetTimestamp();
            if (_fastRuntimePath && gmGrant is null)
            {
                materialized = materialized with { ReceiptStoreSnapshot = expectedReceipts ?? receiptBefore };
            }
            else
            {
                var (saved,savedAssets,_)=gmGrant is null
                    ?await ReadGameplaySnapshot(db,transaction,proposed,false,token,expectedReceipts,
                        selectedCharacterOnly:selectedCharacterOnly,pickupScope:pickupScope,pickupAssets:materialized,deathScope:deathScope,
                        pickupCheckpointChanged:pickupCheckpointChanged)
                    :await ReadGmTargetSnapshot(db,transaction,proposed.Account,before.CharacterId,token,expectedReceipts,onlineOwner:gmGrant.OnlineOwner);
                LocalAssetsRules.Validate(savedAssets,saved);
                var facts=saved with {EmptyRosterProbe=proposed.EmptyRosterProbe,LastSceneTransition=proposed.LastSceneTransition};
                if(!SameGameplayAccountFacts(facts,proposed,selectedCharacterOnly)||!LocalItemRules.SameAssets(savedAssets,materialized))
                    throw new InvalidDataException("Stored gameplay facts differ from the authorized complete mutation");
                await ValidateRelatedAssetIdentitiesAsync(db,transaction,saved,identities,token);
                materialized=materialized with {ReceiptStoreSnapshot=savedAssets.ReceiptStoreSnapshot};
            }
            token.ThrowIfCancellationRequested();
            var finalProposed = proposed;
            var finalMaterialized = materialized;
            var finalMailRecipient = mailRecipient;
            Action? onCommitted = _fastRuntimePath
                ? () =>
                {
                    mainMissionCommitted?.Invoke();
                    if (expectedReceipts is not null)
                        _receiptJson.Put(expectedReceipts);
                    if (gmGrant is not null)
                        InvalidateCommittedSnapshot(finalProposed.Account, (ushort)before.CharacterId);
                    else
                        RememberCommittedSnapshot(finalProposed, finalMaterialized);
                    if (finalMailRecipient is not null)
                        InvalidateCommittedSnapshot(finalProposed.Account, finalMailRecipient.Id);
                }
                : null;
            return new AssetsWrite(write,proposed,materialized,progressProof,
                cardUpgrade?.Deadline is long deadline ? () =>
                {
                    if (_clock.GetUtcNow().ToUnixTimeSeconds() >= deadline)
                        throw new LocalEntryPersistenceException("CardUpgradeExpired",
                            new InvalidDataException("A card expired before the upgrade transaction committed"));
                } : null,
                onCommitted);
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            token.ThrowIfCancellationRequested();
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("AssetsPrepare", error);
            throw;
        }
        }
        catch (Exception error) when (sharedWrite is not null)
        {
            DisposeFailedLocalWrite(sharedWrite, error);
            throw;
        }
    }
    private sealed class AssetsWrite(MySqlWriteTransaction write, LocalAccountSnapshot proposed,
        LocalAssetsSnapshot assets, LocalBattlePassGameplayProgress? battlePassProgress = null, Action? beforeCommit = null, Action? onCommitted = null) : IPreparedLocalAssetsWrite
    {
        public LocalBattlePassGameplayProgress? BattlePassProgress => battlePassProgress;
        public LocalAccountSnapshot ProposedAccount => proposed;
        public LocalAssetsSnapshot ProposedAssets => assets;
        public void Commit()
        {
            write.Commit(beforeCommit);
            onCommitted?.Invoke();
        }
        public void Dispose() => write.Dispose();
    }
}
