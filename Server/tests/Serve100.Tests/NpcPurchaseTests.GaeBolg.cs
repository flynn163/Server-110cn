using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private const uint GaeBolgNpc=100001924, GaeBolgShop=100000774;
    private const uint EnergyCore=10341835, SuperCore=10341836, SuperBoxTrade=10341837, SuperBox=10341839;

    // Independent vectors retain the matched 110CN material subtype, account-inventory
    // marker, booster tuple and separate shop gold/material/quota acquisition rules.
    private static (LocalCommerceCatalog Catalog,LocalItemTemplate Core) GaeBolgExchangeCatalog()
    {
        Dictionary<string,string>? sourceTexts=null;
        Dictionary<string,IReadOnlyDictionary<long,string>>? sourceIndices=null;
        _=CommerceTests.FixtureCatalog(prepare:false,change:(texts,indices)=>
        {
            texts["npc/gaebolg.npc"]=$"[role]\n`[item shop]` {GaeBolgShop}\n[/role]\n";
            texts["map/local.map"]=$"[NPC]\n{GaeBolgNpc} `[left]` 100 100 0\n[/NPC]\n";
            texts["itemshop/gaebolg.shp"]=$"[NPC]\n{GaeBolgNpc}\n[type]\n`[weapon shop]`\n[sell info]\n[tab]\n`cores`\n[item list]\n{SuperBox} {SuperBoxTrade}\n[/item list]\n[/tab]\n[/sell info]\n[material account inventory type]\n";
            ((Dictionary<long,string>)indices["npc"])[GaeBolgNpc]="npc/gaebolg.npc";
            ((Dictionary<long,string>)indices["itemshop"])[GaeBolgShop]="itemshop/gaebolg.shp";
            foreach(uint id in new[]{EnergyCore,SuperCore,SuperBox,SuperBoxTrade})
            {
                string path=$"stackable/gaebolg-{id}.stk";
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
                string common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
                if(id is EnergyCore or SuperCore)
                    texts[path]=common+"[attach type]\n`"+(id==EnergyCore?"[account]":"[trade]")+"`\n[stackable type]\n`[material]` 1\n[item group name]\n`mineral stuff`\n[stack in account inventory]\n1\n";
                else
                    texts[path]=common+"[stackable type]\n`[booster]` 0\n"
                        +(id==SuperBox?"[attach type]\n`[account]`\n":"[price]\n125000\n[trade limit]\n1 `[account]`\n")
                        +$"[need material]\n{EnergyCore} 125\n[/need material]\n[booster info]\n[etc]\n1 {SuperCore} 1000 1\n[/etc]\n[/booster info]\n[purchase limit]\n`account` `weekly` {(id==SuperBox?16:8)}\n[/purchase limit]\n";
            }
            sourceTexts=texts;sourceIndices=indices;
        });
        var catalog=LocalCommerceCatalog.Parse(sourceTexts!,sourceIndices!,ResourceBudgetPolicy.Client110);
        catalog.Prepare();
        var core=LocalPvfItemTemplates.ParseGm(EnergyCore,false,sourceTexts![$"stackable/gaebolg-{EnergyCore}.stk"],
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceTexts[$"stackable/gaebolg-{EnergyCore}.stk"]))))!;
        return(catalog,core);
    }

    private static Task GaeBolgExchangeRules()
    {
        var (catalog,core)=GaeBolgExchangeCatalog();
        var character=new LocalCharacter(1,0,"GaeBolg",0,110,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("cloud:gaebolg-test",Guid.NewGuid(),1,LocalEntryPhase.Selected,[character],character);
        var scene=new LocalChannelTownScene(account.OwnerGuid,account.Epoch,character.Id,new(170,2,600,200,0))
            {ChannelId=88,SelectionGeneration=1,RelaxedClient110Admission=true};
        Check.True(core.AccountMaterialInventory&&!core.FateCollection&&!core.AccountCommonInventory);
        var row=new LocalItemAsset(Guid.NewGuid(),core,180,44,24,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Items=[row],Gold=125000};
        Check.True(LocalItemRules.Position(row with {Slot=63},before));
        Check.True(!LocalItemRules.Position(row with {Slot=64},before));
        Check.True(!LocalItemRules.ValidTemplate(core with {FateCollection=true}));
        foreach(uint product in new[]{SuperBox,SuperBoxTrade})
        {
            var offer=catalog.ResolveNpc(scene.TownCharacter(account),GaeBolgNpc,GaeBolgShop,product);
            Check.True(LocalItemRules.SameBoxSourceTemplate(core,offer.Purchase!.Payments.Single().Template));
            Check.Equal(125u,offer.Purchase.Payments.Single().Count);
            Check.Equal(product==SuperBox?16u:8u,offer.Purchase.Limit!.Count);
            var proof=new LocalNpcPurchaseProof(new(1,product,1,GaeBolgNpc,GaeBolgShop),Now,0){TownScene=scene};
            var plan=LocalNpcPurchaseRules.Plan(account,before,proof,catalog);
            Check.Equal(55u,plan.Assets.Items.Single(r=>r.Template.TemplateId==EnergyCore).Count);
            Check.Equal((byte)44,plan.Assets.Items.Single(r=>r.Template.TemplateId==EnergyCore).Location);
            Check.Equal(product==SuperBox?125000L:0L,plan.Assets.Gold);
            Check.Equal(1u,plan.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(product)].Count);
            LocalNpcPurchaseRules.Validate(account,before,plan.Character,plan.Assets,proof,catalog);
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,before with {Items=[row with {Count=124}]},proof,catalog));
            var legacy=row with {Location=0,Slot=167,Template=core with {AccountMaterialInventory=false}};
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,before with {Items=[legacy]},proof,catalog));
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,before with {Items=[row with {Attributes=row.Attributes with {Locked=true}}]},proof,catalog));
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,before,proof with {TownScene=null},catalog));
            Check.Throws<LocalEntryLeaseException>(()=>LocalNpcPurchaseRules.Plan(account with {Epoch=2},before,proof,catalog));
            var bought=plan.Assets with {Items=plan.Assets.Items.Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=Guid.NewGuid()}:r).ToImmutableArray()};
            var box=catalog.EnsureGiftBox(product)!;
            Check.True(box is {RandomUse:true,Materials.IsEmpty:true});
            var boxRow=bought.Items.Single(r=>r.Template.TemplateId==product);
            var opened=LocalGiftBoxRules.Plan(account,bought,boxRow.Slot,[],box,Now,random:_=>0);
            Check.Equal(SuperCore,opened.Rewards.Single().TemplateId);
            Check.Equal(1u,opened.Rewards.Single().Count);
            Check.Equal((byte)44,opened.Assets.Items.Single(r=>r.Template.TemplateId==SuperCore).Location);
            Check.Equal(55u,opened.Assets.Items.Single(r=>r.Template.TemplateId==EnergyCore).Count);
            Check.True(opened.Assets.Items.All(r=>r.Template.TemplateId!=product));
            var quota=offer.Purchase.Limit;
            var exhausted=before with {CashPurchases=before.CashPurchases.Add(LocalNpcPurchaseRules.Counter(product),
                new(LocalCashPurchaseLimits.PeriodStart(quota.Period,Now),quota.Count))};
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,exhausted,proof,catalog));
        }
        return Task.CompletedTask;
    }

    private static async Task GaeBolgExchangeMySql()
    {
        var (catalog,core)=GaeBolgExchangeCatalog();
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.Save(f.Account.Selected! with {Level=110});
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(core,320,Now)],new(Gold:250000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await SelectLobby();
        var saved=f.Account.Selected!;
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(170,2,600,200,0))
            {SpecialChannelId=88,SelectionGeneration=1,RelaxedClient110Admission=true};
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new GaeBolgTemplates(catalog),new FoundationExecutor(),clock:()=>Now);
        LocalCommerceReplay? replay=null;
        CommandContext Context(LocalChannelState? scene=null,LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)
        {
            var state=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account??f.Account)
                .Add(typeof(LocalAssetsSnapshot),assets??f.Assets).Add(typeof(LocalChannelState),scene??channel);
            if(replay is not null)state=state.Add(typeof(LocalCommerceReplay),replay);
            return new((account??f.Account).OwnerGuid,new(true,0,null,state));
        }
        async Task<LocalCommerceOutcome> Run(SessionCommand command,LocalCommerceStatus expected,LocalChannelState? scene=null)
        {
            var effect=await executor.ExecuteAsync(command,Context(scene),default);
            using var write=effect.Prepared;
            Check.True(write?.Commit() is null);
            var result=(LocalCommerceOutcome)(write?.Success??effect).Outcome!;
            Check.Equal(expected,result.Result);
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}
            return result;
        }
        var request=new LocalNpcBuyCommand(40,SuperBox,1,GaeBolgNpc,GaeBolgShop);
        string facts=await f.ReadFactsAsync();var original=f.Assets;
        await f.ExecuteMySqlAsync("CREATE TRIGGER gaebolg_exchange_failure BEFORE INSERT ON local_cash_purchases FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gaebolg exchange rollback'");
        try{await Run(request,LocalCommerceStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER gaebolg_exchange_failure");}
        Check.Equal(facts,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(original,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        foreach(uint product in new[]{SuperBox,SuperBoxTrade})
        {
            request=request with {Template=product,Seq=(ushort)(request.Seq+1)};
            await Run(request,LocalCommerceStatus.Bought);
            var purchased=f.Assets;
            await Run(request,LocalCommerceStatus.Replayed);
            Check.True(LocalItemRules.SameAssets(purchased,f.Assets));
            var box=f.Assets.Items.Single(r=>r.Template.TemplateId==product);
            var open=new LocalCashPackageOpenCommand((ushort)(request.Seq+1),box.Slot){RequestOpcode=160,RandomRequest=true};
            await Run(open,LocalCommerceStatus.PackageOpened);
            var opened=f.Assets;
            await Run(open,LocalCommerceStatus.Replayed);
            Check.True(LocalItemRules.SameAssets(opened,f.Assets));
        }
        Check.Equal(70u,f.Assets.Items.Single(r=>r.Template.TemplateId==EnergyCore).Count);
        Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==SuperCore).Count);
        Check.Equal(125000L,f.Assets.Gold);
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
        Check.Equal(saved.Town,f.Account.Selected!.Town);Check.Equal(saved.Area,f.Account.Selected.Area);
        var stable=f.Assets;var oldAccount=f.Account;
        await Run(request with {Seq=50},LocalCommerceStatus.Rejected,channel with {Ready=false});
        Check.True(LocalItemRules.SameAssets(stable,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.Reconnect(Guid.NewGuid());await SelectLobby();replay=null;
        Check.True(LocalItemRules.SameAssets(stable with {Owner=f.Assets.Owner,Epoch=f.Assets.Epoch},f.Assets));
        var stale=await executor.ExecuteAsync(request with {Seq=51},Context(account:oldAccount,assets:stable),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"CoreAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();f.Account=create.Proposed;}
        var alternate=f.Account.Characters.Single(c=>c.Name=="CoreAlt");
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=alternate},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        foreach(uint material in new[]{EnergyCore,SuperCore})
        {
            var old=stable.Items.Single(r=>r.Template.TemplateId==material);
            var shared=f.Assets.Items.Single(r=>r.Template.TemplateId==material);
            Check.Equal(old.InstanceId,shared.InstanceId);Check.Equal(old.Count,shared.Count);
            Check.Equal((byte)44,shared.Location);
        }
        Check.Equal(stable.CashPurchases[LocalNpcPurchaseRules.Counter(SuperBox)],f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(SuperBox)]);

        async Task SelectLobby()
        {
            using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default);
            write.Commit();f.Account=write.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        }
    }

    private static async Task GaeBolgInventory44Projection()
    {
        var (_,core)=GaeBolgExchangeCatalog();
        var executor=new GaeBolgProjectionExecutor();
        await using var session=new GameSession(8,executor);
        var ch=new LocalCharacter(1,0,"CoreProjection",0,110,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var account=new LocalAccountSnapshot("cloud:core-projection",session.Id,1,LocalEntryPhase.Selected,[ch],ch);
        var before=new LocalAssetsSnapshot(session.Id,1,ch.Id,ch.Revision,[]);
        var row=new LocalItemAsset(Guid.NewGuid(),core,220,44,24,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var after=before with {Items=[row]};
        executor.Seed=new(LocalCommerceStatus.MailDelivered,account,after,Apply:true);
        await session.SubmitAsync(new LocalAssetsReadCommand(),default);
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context,7,before,executor.Seed,default);
        var projected=sent.Single(p=>p.Opcode==13&&p.Body[0]==44);
        Check.Equal(3+188,projected.Body.Length);
        Check.Equal((ushort)24,BinaryPrimitives.ReadUInt16LittleEndian(projected.Body.AsSpan(3)));
        Check.Equal(EnergyCore,BinaryPrimitives.ReadUInt32LittleEndian(projected.Body.AsSpan(5)));
        Check.Equal(220u,BinaryPrimitives.ReadUInt32LittleEndian(projected.Body.AsSpan(9)));
        sent.Clear();
        await Client110AssetsSkillsModule.ProjectBagAsync(context,8,session.Snapshot.Get<LocalAssetsSnapshot>()!,default);
        Check.Bytes(projected.Body,sent.Single(p=>p.Opcode==13&&p.Body[0]==44).Body);
        Check.True(Client110AssetsSkillsModule.BuildAccountMaterialInventoryChangePacket110(after,after) is null);
        var reduced=after with {Items=[row with {Count=95}]};
        var reduction=Client110AssetsSkillsModule.BuildAccountMaterialInventoryChangePacket110(after,reduced)!;
        Check.Equal(95u,BinaryPrimitives.ReadUInt32LittleEndian(reduction.AsSpan(9)));
        var cleared=Client110AssetsSkillsModule.BuildAccountMaterialInventoryChangePacket110(after,before)!;
        Check.Bytes([44,0,0],cleared);
        var fate=row with {InstanceId=Guid.NewGuid(),Slot=0,Count=1,
            Template=core with {TemplateId=50001,AccountMaterialInventory=false,FateCollection=true,StackLimit=1}};
        var combined=after with {Items=[fate,row]};
        var combinedPacket=Client110AssetsSkillsModule.BuildAccountMaterialInventoryChangePacket110(null,combined)!;
        Check.Equal(3+2*188,combinedPacket.Length);
        Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(combinedPacket.AsSpan(3)));
        Check.Equal((ushort)24,BinaryPrimitives.ReadUInt16LittleEndian(combinedPacket.AsSpan(3+188)));
        LocalFateRules.ValidateCollectionTransition(account,combined,ch,combined with {Items=[fate,row with {Count=95}]});
        Check.Throws<InvalidDataException>(()=>LocalFateRules.ValidateCollectionTransition(account,combined,ch,after));
    }

    private sealed class GaeBolgProjectionExecutor:ICommandExecutor
    {
        public LocalCommerceOutcome Seed {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("Seed",Seed));
    }

    private sealed class GaeBolgTemplates(LocalCommerceCatalog catalog):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>catalog.NpcPurchaseTemplates.FirstOrDefault(t=>t.TemplateId==id)
            ??catalog.EnsureGiftBox(SuperBox)?.RandomPools.SelectMany(p=>p.Entries).Select(e=>e.Reward.Template).FirstOrDefault(t=>t?.TemplateId==id);
    }
}
