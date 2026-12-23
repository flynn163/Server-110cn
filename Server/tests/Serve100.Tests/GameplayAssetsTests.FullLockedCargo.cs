using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static LocalItemAsset CargoStack(byte list,ushort slot,uint count)
        =>new(Guid.NewGuid(),Stack with {FirstBagSlot=65,LastBagSlot=120,StackLimit=10},
            count,list,slot,new(0,0),new byte[119].ToImmutableArray(),[]);

    private static Task FullLockedCargo(bool merge)
    {
        var account=CargoRuleAccount();
        const byte extended=LocalItemRules.ExtendedPersonalCargoLocation;
        foreach(var (from,to) in new (byte,byte)[]{(0,2),(2,0),(0,12),(12,0),(2,12),(12,2),(0,extended),(extended,0)})
        {
            var source=CargoStack(from,from==0?(ushort)70:(ushort)6,8);
            var first=to==0?(ushort)65:(ushort)0;
            var full=CargoStack(to,to==0?(ushort)66:(ushort)2,10);
            var compatible=CargoStack(to,to==0?(ushort)3:(ushort)4,9);
            var stock=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
            {
                Items=merge?[source,full,compatible]:[source,full],PersonalCargoCapacity=8,AccountCargoCapacity=8,
                ExtendedPersonalCargoCapacity=8
            };
            var before=LocalItemLockRules.PlanOrdinary(account,stock,new(to,full.Slot,LocalItemLockOperation.Lock,1770000000)).Next;
            var locked=before.Items.Single(r=>r.InstanceId==full.InstanceId);
            var owner=LocalAssetsRules.ProposedGameplayAccount(account,stock,account.Selected!,before);
            var planned=LocalAssetsRules.Plan(owner,before,Move(source,to,full.Slot,8,destination:source.Template.TemplateId));
            Check.Equal(merge?compatible.Slot:first,planned.Result.DestinationSlot);
            Check.Equal(merge?1u:8u,planned.Result.Count);
            Check.Equal(locked,planned.Next.Items.Single(r=>r.InstanceId==locked.InstanceId));
            var moved=planned.Next.Items.Single(r=>r.InstanceId==source.InstanceId);
            Check.Equal(first,moved.Slot);
            Check.Equal(to,moved.Location);
            Check.Equal(merge?7u:8u,moved.Count);
            if(merge)Check.Equal(10u,planned.Next.Items.Single(r=>r.InstanceId==compatible.InstanceId).Count);
            Check.True(LocalItemRules.SameQuantities(before,planned.Next));
        }
        return Task.CompletedTask;
    }

    private static Task FullLockedCargoLimits()
    {
        var account=CargoRuleAccount();
        var source=CargoStack(0,70,3);
        var obstacle=CargoStack(12,0,10);
        var locked=obstacle with {Attributes=obstacle.Attributes with {Locked=true}};
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
            { Items=[source,locked],AccountCargoCapacity=1 };
        var request=Move(source,12,0,3);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,request));
        var open=before with {AccountCargoCapacity=2};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,open,request with {DestinationTemplate=999}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,open,request with {DestinationStack=9}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,open,request with {Count=4}));
        var blocked=open with {Items=[source with {Attributes=source.Attributes with {Locked=true}},locked]};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,blocked,request));
        var partial=open with {Items=[source,locked with {Count=9}]};
        var planned=LocalAssetsRules.Plan(account,partial,request);
        var kept=planned.Next.Items.Single(x=>x.InstanceId==locked.InstanceId);
        Check.True(kept.Attributes.Locked&&kept.Count==10);
        Check.Equal(2u,planned.Next.Items.Single(x=>x.InstanceId==source.InstanceId).Count);
        return Task.CompletedTask;
    }

    private static async Task FullLockedCargoPersistence()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        var stock=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,stock,LocalAssetsRules.PlanGrant(account,stock,new LocalAssetGrant(Stack,120,new(0,0))));
        account=seeded.Account;
        stock=seeded.Assets;
        var full=stock.Items.Single(x=>x.Count==100);
        var remainder=stock.Items.Single(x=>x.Count==20);
        var deposit=LocalAssetsRules.Plan(account,stock,Move(remainder,2,2,12));
        using(var write=await store.PrepareAssetsAsync(account,stock,deposit.Next,default))
        { write.Commit();account=write.ProposedAccount;stock=write.ProposedAssets; }
        var secured=LocalItemLockRules.PlanOrdinary(account,stock,new(0,full.Slot,LocalItemLockOperation.Lock,1770000000)).Next;
        using(var write=await store.PrepareAssetsAsync(account,stock,secured,default))
        { write.Commit();account=write.ProposedAccount;stock=write.ProposedAssets; }
        var vault=stock.Items.Single(x=>x.Location==2);
        var withdraw=LocalAssetsRules.Plan(account,stock,Move(vault,0,full.Slot,12));
        Check.Equal(remainder.Slot,withdraw.Result.DestinationSlot);
        using(var rollback=await store.PrepareAssetsAsync(account,stock,withdraw.Next,default))
            Check.Equal(2,rollback.ProposedAssets.Items.Length);
        Check.True(LocalItemRules.SameAssets(stock,await store.ReadAssetsAsync(account,default)));
        using(var write=await store.PrepareAssetsAsync(account,stock,withdraw.Next,default))
        { write.Commit();account=write.ProposedAccount; }
        await database.Factory.ClearPoolAsync();
        var cold=new MySqlStateStore(lease);
        var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var after=await cold.ReadAssetsAsync(saved,default);
        Check.True(LocalItemRules.Same(stock.Items.Single(x=>x.InstanceId==full.InstanceId),after.Items.Single(x=>x.InstanceId==full.InstanceId)));
        Check.True(after.Items.All(x=>x.Location==0));
        Check.Equal(20u,after.Items.Single(x=>x.InstanceId==remainder.InstanceId).Count);
        Check.True(LocalItemRules.SameQuantities(stock,after));
    }
}
