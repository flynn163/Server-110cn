using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> RandomGiftCapacityCases()
    {
        yield return("Gift random pre-draw full pet category and fixed bonus wallet reject without filtering the lottery",RandomGiftSpecialCapacity);
        yield return("Gift random pre-draw source material release compatible stacks and shared slots retain usable capacity",RandomGiftOrdinaryCapacity);
        yield return("Gift random pre-draw coin gold level weight and legacy reduction budgets",RandomGiftWalletWeightCapacity);
        yield return("110CN B27 box common45 ignores full ordinary material page and carry weight",RandomGiftCommonPlacement);
        yield return("110CN B27 box common45 full pool rejects before drawing and merges the last stack",RandomGiftCommonCapacity);
        yield return("110CN B27 box account44 and common45 respect signed grant and stack limits",RandomGiftAccountLimits);
    }
    private sealed class GiftCapacityPolicy(long gold=uint.MaxValue,long unitWeight=1) : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>gold;
        public long ItemWeight(uint id)=>unitWeight;
    }
    private static void RejectRandomBeforeDraw(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGiftBoxDefinition definition)
    {
        int calls=0;
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,random:_=>{calls++;return 0;}));
        Check.Equal(0,calls);
    }
    private static LocalGiftBoxDefinition AccountRewardBox(LocalItemTemplate template,uint count)
        =>RandomGift(new LocalGiftBoxRandomPool(1,[new(1,GiftCoins(1)),new(1,new(template.TemplateId,count,template))]));
    private static Task RandomGiftCommonPlacement()
    {
        var (account,before)=GiftState();
        var material=GiftTemplate(GiftMaterialId);
        var common=material with {TemplateId=700004,AccountCommonInventory=true};
        var box=AccountRewardBox(common,2);
        var packed=before with {BagExpansion=0,Items=before.Items.AddRange(
            Enumerable.Range(121,32).Select(slot=>GiftRow(material,(ushort)slot)))};
        var weighted=before with {CarryLimits=new(new GiftCapacityPolicy(),1)};
        foreach(var state in new[]{packed,weighted})
        {
            int draws=0;
            var plan=LocalGiftBoxRules.Plan(account,state,65,[],box,GiftNow,random:_=>{draws++;return 1;});
            Check.Equal(1,draws);
            var reward=plan.Assets.Items.Single(row=>row.Template==common);
            Check.Equal((byte)45,reward.Location);Check.Equal((ushort)0,reward.Slot);Check.Equal(2u,reward.Count);
            Check.True(plan.Assets.Items.All(row=>row.Template.TemplateId!=GiftBoxId));
            Check.Equal(state.Items.Length,plan.Assets.Items.Length);
        }
        return Task.CompletedTask;
    }
    private static Task RandomGiftCommonCapacity()
    {
        var (account,before)=GiftState();
        var common=GiftTemplate(GiftMaterialId) with {AccountCommonInventory=true,StackLimit=100};
        var packed=before with {Items=before.Items.AddRange(Enumerable.Range(0,50)
            .Select(slot=>GiftRow(common,(ushort)slot,slot==49?98u:100u) with {Location=45}))};
        // A coin outcome would fit. The other positive-weight outcome must fit too.
        RejectRandomBeforeDraw(account,packed,AccountRewardBox(common,3));
        var last=packed.Items.Single(row=>row.Slot==49);
        var plan=LocalGiftBoxRules.Plan(account,packed,65,[],AccountRewardBox(common,2),GiftNow,random:_=>1);
        var merged=plan.Assets.Items.Single(row=>row.InstanceId==last.InstanceId);
        Check.Equal(100u,merged.Count);Check.Equal((byte)45,merged.Location);Check.Equal((ushort)49,merged.Slot);
        Check.Equal(50,plan.Assets.Items.Length);Check.Equal(98u,last.Count);
        return Task.CompletedTask;
    }
    private static Task RandomGiftAccountLimits()
    {
        var (account,before)=GiftState();
        var material=GiftTemplate(GiftMaterialId) with {StackLimit=uint.MaxValue};
        var common=material with {AccountCommonInventory=true};
        var accountMaterial=material with {TemplateId=10341835,AccountMaterialInventory=true};
        foreach(var template in new[]{common,accountMaterial})
        {
            RejectRandomBeforeDraw(account,before,AccountRewardBox(template,(uint)int.MaxValue+1));
            int first=template.AccountCommonInventory?0:24, count=template.AccountCommonInventory?50:40;
            byte location=template.AccountCommonInventory?(byte)45:(byte)44;
            var packed=before with {Items=before.Items.AddRange(Enumerable.Range(first,count)
                .Select(slot=>GiftRow(template,(ushort)slot,slot==first?(uint)int.MaxValue-1:(uint)int.MaxValue) with {Location=location}))};
            RejectRandomBeforeDraw(account,packed,AccountRewardBox(template,2));
            var plan=LocalGiftBoxRules.Plan(account,packed,65,[],AccountRewardBox(template,1),GiftNow,random:_=>1);
            Check.Equal(count,plan.Assets.Items.Length);
            Check.True(plan.Assets.Items.All(row=>row.Location==location&&row.Count==int.MaxValue));
        }
        return Task.CompletedTask;
    }
    private static Task RandomGiftSpecialCapacity()
    {
        var (account,before)=GiftState();
        var pet=new LocalSpecialTemplate(700007,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,Hash);
        var product=new LocalGiftSpecialProduct(pet,ImmutableDictionary<byte,ushort>.Empty,0,0,0);
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,GiftCoins(1)),new(1,new(700007,1,null){SpecialProduct=product})]));
        var pending=LocalSpecialAssetsRules.PlanGrant(account.Selected!.Gameplay,
            Enumerable.Repeat(LocalGiftSpecialRewards.Pet(pet,GiftNow),160).ToImmutableArray());uint serial=0;
        var character=account.Selected with {Gameplay=pending.MaterializeSpecialAssets(Guid.NewGuid,()=>++serial)};
        var full=account with {Selected=character,Characters=[character]};
        RejectRandomBeforeDraw(full,before,definition);Check.Equal(160,full.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(0L,before.Coin);Check.Equal(GiftBoxId,before.Items.Single().Template.TemplateId);
        var ordinary=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1))])) with
            {Usage=new(){AccumulatedRewards=[new(1,[GiftCoins(2)])]}};
        RejectRandomBeforeDraw(account,before with {Coin=uint.MaxValue-1},ordinary);
        Check.Equal(0,account.Selected.Gameplay.GiftBoxUses.Count);
        return Task.CompletedTask;
    }
    private static Task RandomGiftOrdinaryCapacity()
    {
        var (account,before)=GiftState();var weapon=GiftTemplate(20);
        var full=LocalItemRules.WithItems(before,[before.Items.Single(),..Enumerable.Range(9,56).Select(slot=>
            new LocalItemAsset(Guid.NewGuid(),weapon,1,0,(ushort)slot,new(77,45),new byte[119].ToImmutableArray(),[]))]);
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(20,1,weapon))]));
        RejectRandomBeforeDraw(account,full,definition);
        int calls=0;var released=LocalGiftBoxRules.Plan(account,full,65,[],definition with {Materials=[new(20,1)]},GiftNow,random:_=>{calls++;return 0;});
        Check.Equal(1,calls);Check.Equal(56,released.Assets.Weapons.Length);Check.True(released.Assets.Items.All(row=>row.Template.TemplateId!=GiftBoxId));

        var stack=GiftTemplate(GiftStackId) with {StackLimit=100};
        var closed=before with {Items=[before.Items.Single(),..Enumerable.Range(66,55).Select(slot=>GiftRow(GiftTemplate(10),(ushort)slot,5))]};
        var repeated=RandomGift(new LocalGiftBoxRandomPool(100,[new(1,new(GiftStackId,1,stack))]));
        calls=0;var packed=LocalGiftBoxRules.Plan(account,closed,65,[],repeated,GiftNow,random:_=>{calls++;return 0;});
        Check.Equal(100,calls);Check.Equal(100u,packed.Assets.Items.Single(row=>row.Template.TemplateId==GiftStackId).Count);
        Check.Equal((ushort)3,packed.Assets.Items.Single(row=>row.Template.TemplateId==GiftStackId).Slot);
        var existing=GiftRow(stack,66,98);var occupied=closed with
            {Items=closed.Items.Select(row=>row.Slot==66?existing:row).Concat(Enumerable.Range(3,6).Select(slot=>GiftRow(GiftTemplate(10),(ushort)slot,5))).ToImmutableArray()};
        var retained=RandomGift(new LocalGiftBoxRandomPool(2,[new(1,new(GiftStackId,1,stack))])) with {Usage=new(false)};
        calls=0;var merged=LocalGiftBoxRules.Plan(account,occupied,65,[],retained,GiftNow,random:_=>{calls++;return 0;});
        Check.Equal(2,calls);Check.Equal(existing.InstanceId,merged.Assets.Items.Single(row=>row.Template.TemplateId==GiftStackId).InstanceId);
        Check.Equal(100u,merged.Assets.Items.Single(row=>row.Template.TemplateId==GiftStackId).Count);
        Check.Equal(GiftBoxId,merged.Assets.Items.Single(row=>row.Slot==65).Template.TemplateId);
        RejectRandomBeforeDraw(account,occupied,retained with {RandomPools=[new(3,[new(1,new(GiftStackId,1,stack))]) ]});

        var shared=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,Hash);
        var materials=before with {Items=[before.Items.Single(),..Enumerable.Range(121,56).Select(slot=>GiftRow(GiftTemplate(GiftMaterialId),(ushort)slot))]};
        var sharedDefinition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(3033,1,shared))]));
        var sharedGrant=LocalGiftBoxRules.Plan(account,materials,65,[],sharedDefinition,GiftNow,random:_=>0);
        Check.Equal((ushort)363,sharedGrant.Assets.Items.Single(row=>row.Template.TemplateId==3033).Slot);
        return Task.CompletedTask;
    }
    private static Task RandomGiftWalletWeightCapacity()
    {
        var (account,before)=GiftState();
        var coin=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1)),new(1,GiftCoins(1))]));
        RejectRandomBeforeDraw(account,before with {Coin=uint.MaxValue},coin);
        var gold=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1)),new(1,new(0,1,null){Wallet=new(Gold:1)})]));
        RejectRandomBeforeDraw(account,before with {Gold=uint.MaxValue},gold);
        RejectRandomBeforeDraw(account,before with {CarryLimits=new(new GiftCapacityPolicy(gold:before.Gold),10)},gold);
        var weighted=before with {BagExpansion=0,CarryLimits=new(new GiftCapacityPolicy(),1)};
        var heavy=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,GiftCoins(1)),new(1,RandomReward(2))]));
        RejectRandomBeforeDraw(account,weighted,heavy);
        var light=LocalGiftBoxRules.Plan(account,weighted,65,[],RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1))])),GiftNow,random:_=>0);
        Check.Equal(1L,LocalAssetCarryingRules.Weight(light.Assets));
        // An existing overweight state may reduce its weight while remaining above the current limit.
        var legacy=weighted with {Items=[weighted.Items.Single() with {Count=3}]};
        var reducing=LocalGiftBoxRules.Plan(account,legacy,65,[],RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1))])),GiftNow,random:_=>0);
        Check.Equal(3L,LocalAssetCarryingRules.Weight(reducing.Assets));
        return Task.CompletedTask;
    }
}
