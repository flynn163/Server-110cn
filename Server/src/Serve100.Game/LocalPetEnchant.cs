using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPetEnchantCommand(ushort Sequence,byte List,ushort Slot,byte SourceList,ushort SourceSlot,int Selection=-1):SessionCommand;
public sealed record LocalPetEnchantPlan(LocalPetEnchantCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalEquipmentCraftCatalog Catalog,LocalChannelTownScene? TownScene=null);
public enum LocalPetEnchantStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalPetEnchantReplay(Guid Owner,long Epoch,int CharacterId,LocalPetEnchantCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalPetEnchantOutcome(LocalPetEnchantStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalPetEnchantReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalPetEnchantStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalPetEnchantRules
{
    public static LocalPetEnchantPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetEnchantCommand request,
        ILocalEquipmentCraftCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Pet enchant requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0
            ||request.SourceList!=0||request.SourceSlot==ushort.MaxValue||request.Selection is not (-1 or 0)
            ||!(request.List==7&&request.Slot<=159 || request.List==3&&request.Slot==26))
            throw new InvalidDataException("Pet enchant requires a town pet and inventory bead");
        var bead=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Pet enchant bead slot is empty");
        var enchant=catalog.FindEnchant(bead.Template.TemplateId)??throw new InvalidDataException("Pet enchant bead resource is unavailable");
        LocalItemTradeRules.ValidateState(bead);
        if(bead.InstanceId==Guid.Empty||bead.Count==0||bead.Template.Kind!=LocalItemKind.Stackable||bead.Raw119.Length!=119
            ||bead.Detail.IsDefault||!bead.Detail.IsEmpty||!LocalItemRules.Position(bead,before)||bead.Attributes.Locked
            ||!LocalItemQuickSlots.OpenInventory(bead,before)||LocalFixedExpirationPolicy.IsExpired(bead,now/1000)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(bead.Template) is {} beadResourceEnd&&beadResourceEnd<=now/1000
            ||character.Level<bead.Template.MinimumLevel||!LocalItemRules.PermitsJob(bead.Template.UsableJobs,character.Job)
            ||bead.Template.TemplateId!=enchant.BeadTemplateId||bead.Template.ResourceHash!=enchant.ResourceHash
            ||bead.Attributes.EnchantUpgradeCount!=bead.Raw119[18]
            ||!LocalItemRules.OrdinaryCore(bead with {Attributes=bead.Attributes with {EnchantUpgradeCount=0},Raw119=bead.Raw119.SetItem(18,0)})
            ||!enchant.UpgradeLevels.Contains(bead.Raw119[18])||enchant.CardTemplateId==0||enchant.RandomTitle is not null
            ||enchant.EquipmentTypes.Length!=1||enchant.EquipmentTypes[0]!="[creature]"||!enchant.TargetRarities.IsEmpty)
            throw new InvalidDataException("Pet enchant bead identity or card type is invalid");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var pet=state.Items.SingleOrDefault(x=>x.Location==request.List&&x.Slot==request.Slot)
            ??throw new InvalidDataException("Pet enchant target slot is empty");
        if(pet.Template.Kind!=LocalSpecialItemKind.Pet||pet.Pet is null||pet.Attributes.Locked
            ||LocalFixedExpirationPolicy.EffectiveExpiry(pet) is {} petEnd&&petEnd<=now/1000
            ||(!LocalFixedExpirationPolicy.DisableFixedExpirations&&pet.Template.ResourceExpiration is {} petResourceEnd&&petResourceEnd<=now/1000)
            ||!enchant.TargetTemplateIds.IsEmpty&&!enchant.TargetTemplateIds.Contains(pet.Template.TemplateId)
            ||!enchant.LimitedTemplateIds.IsEmpty&&!enchant.LimitedTemplateIds.Contains(pet.Template.TemplateId)
            ||BinaryPrimitives.ReadUInt32LittleEndian(pet.Core153.AsSpan(14,4))!=pet.Attributes.Enchantment
            ||pet.Core153[18]!=pet.Attributes.EnchantUpgradeCount
            ||pet.Attributes.Enchantment==0&&pet.Attributes.EnchantUpgradeCount!=0)
            throw new InvalidDataException("Pet identity, lifetime or bead target is invalid");
        var core=pet.Core153.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(14,4),enchant.CardTemplateId);
        core[18]=bead.Raw119[18];
        var changed=pet with {Attributes=pet.Attributes with {Enchantment=enchant.CardTemplateId,EnchantUpgradeCount=core[18]},Core153=core.ToImmutableArray()};
        var nextCharacter=character with {Gameplay=character.Gameplay with {SpecialAssets=state with
            {Items=state.Items.Select(x=>x.InstanceId==pet.InstanceId?changed:x).ToImmutableArray()}}};
        var next=LocalAssetsRules.PlanChange(account,before,[new(bead.InstanceId,1,bead)],[],new(),nextCharacter:nextCharacter);
        return new(request,now,nextCharacter,next,catalog,townScene);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetEnchantPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Pet enchant plan changes unrelated assets or character state");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalPetEnchantExecutor(ILocalAssetsStore store,ILocalEquipmentCraftCatalog catalog,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPetEnchantCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPetEnchantStatus status,string? reason=null)=>new("LocalPetEnchant",new LocalPetEnchantOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPetEnchantStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalPetEnchantStatus.Rejected,"Pet enchant requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalPetEnchantReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalPetEnchantStatus.Replay,"Pet enchant already committed");
            var plan=LocalPetEnchantRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),townScene);
            var write=await store.PreparePetEnchantAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var saved=write.ProposedAssets;
                var success=new CommandEffect("LocalPetEnchant",new LocalPetEnchantOutcome(LocalPetEnchantStatus.Used,next,saved,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,saved.Revision,saved.AccountRevision)));
                return new("LocalPetEnchant",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalPetEnchantStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalPetEnchantStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPetEnchantStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPetEnchantStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalPetEnchantStatus.Rejected,"Pet enchant values exceed supported bounds");}
    }
}
