using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonPaidCardRewardPlan PaidStackPlan(LocalItemTemplate template,uint count=1)
    {
        var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UnixEpoch);
        return new(count==1?LocalDungeonSettlementRules.RandomPaidStackablePolicy:LocalDungeonSettlementRules.GroupPaidPolicy,
            new('D',64),20,0,[new(template,grant.Attributes,grant.Raw119,[]){StackCount=count}]);
    }

    private static LocalItemTemplate QuickCardConsumable()=>new(900001,LocalItemKind.Stackable,65,120,
        ushort.MaxValue,2,0,1,ushort.MaxValue,new('A',64));

    private static Task CardDestinationRules()
    {
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,7,10,[]);
        var run=LocalDungeonState.Empty with {Owner=assets.Owner,Epoch=assets.Epoch,CharacterId=assets.CharacterId,RunId=Guid.NewGuid()};
        bool Claimed(LocalDungeonPaidCardRewardPlan plan,params LocalAssetGrantResult[] grants)
        {
            var result=new LocalDungeonSettlementReceiptResult(0,0,[],PaidCardReward:plan);
            var receipt=LocalDungeonSettlementRules.PaidCardReceipt(run,result) with {Revision=10,Grants=[..grants]};
            return LocalDungeonSettlementRules.HasPaidCardClaim(assets with {Receipts=assets.Receipts.Add(receipt.Key,receipt)},run,result);
        }
        var item=QuickCardConsumable();
        var quick=new LocalAssetGrantResult(Guid.NewGuid(),item.TemplateId,0,3,1);
        var normal=PaidStackPlan(item);
        Check.True(Claimed(normal,quick));
        Check.True(Claimed(normal,quick with {Slot=65}));
        Check.Throws<InvalidDataException>(()=>Claimed(normal,quick with {Slot=9}));
        Check.Throws<InvalidDataException>(()=>Claimed(normal,quick with {Location=2}));
        Check.Throws<InvalidDataException>(()=>Claimed(PaidPlan(),quick with {TemplateId=811}));

        var grouped=PaidStackPlan(item,3);
        var second=quick with {InstanceId=Guid.NewGuid(),Slot=4,Granted=2};
        Check.True(Claimed(grouped,quick,second));
        Check.Throws<InvalidDataException>(()=>Claimed(grouped,quick,second with {Slot=3}));
        Check.Throws<InvalidDataException>(()=>Claimed(grouped,quick,second with {InstanceId=quick.InstanceId}));
        Check.Throws<InvalidDataException>(()=>Claimed(grouped,quick with {Granted=3}));

        var shared=PaidStackPlan(SpecialMaterial(3033),3);
        var fixedGrant=quick with {TemplateId=3033,Slot=363,Granted=3};
        Check.True(Claimed(shared,fixedGrant));
        Check.Throws<InvalidDataException>(()=>Claimed(shared,fixedGrant with {Slot=364}));
        var material=PaidStackPlan(SpecialMaterial(10341835) with {AccountMaterialInventory=true});
        var accountGrant=quick with {TemplateId=10341835,Location=44,Slot=24};
        Check.True(Claimed(material,accountGrant));
        Check.Throws<InvalidDataException>(()=>Claimed(material,accountGrant with {Slot=23}));
        Check.Throws<InvalidDataException>(()=>Claimed(material,accountGrant with {Location=0,Slot=121}));
        var common=PaidStackPlan(SpecialMaterial(900002) with {AccountCommonInventory=true});
        var commonGrant=quick with {TemplateId=900002,Location=45,Slot=49};
        Check.True(Claimed(common,commonGrant));
        Check.Throws<InvalidDataException>(()=>Claimed(common,commonGrant with {Slot=50}));
        Check.Throws<InvalidDataException>(()=>Claimed(common,commonGrant with {Location=0,Slot=121}));
        return Task.CompletedTask;
    }

    private static async Task PaidQuickSlotReplay()
    {
        var paid=new PaidRewards(PaidStackPlan(QuickCardConsumable(),3));
        await using var f=await PaidRewardFixture("paid-quick-slot",paid);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(80L,f.Assets.Gold);
        var key=LocalDungeonSettlementRules.PaidCardKey(f.Run);
        var grants=f.Assets.Receipts[key].Grants;
        Check.Equal(2,grants.Length);
        Check.Equal((ushort)3,grants[0].Slot);Check.Equal(2u,grants[0].Granted);
        Check.Equal((ushort)4,grants[1].Slot);Check.Equal(1u,grants[1].Granted);
        long revision=f.Assets.Revision;
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        f.Settlement=null;
        var executor=new LocalDungeonSettlementExecutor(cold,cold,new FoundationExecutor(),null,paid);
        var effect=await executor.ExecuteAsync(Paid(),f.Context,default);
        Check.True(effect.Prepared is null);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,((LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!).Result);
        Check.Equal(80L,f.Assets.Gold);Check.Equal(revision,f.Assets.Revision);
        Check.True(f.Assets.Receipts[key].Grants.SequenceEqual(grants));
        Check.Equal(3L,LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId==900001).Sum(row=>(long)row.Count));
        Check.Equal(1,paid.Calls.Count);
    }
}
