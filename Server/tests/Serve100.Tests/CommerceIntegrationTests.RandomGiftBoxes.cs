using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> RandomGiftBoxCases()
    {
        yield return("Gift use independent random6 selection14 avatar82 and resource-count disambiguation",RandomGiftWire);
        yield return("Gift random weighted complete pools conditions replacement and unavailable candidates",RandomGiftRules);
        yield return("110CN B123 gift cost skips an opaque earlier stack",()=>GiftPayment(true,false));
        yield return("110CN B123 gift cost rejects a shortfall before drawing",()=>GiftPayment(true,true));
        yield return("110CN B123 gift cost can consume a suppressed fixed deadline",()=>GiftPayment(false,false,legacy:true));
        yield return("110CN B123 gift cost keeps usable quick stacks first",()=>GiftPayment(false,false));
        yield return("110CN B123 gift cost still accepts shared material slots",()=>GiftPayment(false,false,shared:true));
        yield return("Gift material repeated requirements source aggregation and atomic insufficiency",RandomGiftMaterials);
        yield return("Gift ordinary relative lifetime freezes typed expiry and core56 within absolute deletion",RandomGiftRelative);
        foreach(var test in RandomGiftCapacityCases())yield return test;
    }
    private static LocalGiftBoxDefinition RandomGift(params LocalGiftBoxRandomPool[] pools)=>new(GiftTemplate(GiftBoxId),-1,[])
        {RandomUse=true,RandomPools=pools.ToImmutableArray()};
    private static LocalGiftBoxReward RandomReward(uint count)=>new(GiftStackId,count,GiftTemplate(GiftStackId)){AttachType=5};
    private static LocalCashPackageOpenCommand RandomCommand(ushort sequence,ushort slot)=>new(sequence,slot){RequestOpcode=160,RandomRequest=true};
    private static Task RandomGiftWire()
    {
        var random=LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("410001000000"));
        Check.Equal((ushort)65,random.Slot);Check.Equal(1u,random.OpenCount);Check.True(random.Random);Check.Equal(0,random.Candidates.Length);
        var single=LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("410001000000000062AE0A000000"));
        Check.True(!single.Random);Check.Equal(GiftStackId,single.Candidates.Single().Items.Single());Check.Equal(0,single.Candidates.Single().Attributes.Length);
        // Synthetic native160: eight IDs followed by eight ID/ability rows and the zero tail; no ID-count byte.
        var body=new byte[82];body[0]=65;body[2]=1;body[6]=2;body[7]=3;body[40]=8;
        for(int i=0;i<8;i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8+4*i),(uint)(60100+i));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(41+5*i),(uint)(60100+i));body[45+5*i]=(byte)(i%2);
        }
        var avatars=LocalCommercePackets.ReadGiftBoxUse(body);var eight=avatars.Candidates.Single(c=>c.Items.Length==8);
        Check.Equal((byte)2,avatars.Category);Check.Equal((byte)3,avatars.Subcategory);Check.Equal(8,eight.Attributes.Length);
        Check.True(eight.Items.SequenceEqual(Enumerable.Range(60100,8).Select(i=>(uint)i)));
        for(int i=0;i<8;i++){Check.Equal((uint)(60100+i),eight.Attributes[i].TemplateId);Check.Equal((byte)(i%2),eight.Attributes[i].Ability);}
        foreach(int offset in new[]{0,2,40,41,81})
        {var bad=(byte[])body.Clone();bad[offset]=255;Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(bad));}
        foreach(byte[] bad in new byte[][]{new byte[5],new byte[7],body[..81],[..body,0],Convert.FromHexString("410002000000")})
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(bad));
        var command=new LocalCashPackageOpenCommand(970,65){RequestOpcode=160,Candidates=[
            new([new(GiftStackId,0)],[]),new([new(GiftStackId,0),new(GiftMaterialId,0)],[new(GiftStackId,1)])]};
        var exact=LocalGiftBoxRules.ResolveChoices(command,2);Check.Equal(2,exact.Items.Length);Check.Equal((byte)1,exact.Attributes.Single().Ability);
        Check.Equal(1,LocalGiftBoxRules.ResolveChoices(command,1).Items.Length);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.ResolveChoices(command,3));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.ResolveChoices(command with {RandomRequest=true},2));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.ResolveChoices(command with {Candidates=[command.Candidates[1],command.Candidates[1]]},2));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.ResolveChoices(command with {Candidates=default},2));
        return Task.CompletedTask;
    }
    private static Task RandomGiftRules()
    {
        var (account,before)=GiftState();
        var a=RandomReward(2);var b=RandomReward(4);var material=new LocalGiftBoxReward(GiftMaterialId,3,GiftTemplate(GiftMaterialId));
        var definition=RandomGift(new LocalGiftBoxRandomPool(2,[new(0,new(999,1,null)),new(2,a),new(3,b)]),new(1,[new(1,material)]));
        var picks=new Queue<ulong>([0,4,0]);var uppers=new List<ulong>();
        var plan=LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,random:upper=>{uppers.Add(upper);return picks.Dequeue();});
        Check.True(uppers.SequenceEqual(new ulong[]{5,5,1}));Check.Equal(3,plan.Rewards.Length);
        Check.Equal(2u,plan.Rewards[0].Count);Check.Equal(4u,plan.Rewards[1].Count);Check.Equal(3u,plan.Rewards[2].Count);
        Check.Equal(6L,plan.Assets.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
        Check.Equal(3u,plan.Assets.Items.Single(row=>row.Template.TemplateId==GiftMaterialId).Count);
        var replaced=LocalGiftBoxRules.Plan(account,before,65,[],RandomGift(new LocalGiftBoxRandomPool(3,[new(1,a),new(1,b)])),GiftNow,random:_=>0);
        Check.Equal(3,replaced.Rewards.Length);Check.True(replaced.Rewards.All(reward=>reward.Count==2));
        Check.Equal(6L,replaced.Assets.Items.Sum(row=>(long)row.Count));
        var conditioned=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,a)]){MinimumLevel=20,MaximumLevel=20,GrowType=0},
            new(1,[new(1,new(999,1,null))]){UsableJobs=2},new(1,[new(1,new(999,1,null))]){MinimumLevel=21},
            new(1,[new(1,new(999,1,null))]){MaximumLevel=19},new(1,[new(1,new(999,1,null))]){GrowType=1});
        int calls=0;var matched=LocalGiftBoxRules.Plan(account,before,65,[],conditioned,GiftNow,random:upper=>{calls++;Check.Equal(1UL,upper);return 0;});
        Check.Equal(1,calls);Check.Equal(1,matched.Rewards.Length);
        foreach(var bad in new[]{new LocalGiftBoxReward(999,1,null,"missing complete reward"),
            a with {Template=GiftTemplate(GiftStackId) with {StackLimit=0}},
            a with {Template=GiftTemplate(GiftStackId) with {ResourceExpiration=GiftNow.ToUnixTimeSeconds()}},
            new LocalGiftBoxReward(20,57,GiftTemplate(20)),
            new LocalGiftBoxReward(700007,161,null){SpecialProduct=new(new(700007,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,Hash),
                ImmutableDictionary<byte,ushort>.Empty,0,0,0)},
            a with {Template=GiftTemplate(GiftStackId) with {ResourceExpiration=null,RelativeLifetimeSeconds=int.MaxValue}}})
        {
            calls=0;var badPool=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,a)]),new(1,[new(100,a),new(1,bad)]));
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],badPool,GiftNow,random:_=>{calls++;return 0;}));
            Check.Equal(0,calls);
        }
        foreach(var badPool in new LocalGiftBoxRandomPool[]{new(0,[new(1,a)]),new(256,[new(1,a)]),new(1,[]),
            new(1,[new(0,a)]),new(1,[new((ulong)long.MaxValue+1,a)]),new(1,[new(ulong.MaxValue,a),new(1,b)]),
            new(1,[new(1,a)]){UnavailableReason="unsupported rule"},new(1,[new(1,a)]){UsableJobs=2}})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],RandomGift(badPool),GiftNow,random:_=>0));
        foreach(Func<ulong,ulong> badRandom in new Func<ulong,ulong>[] {upper=>upper,_=>ulong.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],RandomGift(new LocalGiftBoxRandomPool(1,[new(1,a)])),GiftNow,random:badRandom));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(GiftStackId,0)],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,attributes:[new(GiftStackId,0)]));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition with {UsableFrom=GiftNow.ToUnixTimeSeconds()+1},GiftNow));
        Check.Equal(GiftBoxId,before.Items.Single().Template.TemplateId);return Task.CompletedTask;
    }
    private static Task GiftPayment(bool unknown,bool shortfall,bool legacy=false,bool shared=false)
    {
        var (account,initial)=GiftState();
        var template=GiftTemplate(GiftMaterialId);
        ushort slot=3;
        if(shared)
        {
            template=template with {TemplateId=3033};
            Check.True(LocalSharedMaterialRules.TrySlot(template.TemplateId,out slot));
        }
        if(legacy)template=template with {ResourceExpiration=GiftNow.ToUnixTimeSeconds()-1};
        var first=GiftRow(template,slot,2);
        if(unknown)first=first with {Raw119=first.Raw119.SetItem(78,1)};
        var backup=GiftRow(template,121,shortfall?1u:2u);
        var before=initial with {Items=shared||legacy?[initial.Items[0],first]:[initial.Items[0],first,backup]};
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1))]))
            with {Materials=[new(template.TemplateId,2)]};
        bool saved=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            if(legacy)LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalAssetsRules.Validate(before,account);
            int draws=0;
            LocalGiftBoxPlan Open()=>LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,random:_=>{draws++;return 0;});
            if(shortfall)
            {
                Check.Throws<InvalidDataException>(()=>Open());
                Check.Equal(0,draws);
            }
            else
            {
                var plan=Open();
                Check.Equal(1,draws);
                Check.True(!plan.Assets.Items.Any(row=>row.InstanceId==(unknown?backup:first).InstanceId));
                if(!shared&&!legacy)
                {
                    var kept=unknown?first:backup;
                    Check.True(LocalItemRules.Same(kept,plan.Assets.Items.Single(row=>row.InstanceId==kept.InstanceId)));
                }
                Check.Equal(1u,plan.Assets.Items.Single(row=>row.Template.TemplateId==GiftStackId).Count);
            }
            return Task.CompletedTask;
        }
        finally{LocalFixedExpirationPolicy.DisableFixedExpirations=saved;}
    }

    private static Task RandomGiftMaterials()
    {
        var (account,initial)=GiftState();var source=initial.Items.Single() with {Count=3};var spare=GiftRow(source.Template,66,2);
        var first=GiftRow(GiftTemplate(10),67,2);var second=GiftRow(GiftTemplate(10),68,3);
        var before=initial with {Items=[source,spare,first,second]};
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(GiftMaterialId,3,GiftTemplate(GiftMaterialId)))]))
            with {Materials=[new(GiftBoxId,2),new(GiftBoxId,1),new(10,2),new(10,2)]};
        var plan=LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow,random:_=>0);
        Check.Equal(1u,plan.Assets.Items.Single(row=>row.Template.TemplateId==GiftBoxId).Count);
        Check.Equal(spare.InstanceId,plan.Assets.Items.Single(row=>row.Template.TemplateId==GiftBoxId).InstanceId);
        Check.Equal(1u,plan.Assets.Items.Single(row=>row.Template.TemplateId==10).Count);
        Check.Equal(second.InstanceId,plan.Assets.Items.Single(row=>row.Template.TemplateId==10).InstanceId);
        Check.Equal(3u,plan.Assets.Items.Single(row=>row.Template.TemplateId==GiftMaterialId).Count);
        foreach(var invalid in new[]{before with {Items=[source,spare,first]},
            before with {Items=[source,spare,first,second with {Attributes=second.Attributes with {Locked=true}}]}})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,invalid,65,[],definition,GiftNow,random:_=>0));
        var expired=GiftRow(GiftTemplate(GiftStackId) with {ResourceExpiration=GiftNow.ToUnixTimeSeconds()-1},66,5);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,initial with {Items=[initial.Items[0],expired]},65,[],
            definition with {Materials=[new(GiftStackId,1)]},GiftNow,random:_=>0));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,initial,65,[],definition with {Materials=[new(GiftBoxId,1)]},GiftNow,random:_=>0));
        foreach(var invalid in new ImmutableArray<LocalGiftBoxMaterial>[]{default,[new(10,0)],[new(0,1)]})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition with {Materials=invalid},GiftNow,random:_=>0));
        Check.Equal(3u,source.Count);Check.Equal(2u,spare.Count);Check.Equal(3u,second.Count);Check.Equal(4,before.Items.Length);
        return Task.CompletedTask;
    }
    private sealed class RandomGiftCatalog(LocalGiftBoxDefinition definition) : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog inner=new GiftCatalog(definition);
        public int GiftReads {get;private set;}
        public LocalGiftBoxDefinition? FindGiftBox(uint id){GiftReads++;return inner.FindGiftBox(id);}
        public LocalCashOffer ResolveCash(LocalCharacter character,uint id)=>inner.ResolveCash(character,id);
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint id)=>inner.ResolveNpc(character,npc,shop,id);
        public LocalCashPackageOffer ResolvePackage(uint id)=>inner.ResolvePackage(id);
        public uint SalePrice(uint id)=>inner.SalePrice(id);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>inner.DisassemblyRewards(id,random);
        public void RequireNpc(LocalCharacter character,uint npc)=>inner.RequireNpc(character,npc);
    }
    private static Task RandomGiftRelative()
    {
        var template=GiftTemplate(GiftStackId) with {ResourceExpiration=null,RelativeLifetimeSeconds=60};
        var grant=LocalGiftBoxRules.Grant(template,2,GiftNow);long expiry=GiftNow.ToUnixTimeSeconds()+60;
        Check.Equal(expiry,grant.Attributes.ExpiresAt!.Value);Check.Equal((int)expiry,BinaryPrimitives.ReadInt32LittleEndian(grant.Raw119.AsSpan(56,4)));
        var row=new LocalItemAsset(Guid.NewGuid(),template,2,0,65,grant.Attributes,grant.Raw119,[]);Check.True(LocalItemRules.OrdinaryNew(row));
        Check.True(!LocalItemRules.OrdinaryNew(row with {Attributes=row.Attributes with {ExpiresAt=expiry+1}}));
        var absolute=LocalGiftBoxRules.Grant(template with {ResourceExpiration=expiry-30},2,GiftNow);
        Check.Equal(expiry-30,absolute.Attributes.ExpiresAt!.Value);
        return Task.CompletedTask;
    }
    private static async Task RandomGiftStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());var boundary=new CartAssetStore(store);
        var timed=GiftTemplate(GiftStackId) with {ResourceExpiration=null,RelativeLifetimeSeconds=60};var now=GiftNow;
        var catalog=new RandomGiftCatalog(RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(2) with {Template=timed}),new(1,RandomReward(4) with {Template=timed})]))
            with {Materials=[new(10,1),new(10,2)]});
        GameSession OwnerForRandom(MySqlStateStore database,ILocalAssetsStore assets)=>new(8,
            new LocalCommerceExecutor(assets,catalog,new GiftTemplates(),new LocalEntryExecutor(database,new Characters()),clock:()=>now));
        LocalAssetsSnapshot committed;ushort slot;
        await using(var owner=OwnerForRandom(store,boundary))
        {
            await Enter(owner);Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(980,10,4,1,2))).Result);
            var bought=await Run(owner,new LocalCashBuyCommand(981,900001));var before=bought.Assets!;slot=before.Items.Single(row=>row.Template.TemplateId==GiftBoxId).Slot;
            var command=RandomCommand(982,slot);string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_random_gift BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')="+GiftStackId+" THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='random gift rollback'; END IF; END");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,command)).Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));Check.Equal(3,boundary.Preparations);
            Sql(path,"DROP TRIGGER reject_random_gift");var opened=await Run(owner,command);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);committed=opened.Assets!;
            Check.Equal(1u,committed.Items.Single(row=>row.Template.TemplateId==10).Count);Check.True(committed.Items.Single(row=>row.Template.TemplateId==GiftStackId).Count is 2 or 4);
            Check.Equal(GiftNow.ToUnixTimeSeconds()+60,committed.Items.Single(row=>row.Template.TemplateId==GiftStackId).Attributes.ExpiresAt!.Value);
            Check.True(committed.Items.All(row=>row.Template.TemplateId!=GiftBoxId));Check.Equal(before.Gold,committed.Gold);Check.Equal(before.Cera,committed.Cera);
            facts=CashCartFacts(path);int reads=catalog.GiftReads;var replay=await Run(owner,command);
            Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(reads,catalog.GiftReads);Check.Equal(4,boundary.Preparations);
            Check.True(opened.Grants.SequenceEqual(replay.Grants));Check.Equal(facts,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(committed,replay.Assets!));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=now.AddDays(1);
        var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);await using var reconnected=OwnerForRandom(reopened,reopened);await Enter(reconnected);
        var restored=await reopened.ReadAssetsAsync(Account(reconnected),default);Check.True(LocalItemRules.SameAssets(committed,restored));string restoredFacts=CashCartFacts(path);
        Check.Equal(GiftNow.ToUnixTimeSeconds()+60,restored.Items.Single(row=>row.Template.TemplateId==GiftStackId).Attributes.ExpiresAt!.Value);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reconnected,RandomCommand(982,slot))).Result);Check.Equal(restoredFacts,CashCartFacts(path));
    }
    private static async Task RandomGiftTcp()
    {
        string folder=Path.Combine(Program.Work,"random-gift-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(GiftMaterialId,3,GiftTemplate(GiftMaterialId)){AttachType=5})]));
        await using var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        using var socket=await fixture.Open();await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(900001),990);
        await Expected(socket,1,64,990);await Expected(socket,0,53,990);AssertMileageSnapshot((await Expected(socket,0,413,990)).Body);await Expected(socket,0,13,990);string before=CashCartFacts(path);
        await Send(socket,160,Convert.FromHexString("410001000000000063AE0A000000"),991);
        await GiftRefused(socket,160,991,"开启方式与礼盒不符，请重新打开礼盒。");await CashCartBarrier(socket,992);Check.Equal(before,CashCartFacts(path));
        await Send(socket,160,Convert.FromHexString("410001000000"),993);
        Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000010063AE0A00030000000005"),(await Expected(socket,1,160,993)).Body);
        AssertBag((await Expected(socket,0,13,993)).Body,500,0);await CashCartBarrier(socket,994);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(3u,saved.Items.Single().Count);
        Check.Equal(GiftMaterialId,saved.Items.Single().Template.TemplateId);Check.Equal((ushort)121,saved.Items.Single().Slot);Check.Equal(43L,saved.Cera);
    }
}
