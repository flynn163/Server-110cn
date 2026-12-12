using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalRaidEffectCoinUse(uint Item,ushort Slot,bool IsNew=true):SessionCommand;
public sealed record LocalRaidEffectCoinOutcome(bool Used,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,byte Effect=0,string? Reason=null):IModuleOutcome
{
    public string Status=>Used?"Used":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Used&&Assets is not null?[Account,Assets]:[];
}
public sealed record LocalFirecrackerDefinition(LocalItemTemplate Source,LocalItemTemplate Reward);

public sealed class LocalRaidEffectCoinExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ILocalTownRoutes towns,
    ICommandExecutor inner,LocalFirecrackerDefinition? firecracker=null):ICommandExecutor
{
    public const uint Item=490018229;
    public const uint DuskyIslandFirecracker=10351704;
    public const uint DuskyIslandGift=490034101;
    public const uint FirecrackerCooldownMs=100;
    public static LocalCharacter Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalRaidEffectCoinUse use,
        ILocalItemTemplates templates,ILocalTownRoutes towns,LocalChannelTownScene? scene,long now)
    {
        return PlanUse(account,assets,use,templates,towns,scene,now).Character;
    }

    public static (LocalCharacter Character,LocalAssetsSnapshot Assets) PlanUse(LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalRaidEffectCoinUse use,ILocalItemTemplates templates,ILocalTownRoutes towns,
        LocalChannelTownScene? scene,long now,LocalFirecrackerDefinition? firecracker=null)
    {
        LocalAssetsRules.Validate(assets,account);
        scene?.RequireTown(account);
        var c=account.Selected!;
        bool consumes=use.Item==DuskyIslandFirecracker&&firecracker is not null;
        if(!use.IsNew||(use.Item!=Item&&!consumes)||now<=0||!LocalChannelTownScene.ReadyTown(account,scene)||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||(scene?.IsSeriaRoom??towns.IsRoom(c.Town,c.Area)))
            throw new InvalidDataException("Shared effect use requires a living character in an outdoor town");
        var position=scene?.TownCharacter(account)??c;
        var template=(consumes?firecracker!.Source:templates.Get(Item))
            ??throw new InvalidDataException("Shared effect item resource is unavailable");
        var coin=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
        if(coin is null||coin.InstanceId==Guid.Empty||coin.Count==0||!consumes&&coin.Count!=1||!LocalItemQuickSlots.OpenInventory(coin,assets)
            ||template.TemplateId!=use.Item||template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120}
            ||!consumes&&template.StackLimit!=1
            ||!LocalItemRules.SameBoxSourceTemplate(coin.Template,template)||!(consumes?LocalItemRules.OrdinaryUsable(coin):LocalItemRules.OrdinaryNew(coin))||coin.Attributes.Locked||!coin.Detail.IsEmpty
            ||LocalFixedExpirationPolicy.IsExpired(coin,now/1000)||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} end&&end<=now/1000
            ||c.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,c.Job)||!towns.AllowsPosition(position,LocalTownRules.Point(position)))
            throw new InvalidDataException("The shared effect source or location is invalid");
        var cooldowns=LocalPotionRules.ApplyCooldown(c,$"item:{use.Item}",now,consumes?FirecrackerCooldownMs:300000);
        var nextCharacter=c with {Gameplay=c.Gameplay with {PotionCooldowns=cooldowns}};
        if(!consumes)return (nextCharacter,assets);

        var reward=firecracker!.Reward;
        if(reward is not {TemplateId:DuskyIslandGift,Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120})
            throw new InvalidDataException("Firecracker reward resource is unavailable");
        var at=DateTimeOffset.FromUnixTimeMilliseconds(now);
        var grant=LocalGiftBoxRules.Grant(reward,1,at);
        var next=LocalAssetsRules.PlanChange(account,assets,[new(coin.InstanceId,1,coin)],[grant],
            new LocalWalletChange(),nextCharacter:nextCharacter,preferQuickSlots:false,debitTime:at);
        return (nextCharacter,next);
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRaidEffectCoinUse use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalRaidEffectCoin",new LocalRaidEffectCoinOutcome(false,account,null,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Coin owner retired");
        var scene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&scene is null||!LocalAssetsRules.CanMove(account,
            context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),scene))return Reject("A ready town is required");
        if(use.Item==DuskyIslandFirecracker&&context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town})
            return Reject("Firecracker use requires an ordinary town channel");
        if(use.Item==DuskyIslandFirecracker&&context.Snapshot.Get<LocalDungeonState>() is {} run
            &&run.Current(account)&&run.Phase!=LocalDungeonPhase.Idle)
            return Reject("Firecracker use requires an outdoor town");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var (character,next)=PlanUse(account,before,use,templates,towns,scene,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),firecracker);
            var write=scene is null?await store.PrepareGameplayChangeAsync(account,before,character,next,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,before,character,next,scene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,next);
                var result=new LocalRaidEffectCoinOutcome(true,write.ProposedAccount,write.ProposedAssets,
                    use.Item==DuskyIslandFirecracker?(byte)0:(byte)RandomNumberGenerator.GetInt32(3));
                return new("LocalRaidEffectCoin",Prepared:new LocalDungeonPreparedEffect(write,new("LocalRaidEffectCoin",result),Reject("Coin cooldown rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Coin owner retired");}
        catch(LocalEntryPersistenceException error){return Reject(error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
    }
}
