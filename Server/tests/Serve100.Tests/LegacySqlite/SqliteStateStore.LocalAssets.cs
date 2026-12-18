using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalAssetsStore
{
    // Mirror MySQL's zero sentinel for NPC counters. Both schemas require a positive stored count.
    private const uint EmptyNpcQuota=uint.MaxValue;

    public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            var assets=await ReadAssets(db,transaction,current,token);LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();transaction.Commit();return assets;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AssetsQuery",ex);}
    }
    private static void FenceAssets(LocalAccountSnapshot current,LocalAccountSnapshot expected)
    {
        Fence(current,expected);
        if(current.Selected is not {} selected || expected.Selected is not {} previous
            || selected.Revision!=previous.Revision || selected.Weapon!=previous.Weapon
            || current.AssetRevision!=expected.AssetRevision || current.Cera!=expected.Cera)
            throw new LocalEntryLeaseException();
    }
    private async Task<LocalAssetsSnapshot> ReadAssets(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot account,CancellationToken token)
        =>(await ReadAssetsAndReceipts(db,transaction,account,token)).Assets;
    private async Task<(LocalAssetsSnapshot Assets,ReceiptJson? Receipts)> ReadAssetsAndReceipts(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot account,CancellationToken token)
    {
        var weapons=ImmutableArray.CreateBuilder<LocalWeaponAsset>();var items=ImmutableArray.CreateBuilder<LocalItemAsset>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;
            command.CommandText="""
                SELECT instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,resource_hash,
                    location,slot,raw119,attributes_json,detail,weapon_qualification_json FROM local_weapon_assets
                WHERE account='local' AND (character_id=$id OR location=12) ORDER BY location,slot;
                """;
            command.Parameters.AddWithValue("$id",account.Selected!.Id);
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var weapon=new LocalEquippedWeapon(Guid.ParseExact(reader.GetString(0),"N"),checked((uint)reader.GetInt64(1)),
                    checked((uint)reader.GetInt64(2)),checked((ushort)reader.GetInt32(3)),checked((ushort)reader.GetInt32(4)),
                    checked((byte)reader.GetInt32(5)),checked((ushort)reader.GetInt32(6)),reader.GetString(7))
                    {Qualification=WeaponQualification(checked((uint)reader.GetInt64(1)),reader.GetString(7),reader.GetString(13),
                        checked((ushort)reader.GetInt32(4)),checked((byte)reader.GetInt32(5)),checked((ushort)reader.GetInt32(6)),reader.GetString(11))};
                string attributesJson=reader.GetString(11);
                var attributes=attributesJson=="null"?null:JsonSerializer.Deserialize<LocalItemAttributes>(attributesJson);
                weapons.Add(new(weapon,checked((byte)reader.GetInt32(8)),checked((ushort)reader.GetInt32(9)),
                    ImmutableArray.CreateRange((byte[])reader.GetValue(10)),attributes,ImmutableArray.CreateRange((byte[])reader.GetValue(12)))
                    {FrozenTemplate=ReadFrozenWeaponTemplate(attributesJson)});
            }
        }
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT instance_id,template_json,count,location,slot,attributes_json,raw119,detail FROM local_item_assets
                WHERE account='local' AND (character_id=$id OR location IN (12,44,45))
                UNION ALL
                SELECT instance_id,template_json,count,0,slot,attributes_json,raw119,detail FROM local_shared_material_assets
                WHERE account='local' ORDER BY location,slot;
                """;
            command.Parameters.AddWithValue("$id",account.Selected!.Id);using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))items.Add(new(Guid.ParseExact(reader.GetString(0),"N"),
                JsonSerializer.Deserialize<LocalItemTemplate>(reader.GetString(1))??throw new InvalidDataException("Saved item template is absent"),
                checked((uint)reader.GetInt64(2)),checked((byte)reader.GetInt32(3)),checked((ushort)reader.GetInt32(4)),
                JsonSerializer.Deserialize<LocalItemAttributes>(reader.GetString(5))??throw new InvalidDataException("Saved item attributes are absent"),
                ImmutableArray.CreateRange((byte[])reader.GetValue(6)),ImmutableArray.CreateRange((byte[])reader.GetValue(7))));
        }
        var selected=account.Selected!;
        var cashPurchases=ImmutableDictionary.CreateBuilder<uint,LocalCashPurchaseCount>();
        using(var history=db.CreateCommand())
        {
            history.Transaction=transaction;history.CommandText="SELECT restriction_id,period_start,count FROM local_cash_purchases WHERE account='local' ORDER BY period_start";
            using var historyReader=await history.ExecuteReaderAsync(token);
            while(await historyReader.ReadAsync(token))
            {
                uint key=checked((uint)historyReader.GetInt64(0)),stored=checked((uint)historyReader.GetInt64(2));
                cashPurchases[key]=new(historyReader.GetInt64(1),LocalNpcPurchaseRules.IsCounter(key)&&stored==EmptyNpcQuota?0u:stored);
            }
        }
        using var wallet=db.CreateCommand();wallet.Transaction=transaction;
        wallet.CommandText="SELECT gold,coin,personal_capacity_100,(SELECT cargo_capacity FROM local_entry_accounts WHERE account='local'),bag_expansion,(SELECT oculus_guide_bindings_json FROM local_entry_accounts WHERE account='local'),(SELECT treasure_gauge FROM local_entry_accounts WHERE account='local'),(SELECT unique_avatar_gauge FROM local_entry_accounts WHERE account='local') FROM local_entry_characters WHERE id=$id";
        wallet.Parameters.AddWithValue("$id",selected.Id);using var values=await wallet.ExecuteReaderAsync(token);
        if(!await values.ReadAsync(token))throw new LocalEntryLeaseException();
        var receipts=ReadReceiptJson(db,transaction,selected.Id,token);
        return(BindCarrySnapshot(account,new(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,weapons.ToImmutable())
        {
            Items=items.ToImmutable(),Gold=values.GetInt64(0),Coin=values.GetInt64(1),PersonalCargoCapacity=checked((ushort)values.GetInt32(2)),
            Receipts=receipts.Values,
            AccountCargoCapacity=checked((ushort)values.GetInt32(3)),Cera=account.Cera,AccountCargoGold=account.AccountCargoGold,AccountRevision=account.AssetRevision,
            BagExpansion=checked((ushort)values.GetInt32(4)),CashPurchases=cashPurchases.ToImmutable(),Exchange=account.Exchange,Premium=account.Premium,
            OculusGuideBindings=JsonSerializer.Deserialize<ImmutableArray<LocalOculusGuideBinding>>(values.GetString(5)),
            UniqueAvatarGauge=values.GetInt32(7),TreasureGauge=checked((uint)values.GetInt64(6))
        }),receipts.Memo);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
    {
        if(next.AccountCargoGold!=before.AccountCargoGold||next.Gold!=before.Gold||next.Coin!=before.Coin||next.Cera!=before.Cera||next.Receipts!=before.Receipts||!LocalItemRules.SameCashPurchases(before,next)
            ||!LocalOculusGuideBindingRules.Same(before,next))
            throw new InvalidDataException("Inventory move cannot change a wallet or receipt");
        if(next.PersonalCargoCapacity!=before.PersonalCargoCapacity || next.AccountCargoCapacity!=before.AccountCargoCapacity || next.BagExpansion!=before.BagExpansion
            || !LocalAssetsRules.ConservesMoveQuantities(expected,before,next))throw new InvalidDataException("Inventory move must conserve every frozen asset quantity and container capacity");
        return PrepareGameplayChangeAsync(expected,before,expected.Selected! with {Weapon=next.Equipped},next,token);
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAncientHeroLuckyBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,luckyBox:plan,luckyBoxTowns:towns,contractGrant:plan.ContractGrant);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petCare:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalPetGrowthPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petGrowth:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetRenameAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetRenamePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,rename:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetHatchAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetHatchPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,before,null,token,hatch:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetEvolutionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalPetEvolutionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petEvolution:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAutomaticRepairPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,automaticRepair:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareHpMpRecoveryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalHpMpRecoveryPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,hpMpRecovery:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSevenBuffAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalSevenBuffPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,sevenBuff:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDyePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,dye:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareRuneReconfigurationAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalRuneReconfigurationPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,runeReconfiguration:plan,townScene:plan.TownScene);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,skillMaterial:plan,skillMaterialTemplates:templates);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalInventoryAction action,
        LocalChannelTownScene? scene,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,townScene:scene,
            allowPetArtifactDisassembly:action==LocalInventoryAction.Disassemble);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalChannelTownScene scene,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,townScene:scene);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof proof,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token,contractGrant:proof);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCloneMoveAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,before,null,token,cloneMove:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareNpcPurchaseAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalNpcTradeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,character,next,null,token,npcPurchase:proof,npcCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSeriaExchangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,seriaPurchase:proof,seriaCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareFreeCashPurchaseAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalCashFreePurchaseProof proof,
        ILocalCommerceCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,freePurchase:proof,freeCatalog:catalog,freeTemplates:templates);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,accountCargoGold:command,accountCargoCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,accountCargoOpen:open,accountCargoCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,repairCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareEquipmentCraftAsync(expected,before,next,catalog,templates,token,null);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token,
        LocalChannelTownScene? townScene)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,craftCatalog:catalog,craftTemplates:templates,townScene:townScene);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCrystalSelectionPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,crystalSelection:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareContainerCouponAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalContainerCouponPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,containerCoupon:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareCargoStageGiftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCargoStageGiftPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,cargoStageGift:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareQualityBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalQualityBoxPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,qualityBox:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarAbilityChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarAbility:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillStyleCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,skillStyle:purchase,premiumCatalog:catalog,
            freeTemplates:templates,premiumAvatars:avatars,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDurabilityAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEquipmentDurabilityPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,durability:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,compound:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAbsoluteAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,absoluteCompound:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareUniqueAvatarAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,uniqueAvatar:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDrillAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDrillPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,drill:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblem:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentEmblemPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,equipmentEmblem:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentSocketAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentSocketPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,equipmentSocket:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemUpgradePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblemUpgrade:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarConversionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarConversionPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,conversion:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblemCompound:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarDisassembly:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAuraSkinAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraSkinPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,auraSkin:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,tutorial:plan);
    private async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeCore(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalPlayerMailPlan? playerMail,CancellationToken token,LocalCommunicatorPlan? communicator=null,
        ILocalCommerceCatalog? repairCatalog=null,ILocalEquipmentCraftCatalog? craftCatalog=null,ILocalItemTemplates? craftTemplates=null,LocalAvatarDyePlan? dye=null,LocalRuneReconfigurationPlan? runeReconfiguration=null,
        LocalCashFreePurchaseProof? freePurchase=null,ILocalCommerceCatalog? freeCatalog=null,ILocalItemTemplates? freeTemplates=null,LocalPetHatchPlan? hatch=null,LocalCharacterRenameGrantPlan? characterRename=null,LocalPetCarePlan? petCare=null,LocalPetGrowthPlan? petGrowth=null,LocalPetRenamePlan? rename=null,
        LocalPremiumPurchase? premium=null,ILocalCommerceCatalog? premiumCatalog=null,ILocalCashAvatarCatalog? premiumAvatars=null,
        LocalBattlePassPlan? battlePass=null,ILocalItemTemplates? battlePassTemplates=null,
        LocalBattlePassMissionPlan? battlePassMission=null,LocalBattlePassCombatProof? battlePassCombat=null,LocalSkillMaterialConsumePlan? skillMaterial=null,ILocalItemTemplates? skillMaterialTemplates=null,
        LocalAncientHeroLuckyBoxPlan? luckyBox=null,ILocalTownRoutes? luckyBoxTowns=null,bool? accountCargoOpen=null,ILocalCommerceCatalog? accountCargoCatalog=null,
        ILocalSkillCatalog? skillCatalog=null,LocalSkillMasterExpiry? skillMasterExpiry=null,LocalAutomaticAwakeningRecovery? awakeningRecovery=null,
        LocalAutomaticRepairPlan? automaticRepair=null,LocalSevenBuffPlan? sevenBuff=null,LocalHpMpRecoveryPlan? hpMpRecovery=null,
        LocalCrystalSelectionPlan? crystalSelection=null,LocalEquipmentDurabilityPlan? durability=null,LocalSkillStylePurchase? skillStyle=null,LocalTeleportPlan? teleport=null,LocalAvatarAbilityChangePlan? avatarAbility=null,
        LocalAvatarCompoundPlan? compound=null,LocalAbsoluteAvatarPlan? absoluteCompound=null,LocalUniqueAvatarPlan? uniqueAvatar=null,
        LocalAvatarDrillPlan? drill=null,LocalAvatarConversionPlan? conversion=null,LocalAvatarDisassemblyPlan? avatarDisassembly=null,LocalEmblemCompoundPlan? emblemCompound=null,LocalAuraSkinPlan? auraSkin=null,
        LocalQualityBoxPlan? qualityBox=null,LocalContainerCouponPlan? containerCoupon=null,LocalCargoStageGiftPlan? cargoStageGift=null,LocalSeriaExchangeProof? seriaPurchase=null,ILocalCommerceCatalog? seriaCatalog=null,LocalNpcTradeProof? npcPurchase=null,ILocalCommerceCatalog? npcCatalog=null,LocalAvatarCloneMovePlan? cloneMove=null,LocalAccountCargoGoldCommand? accountCargoGold=null,
        LocalEmblemPlan? emblem=null,LocalEquipmentEmblemPlan? equipmentEmblem=null,LocalEquipmentSocketPlan? equipmentSocket=null,
        LocalEmblemUpgradePlan? emblemUpgrade=null,LocalContractGrantProof? contractGrant=null,LocalTutorialCompletionPlan? tutorial=null,
        LocalPetEvolutionPlan? petEvolution=null,LocalChannelTownScene? townScene=null,LocalDamageFontPlan? damageFont=null,
        LocalBattlePassExperienceItemPlan? battlePassExperienceItem=null,bool allowPetArtifactDisassembly=false)
    {
        LocalAssetsRules.Validate(before,expected);
        townScene?.RequireTown(expected);
        if(damageFont is not null)
        {
            LocalDamageFontRules.ValidatePlan(expected,before,damageFont);
            if(!LocalItemRules.SameAssets(next,damageFont.Assets)
                ||!LocalAssetsRules.SameAccountFacts(expected with {Selected=nextCharacter},expected with {Selected=damageFont.Character}))
                throw new InvalidDataException("Damage-font writer differs from its frozen character and asset proof");
        }
        if(tutorial is not null)LocalTutorialRules.Validate(expected,before,tutorial);
        else if(nextCharacter.Gameplay.Tutorial!=expected.Selected!.Gameplay.Tutorial)
            throw new InvalidDataException("Tutorial progress requires its dedicated durable proof");
        if(cloneMove is not null)
        {
            LocalAvatarCloneMoveRules.ValidatePlan(expected,before,cloneMove);
            if(!LocalAssetsRules.SameAccountFacts(expected with {Selected=cloneMove.Character},expected with {Selected=nextCharacter})
                ||!LocalItemRules.SameAssets(before,next))throw new InvalidDataException("Clone move storage proof differs from the complete proposed change");
        }
        if(crystalSelection is not null)LocalCrystalContractRules.ValidatePlan(expected,before,crystalSelection);
        if(next.Owner!=before.Owner||next.Epoch!=before.Epoch||next.CharacterId!=before.CharacterId||nextCharacter.Id!=before.CharacterId)
            throw new InvalidDataException("Gameplay plan changes the owner identity");
        if(accountCargoGold is not null)LocalAccountCargoGoldRules.Validate(expected,before,next,accountCargoGold,accountCargoCatalog!);
        if(accountCargoOpen is {} opening)LocalAccountCargoUpgradeRules.Validate(expected,before,next,opening,accountCargoCatalog!);
        if(luckyBox is not null)LocalAncientHeroLuckyBoxRules.ValidatePlan(expected,before,luckyBox,luckyBoxTowns!);
        if(skillMaterial is not null)LocalSkillMaterialConsumeRules.ValidatePlan(expected,before,skillMaterial,skillMaterialTemplates!);
        if(communicator is not null)LocalCommunicatorRules.ValidatePlan(expected,before,communicator);
        if(automaticRepair is not null)LocalAutomaticRepairRules.ValidatePlan(expected,before,automaticRepair);
        if(sevenBuff is not null)LocalSevenBuffRules.ValidatePlan(expected,before,sevenBuff);
        if(hpMpRecovery is not null)LocalHpMpRecoveryRules.ValidatePlan(expected,before,hpMpRecovery);
        if(containerCoupon is not null)LocalContainerCouponRules.ValidatePlan(expected,before,containerCoupon);
        if(cargoStageGift is not null)LocalCargoStageGiftRules.ValidatePlan(expected,before,cargoStageGift);
        if(qualityBox is not null)LocalQualityBoxRules.ValidatePlan(expected,before,qualityBox);
        if(teleport is not null)LocalTeleportRules.Validate(expected,before,teleport);
        if(avatarAbility is not null)LocalAvatarAbilityChangeRules.ValidatePlan(expected,before,avatarAbility);
        if(durability is not null)LocalEquipmentDurabilityRules.ValidatePlan(expected,before,durability);
        if(auraSkin is not null)LocalAuraSkinRules.ValidatePlan(expected,before,auraSkin);
        if(dye is not null)LocalAvatarDyeRules.ValidatePlan(expected,before,dye);
        if(runeReconfiguration is not null)LocalRuneReconfigurationRules.ValidatePlan(expected,before,runeReconfiguration);
        if(hatch is not null)LocalPetHatchRules.ValidatePlan(expected,before,hatch);
        if(petEvolution is not null)LocalPetEvolutionRules.ValidatePlan(expected,before,petEvolution);
        if(characterRename is not null)LocalCharacterRenameRules.ValidatePlan(expected,before,characterRename);
        if(petCare is not null)LocalPetCareRules.ValidatePlan(expected,before,petCare);
        if(petGrowth is not null)LocalPetGrowthRules.ValidatePlan(expected,before,petGrowth);
        if(rename is not null)LocalPetRenameRules.ValidatePlan(expected,before,rename);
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
        if(emblemUpgrade is not null)LocalEmblemUpgradeRules.ValidatePlan(expected,before,emblemUpgrade);
        if(conversion is not null)LocalAvatarConversionRules.ValidatePlan(expected,before,conversion);
        if(avatarDisassembly is not null)LocalAvatarDisassemblyRules.ValidatePlan(expected,before,avatarDisassembly);
        if(emblemCompound is not null)LocalEmblemCompoundRules.ValidatePlan(expected,before,emblemCompound);
        if(skillStyle is not null)LocalSkillStyles.ValidatePurchase(expected,before,nextCharacter,next,skillStyle,premiumCatalog!,freeTemplates!,premiumAvatars,skillCatalog!);
        var verifiedCharacter=communicator is null?nextCharacter:LocalCommunicatorRules.RestoreOrigin(nextCharacter,expected.Selected!);
        if(crystalSelection is not null)verifiedCharacter=LocalCrystalContractRules.RestoreSelection(verifiedCharacter,expected.Selected!);
        if(dye is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(runeReconfiguration is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(cloneMove is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(hatch is not null)verifiedCharacter=LocalPetHatchRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(petEvolution is not null)verifiedCharacter=LocalPetEvolutionRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(skillMasterExpiry is not null||awakeningRecovery is not null)verifiedCharacter=verifiedCharacter with {Gameplay=expected.Selected!.Gameplay};
        if(automaticRepair is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(sevenBuff is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(teleport is not null)verifiedCharacter=LocalTeleportRules.RestoreOrigin(nextCharacter,expected.Selected!);
        if(avatarAbility is not null)verifiedCharacter=LocalAvatarAbilityChangeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(characterRename is not null)verifiedCharacter=LocalCharacterRenameRules.Restore(verifiedCharacter,expected.Selected!);
        if(petCare is not null)verifiedCharacter=LocalPetCareRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(petGrowth is not null)verifiedCharacter=LocalPetGrowthRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(rename is not null)verifiedCharacter=LocalPetRenameRules.RestoreDetails(verifiedCharacter,expected.Selected!);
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
        var verifiedAssets=skillStyle is null&&premium is null&&battlePass is null&&battlePassMission is null&&battlePassExperienceItem is null?next:next with {Premium=before.Premium};
        if(luckyBox is not null)verifiedAssets=verifiedAssets with {TreasureGauge=before.TreasureGauge};
        if(automaticRepair is not null)verifiedAssets=LocalAutomaticRepairRules.RestoreTargets(before,verifiedAssets,automaticRepair);
        if(containerCoupon is not null)verifiedAssets=LocalContainerCouponRules.RestoreCapacity(before,verifiedAssets);
        if(cargoStageGift is not null)verifiedAssets=verifiedAssets with {PersonalCargoCapacity=before.PersonalCargoCapacity};
        if(qualityBox is not null)verifiedAssets=LocalQualityBoxRules.RestoreTarget(before,verifiedAssets,qualityBox);
        if(durability is not null)verifiedAssets=LocalEquipmentDurabilityRules.RestoreTarget(before,verifiedAssets,durability);
        if(accountCargoGold is not null)verifiedAssets=verifiedAssets with {AccountCargoGold=before.AccountCargoGold};
        if(accountCargoOpen is not null)verifiedAssets=verifiedAssets with {AccountCargoCapacity=before.AccountCargoCapacity};
        if(compound is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(absoluteCompound is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(uniqueAvatar is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(drill is not null)verifiedCharacter=LocalAvatarDrillRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(conversion is not null)verifiedCharacter=LocalAvatarConversionRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(avatarDisassembly is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(uniqueAvatar is not null)verifiedAssets=verifiedAssets with {UniqueAvatarGauge=before.UniqueAvatarGauge};
        ImmutableHashSet<Guid>? socketedItems=null;
        if(equipmentEmblem is not null)socketedItems=LocalEquipmentEmblemRules.SocketedItems(equipmentEmblem);
        if(equipmentSocket is not null)socketedItems=(socketedItems??ImmutableHashSet<Guid>.Empty).Union(LocalEquipmentSocketRules.SocketedItems(equipmentSocket));
        if(emblemUpgrade is not null)socketedItems=(socketedItems??ImmutableHashSet<Guid>.Empty).Union(LocalEmblemUpgradeRules.SocketedItems(emblemUpgrade));
        LocalAssetsRules.ValidateGameplayPlan(expected,before,verifiedCharacter,verifiedAssets,repairCatalog,craftCatalog,craftTemplates,freePurchase,freeCatalog,freeTemplates,seriaPurchase,seriaCatalog,npcPurchase,npcCatalog,
            emblem is null?null:LocalEmblemRules.SocketedAvatars(emblem),socketedItems,contractGrant,townScene:townScene,allowPetArtifactDisassembly:allowPetArtifactDisassembly);
        LocalAssetCarryingRules.ValidateTransition(expected,before,next,nextCharacter);
        if(playerMail is not null)LocalPlayerMailValidation.ValidatePlan(expected,before,playerMail);
        if(battlePassCombat is not null)_=battlePassCombat.Events(expected,before,next);
        LocalBattlePassGameplayProgress? progressProof=_battlePassDefinition is {} passDefinition&&playerMail is null
            ?new(passDefinition,_battlePassClock(),battlePassCombat,skillMaterial):null;
        var progressed=progressProof?.Apply(expected,before,nextCharacter,next)??next;
        if(progressed.Premium==next.Premium)progressProof=null;
        bool unchanged=LocalItemRules.SameAssets(before,next) && nextCharacter.Level==expected.Selected!.Level && nextCharacter.State==expected.Selected.State
            && nextCharacter.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(expected.Selected.Stats.Values.OrderBy(p=>p.Key))
            && LocalItemRules.SameProfile(nextCharacter.Gameplay,expected.Selected.Gameplay) && playerMail is null
            && LocalTownRules.Point(nextCharacter)==LocalTownRules.Point(expected.Selected)&&progressProof is null;
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenAssetsDatabase(token);transaction=db.BeginTransaction(deferred:unchanged);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var (actual,receiptBefore)=await ReadAssetsAndReceipts(db,transaction,current,token);
            if(tutorial is not null)LocalTutorialRules.Validate(current,actual,tutorial);
            else if(nextCharacter.Gameplay.Tutorial!=current.Selected!.Gameplay.Tutorial)
                throw new InvalidDataException("Tutorial progress changed during preparation");
            if(cloneMove is not null)LocalAvatarCloneMoveRules.ValidatePlan(current,actual,cloneMove);
            if(damageFont is not null)LocalDamageFontRules.ValidatePlan(current,actual,damageFont);
            if(crystalSelection is not null)LocalCrystalContractRules.ValidatePlan(current,actual,crystalSelection);
            if(!LocalItemRules.SameAssets(actual,before))throw new LocalEntryLeaseException();
            townScene?.RequireTown(current);
            LocalOculusGuideBindingRules.ValidateTransition(actual,next);
            if(accountCargoGold is not null)LocalAccountCargoGoldRules.Validate(current,actual,next,accountCargoGold,accountCargoCatalog!);
            if(luckyBox is not null)LocalAncientHeroLuckyBoxRules.ValidatePlan(current,actual,luckyBox,luckyBoxTowns!);
            if(repairCatalog is not null)_=LocalEquipmentRepairRules.ValidateTransition(current,actual,current.Selected!,next,repairCatalog);
            if(craftCatalog is not null)_=LocalEquipmentCraftRules.ValidateTransition(current,actual,current.Selected!,next,craftCatalog,craftTemplates,townScene);
            LocalAssetCarryingRules.ValidateTransition(current,actual,next,nextCharacter);
            if(playerMail is not null)RevalidatePlayerMail(current,actual,playerMail);
            if(skillMaterial is not null)LocalSkillMaterialConsumeRules.ValidatePlan(current,actual,skillMaterial,skillMaterialTemplates!);
            if(communicator is not null)LocalCommunicatorRules.ValidatePlan(current,actual,communicator);
            if(automaticRepair is not null)LocalAutomaticRepairRules.ValidatePlan(current,actual,automaticRepair);
            if(sevenBuff is not null)LocalSevenBuffRules.ValidatePlan(current,actual,sevenBuff);
            if(hpMpRecovery is not null)LocalHpMpRecoveryRules.ValidatePlan(current,actual,hpMpRecovery);
            if(containerCoupon is not null)LocalContainerCouponRules.ValidatePlan(current,actual,containerCoupon);
            if(cargoStageGift is not null)LocalCargoStageGiftRules.ValidatePlan(current,actual,cargoStageGift);
            if(qualityBox is not null)LocalQualityBoxRules.ValidatePlan(current,actual,qualityBox);
            if(teleport is not null)LocalTeleportRules.Validate(current,actual,teleport);
            if(avatarAbility is not null)LocalAvatarAbilityChangeRules.ValidatePlan(current,actual,avatarAbility);
            if(durability is not null)LocalEquipmentDurabilityRules.ValidatePlan(current,actual,durability);
            if(dye is not null)LocalAvatarDyeRules.ValidatePlan(current,actual,dye);
            if(runeReconfiguration is not null)LocalRuneReconfigurationRules.ValidatePlan(current,actual,runeReconfiguration);
            if(hatch is not null)LocalPetHatchRules.ValidatePlan(current,actual,hatch);
            if(petEvolution is not null)LocalPetEvolutionRules.ValidatePlan(current,actual,petEvolution);
            if(characterRename is not null)LocalCharacterRenameRules.ValidatePlan(current,actual,characterRename);
            if(petCare is not null)LocalPetCareRules.ValidatePlan(current,actual,petCare);
            if(petGrowth is not null)LocalPetGrowthRules.ValidatePlan(current,actual,petGrowth);
            if(rename is not null)LocalPetRenameRules.ValidatePlan(current,actual,rename);
            if(auraSkin is not null)LocalAuraSkinRules.ValidatePlan(current,actual,auraSkin);
            if(compound is not null)LocalAvatarCompoundRules.ValidatePlan(current,actual,compound);
            if(absoluteCompound is not null)LocalAbsoluteAvatarRules.ValidatePlan(current,actual,absoluteCompound);
            if(uniqueAvatar is not null)LocalUniqueAvatarRules.ValidatePlan(current,actual,uniqueAvatar);
            if(drill is not null)LocalAvatarDrillRules.ValidatePlan(current,actual,drill);
            if(emblem is not null)LocalEmblemRules.ValidatePlan(current,actual,emblem);
            if(equipmentEmblem is not null)LocalEquipmentEmblemRules.ValidatePlan(current,actual,equipmentEmblem);
            if(equipmentSocket is not null)LocalEquipmentSocketRules.ValidatePlan(current,actual,equipmentSocket);
            if(emblemUpgrade is not null)LocalEmblemUpgradeRules.ValidatePlan(current,actual,emblemUpgrade);
            if(conversion is not null)LocalAvatarConversionRules.ValidatePlan(current,actual,conversion);
            if(avatarDisassembly is not null)LocalAvatarDisassemblyRules.ValidatePlan(current,actual,avatarDisassembly);
            if(emblemCompound is not null)LocalEmblemCompoundRules.ValidatePlan(current,actual,emblemCompound);
            if(premium is not null)LocalPremiumRules.ValidatePlan(current,actual,nextCharacter,next,premium,premiumCatalog!,premiumAvatars,freeTemplates);
            if(skillMasterExpiry is not null)LocalSkillMasterRules.ValidatePlan(current,nextCharacter,skillMasterExpiry,skillCatalog!);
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
            if(unchanged)
            {token.ThrowIfCancellationRequested();return new AssetsWrite(db,transaction,expected,before);}
            var identityIndex=await ReadGlobalAssetIdentityIndex(db,transaction,current,token);var used=identityIndex.Identities;
            Guid Allocate(){Guid id;do{id=Guid.NewGuid();}while(!used.Add(id));return id;}
            uint AllocatePetSerial()
            {
                // The allocator belongs to this same SQLite transaction: dispose/fault rolls it back with the grant.
                using var command=db.CreateCommand();command.Transaction=transaction;
                command.CommandText="""
                    UPDATE local_asset_sequences SET next=MAX(next,$minimum)+1
                    WHERE name='pet_serial' AND MAX(next,$minimum)<=4294967295 RETURNING next-1;
                    """;
                command.Parameters.AddWithValue("$minimum",identityIndex.Serials.Count==0?1L:checked((long)identityIndex.Serials.Max()+1));
                object? value=command.ExecuteScalar();token.ThrowIfCancellationRequested();
                if(value is null || value is DBNull)throw new InvalidDataException("Native pet serial allocator is exhausted or absent");
                uint serial=checked((uint)Convert.ToInt64(value));
                if(!identityIndex.Serials.Add(serial))throw new InvalidDataException("Native pet serial duplicates a saved pet");return serial;
            }
            var materialized=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==Guid.Empty?x with {InstanceId=Allocate()}:x));
            long revision=checked(before.Revision+1);
            bool shared=next.AccountCargoGold!=before.AccountCargoGold||next.UniqueAvatarGauge!=before.UniqueAvatarGauge||next.Cera!=before.Cera||next.Premium!=before.Premium||next.TreasureGauge!=before.TreasureGauge||next.AccountCargoCapacity!=before.AccountCargoCapacity||!SameCargo(before,next)||!LocalItemRules.SameCashPurchases(before,next)||!LocalOculusGuideBindingRules.Same(before,next);
            materialized=materialized with {Revision=revision,LastMove=next.LastMove,
                AccountRevision=shared?checked(before.AccountRevision+1):before.AccountRevision};
            var completeGrants=LocalAssetMutations.Granted(before,materialized);
            var plannedReceipts=LocalReceiptChanges.NewReceipts(before,next);
            materialized=LocalReceiptChanges.MapNewReceipts(before,materialized,receipt=>receipt with
                {Revision=revision,Grants=LocalReceiptChanges.MaterializedGrants(receipt,materialized,completeGrants),PlannedGrants=default});
            LocalReceiptChanges.ValidatePickupGrantTotals(plannedReceipts,materialized,completeGrants);
            materialized=materialized with {Exchange=LocalFateExchangeRules.Materialize(before,next,materialized),PendingExchange=null};
            battlePassCombat?.ValidateMaterialized(current,actual,materialized);
            var character=nextCharacter with {Revision=revision,Gameplay=nextCharacter.Gameplay.MaterializePendingAssets(Allocate)
                .MaterializeSpecialAssets(Allocate,AllocatePetSerial)};
            if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(nextCharacter.Gameplay,character.Gameplay))
                throw new InvalidDataException("Prepared special assets differ from their complete frozen plan");
            materialized=materialized with {Receipts=materialized.Receipts.SetItems(materialized.Receipts
                .Where(p=>!before.Receipts.ContainsKey(p.Key)&&!p.Value.SpecialGrants.IsDefault)
                .Select(p=>new KeyValuePair<string,LocalRewardReceipt>(p.Key,p.Value with
                {SpecialGrants=LocalSpecialReceiptRules.Materialize(p.Value.SpecialGrants,nextCharacter.Gameplay,character.Gameplay)})))};
            var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,materialized);
            LocalCharacter? mailRecipient=null;
            if(playerMail is not null)
            {
                mailRecipient=playerMail.Recipient with {Revision=checked(playerMail.Recipient.Revision+1),
                    Gameplay=playerMail.Recipient.Gameplay.MaterializePendingAssets(Allocate)};
                proposed=proposed with {Characters=proposed.Characters.Select(c=>c.Id==mailRecipient.Id?mailRecipient:c).ToImmutableArray()};
                LocalPlayerMailValidation.ValidatePrepared(expected,before,playerMail,proposed,materialized);
            }
            materialized=BindCarrySnapshot(proposed,materialized);
            LocalAssetsRules.Validate(materialized,proposed);
            var reserved=proposed.Selected!.Gameplay.ReservedAssets();
            if(reserved.Any(x=>x.InstanceId==Guid.Empty)||reserved.Select(x=>x.InstanceId).Distinct().Count()!=reserved.Length
                || reserved.Any(x=>LocalItemRules.All(materialized).Any(y=>y.InstanceId==x.InstanceId)))
                throw new InvalidDataException("Reserved assets duplicate an inventory identity");
            SaveReceiptJson(db,transaction,character.Id,materialized.Receipts,receiptBefore,token);
            using(var update=db.CreateCommand())
            {
                string positionColumns=communicator is null&&teleport is null?"":",town=$town,area=$area,x=$x,y=$y,direction=$direction";
                if(teleport is not null)positionColumns+=",return_town=$returnTown,return_area=$returnArea,return_x=$returnX,return_y=$returnY,return_direction=$returnDirection";
                update.Transaction=transaction;update.CommandText=$"""
                    UPDATE local_entry_characters SET revision=$nextRevision,level=$level,stats_json=$stats,gameplay_json=$gameplay,
                        gold=$gold,coin=$coin,personal_capacity_100=$capacity,state=$state,bag_expansion=$bagExpansion{positionColumns}
                    WHERE id=$id AND account='local' AND revision=$revision
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch
                        AND phase=$phase AND selected_id=$id AND asset_revision=$assetRevision AND cera=$oldCera);
                    """;
                update.Parameters.AddWithValue("$id",character.Id);update.Parameters.AddWithValue("$revision",before.Revision);
                update.Parameters.AddWithValue("$nextRevision",revision);update.Parameters.AddWithValue("$level",character.Level);
                update.Parameters.AddWithValue("$state",character.State);
                if(communicator is not null||teleport is not null)
                {
                    update.Parameters.AddWithValue("$town",character.Town);update.Parameters.AddWithValue("$area",character.Area);
                    update.Parameters.AddWithValue("$x",character.X);update.Parameters.AddWithValue("$y",character.Y);update.Parameters.AddWithValue("$direction",character.Direction);
                }
                if(teleport is not null)
                {
                    update.Parameters.AddWithValue("$returnTown",character.RoomReturnPoint is {} r1?(object)r1.Town:DBNull.Value);
                    update.Parameters.AddWithValue("$returnArea",character.RoomReturnPoint is {} r2?(object)r2.Area:DBNull.Value);
                    update.Parameters.AddWithValue("$returnX",character.RoomReturnPoint is {} r3?(object)r3.X:DBNull.Value);
                    update.Parameters.AddWithValue("$returnY",character.RoomReturnPoint is {} r4?(object)r4.Y:DBNull.Value);
                    update.Parameters.AddWithValue("$returnDirection",character.RoomReturnPoint is {} r5?(object)r5.Direction:DBNull.Value);
                }
                update.Parameters.AddWithValue("$stats",JsonSerializer.Serialize(character.Stats));update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,character.Id,character.Gameplay,token));
                update.Parameters.AddWithValue("$gold",materialized.Gold);update.Parameters.AddWithValue("$coin",materialized.Coin);
                update.Parameters.AddWithValue("$capacity",materialized.PersonalCargoCapacity);
                update.Parameters.AddWithValue("$bagExpansion",materialized.BagExpansion);
                update.Parameters.AddWithValue("$assetRevision",before.AccountRevision);update.Parameters.AddWithValue("$oldCera",before.Cera);LocalExpected(update,expected);
                if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            if(mailRecipient is not null)
                await SavePlayerMailRecipient(db,transaction,expected,playerMail!.Recipient.Revision,mailRecipient,token);
            if(shared)
            {
                using var wallet=db.CreateCommand();wallet.Transaction=transaction;wallet.CommandText="""
                    UPDATE local_entry_accounts SET cera=$cera,cargo_gold=$cargoGold,asset_revision=$next,cargo_capacity=$capacity,treasure_gauge=$gauge,unique_avatar_gauge=$uniqueGauge,oculus_guide_bindings_json=$oculusBindings
                    WHERE account='local' AND owner=$owner AND epoch=$epoch AND asset_revision=$old AND cera=$before AND cargo_gold=$oldCargoGold AND treasure_gauge=$oldGauge;
                    """;
                wallet.Parameters.AddWithValue("$uniqueGauge",materialized.UniqueAvatarGauge);
                wallet.Parameters.AddWithValue("$cargoGold",materialized.AccountCargoGold);wallet.Parameters.AddWithValue("$oldCargoGold",before.AccountCargoGold);
                wallet.Parameters.AddWithValue("$cera",materialized.Cera);wallet.Parameters.AddWithValue("$next",materialized.AccountRevision);
                wallet.Parameters.AddWithValue("$capacity",materialized.AccountCargoCapacity);wallet.Parameters.AddWithValue("$old",before.AccountRevision);
                wallet.Parameters.AddWithValue("$oculusBindings",JsonSerializer.Serialize(materialized.OculusGuideBindings));
                wallet.Parameters.AddWithValue("$gauge",(long)materialized.TreasureGauge);wallet.Parameters.AddWithValue("$oldGauge",(long)before.TreasureGauge);
                wallet.Parameters.AddWithValue("$before",before.Cera);wallet.Parameters.AddWithValue("$owner",expected.OwnerGuid.ToString("N"));wallet.Parameters.AddWithValue("$epoch",expected.Epoch);
                if(await wallet.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            foreach(var purchase in materialized.CashPurchases.Where(p=>before.CashPurchases.GetValueOrDefault(p.Key)!=p.Value))
            {
                using var history=db.CreateCommand();history.Transaction=transaction;
                history.CommandText="INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',$id,$period,$count) ON CONFLICT(account,restriction_id,period_start) DO UPDATE SET count=excluded.count";
                uint stored=purchase.Value.Count==0&&LocalNpcPurchaseRules.IsCounter(purchase.Key)?EmptyNpcQuota:purchase.Value.Count;
                history.Parameters.AddWithValue("$id",(long)purchase.Key);history.Parameters.AddWithValue("$period",purchase.Value.PeriodStart);history.Parameters.AddWithValue("$count",(long)stored);
                await history.ExecuteNonQueryAsync(token);
            }
            await SaveAssetRows(db,transaction,before,materialized,token);
            await SavePremium(db,transaction,before,materialized,token);
            await AppendFateExchange(db,transaction,before,next,materialized,token);
            var saved=await ReadLocalSnapshot(db,transaction,token);var savedAssets=await ReadAssets(db,transaction,saved,token);
            _=await ReadGlobalAssetIdentityIndex(db,transaction,saved,token);
            LocalAssetsRules.Validate(savedAssets,saved);
            var facts=saved with {EmptyRosterProbe=proposed.EmptyRosterProbe,LastSceneTransition=proposed.LastSceneTransition};
            if(!LocalAssetsRules.SameAccountFacts(facts,proposed)||!LocalItemRules.SameAssets(savedAssets,materialized))
                throw new InvalidDataException("Stored gameplay facts differ from the authorized complete mutation");
            token.ThrowIfCancellationRequested();return new AssetsWrite(db,transaction,proposed,materialized,progressProof);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("AssetsPrepare",ex);throw;
        }
    }
    private static bool SameCargo(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        var a=LocalItemRules.All(before).Where(x=>LocalItemRules.SharedLocation(x.Location)||LocalSharedMaterialRules.IsShared(x)).ToArray();
        var b=LocalItemRules.All(next).Where(x=>LocalItemRules.SharedLocation(x.Location)||LocalSharedMaterialRules.IsShared(x)).ToArray();
        return a.Length==b.Length&&a.All(x=>b.Any(y=>LocalItemRules.Same(x,y)));
    }
    private sealed class AssetsWrite(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot proposed,LocalAssetsSnapshot assets,LocalBattlePassGameplayProgress? battlePassProgress=null) : IPreparedLocalAssetsWrite
    {
        private bool _finished;private int _disposed;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>battlePassProgress;
        public LocalAccountSnapshot ProposedAccount=>proposed;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit()
        {
            try{transaction.Commit();_finished=true;}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19)
            {
                bool rolledBack=false;try{transaction.Rollback();rolledBack=true;}catch(Exception){ }
                if(!rolledBack)throw;_finished=true;throw new LocalEntryPersistenceException("AssetsCommit",ex);
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            try{if(!_finished)transaction.Rollback();}
            finally{try{transaction.Dispose();}finally{db.Dispose();}}
        }
    }
}
