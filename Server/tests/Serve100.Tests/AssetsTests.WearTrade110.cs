using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private sealed class WearCatalog(LocalItemTemplate limited):ILocalItemTemplates,ILocalSkillCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id==limited.TemplateId?limited:null;
        public bool BindsOnWear(LocalItemTemplate saved)=>Get(saved.TemplateId)?.ResourceHash==saved.ResourceHash;
        public LocalSkillDefinition? Get(byte job,ushort id)=>null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }

    private static Task WearTradeResource(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalPvfItemTemplates(provider);
        catalog.Prepare([100313226,100313340]);
        var limited=catalog.Get(100313226)!;
        Check.True(limited!=null&&catalog.BindsOnWear(limited));
        Check.True(!catalog.BindsOnWear(limited! with {ResourceHash=new string('0',64)}));
        Check.True(catalog.Get(100313340) is {} other&&!catalog.BindsOnWear(other));
        ExerciseBracelet(limited!,catalog);
        return Task.CompletedTask;
    }

    private static Task WearTrade()
    {
        Check.True(LocalPvfItemTemplates.HasWearLimit110("[trade limit]\n1 `[account equipped not trade]`\n[trade only auction]\n"));
        Check.True(!LocalPvfItemTemplates.HasWearLimit110("[trade limit]\n1 `[account]`"));
        Check.True(!LocalPvfItemTemplates.HasWearLimit110("[trade limit]\n2 `[account equipped not trade]`"));
        Check.True(!LocalPvfItemTemplates.HasWearLimit110("[attach type]\n`[trade]`"));
        var wrist=new LocalItemTemplate(100313226,LocalItemKind.Equipment,9,64,20,1,0,100,2,new string('B',64)){WornSlotIsNative=true};
        ExerciseBracelet(wrist,new WearCatalog(wrist));
        return Task.CompletedTask;
    }

    private static void ExerciseBracelet(LocalItemTemplate wrist,ILocalItemTemplates catalog)
    {
        var account=Account(null);
        var character=account.Selected! with {Job=1,Level=110,Gameplay=account.Selected.Gameplay with {Initialized=true}};
        account=account with {Selected=character,Characters=[character]};
        var row=new LocalItemAsset(Instance,wrist,1,0,9,new(Quality,0),Raw(),[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[row],AccountCargoCapacity=8,PersonalCargoCapacity=8};
        var equip=Move(sourceTemplate:wrist.TemplateId,to:wrist.WornSlot,destinationTemplate:0);
        var unbound=LocalAssetsModule.ItemView(row);
        Check.Equal((byte)0,Client110AssetsPackets.ItemRow(unbound)[120]);
        Check.Equal((byte)1,Client110AssetsPackets.ItemRow(unbound with {CompletedTrades=1})[120]);
        var worn=LocalAssetsRules.PlanContainerMove(account,before,equip,templates:catalog).Next;
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account,before,worn,catalog));
        Check.True(!LocalAssetsRules.ConservesMoveQuantities(account,before,worn));
        var item=worn.Items.Single();
        Check.True(item.Attributes.TradeState is {Completed:1,Limit:1,BoundByWear:true});
        Check.True(!LocalItemTradeRules.IsValidState(item with {Attributes=item.Attributes with
            {TradeState=item.Attributes.TradeState! with {Completed=0}}}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,character,worn));
        Check.Equal((byte)0x11,Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(item))[120]);
        Check.Bytes(row.Raw119.ToArray(),item.Raw119.ToArray());
        Check.Throws<InvalidDataException>(()=>LocalItemTradeRules.AdvanceTransfer(item));
        var current=LocalAssetsRules.ProposedGameplayAccount(account,before,character,worn);
        var remove=Move(sequence:31,to:wrist.WornSlot,destinationTemplate:wrist.TemplateId);
        var bag=LocalAssetsRules.PlanContainerMove(current,worn,remove,templates:catalog).Next;
        var after=LocalAssetsRules.ProposedGameplayAccount(current,worn,current.Selected!,bag);
        var result=bag.Items.Single();
        Check.True(LocalItemRules.Same(item with {Location=0,Slot=9},result));
        var view=LocalAssetsModule.ItemView(result);
        Check.Equal((byte)0x11,Client110AssetsPackets.OrdinaryBagDelta(0,[view])[3+120]);
        Check.Equal((byte)0x11,Client110AssetsPackets.OrdinaryBag(0,0,[view])[5+2*188+120]);
        var part=(byte)wrist.WornSlot;
        var registered=LocalBuffRegistrationRules.Plan(after,bag,new(0,part,0,9),new WearCatalog(wrist),1);
        Check.Equal(row.InstanceId,registered.Gameplay.BuffRegistration!.Items[part]);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(after,bag,
            Move(sourceTemplate:wrist.TemplateId,destination:12,to:0,destinationTemplate:0),templates:catalog));
        var cargo=LocalAssetsRules.PlanContainerMove(after,bag,
            Move(sourceTemplate:wrist.TemplateId,destination:2,to:0,destinationTemplate:0),templates:catalog).Next;
        Check.Equal(result.Attributes,cargo.Items.Single().Attributes);
        // Both the incoming and the legacy outgoing instance need the same one-way transition.
        var old=item with {InstanceId=Guid.NewGuid(),Attributes=row.Attributes};
        var swap=before with {Items=[row,old]};
        var swapped=LocalAssetsRules.PlanContainerMove(account,swap,equip with {Count=0,DestinationTemplate=wrist.TemplateId},templates:catalog).Next;
        Check.True(swapped.Items.All(x=>x.Attributes.TradeState is {BoundByWear:true}));
        var unrelated=LocalAssetsRules.PlanContainerMove(account,before,equip,templates:new WearCatalog(wrist with {ResourceHash=new string('A',64)}));
        Check.True(unrelated.Next.Items.Single().Attributes.TradeState is null);
    }

    private static async Task WearTradeMySql()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        await Seed(database.Factory,lease);
        var store=new MySqlStateStore(lease,fastRuntimePath:true);
        var account=await Select(store,Guid.NewGuid());
        var before=await store.ReadAssetsAsync(account,default);
        var weapon=LocalItemRules.All(before).Single();
        var catalog=new WearCatalog(weapon.Template);
        store.BindWeaponTemplates(catalog);
        var bag=LocalAssetsRules.PlanContainerMove(account,before,Move(),templates:catalog).Next;
        using(var pending=await store.PrepareAssetsAsync(account,before,bag,default))
            Check.True(LocalItemRules.All(pending.ProposedAssets).Single().Attributes.TradeState is {BoundByWear:true});
        Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,default)));
        using(var committed=await store.PrepareAssetsAsync(account,before,bag,default))
        {committed.Commit();account=committed.ProposedAccount;}
        var restored=await new MySqlStateStore(lease).ReadAssetsAsync(account,default);
        var item=LocalItemRules.All(restored).Single();
        Check.Equal(Instance,item.InstanceId);
        Check.Equal((byte)0x11,Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(item))[120]);
        Check.Bytes(weapon.Raw119.ToArray(),item.Raw119.ToArray());
    }
}
