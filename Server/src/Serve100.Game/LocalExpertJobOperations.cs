using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalExpertJobOperation { Learn,Craft,Enchant,Repair,Upgrade,Disassemble,Extract,GiveUp }
public sealed record LocalExpertJobCommand(ushort Sequence,LocalExpertJobOperation Operation,uint Recipe=0,
    ushort Count=1,short SourceSlot=-1,byte TargetList=0,ushort TargetSlot=ushort.MaxValue,ushort Owner=0):SessionCommand
{
    public ImmutableArray<ushort> SourceSlots {get;init;}=[];
    public byte RequestJob {get;init;}
    public ushort ToolSlot {get;init;}=ushort.MaxValue;
    public bool SameRequest(LocalExpertJobCommand other)=>this with {SourceSlots=[]}==other with {SourceSlots=[]}&&SourceSlots.SequenceEqual(other.SourceSlots);
}
public sealed record LocalExpertJobResult(ushort Successes,ushort Failures,ImmutableArray<LocalExpertJobMaterial> Products)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalExpertJobTutorialCredit? Tutorial {get;init;}
}
public sealed record LocalExpertJobPlan(LocalExpertJobCommand Request,int Seed,long At,LocalCharacter Character,
    LocalAssetsSnapshot Assets,LocalExpertJobResult Result,ILocalExpertJobCatalog Catalog,ILocalItemTemplates Templates,
    ILocalEquipmentCraftCatalog Equipment,ILocalCommerceCatalog Commerce,ILocalClient110GrowthCatalog? Growth110=null,
    LocalChannelTownScene? TownScene=null);

public static class LocalExpertJobOperations
{
    public static LocalExpertJobPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalExpertJobCommand request,
        ILocalExpertJobCatalog catalog,ILocalItemTemplates templates,ILocalEquipmentCraftCatalog equipment,ILocalCommerceCatalog commerce,
        int seed,long now,ILocalClient110GrowthCatalog? growth110=null,LocalChannelTownScene? townScene=null)
    {
        LocalEquipmentCraftRules.RequireTown(account,townScene);LocalAssetsRules.Validate(before,account);
        var character=account.Selected!;var serviceCharacter=townScene?.TownCharacter(account)??character;var state=character.Gameplay.ExpertJob??throw new InvalidDataException("Character has no expert job");
        LocalExpertJobRules.Validate(state);
        var definition=catalog.FindJob(state.Job)??throw new InvalidDataException("Expert-job rules are unavailable");
        if(request.Owner!=0&&request.Owner!=character.Id)throw new InvalidDataException("Expert service owner is not the current character");
        if(request.Count is 0 or >100)throw new InvalidDataException("Expert operation count exceeds native batch bounds");
        var random=new Random(seed);var payments=new Dictionary<uint,uint>();var direct=new List<LocalAssetDebit>();
        var products=new Dictionary<uint,uint>();long gold=0;uint gained=0;ushort successes=0,failures=0;
        LocalItemAsset? target=null;LocalItemAsset? changed=null;uint beadProduct=0;byte beadUpgrade=0;
        LocalExpertJobState nextState=state;
        var profile=character.Gameplay;
        switch(request.Operation)
        {
            case LocalExpertJobOperation.Learn:
            {
                if(request.Count!=1)throw new InvalidDataException("Recipe learning consumes one recipe");
                var source=Source(before,request.SourceSlot,now);
                if(request.Recipe!=source.Template.TemplateId)throw new InvalidDataException("Recipe identity differs from the selected learning item");
                var recipe=catalog.FindRecipe(source.Template.TemplateId)??throw new InvalidDataException("Recipe is unavailable or retired");
                RequireRecipe(recipe,state,false);
                if(state.Recipes.Contains(recipe.RecipeId))throw new InvalidDataException("Recipe is already learned");
                direct.Add(new(source.InstanceId,1,source));nextState=state with {Recipes=state.Recipes.Add(recipe.RecipeId)};successes=1;
                break;
            }
            case LocalExpertJobOperation.Enchant:
            {
                var attempt=PlanEnchant(before,state,definition,request,catalog,equipment,random,now);
                direct.AddRange(attempt.Debits);
                target=attempt.Target;changed=attempt.Changed;
                nextState=state with {Durability=checked((ushort)(state.Durability-attempt.DurabilityLoss))};
                gained=attempt.Experience;
                successes=attempt.Success?(ushort)1:(ushort)0;
                failures=attempt.Success?(ushort)0:(ushort)1;
                break;
            }
            case LocalExpertJobOperation.Craft:
            {
                var recipe=catalog.FindRecipe(request.Recipe)??throw new InvalidDataException("Unknown expert recipe");
                RequireRecipe(recipe,state,true);
                LocalExpertJobCard? card=null;
                if(recipe.IsEnchant)
                {
                    var source=Source(before,request.SourceSlot,now);
                    card=RequireCard(source,recipe,state,catalog);
                    if(source.Count<request.Count)throw new InvalidDataException("Not enough enchant cards");
                    direct.Add(new(source.InstanceId,request.Count,source));
                    beadProduct=card.BeadId;beadUpgrade=source.Attributes.EnchantUpgradeCount;
                    foreach(var material in recipe.BeadMaterials)Add(payments,material.ItemId,checked(material.Count*request.Count));
                }
                else if(request.SourceSlot!=-1)throw new InvalidDataException("Ordinary expert production has no card slot");
                foreach(var material in recipe.Materials)Add(payments,material.ItemId,checked(material.Count*request.Count));
                LocalExpertJobCompoundRate rate;
                if(state.Job==1&&card is not null)rate=CardRate(state,definition,card);
                else if(state.Job==1)
                {
                    var rule=definition.ProductExperience.SingleOrDefault(row=>row.ItemId==recipe.RecipeId)
                        ??throw new InvalidDataException("Enchanter production experience table is unavailable");
                    rate=new(0,100,rule.MinimumExperience,rule.MaximumExperience);
                }
                else
                {
                    int diff=recipe.RequiredLevel-state.Level;
                    rate=definition.CompoundRates.OrderBy(row=>Math.Abs(row.LevelDifference-diff)).FirstOrDefault()
                        ??throw new InvalidDataException("Expert recipe success table is unavailable");
                }
                for(int i=0;i<request.Count;i++)
                {
                    if(random.Next(100)<rate.SuccessPercent)
                    {
                        successes++;
                        Add(products,card?.BeadId??recipe.OutputItemId,card is null?recipe.OutputCount:1);
                        gained=checked(gained+(uint)random.NextInt64(rate.MinimumExperience,(long)rate.MaximumExperience+1));
                    }
                    else failures++;
                }
                break;
            }
            case LocalExpertJobOperation.Repair:
            {
                if(request.Count!=1)throw new InvalidDataException("Expert repair is a single operation");
                if(state.Job is not (1 or 3))throw new InvalidDataException("This expert job has no shop durability");
                var repair=definition.Repairs.SingleOrDefault(row=>row.Level==(state.Job==1?state.Level:state.MachineLevel))
                    ??throw new InvalidDataException("Expert repair rule is unavailable");
                if(state.Durability>=repair.MaximumDurability)throw new InvalidDataException("Expert machine is already repaired");
                // Native100 05AF8F58..68: full cost minus the truncated remaining-durability share.
                gold=-checked((long)repair.Gold-(long)repair.Gold*state.Durability/repair.MaximumDurability);
                nextState=state with {Durability=repair.MaximumDurability};successes=1;break;
            }
            case LocalExpertJobOperation.Upgrade:
            {
                RequireService(serviceCharacter,request,commerce);
                if(state.Job!=3||state.MachineLevel>=state.Level)throw new InvalidDataException("Disassembly machine needs a higher expert level");
                var currentRepair=definition.Repairs.SingleOrDefault(row=>row.Level==state.MachineLevel)
                    ??throw new InvalidDataException("Current machine durability rule is unavailable");
                if(state.Durability!=currentRepair.MaximumDurability)throw new InvalidDataException("Machine upgrade requires full durability");
                byte level=checked((byte)(state.MachineLevel+1));
                var upgrade=definition.Upgrades.SingleOrDefault(row=>row.Level==level)??throw new InvalidDataException("Machine upgrade is unavailable");
                var repair=definition.Repairs.SingleOrDefault(row=>row.Level==level)??throw new InvalidDataException("Machine durability rule is unavailable");
                gold=-(long)upgrade.Gold;nextState=state with {MachineLevel=level,Durability=repair.MaximumDurability};successes=1;break;
            }
            case LocalExpertJobOperation.Extract:
            {
                if(request.Count!=1||request.TargetList!=0||request.RequestJob!=state.Job||catalog is not ILocalExpertJobExtractionCatalog extraction)
                    throw new InvalidDataException("Invalid extraction request or catalog");
                var operation=LocalExpertJobExtractionOperations.Plan(before,state,request.SourceSlot,checked((short)request.ToolSlot),extraction,commerce,random,now);
                direct.Add(operation.Debit);foreach(var product in operation.Products)Add(products,product.ItemId,product.Count);
                gained=operation.Experience;successes=1;break;
            }
            case LocalExpertJobOperation.Disassemble:
            {
                if(request.Count!=1||request.TargetList!=0||request.SourceSlots.IsDefaultOrEmpty||request.SourceSlots.Length>56
                    ||request.SourceSlots.Distinct().Count()!=request.SourceSlots.Length||request.Owner!=character.Id)
                    throw new InvalidDataException("Invalid personal disassembly sources or owner");
                foreach(ushort slot in request.SourceSlots)
                {
                    var operation=LocalExpertJobDisassemblyOperations.Plan(before,nextState,checked((short)slot),catalog,commerce,random,now);
                    direct.Add(operation.Debit);
                    if(operation.Debit.Expected is {} sourceItem)
                        profile=LocalCustomOptionCollectionRules.CollectFromCustomEquipment(profile,sourceItem,growth110);
                    foreach(var product in operation.Products)Add(products,product.ItemId,product.Count);
                    nextState=nextState with {Durability=checked((ushort)(nextState.Durability-operation.DurabilityLoss))};
                    gained=checked(gained+operation.Experience);successes++;
                }
                break;
            }
            case LocalExpertJobOperation.GiveUp:
            {
                RequireService(serviceCharacter,request,commerce);
                var costs=definition.GiveUpCosts;var clearQuests=definition.GiveUpClearQuests;
                if(costs.IsDefaultOrEmpty||clearQuests.IsDefaultOrEmpty)
                    throw new InvalidDataException("Expert-job give-up rules are unavailable");
                uint prior=profile.ExpertJobGiveUpCount;
                uint fee=costs[(int)Math.Min(prior,(uint)(costs.Length-1))];
                if(before.Gold<fee)throw new InvalidDataException("Insufficient gold to give up expert job");
                gold=-(long)fee;
                profile=LocalExpertJobSkills.Remove(profile,state.Job) with
                {
                    ExpertJobGiveUpCount=checked(prior+1),
                    Quests=profile.Quests with
                    {
                        Active=profile.Quests.Active.RemoveRange(clearQuests),
                        Cleared=profile.Quests.Cleared.RemoveRange(clearQuests)
                    }
                };
                foreach(var item in LocalItemRules.All(before).Where(item=>item.Location is 0 or 2
                    &&definition.GiveUpDeleteItems.Contains(item.Template.TemplateId)))
                    direct.Add(new(item.InstanceId,item.Count,item));
                successes=1;
                break;
            }
            default:throw new InvalidDataException("Unknown expert operation");
        }
        if(gained!=0)nextState=Advance(character,nextState,gained,definition);
        var afterCharacter=character with {Gameplay=profile with {ExpertJob=request.Operation==LocalExpertJobOperation.GiveUp?null:nextState}};
        var debits=Debits(before,payments,direct,now);
        var grants=products.OrderBy(pair=>pair.Key).Select(pair=>
        {
            var grant=LocalGiftBoxRules.Grant(
                templates.Get(pair.Key) ?? growth110?.PrepareStackableTemplate(pair.Key) ?? throw new InvalidDataException("Expert product template is unavailable"),
                pair.Value,DateTimeOffset.FromUnixTimeSeconds(now));
            return pair.Key==beadProduct?grant with {Attributes=grant.Attributes with {EnchantUpgradeCount=beadUpgrade},
                Raw119=grant.Raw119.SetItem(18,beadUpgrade)}:grant;
        }).ToImmutableArray();
        var result=new LocalExpertJobResult(successes,failures,products.OrderBy(pair=>pair.Key).Select(pair=>new LocalExpertJobMaterial(pair.Key,pair.Value)).ToImmutableArray());
        string key=$"expert-job:{account.OwnerGuid:N}:{account.Epoch}:{character.Id}:{before.Revision}:{request.Sequence}";
        (afterCharacter,result)=LocalExpertJobTutorialRules.Advance(afterCharacter,catalog,request.Operation,result,key);
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(new {Request=request,Seed=seed,At=now}),JsonSerializer.Serialize(result));
        var next=LocalAssetMutations.PlanChange(account,before,debits,grants,new(Gold:gold),receipt,afterCharacter,
            debitTime:DateTimeOffset.FromUnixTimeSeconds(now),expertJobBeads:beadProduct==0?null:ImmutableHashSet.Create(beadProduct));
        if(changed is not null)next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(item=>item.InstanceId==target!.InstanceId?changed:item));
        return new(request,seed,now,afterCharacter,next,result,catalog,templates,equipment,commerce,growth110,townScene);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalExpertJobPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Templates,plan.Equipment,plan.Commerce,plan.Seed,plan.At,plan.Growth110,plan.TownScene);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||plan.Assets.Owner!=expected.Assets.Owner||plan.Assets.Epoch!=expected.Assets.Epoch
            ||plan.Assets.CharacterId!=expected.Assets.CharacterId||plan.Assets.Revision!=expected.Assets.Revision
            ||plan.Result.Successes!=expected.Result.Successes||plan.Result.Failures!=expected.Result.Failures
            ||plan.Result.Tutorial!=expected.Result.Tutorial
            ||!plan.Result.Products.SequenceEqual(expected.Result.Products)||!LocalItemRules.SameAssets(expected.Assets,plan.Assets))throw new InvalidDataException("Expert operation differs from its frozen plan");
    }
    public static ImmutableHashSet<uint> BeadProducts(LocalAssetsSnapshot before,LocalExpertJobPlan plan)
    {
        if(plan.Request.Operation!=LocalExpertJobOperation.Craft||plan.Result.Successes==0)return ImmutableHashSet<uint>.Empty;
        var source=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==0&&item.Slot==plan.Request.SourceSlot);
        var card=source is null?null:plan.Catalog.FindCard(source.Template.TemplateId);
        return card is null?ImmutableHashSet<uint>.Empty:ImmutableHashSet.Create(card.BeadId);
    }
    public static LocalAssetsSnapshot RestoreEnchant(LocalAssetsSnapshot before,LocalExpertJobPlan plan)
    {
        if(plan.Request.Operation!=LocalExpertJobOperation.Enchant)return plan.Assets;
        var target=LocalItemRules.All(before).Single(item=>item.Location==plan.Request.TargetList&&item.Slot==plan.Request.TargetSlot);
        return LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(item=>item.InstanceId==target.InstanceId?target:item));
    }
    public static LocalExpertJobState Advance(LocalCharacter character,LocalExpertJobState state,uint gain,LocalExpertJobDefinition definition)
    {
        uint cap=definition.Levels[^1].Experience;
        uint experience=state.Experience>=cap?state.Experience:(uint)Math.Min((ulong)state.Experience+gain,cap);
        byte level=1;
        foreach(var row in definition.Levels)
        {
            if(experience<row.Experience)break;
            level=checked((byte)Math.Min(definition.Levels.Length,row.Level+1));
        }
        level=Math.Max(state.Level,Math.Min(level,definition.Levels.Where(row=>row.MinimumCharacterLevel<=character.Level).Max(row=>row.Level)));
        var recipes=state.Recipes.Union(definition.AutoRecipes.Where(row=>row.Level<=level).Select(row=>row.RecipeId));
        return state with {Experience=experience,Level=level,Recipes=recipes,MachineLevel=state.Job==1?level:state.MachineLevel};
    }
    private static void RequireRecipe(LocalExpertJobRecipe recipe,LocalExpertJobState state,bool learned)
    {
        if(recipe.Job!=state.Job||recipe.RequiredLevel>state.Level||learned&&!state.Recipes.Contains(recipe.RecipeId))
            throw new InvalidDataException("Expert recipe requires its learned profession and level");
    }
    private static void RequireService(LocalCharacter character,LocalExpertJobCommand request,ILocalCommerceCatalog commerce)
    {
        if(request.Count!=1)throw new InvalidDataException("Expert maintenance is a single operation");
        commerce.RequireNpc(character,144);
    }
    private static void Add(Dictionary<uint,uint> rows,uint item,uint count)
    {if(item==0||count==0)throw new InvalidDataException("Invalid expert material or product");rows[item]=checked(rows.GetValueOrDefault(item)+count);}
    private static LocalItemAsset Source(LocalAssetsSnapshot before,short slot,long now)
    {
        var row=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==0&&item.Slot==slot)
            ??throw new InvalidDataException("Expert source item is missing");
        if(row.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(row,now)
            ||!LocalItemQuickSlots.OpenInventory(row,before)||row.Count==0||row.Raw119.Length!=119)
            throw new InvalidDataException("Expert source is locked, expired or unavailable");
        return row;
    }
    private static ImmutableArray<LocalAssetDebit> Debits(LocalAssetsSnapshot before,Dictionary<uint,uint> payments,List<LocalAssetDebit> direct,long now)
    {
        var rows=LocalItemRules.All(before);var result=direct.ToList();
        foreach(var payment in payments)
        {
            uint left=payment.Value;
            // 优先扣除背包与共享材料栏 (0)，不足时依次回退扣除账号金库 (12)、个人金库 (2) 与扩展个人金库 (0x31)。
            foreach(byte loc in (ReadOnlySpan<byte>)[0,12,2,LocalItemRules.ExtendedPersonalCargoLocation])
            {
                if(left==0)break;
                foreach(var item in rows.Where(item=>item.Location==loc&&item.Template.TemplateId==payment.Key).OrderBy(item=>item.Slot))
                {
                    bool eligible=loc switch
                    {
                        0=>LocalItemQuickSlots.OpenInventory(item,before)||LocalSharedMaterialRules.IsShared(item),
                        12=>item.Slot<before.AccountCargoCapacity,
                        2=>item.Slot<before.PersonalCargoCapacity,
                        LocalItemRules.ExtendedPersonalCargoLocation=>item.Slot<before.ExtendedPersonalCargoCapacity,
                        _=>false
                    };
                    if(!eligible||item.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(item,now))continue;
                    uint already=checked((uint)result.Where(row=>row.InstanceId==item.InstanceId).Sum(row=>(long)row.Count));
                    uint count=Math.Min(left,item.Count-already);if(count==0)continue;
                    int at=result.FindIndex(row=>row.InstanceId==item.InstanceId);
                    if(at<0)result.Add(new(item.InstanceId,count,item));else result[at]=new(item.InstanceId,checked(already+count),item);
                    left-=count;if(left==0)break;
                }
            }
            if(left!=0)throw new InvalidDataException("Not enough expert recipe materials");
        }
        return result.ToImmutableArray();
    }
    internal sealed record EnchantAttempt(ImmutableArray<LocalAssetDebit> Debits,LocalItemAsset Target,LocalItemAsset? Changed,
        ushort DurabilityLoss,uint Experience,bool Success);

    internal static EnchantAttempt PlanEnchant(LocalAssetsSnapshot before,LocalExpertJobState state,LocalExpertJobDefinition definition,
        LocalExpertJobCommand request,ILocalExpertJobCatalog catalog,ILocalEquipmentCraftCatalog equipment,Random random,long now)
    {
        var recipe=catalog.FindRecipe(request.Recipe)??throw new InvalidDataException("Unknown expert recipe");
        RequireRecipe(recipe,state,true);
        if(state.Job!=1||!recipe.IsEnchant||request.Count!=1)
            throw new InvalidDataException("Equipment enchant requires one enchanter recipe");
        var source=Source(before,request.SourceSlot,now);
        var card=RequireCard(source,recipe,state,catalog);
        ushort loss=state.Level>=definition.EnchantDurabilityMinimumLevel?definition.EnchantDurabilityReduction:(ushort)0;
        if(state.Durability<loss)throw new InvalidDataException("Expert shop durability is exhausted");
        var target=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==request.TargetList&&item.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Enchant target is missing");
        var changed=Enchant(target,source,card,equipment,now);
        var payments=new Dictionary<uint,uint>();
        foreach(var material in recipe.Materials)Add(payments,material.ItemId,material.Count);
        var debits=Debits(before,payments,[new(source.InstanceId,1,source)],now);
        var rate=CardRate(state,definition,card);
        bool success=random.Next(100)<rate.SuccessPercent;
        uint experience=success?checked((uint)random.NextInt64(rate.MinimumExperience,(long)rate.MaximumExperience+1)):0;
        return new(debits,target,success?changed:null,loss,experience,success);
    }

    private static LocalExpertJobCard RequireCard(LocalItemAsset source,LocalExpertJobRecipe recipe,LocalExpertJobState state,ILocalExpertJobCatalog catalog)
    {
        var card=catalog.FindCard(source.Template.TemplateId)??throw new InvalidDataException("Enchant card rules are unavailable");
        bool registered=card.RecipeId==recipe.RecipeId
            ||card.AdditionalRecipeIds.Contains(recipe.RecipeId);
        if(!registered||card.RequiredLevel>state.Level||!card.EnchantIndices.Contains(source.Attributes.EnchantUpgradeCount)
            ||source.Raw119[18]!=source.Attributes.EnchantUpgradeCount)
            throw new InvalidDataException("Enchant card does not match the recipe or saved upgrade");
        return card;
    }

    private static LocalExpertJobCompoundRate CardRate(LocalExpertJobState state,LocalExpertJobDefinition definition,LocalExpertJobCard card)
    {
        var rule=definition.MonsterCardExperience.SingleOrDefault(row=>row.Level==state.Level)
            ??throw new InvalidDataException("Enchanter card success table is unavailable");
        byte chance=card.Rarity<rule.SuccessRates.Length?rule.SuccessRates[card.Rarity]:card.Rarity==6?rule.LegendarySuccessPercent
            :throw new InvalidDataException("Enchanter card rarity is unsupported");
        return new(0,chance,rule.MinimumExperience,rule.MaximumExperience);
    }

    private static LocalItemAsset Enchant(LocalItemAsset target,LocalItemAsset card,LocalExpertJobCard rule,
        ILocalEquipmentCraftCatalog equipment,long now)
    {
        var enchant=equipment.FindEnchant(rule.BeadId)??throw new InvalidDataException("Expert enchant target rules are unavailable");
        var definition=equipment.FindEquipment(target.Template.TemplateId)??throw new InvalidDataException("Expert enchant equipment is unavailable");
        if(target.Location is not (0 or 3)||target.Attributes.Locked||target.Attributes.ExpiresAt is {} end&&end<=now
            ||!LocalEquipmentCraftRules.Ordinary(target)||enchant.CardTemplateId!=card.Template.TemplateId
            ||!enchant.UpgradeLevels.Contains(card.Attributes.EnchantUpgradeCount)
            ||!enchant.EquipmentTypes.Contains(definition.EquipmentType,StringComparer.OrdinalIgnoreCase)
            ||!enchant.TargetRarities.IsEmpty&&!enchant.TargetRarities.Contains(definition.Rarity)
            ||!enchant.TargetTemplateIds.IsEmpty&&!enchant.TargetTemplateIds.Contains(definition.TemplateId)
            ||!enchant.LimitedTemplateIds.IsEmpty&&!enchant.LimitedTemplateIds.Contains(definition.TemplateId))
            throw new InvalidDataException("Expert card or target equipment is ineligible");
        target=LocalTitleEnchantCore.WithoutState(target);
        return LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {Enchantment=card.Template.TemplateId,EnchantUpgradeCount=card.Attributes.EnchantUpgradeCount});
    }
}
