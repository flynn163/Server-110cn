using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalExpertJobShopState(Guid ShopId,Guid Owner,long Epoch,ushort Character,ushort Town,ushort Area,
    byte Job,uint Fee,ushort X,ushort Y,bool Active=true) : IModuleState
{
    public ushort AnchorX {get;init;}
    public ushort AnchorY {get;init;}

    public bool Current(LocalAccountSnapshot account)
        => OwnsStall(account, out var character) && AnchorX == character.X && AnchorY == character.Y;

    public LocalExpertJobShopState? AdvancePlacement(LocalAccountSnapshot account)
    {
        if (!OwnsStall(account, out var character)
            || !Toward(AnchorX, X, character.X) || !Toward(AnchorY, Y, character.Y))
            return null;
        return this with { AnchorX = character.X, AnchorY = character.Y };

        static bool Toward(ushort anchor, ushort target, ushort position)
            => position >= Math.Min(anchor, target) && position <= Math.Max(anchor, target);
    }

    private bool OwnsStall(LocalAccountSnapshot account,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out LocalCharacter? character)
    {
        character = account.Selected;
        return Active && ShopId != Guid.Empty && LocalEntryRules.Owns(account, Owner) && Epoch == account.Epoch
            && account.Phase == LocalEntryPhase.TownReady && character is { Gameplay.Initialized: true }
            && Character == character.Id && Town == character.Town && Area == character.Area
            && character.Gameplay.Progression.Hp != 0 && Job == character.Gameplay.ExpertJob?.Job;
    }
}

public sealed record LocalExpertJobShopPlan(LocalSocialTransferPlan Transfer,LocalExpertJobResult Result,
    LocalExpertJobState AfterState,long Fee);

public static class LocalExpertJobShopRules
{
    public static LocalExpertJobShopState Open(LocalAccountSnapshot account,byte job,uint fee,ushort x,ushort y,Guid shopId,
        ILocalExpertJobCatalog catalog)
    {
        LocalEquipmentCraftRules.RequireTown(account);
        var character=account.Selected!;
        var shop=new LocalExpertJobShopState(shopId,account.OwnerGuid,account.Epoch,character.Id,character.Town,character.Area,job,fee,x,y)
            {AnchorX=character.X,AnchorY=character.Y};
        RequireShop(account,shop,catalog);
        return shop;
    }

    public static LocalExpertJobShopPlan Plan(LocalSocialParticipant customer,LocalSocialParticipant keeper,LocalExpertJobCommand request,
        LocalExpertJobShopState shop,ILocalExpertJobCatalog catalog,ILocalItemTemplates templates,ILocalEquipmentCraftCatalog equipment,
        ILocalCommerceCatalog commerce,int seed,long now,long? nativeRequestPosition=null,ILocalClient110GrowthCatalog? growth110=null)
    {
        LocalEquipmentCraftRules.RequireTown(customer.Account);
        var (state,definition)=RequireShop(keeper.Account,shop,catalog);
        var buyer=customer.Account.Selected!;
        var seller=keeper.Account.Selected!;
        if(!LocalEntryRules.Owns(customer.Account,customer.Account.OwnerGuid)||customer.Account.Account==keeper.Account.Account
            ||customer.Account.OwnerGuid==keeper.Account.OwnerGuid||buyer.Id==seller.Id
            ||buyer.Town!=seller.Town||buyer.Area!=seller.Area||request.Owner!=seller.Id||now<0||request.Count!=1)
            throw new InvalidDataException("Expert shop requires another current owner in the same ready town area");
        var before=customer.Assets??throw new InvalidDataException("Expert shop customer inventory is missing");
        var keeperAssets=keeper.Assets??throw new InvalidDataException("Expert shop keeper inventory is missing");
        LocalAssetsRules.Validate(before,customer.Account);
        LocalAssetsRules.Validate(keeperAssets,keeper.Account);
        string receiptKey=Key(customer.Account,request.Sequence,nativeRequestPosition);
        if(before.Receipts.ContainsKey(receiptKey))
            throw new InvalidDataException("Expert shop request position has already committed");

        var at=DateTimeOffset.FromUnixTimeSeconds(now);
        var random=new Random(seed);
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var products=new Dictionary<uint,uint>();
        var buyerProfile=buyer.Gameplay;
        LocalItemAsset? target=null,changed=null;
        ushort successes=0,failures=0;
        uint experience=0;
        long fee;
        if(request.Operation==LocalExpertJobOperation.Disassemble&&shop.Job==3)
        {
            if(request.TargetList!=0||request.SourceSlots.IsDefaultOrEmpty||request.SourceSlots.Length>56
                ||request.SourceSlots.Any(slot=>slot is <9 or >64)||request.SourceSlots.Distinct().Count()!=request.SourceSlots.Length)
                throw new InvalidDataException("Expert shop requires distinct equipment slots in ordinary inventory");
            fee=checked((long)shop.Fee*request.SourceSlots.Length);
            if(fee>int.MaxValue)throw new InvalidDataException("Expert shop batch fee exceeds its signed native range");
            foreach(ushort slot in request.SourceSlots)
            {
                var source=LocalExpertJobDisassemblyOperations.Plan(before,state,(short)slot,catalog,commerce,random,now,selfService:false);
                debits.Add(source.Debit);
                if(source.Debit.Expected is {} sourceItem)
                    buyerProfile=LocalCustomOptionCollectionRules.CollectFromCustomEquipment(buyerProfile,sourceItem,growth110);
                foreach(var item in source.Products)products[item.ItemId]=checked(products.GetValueOrDefault(item.ItemId)+item.Count);
                state=state with {Durability=checked((ushort)(state.Durability-source.DurabilityLoss))};
                experience=checked(experience+source.Experience);
                successes++;
            }
        }
        else if(request.Operation==LocalExpertJobOperation.Enchant&&shop.Job==1)
        {
            if(!request.SourceSlots.IsDefaultOrEmpty)throw new InvalidDataException("Expert shop enchant has one card and one equipment target");
            fee=shop.Fee;
            var attempt=LocalExpertJobOperations.PlanEnchant(before,state,definition,request,catalog,equipment,random,now);
            debits.AddRange(attempt.Debits);
            target=attempt.Target;changed=attempt.Changed;
            state=state with {Durability=checked((ushort)(state.Durability-attempt.DurabilityLoss))};
            experience=attempt.Experience;
            if(attempt.Success)successes=1;else failures=1;
        }
        else throw new InvalidDataException("Expert operation does not match this shop");

        if(experience!=0)state=LocalExpertJobOperations.Advance(seller,state,experience,definition);
        var keeperNext=seller with {Gameplay=seller.Gameplay with {ExpertJob=state}};
        var output=products.OrderBy(pair=>pair.Key).Select(pair=>new LocalExpertJobMaterial(pair.Key,pair.Value)).ToImmutableArray();
        var grants=output.Select(product=>
        {
            var template=templates.Get(product.ItemId) ?? growth110?.PrepareStackableTemplate(product.ItemId)
                ?? throw new InvalidDataException("Expert shop output template is unavailable");
            if(template.TemplateId!=product.ItemId||template.AccountCommonInventory||LocalItemRules.BagLocation(template)!=0)
                throw new InvalidDataException("Expert shop output must use ordinary inventory");
            return LocalGiftBoxRules.Grant(template,product.Count,at);
        }).ToImmutableArray();
        var result=new LocalExpertJobResult(successes,failures,output);
        string teachingKey=FormattableString.Invariant($"expert-tutorial-shop:{keeper.Account.OwnerGuid:N}:{keeper.Account.Epoch}:{seller.Id}:{keeperAssets.Revision}:{buyer.Id}:{request.Sequence}:{nativeRequestPosition}");
        (keeperNext,result)=LocalExpertJobTutorialRules.Advance(keeperNext,catalog,request.Operation,result,teachingKey,shop:true);
        var frozenDebits=debits.ToImmutable();
        var sourceRows=frozenDebits.Select(debit=>debit.Expected!).ToImmutableArray();
        if(target is not null)sourceRows=sourceRows.Add(target);
        var input=new ReceiptInput(request,shop,nativeRequestPosition,seed,now,before.Revision,keeperAssets.Revision,
            frozenDebits.Select(debit=>new ReceiptSource(debit.Expected!.Location,debit.Expected.Slot,debit.InstanceId,
                debit.Expected.Template.TemplateId,debit.Count)).ToImmutableArray(),
            target is null?null:new ReceiptSource(target.Location,target.Slot,target.InstanceId,target.Template.TemplateId,1));
        var receipt=new LocalRewardReceipt(receiptKey,JsonSerializer.Serialize(input),JsonSerializer.Serialize(new {Result=result,Fee=fee,KeeperState=state}));
        var buyerNext=ReferenceEquals(buyerProfile,buyer.Gameplay)?buyer:buyer with {Gameplay=buyerProfile};
        var customerNext=LocalAssetMutations.PlanChange(customer.Account,before,frozenDebits,grants,new(Gold:-fee),receipt,buyerNext,debitTime:at);
        if(changed is not null)customerNext=LocalItemRules.WithItems(customerNext,
            LocalItemRules.All(customerNext).Select(item=>item.InstanceId==changed.InstanceId?changed:item));
        LocalRewardReceipt? teaching=result.Tutorial is null?null:new(teachingKey,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result));
        var keeperNextAssets=LocalAssetMutations.PlanChange(keeper.Account,keeperAssets,[],[],new(Gold:fee),teaching,keeperNext);
        var proof=new LocalExpertJobShopProof(shop,request,nativeRequestPosition,catalog,templates,equipment,commerce,seed,now,sourceRows,teaching?.Key,growth110);
        return new(new(customer,keeper,new(buyerNext,customerNext),new(keeperNext,keeperNextAssets),proof),result,state,fee);
    }

    public static bool IsReplay(LocalSocialParticipant customer,LocalExpertJobCommand request,long? nativeRequestPosition=null)
    {
        if(customer.Assets is not {} assets||!assets.Current(customer.Account))return false;
        string key=Key(customer.Account,request.Sequence,nativeRequestPosition);
        if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Revision<=0||receipt.Revision>assets.Revision)return false;
        try
        {
            var input=JsonSerializer.Deserialize<ReceiptInput>(receipt.Input);
            return input is not null&&input.NativeRequestPosition==nativeRequestPosition&&request.SameRequest(input.Request);
        }
        catch(JsonException error){throw new InvalidDataException("Expert shop receipt input is invalid",error);}
    }

    private static (LocalExpertJobState State,LocalExpertJobDefinition Definition) RequireShop(LocalAccountSnapshot keeper,
        LocalExpertJobShopState shop,ILocalExpertJobCatalog catalog)
    {
        if(!shop.Current(keeper)||shop.Job is not (1 or 3)||shop.Fee>int.MaxValue
            ||keeper.Selected!.Gameplay.ExpertJob is not {Durability:>0} state)
            throw new InvalidDataException("Expert shop owner, profession, fee or durability is invalid");
        LocalExpertJobRules.Validate(state);
        var definition=catalog.FindJob(shop.Job)??throw new InvalidDataException("Expert shop profession rules are unavailable");
        byte machine=shop.Job==3?state.MachineLevel:state.Level;
        var repair=definition.Repairs.SingleOrDefault(row=>row.Level==machine);
        if(definition.Job!=state.Job||definition.MaximumShopFee is not {} maxFee||shop.Fee>maxFee
            ||machine>state.Level||repair is null||state.Durability>repair.MaximumDurability)
            throw new InvalidDataException("Expert shop machine state differs from the prepared profession rules");
        return (state,definition);
    }

    private static string Key(LocalAccountSnapshot account,ushort sequence,long? position)
    {
        if(position is {} native&&(native<0||unchecked((ushort)native)!=sequence))
            throw new InvalidDataException("Expert shop native request position is invalid");
        string identity=position is {} number?"native:"+number.ToString(CultureInfo.InvariantCulture):"sequence:"+sequence.ToString(CultureInfo.InvariantCulture);
        return FormattableString.Invariant($"expert-shop:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{identity}");
    }

    private sealed record ReceiptSource(byte List,ushort Slot,Guid Id,uint Template,uint Count);
    private sealed record ReceiptInput(LocalExpertJobCommand Request,LocalExpertJobShopState Shop,long? NativeRequestPosition,
        int Seed,long At,long BuyerRevision,long KeeperRevision,ImmutableArray<ReceiptSource> Debits,ReceiptSource? Target);
}
