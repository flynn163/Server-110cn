using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ItemQuickSlotsTests
{
    internal sealed class Items : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id is >=10 and <=13?PotionTests.Template(id):null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} t?new(id,t.ResourceHash):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Item quick slots independent native reverse28 fields ACK11 and list0 inventory153",Wire);
        yield return("Item quick slots all six positions swaps split merge closed capacity and dedicated containers",Rules);
        yield return("Item quick slots ordinary weapon armor material quest and profession preserve identity across bag wear and cargo",AllTypesRules);
        yield return("Item quick slots acquisitions merge first then quick slots then bag with complete capacity and equipment policy",Acquisition);
        yield return("Item quick slots canonical pickup preserves quick stack and emits single-slot delta without false gain",CanonicalPickupPreservesQuickSlot);
        yield return("Inventory acquisition native delta replaces consumed slot preserves wallet and excludes movement replay and owner changes",Projection);
        yield return("Item quick slots SQLite rollback reopen potion debit reward merge and discard preserve one UID",Storage);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Inventory acquisition mail real TCP delta rollback merge UID reopen and no false replay hint",CommerceIntegrationTests.AcquisitionMailTcp);
        yield return("Inventory acquisition equipment real TCP keeps native new-instance delta and replay full projection",CommerceIntegrationTests.AcquisitionEquipmentTcp);
        yield return("Item quick slots real TCP move use last unit clear reverse replay rollback and reconnect",CommerceIntegrationTests.ItemQuickSlotsTcp);
        yield return("Item quick slots all ordinary types real TCP rejection rollback inventory bytes and cold reconnect",CommerceIntegrationTests.ItemQuickSlotTypesTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Item quick slots actual PVF consumables beads awakening coupons and equipment retain original templates",Actual);}
    internal static LocalAssetMove Move(ushort quick,ushort bag=65,uint template=10,ushort sequence=801)
        =>new(sequence,0,quick,0,0,0,bag,template,0,uint.MaxValue,0,0);
    private static Task Wire()
    {
        var request=LocalAssetsPackets.ReadMove(Convert.FromHexString("0008000000000000000000004300398C3F1D00000000FFFFFFFF0000"));
        Check.Equal((ushort)8,request.SourceSlot);Check.Equal(0u,request.SourceInstance);Check.Equal(0u,request.Count);
        Check.Equal((ushort)67,request.DestinationSlot);Check.Equal(490703929u,request.DestinationInstance);
        Check.Bytes(Convert.FromHexString("0100080000000000004300"),LocalAssetsPackets.MoveAccepted(0,8,0,0,67));
        var row=new LocalBagItemView(8,490703929,49,0,new byte[119]);var body=LocalAssetsPackets.OrdinaryBag(0,0,[row]);
        Check.Equal((byte)0,body[0]);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
        // Two wallet rows precede the single real item; the quick bar is list0.
        int offset=5+2*153;Check.Equal((ushort)8,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset)));
        Check.Equal(490703929u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+2)));
        Check.Equal(49u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+6)));
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        var f=await PotionTests.Fixture.Create();var account=f.F.Account;var before=f.F.Assets;var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        foreach(ushort slot in Enumerable.Range(3,6).Select(i=>(ushort)i))
        {
            var moved=LocalAssetsRules.Plan(account,before,Move(slot)).Next;
            Check.True(LocalItemRules.Same(source with {Slot=slot},LocalItemRules.All(moved).Single(r=>r.InstanceId==source.InstanceId)));
            Check.Equal(before.BagExpansion,moved.BagExpansion);Check.Equal(4,LocalItemRules.All(moved).Length);
            var changed=LocalAssetsRules.ProposedAccount(account,before,moved);
            var back=LocalAssetsRules.Plan(changed,moved,new(802,0,slot,10,0,0,65,0,0,uint.MaxValue,0,0)).Next;
            Check.True(LocalItemRules.Same(source,LocalItemRules.All(back).Single(r=>r.InstanceId==source.InstanceId)));
        }
        foreach(ushort slot in new ushort[]{0,1,2,9,64,97})Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,Move(slot)));
        var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==source.InstanceId?r with {Attributes=r.Attributes with {Locked=true}}:r));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,locked,Move(3)));
        var material=source with {InstanceId=Guid.NewGuid(),Slot=121,Template=source.Template with {TemplateId=500,FirstBagSlot=121,LastBagSlot=176}};
        var materialBag=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(material));
        var materialMoved=LocalAssetsRules.Plan(account,materialBag,Move(3,121,500)).Next;
        Check.True(LocalItemRules.Same(material with {Slot=3},LocalItemRules.All(materialMoved).Single(r=>r.InstanceId==material.InstanceId)));
        foreach(var special in new[]{source.Template with {PvfGiftItem=true},source.Template with {CashPackage=true},
            source.Template with {TemplateId=LocalCommunicatorRules.ItemId},new CommerceIntegrationTests.Items().Get(20)!})
            Check.True(LocalItemQuickSlots.Eligible(special));
        foreach(var special in new[]{source.Template with {PetConsumable=true,FirstBagSlot=216,LastBagSlot=271},
            source.Template with {FateCollection=true},source.Template with {AccountCommonInventory=true}})
            Check.True(!LocalItemQuickSlots.Eligible(special));
        foreach(var equipment in new[]{new CommerceIntegrationTests.Items().Get(20)!,
            new CommerceIntegrationTests.Items().Get(20)! with {Kind=LocalItemKind.Equipment,WornSlot=14,WornSlotIsNative=true}})
        {
            var item=new LocalItemAsset(Guid.NewGuid(),equipment,1,0,9,new(12345,40),ImmutableArray.CreateRange(new byte[119]),[]);
            var bag=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(item));
            var moved=LocalAssetsRules.Plan(account,bag,Move(8,9,equipment.TemplateId)).Next;
            Check.True(LocalItemRules.Same(item with {Slot=8},LocalItemRules.All(moved).Single(r=>r.InstanceId==item.InstanceId)));
        }
        var at3=LocalAssetsRules.Plan(account,before,Move(3)).Next;var a3=LocalAssetsRules.ProposedAccount(account,before,at3);
        var swapped=LocalAssetsRules.Plan(a3,at3,new(803,0,66,11,0,0,3,10,0,uint.MaxValue,0,0)).Next;
        Check.Equal(11u,LocalItemRules.All(swapped).Single(r=>r.Slot==3).Template.TemplateId);Check.Equal(source.InstanceId,LocalItemRules.All(swapped).Single(r=>r.Slot==66).InstanceId);
        var split=LocalAssetsRules.Plan(a3,at3,new(804,0,3,10,1,0,65,0,0,uint.MaxValue,0,0)).Next;
        Check.Equal(2u,LocalItemRules.All(split).Single(r=>r.Slot==3).Count);Check.Equal(source.InstanceId,LocalItemRules.All(split).Single(r=>r.Slot==3).InstanceId);
        Check.Equal(Guid.Empty,LocalItemRules.All(split).Single(r=>r.Slot==65).InstanceId);
        var extra=source with {InstanceId=Guid.NewGuid(),Slot=69,Count=2};var mergeBag=LocalItemRules.WithItems(at3,LocalItemRules.All(at3).Append(extra));
        var merged=LocalAssetsRules.Plan(a3,mergeBag,new(805,0,69,10,1,0,3,10,3,uint.MaxValue,0,0)).Next;
        Check.Equal(4u,LocalItemRules.All(merged).Single(r=>r.Slot==3).Count);Check.Equal(source.InstanceId,LocalItemRules.All(merged).Single(r=>r.Slot==3).InstanceId);
        var fullRows=Enumerable.Range(65,32).Select(i=>source with {InstanceId=Guid.NewGuid(),Slot=(ushort)i}).Append(source with {Slot=3});
        var full=LocalItemRules.WithItems(before,fullRows);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,full,new(806,0,3,10,0,0,ushort.MaxValue,0,0,uint.MaxValue,0,0)));
        var header=source.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(header,69);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2),10);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6),2);
        var external=extra with {Raw119=header.ToImmutableArray()};
        var mixedHeaders=LocalItemRules.WithItems(at3,LocalItemRules.All(at3).Append(external));
        var headerMerged=LocalAssetsRules.Plan(a3,mixedHeaders,new(809,0,69,10,2,0,3,10,3,uint.MaxValue,0,0)).Next;
        Check.True(LocalItemRules.SameQuantities(mixedHeaders,headerMerged));
        Check.Bytes(source.Raw119.ToArray(),LocalItemRules.All(headerMerged).Single(r=>r.Slot==3).Raw119.ToArray());
        Check.True(!LocalItemRules.Stack(source,external with {Raw119=external.Raw119.SetItem(40,1)}));
        Check.True(!LocalItemRules.Stack(source,external with {Attributes=external.Attributes with {ExpiresAt=123}}));
    }
    private static async Task Acquisition()
    {
        var f=await PotionTests.Fixture.Create();var before=f.F.Assets;var account=f.F.Account;
        var template=PotionTests.Template(10);var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        // Existing bag stacks win even while every quick position is empty.
        var merged=LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(template,2,new(0,0)));
        var existing=LocalItemRules.All(merged).Single(r=>r.Template.TemplateId==10);
        Check.Equal(source.InstanceId,existing.InstanceId);Check.Equal((ushort)65,existing.Slot);Check.Equal(5u,existing.Count);
        var empty=LocalItemRules.WithItems(before,[]);
        var filled=LocalAssetsRules.PlanGrant(account,empty,new LocalAssetGrant(template,99*6+2,new(0,0)));
        Check.True(LocalItemRules.All(filled).Select(r=>r.Slot).Order().SequenceEqual(new ushort[]{3,4,5,6,7,8,65}));
        Check.Equal(2u,LocalItemRules.All(filled).Single(r=>r.Slot==65).Count);
        // A full ordinary page still accepts a new consumable in an empty quick
        // slot; a full page AND quick bar rejects the entire batch.
        var full=LocalItemRules.WithItems(before,Enumerable.Range(65,32).Select(i=>source with {InstanceId=Guid.NewGuid(),Slot=(ushort)i,Count=99}));
        var accepted=LocalAssetsRules.PlanGrant(account,full,new LocalAssetGrant(template with {TemplateId=99},1,new(0,0)));
        Check.Equal((ushort)3,LocalItemRules.All(accepted).Single(r=>r.Template.TemplateId==99).Slot);
        var allFull=LocalItemRules.WithItems(full,LocalItemRules.All(full).Concat(Enumerable.Range(3,6).Select(i=>source with {InstanceId=Guid.NewGuid(),Slot=(ushort)i,Count=99})));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,allFull,new LocalAssetGrant(template,1,new(0,0))));
        var weapon=new CommerceIntegrationTests.Items().Get(20)!;
        var equipment=LocalAssetsRules.PlanGrant(account,empty,new LocalAssetGrant(weapon,1,new(12345,45)));
        Check.Equal((ushort)9,LocalItemRules.All(equipment).Single().Slot);
        // Broad placement eligibility must not pull materials or equipment
        // into empty quick positions during acquisition.
        foreach(var ordinary in OrdinaryTypes())
        {
            var acquired=LocalAssetsRules.PlanGrant(account,empty,new LocalAssetGrant(ordinary,1,
                ordinary.Kind==LocalItemKind.Stackable?new(0,0):new(12345,45)));
            Check.Equal(ordinary.FirstBagSlot,LocalItemRules.All(acquired).Single().Slot);
        }
        foreach(var special in new[]{template with {PvfGiftItem=true},template with {TemplateId=LocalCommunicatorRules.ItemId}})
        {
            var next=LocalAssetsRules.PlanGrant(account,empty,new LocalAssetGrant(special,1,new(0,0)));
            Check.Equal((ushort)3,LocalItemRules.All(next).Single().Slot);
        }
    }
    private static async Task CanonicalPickupPreservesQuickSlot()
    {
        var f=await PotionTests.Fixture.Create();var account=f.F.Account;var empty=LocalItemRules.WithItems(f.F.Assets,[]);
        var material=PotionTests.Template(702) with {FirstBagSlot=121,LastBagSlot=176,StackLimit=1000};
        // 1. 快捷栏已有 100 个材料时，地面拾取 1 个新材料应原地堆叠为 101，不搬回材料栏且 N14 不产生清空/整组新增。
        var quickRow=new LocalItemAsset(Guid.NewGuid(),material,100,0,3,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=LocalItemRules.WithItems(empty,[quickRow]);
        var after=LocalAssetMutations.PlanChange(account,before,[],[new(material,1,new(0,0))],new(),preferQuickSlots:false);
        var merged=LocalItemRules.All(after).Single();
        Check.Equal(quickRow.InstanceId,merged.InstanceId);
        Check.Equal((ushort)3,merged.Slot);
        Check.Equal(101u,merged.Count);
        var deltas=Client110DungeonModule.BuildBagDeltaN14(before,after,refreshWallets:false);
        Check.Equal(1,deltas.Count);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(deltas[0].AsSpan(1)));
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(deltas[0].AsSpan(3)));
        Check.Equal(material.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(deltas[0].AsSpan(5)));
        Check.Equal(101u,BinaryPrimitives.ReadUInt32LittleEndian(deltas[0].AsSpan(9)));
        // 2. 快捷栏已达堆叠上限时，新拾取的 1 个溢出到材料栏，快捷栏不动且不占用其他空快捷栏。
        var fullQuick=LocalItemRules.WithItems(empty,[quickRow with {Count=1000}]);
        var overflow=LocalAssetMutations.PlanChange(account,fullQuick,[],[new(material,1,new(0,0))],new(),preferQuickSlots:false);
        var rows=LocalItemRules.All(overflow).OrderBy(r=>r.Slot).ToArray();
        Check.Equal(2,rows.Length);
        Check.Equal((ushort)3,rows[0].Slot);Check.Equal(1000u,rows[0].Count);
        Check.Equal((ushort)121,rows[1].Slot);Check.Equal(1u,rows[1].Count);
        // 3. 快捷栏与背包均无该材料时，地面拾取直接进入材料栏而非快捷栏。
        var fresh=LocalAssetMutations.PlanChange(account,empty,[],[new(material,1,new(0,0))],new(),preferQuickSlots:false);
        var freshRow=LocalItemRules.All(fresh).Single();
        Check.Equal((ushort)121,freshRow.Slot);Check.Equal(1u,freshRow.Count);
    }
    private static async Task Projection()
    {
        var f=await PotionTests.Fixture.Create();var before=f.F.Assets;
        var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        var replacement=source with {InstanceId=Guid.NewGuid(),Template=source.Template with {TemplateId=50},Count=2};
        var after=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r==source?replacement:r))
            with {Revision=before.Revision+1,Gold=123,Coin=7};
        Check.True(LocalInventoryAcquisitionModule.HasAcquisition(before,after));
        var bodies=LocalInventoryAcquisitionModule.Delta(before,after);
        Check.Equal(2,bodies.Count);
        var clear=new byte[156];clear[1]=1;clear[3]=65;clear.AsSpan(5,4).Fill(255);
        Check.Bytes(clear,bodies[0]);
        var update=bodies[1];Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
        Check.Equal(123u,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(9)));
        Check.Equal(7u,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(3+153+6)));
        Check.Equal(50u,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(3+306+2)));
        Check.True(!LocalInventoryAcquisitionModule.HasAcquisition(after,after));
        Check.True(!LocalInventoryAcquisitionModule.HasAcquisition(before,after with {Owner=Guid.NewGuid()}));
        var moved=LocalAssetsRules.Plan(f.F.Account,before,Move(3)).Next;
        Check.True(!LocalInventoryAcquisitionModule.HasAcquisition(before,moved));
        var split=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(r=>r!=source)
            .Append(source with {Count=2}).Append(source with {InstanceId=Guid.NewGuid(),Slot=3,Count=1}))
            with {Revision=before.Revision+1};
        Check.True(!LocalInventoryAcquisitionModule.HasAcquisition(before,split));
        Check.Equal((ushort)3,LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("030001000000")).Slot);
        Check.Equal((ushort)8,LocalCommercePackets.ReadCashPackageOpen(Convert.FromHexString("080000")));
    }
    internal static LocalItemTemplate[] OrdinaryTypes()=>
    [
        new(700,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,PotionTests.Hash){WeaponQualification=LocalWeaponQualification.None},
        new(701,LocalItemKind.Equipment,9,64,14,1,45,1,ushort.MaxValue,PotionTests.Hash){WornSlotIsNative=true},
        PotionTests.Template(702) with {FirstBagSlot=121,LastBagSlot=176},
        PotionTests.Template(703) with {FirstBagSlot=177,LastBagSlot=232},
        PotionTests.Template(704) with {FirstBagSlot=233,LastBagSlot=288}
    ];
    private static async Task AllTypesRules()
    {
        var f=await PotionTests.Fixture.Create();var account=f.F.Account;var before=f.F.Assets;
        foreach(var template in OrdinaryTypes())
        foreach(ushort quick in Enumerable.Range(3,6).Select(n=>(ushort)n))
        {
            bool equipment=template.Kind!=LocalItemKind.Stackable;
            var row=new LocalItemAsset(Guid.NewGuid(),template,equipment?1u:7u,0,template.FirstBagSlot,
                equipment?new(12345,44,2,1,0,0,7):new(0,0),new byte[119].ToImmutableArray(),[]);
            var bag=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(row));
            var moved=LocalAssetsRules.Plan(account,bag,Move(quick,row.Slot,template.TemplateId)).Next;
            var inQuick=LocalItemRules.All(moved).Single(r=>r.InstanceId==row.InstanceId);
            Check.True(LocalItemRules.Same(row with {Slot=quick},inQuick));
            var nextAccount=LocalAssetsRules.ProposedAccount(account,bag,moved);
            var back=LocalAssetsRules.Plan(nextAccount,moved,new(840,0,quick,template.TemplateId,0,0,row.Slot,0,0,uint.MaxValue,0,0)).Next;
            Check.True(LocalItemRules.Same(row,LocalItemRules.All(back).Single(r=>r.InstanceId==row.InstanceId)));
            foreach(byte cargo in new byte[]{2,12})
            {
                var stored=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(row with {Location=cargo,Slot=0}))
                    with {AccountCargoCapacity=8};
                var withdrawn=LocalAssetsRules.Plan(account,stored,new(841,cargo,0,template.TemplateId,row.Count,0,quick,0,0,uint.MaxValue,0,0)).Next;
                Check.True(LocalItemRules.Same(row with {Slot=quick},LocalItemRules.All(withdrawn).Single(r=>r.InstanceId==row.InstanceId)));
            }
            if(equipment)
            {
                var worn=LocalAssetsRules.Plan(nextAccount,moved,new(842,0,quick,template.TemplateId,1,3,template.WornSlot,0,0,uint.MaxValue,0,0)).Next;
                var wearer=LocalAssetsRules.ProposedAccount(nextAccount,moved,worn);
                var returned=LocalAssetsRules.Plan(wearer,worn,new(843,0,quick,0,1,3,template.WornSlot,template.TemplateId,0,uint.MaxValue,0,0)).Next;
                Check.True(LocalItemRules.Same(inQuick,LocalItemRules.All(returned).Single(r=>r.InstanceId==row.InstanceId)));
            }
        }
    }
    private static SqliteConnection Open(string file)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static async Task Storage()
    {
        var f=await PotionTests.Fixture.Create();var before=f.F.Assets;var source=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        var plan=LocalAssetsRules.Plan(f.F.Account,before,Move(7)).Next;
        using(var discarded=await f.F.Store.PrepareAssetsAsync(f.F.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.F.Store.ReadAssetsAsync(f.F.Account,default)));
        using(var db=Open(f.F.File)){using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER reject_quick_move BEFORE UPDATE OF slot ON local_item_assets WHEN NEW.slot=7 BEGIN SELECT RAISE(ABORT,'quick slot rollback'); END";sql.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.F.Store.PrepareAssetsAsync(f.F.Account,before,plan,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.F.Store.ReadAssetsAsync(f.F.Account,default)));
        using(var db=Open(f.F.File)){using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER reject_quick_move";sql.ExecuteNonQuery();}
        using(var write=await f.F.Store.PrepareAssetsAsync(f.F.Account,before,plan,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        await f.F.Reconnect(Guid.NewGuid());var loaded=LocalItemRules.All(f.F.Assets).Single(r=>r.InstanceId==source.InstanceId);
        Check.Equal((ushort)7,loaded.Slot);Check.Equal(3u,loaded.Count);
        await f.Apply(LocalPotionStatus.Used);Check.Equal(2u,f.Count(10));Check.Equal(2800u,f.F.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal((ushort)7,LocalItemRules.All(f.F.Assets).Single(r=>r.InstanceId==source.InstanceId).Slot);
        var grant=LocalAssetMutations.PlanChange(f.F.Account,f.F.Assets,[],[new(source.Template,2,new(0,0))],new(),new("quickbar-reward","synthetic","two potions"));
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,grant,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        Check.Equal(4u,f.Count(10));Check.Equal(1,LocalItemRules.All(f.F.Assets).Count(r=>r.Template.TemplateId==10));
        var receipt=f.F.Assets.Receipts["quickbar-reward"];Check.Equal((ushort)7,receipt.Grants.Single().Slot);Check.True(LocalSharedMaterialRules.GrantSlot(source.Template,7));
        var removal=LocalInventoryDiscardRules.Plan(f.F.Account,f.F.Assets,new(807,0,0,0,[new(1,7,10,1)]),new Items());
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,removal,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        await f.F.Reconnect(Guid.NewGuid());Check.Equal(3u,f.Count(10));Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==10).InstanceId);
        var weapon=new CommerceIntegrationTests.Items().Get(20)!;
        var weaponGrant=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,new LocalAssetGrant(weapon,1,new(12345,45)));
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,weaponGrant,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        var savedWeapon=LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==20);
        var quickWeapon=LocalAssetsRules.Plan(f.F.Account,f.F.Assets,Move(8,9,20,808)).Next;
        using(var write=await f.F.Store.PrepareAssetsAsync(f.F.Account,f.F.Assets,quickWeapon,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        await f.F.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.Same(savedWeapon with {Slot=8},LocalItemRules.All(f.F.Assets).Single(r=>r.Template.TemplateId==20)));
    }
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([490703929,1107,1113,2600313,490016733,490016791,18000]);
        var index=provider.ReadIndex("stackable",1024*1024);
        templates.RegisterGiftTemplates(new uint[]{490016733,490016791}.Select(id=>
        {
            string path=index.Entries[id];
            return LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadText(path,1024*1024),provider.Probe(path).Sha256);
        }));
        foreach(uint id in new uint[]{490703929,1107,1113,2600313,490016733,490016791})
        {var template=templates.Get(id)!;Check.True(template is not null);Check.Equal((ushort)65,template!.FirstBagSlot);Check.Equal((ushort)120,template.LastBagSlot);Check.True(LocalItemQuickSlots.Eligible(template));}
        Check.True(LocalItemQuickSlots.Eligible(templates.Get(18000)!));
        return Task.CompletedTask;
    }
}
