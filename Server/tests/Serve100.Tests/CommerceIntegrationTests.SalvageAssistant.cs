using DNF110.Danjin;
using Serve100.Infrastructure.Resources;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static LocalCommerceCatalog SalvageFixture()
    {
        return CommerceTests.FixtureCatalog(equipment:true,change:(texts,indices)=>
        {
            texts["map/local.map"]=texts["map/local.map"].Replace("[/NPC]","30 `[left]` 120 100 0\n[/NPC]");
            texts["npc/quick.npc"]="[role]\n`[disjoint item]` 0\n[/role]\n";
            ((Dictionary<long,string>)indices["npc"])[30]="npc/quick.npc";
            texts["etc/disjoint.etc"]+="[independent result]\n[particular item]\n[input index]\n20\n[/input index]\n"
                +"[output index]\n10 1000 6\n[/output index]\n[/particular item]\n[/independent result]\n";
        });
    }

    private static async Task SalvageAssistant()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);
        var store=await path.OpenStoreAsync();
        var catalog=SalvageFixture();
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
        var exchange=gear with {Attributes=gear.Attributes with {EpicExchangeInstance=true}};
        Check.True(Eligible(exchange));
        Check.True(!Eligible(exchange with {Attributes=exchange.Attributes with {DisjointRestricted=true}}));
        Check.True(!Eligible(exchange with {Attributes=exchange.Attributes with {BanTransportStone=true}}));
        Check.True(!Eligible(exchange with {Attributes=exchange.Attributes with {UnlockAt=1}}));
        var red=gear with {Attributes=gear.Attributes with {AmplificationType=131,AmplificationValue=7,InitialAmplification=true},
            Raw119=gear.Raw119.SetItem(19,128)};
        Check.True(Eligible(red));
        Check.True(!Eligible(red with {Raw119=gear.Raw119}));
        Check.True(!Eligible(red with {Attributes=red.Attributes with {AmplificationType=128,AmplificationValue=0}}));
        Check.True(!Eligible(red with {Attributes=red.Attributes with {AmplificationType=3}}));
        Check.True(!Eligible(red with {Attributes=red.Attributes with {Forge=1}}));
        Check.True(!Eligible(red with {Attributes=red.Attributes with {Locked=true}}));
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

    private sealed class SalvageMachine : ILocalExpertJobCatalog
    {
        public bool Ready=true;
        public int Rolls;
        public LocalExpertJobDefinition? FindJob(byte job)=>job==3 && Ready
            ? new(3,1,[],[],[],100,[],[],[]){Disassembly=new(1,0,1,1,1,1,0,10,1,[new(3,4,1,10,1,0,0,0)],[],[])} : null;
        public LocalExpertJobRecipe? FindRecipe(uint id)=>null;
        public LocalExpertJobRecipe? FindRecipe(byte job,uint index)=>null;
        public LocalExpertJobCard? FindCard(uint id)=>null;
        public LocalExpertJobDisassemblyEquipment? FindDisassemblyEquipment(uint template)=>new(template,4,95,false);
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machineLevel,uint saleGold,byte equipmentState,Random random,bool selfService=true)
        {
            Check.Equal((byte)4,machineLevel);Check.Equal((byte)1,equipmentState);
            Check.True(!selfService && saleGold>0);
            Rolls++;
            return new([new(10,17)],1,1);
        }
    }

    private static async Task SalvageSpecial()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);
        var store=await path.OpenStoreAsync();
        var catalog=SalvageFixture();
        var machine=new SalvageMachine();
        GameSession Session()=>new(8,new LocalCommerceExecutor(store,catalog,new Items(),
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters())),salvageExpert:machine));
        await using(var seed=Session())
        {
            await Enter(seed);
            for(ushort n=1;n<=3;n++)
                Check.Equal(LocalCommerceStatus.Bought,(await Run(seed,new LocalNpcBuyCommand(n,20,0,1,2))).Result);
        }
        // Offline synthetic bag: ordinary exchange, complete hidden roll, protected +9.
        Sql(path,"UPDATE local_weapon_assets SET attributes_json=JSON_SET(CONVERT(attributes_json USING utf8mb4),'$.EpicExchangeInstance',CAST('true' AS JSON)) WHERE slot=9");
        Sql(path,"UPDATE local_weapon_assets SET raw119=INSERT(raw119,20,3,UNHEX('800000')),attributes_json=JSON_SET(CONVERT(attributes_json USING utf8mb4),'$.InitialAmplification',CAST('true' AS JSON),'$.AmplificationType',132,'$.AmplificationValue',7) WHERE slot=10");
        Sql(path,"UPDATE local_weapon_assets SET raw119=INSERT(raw119,11,1,UNHEX('09')),attributes_json=JSON_SET(CONVERT(attributes_json USING utf8mb4),'$.Reinforcement',9) WHERE slot=11");
        await using var owner=Session();
        await Enter(owner);
        var account=Account(owner);
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {Client110Bridge=true,AuthenticatedAccount=account.Account};
        var labels=new SalvageCatalog(_=>("Equipment",4),_=>"Material",()=>null,
            id=>LocalSalvageSelection.SupportsUnidentified(machine,id));
        Task<JarReply> Call(JarAction action)=>DanjinAssistant.ExecuteAsync(context,account.Account,action,default,labels);
        machine.Ready=false;
        var unavailable=await Call(new("salvageList"));
        Check.Equal(2,unavailable.Protected!.Length);
        machine.Ready=true;
        var preview=await Call(new("salvageList"));
        Check.Equal(0,preview.Equipment!.Length);
        Check.True(preview.AdditionalEquipment!.Select(x=>x.Slot).SequenceEqual(new ushort[]{9,10}));
        Check.Equal("强化 +9",preview.Protected!.Single().Reason);
        var action=new JarAction("salvage",Guid.NewGuid(),preview.Preview,2,[9,10]);
        Check.Equal("Stale",(await Call(action with {Slots=[9,11]})).State);
        Check.Equal(0,machine.Rolls);
        var done=await Call(action with {Operation=Guid.NewGuid()});
        Check.Equal("Salvaged",done.State);
        Check.Equal(1,machine.Rolls);
        // The fixture has a fixed independent output, replacing the machine materials.
        Check.Equal(12L,done.Rewards!.Single().Count);
        Check.Equal((ushort)11,(await store.ReadAssetsAsync(Account(owner),default)).Weapons.Single().Slot);
    }
}
