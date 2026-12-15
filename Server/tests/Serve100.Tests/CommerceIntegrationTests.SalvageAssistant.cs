using DNF110.Danjin;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task SalvageAssistant()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);
        var store=await path.OpenStoreAsync();
        var catalog=CommerceTests.FixtureCatalog(equipment:true,change:(texts,indices)=>
        {
            texts["map/local.map"]=texts["map/local.map"].Replace("[/NPC]","30 `[left]` 120 100 0\n[/NPC]");
            texts["npc/quick.npc"]="[role]\n`[disjoint item]` 0\n[/role]\n";
            ((Dictionary<long,string>)indices["npc"])[30]="npc/quick.npc";
            texts["etc/disjoint.etc"]+="[independent result]\n[particular item]\n[input index]\n20\n[/input index]\n"
                +"[output index]\n10 1000 6\n[/output index]\n[/particular item]\n[/independent result]\n";
        });
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters())));
        await Enter(owner);
        var account=Account(owner);
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {Client110Bridge=true,AuthenticatedAccount=account.Account};
        var labels=new SalvageCatalog(_=>("Weapon",4),_=>"Material",()=>null);
        Task<JarReply> Call(JarAction action)=>DanjinAssistant.ExecuteAsync(context,account.Account,action,default,labels);
        var first=await Run(owner,new LocalNpcBuyCommand(59,20,0,1,2));
        Check.Equal(LocalCommerceStatus.Bought,first.Result);
        var preview=await Call(new("salvageList"));
        Check.Equal("Ready",preview.State);
        Check.Equal(1,preview.Equipment!.Length);
        var gear=LocalItemRules.All(first.Assets!).Single();
        bool Eligible(LocalItemAsset row)=>LocalSalvageSelection.Eligible(account.Selected!,row);
        Check.True(Eligible(gear));
        Check.True(!Eligible(gear with {Location=1}));
        Check.True(!Eligible(gear with {Attributes=gear.Attributes with {Locked=true}}));
        Check.True(!Eligible(gear with {Attributes=gear.Attributes with {Enchantment=100}}));
        Check.True(!Eligible(gear with {Attributes=gear.Attributes with {Reinforcement=12}}));
        var before=(await Run(owner,new LocalNpcBuyCommand(60,20,0,1,2))).Assets!;
        var request=new JarAction("salvage",Guid.NewGuid(),preview.Preview,1,[9]);
        Check.True(request.Valid());
        Check.True(!(request with {Count=2,Slots=[9,9]}).Valid());
        Check.True(!(request with {Slots=[65]}).Valid());
        Check.True(!(request with {Action="open"}).Valid());
        Check.Equal("Stale",(await Call(request)).State);
        var list=await Call(new("salvageList"));
        Check.Equal(2,list.Equipment!.Length);
        request=request with {Preview=list.Preview,Count=2,Slots=[9,10]};
        Check.Equal("Stale",(await Call(request with {Slots=[9,11]})).State);
        Sql(path,"CREATE TRIGGER reject_assistant BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback'");
        Check.Equal("Rejected",(await Call(request)).State);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        Sql(path,"DROP TRIGGER reject_assistant");
        Check.Equal("Rejected",(await Call(request)).State);
        request=request with {Operation=Guid.NewGuid()};
        var both=await Task.WhenAll(Call(request),Call(request));
        Check.True(both.All(x=>x.State=="Salvaged" && x.Debited==2 && x.Rewards!.Single().Count==12));
        Check.Equal("Salvaged",(await Call(new("salvageReceipt",request.Operation))).State);
        Check.Equal("Unknown",(await Call(new("receipt",request.Operation))).State);
        Check.Equal("Stale",(await Call(request with {Operation=Guid.NewGuid()})).State);
        var saved=await store.ReadAssetsAsync(Account(owner),default);
        Check.Equal(0,saved.Weapons.Length);
        Check.Equal(12L,saved.Items.Sum(x=>(long)x.Count));
    }
}
