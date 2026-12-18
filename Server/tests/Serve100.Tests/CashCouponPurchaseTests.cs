using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashCouponPurchaseTests
{
    internal const uint Original=990,Discount=991,Coupon=7011,Alternative=7012,Fake=7013,Reward=8011,Filler=8012;
    private static readonly string Hash=new('C',64);
    internal static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,
        id is Reward or Filler?1u:100u,0,1,ushort.MaxValue,Hash)
        {PvfGiftItem=true,RelativeLifetimeSeconds=id is Coupon or Alternative?86400u:0u};
    internal sealed class CouponItems:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is Coupon or Alternative or Fake or Reward or Filler
            ?Template(id):new CommerceIntegrationTests.Items().Get(id);
    }
    internal sealed class Catalog(uint price=7):ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity switch
        {
            Original=>new(Original,Reward,1,checked(price+4)),
            Discount=>Offer(price),
            _=>throw new InvalidDataException("Unknown synthetic coupon product")
        };
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }
    internal static LocalCashOffer Offer(uint price=7)=>new(Discount,Reward,1,price)
        {OriginalCommodity=Original,RequiredCouponTemplates=[Template(Coupon),Template(Alternative)]};
    internal static LocalCashBuySelection Line(uint sku=Discount,uint coupon=Coupon,ushort slot=65)
        =>new(sku,0,255,255){CouponTemplate=coupon,CouponSlot=slot};
    internal static LocalCashBuyCommand Command(ushort sequence,params LocalCashBuySelection[] lines)
        =>new(sequence,lines.Select(row=>row.Commodity).ToImmutableArray()){Selections=lines.ToImmutableArray()};
    internal static byte[] Body(params LocalCashBuySelection[] lines)
    {
        // Independent C64 fixture: four-byte header and fifteen bytes per selected row.
        byte[] body=new byte[4+15*lines.Length];body[2]=checked((byte)lines.Length);
        body[3]=lines.Any(row=>row.CouponTemplate!=0)?(byte)1:(byte)0;
        for(int i=0;i<lines.Length;i++)
        {
            var row=lines[i];int at=4+15*i;body[at]=row.AvatarFlag;body[at+1]=row.AbilityId;body[at+2]=row.PurchaseModel;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+3),row.Commodity);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+9),row.CouponTemplate);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at+13),row.CouponSlot);
        }
        return body;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN B6 trade MySQL checkout cannot debit a coupon expiring before commit",()=>CouponExpiry(true,1));
        yield return("Cash coupon real MySQL atomic wallet coupon reward rollback capacity funds replay and cold facts",CommerceIntegrationTests.CashCouponStorage);
        yield return("Cash coupon real TCP64 ordered ACK wallet full bag rollback exhausted-source replay and cold reconnect",CommerceIntegrationTests.CashCouponTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B6 trade checkout cannot debit a coupon expiring before commit",()=>CouponExpiry(false,1));
        yield return("110CN B6 trade checkout cannot partially debit an expired coupon stack",()=>CouponExpiry(false,2));
        yield return("CERA cart fills the consumed coupon bag slot before empty quick slots",CheckoutBagSlot);
        yield return("Cash coupon independent19B34B grammar complete source qualification and per-row debit aggregation",RulesAndProtocol);
    }
    private static async Task CouponExpiry(bool mysql,uint count)
    {
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql():await QuestCinematicTests.Fixture.Create("coupon-expiry");
        var start=new DateTimeOffset(2030,1,5,12,0,0,TimeSpan.FromHours(8));
        var grant=LocalGiftBoxRules.Grant(Template(Coupon),count,start);
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[grant],new(Cera:50));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=f.Assets.Items.Single(item=>item.Template.TemplateId==Coupon);
        var expires=DateTimeOffset.FromUnixTimeSeconds(source.Attributes.ExpiresAt!.Value);
        var now=expires.AddSeconds(-1);
        long original=f.Assets.Cera;
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new CouponItems(),new FoundationExecutor(),clock:()=>now);
        var request=Command(72,Line(slot:source.Slot));
        CommandEffect? failure;
        using(var prepared=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
        {
            Check.True(prepared is not null);
            now=expires;
            failure=prepared!.Commit();
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(original,f.Assets.Cera);
        Check.True(failure?.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.PersistenceFailure});
        Check.True(LocalItemRules.Same(source,f.Assets.Items.Single(item=>item.Template.TemplateId==Coupon)));
        Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId==Reward));
        var denied=await executor.ExecuteAsync(request,f.Context(),default);
        Check.True(denied.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        now=expires.AddSeconds(-1);
        using var retry=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared;
        Check.True(retry is not null&&retry.Commit() is null);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(original-7,f.Assets.Cera);
        Check.Equal((int)count-1,f.Assets.Items.Where(item=>item.Template.TemplateId==Coupon).Sum(item=>(int)item.Count));
        Check.Equal(1,f.Assets.Items.Count(item=>item.Template.TemplateId==Reward));
    }

    private static Task CheckoutBagSlot()
    {
        var buyer=CashOwlPurchaseTests.Character;
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer){Cera=18};
        var now=DateTimeOffset.UtcNow;
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,buyer.Id,0,[])
        {
            Cera=18,Items=[Asset(Template(Coupon),1,65,now),Asset(Template(Filler),1,3,now)]
        };
        var plan=LocalCashCartRules.Plan(account,before,[Line(),Line(Original,0,0)],now,new Catalog(),new CouponItems(),null);
        Check.Equal(0L,plan.Assets.Cera);
        Check.True(LocalItemRules.Same(before.Items[1],plan.Assets.Items.Single(item=>item.Slot==3)));
        Check.True(plan.Assets.Items.Where(item=>item.Template.TemplateId==Reward).Select(item=>item.Slot)
            .Order().SequenceEqual(new ushort[]{65,66}));
        Check.True(!plan.Assets.Items.Any(item=>item.Template.TemplateId==Coupon));
        return Task.CompletedTask;
    }
    private static LocalItemAsset Asset(LocalItemTemplate template,uint count,ushort slot,DateTimeOffset created)
    {
        var grant=LocalGiftBoxRules.Grant(template,count,created);byte[] raw=grant.Raw119.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(raw,slot);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),count);
        return new(Guid.NewGuid(),template,count,0,slot,grant.Attributes,raw.ToImmutableArray(),[]);
    }
    private static Task RulesAndProtocol()
    {
        byte[] one=Convert.FromHexString("0000010100FFFFDF0300000000631B00004100");
        byte[] mixed=Convert.FromHexString("0000020100FFFFDF0300000000631B0000410000FFFFDE0300000000000000000000");
        Check.Equal(19,one.Length);Check.Equal(34,mixed.Length);Check.Bytes(one,Body(Line()));
        Check.Bytes(mixed,Body(Line(),Line(Original,0,0)));
        var parsed=LocalCommercePackets.ReadCashSelections(one);Check.Equal(1,parsed.Length);
        Check.Equal(Discount,parsed[0].Commodity);Check.Equal(Coupon,parsed[0].CouponTemplate);Check.Equal((ushort)65,parsed[0].CouponSlot);
        var both=LocalCommercePackets.ReadCashSelections(mixed);Check.Equal(2,both.Length);Check.Equal(0u,both[1].CouponTemplate);
        Check.Equal(Coupon,LocalCommercePackets.ReadCashSelections(Body(Line(Original,0,0),Line()))[1].CouponTemplate);
        var malformed=new List<byte[]>{one[..^1],one.Concat(new byte[]{0}).ToArray()};
        foreach(var change in new (int At,byte Value)[]{(0,1),(1,1),(2,0),(2,2),(3,0),(3,2),(11,1),(12,1),(17,64),(17,121),(4,1)})
        {byte[] body=one.ToArray();body[change.At]=change.Value;malformed.Add(body);}
        byte[] noCoupon=Body(Line(Original,0,0));noCoupon[3]=1;malformed.Add(noCoupon);
        byte[] maximum=one.ToArray();maximum.AsSpan(13,4).Fill(255);malformed.Add(maximum);
        byte[] straySlot=Body(Line(Original,0,65));malformed.Add(straySlot);
        foreach(byte[] body in malformed)Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(body));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(one));

        var now=DateTimeOffset.UtcNow;
        var character=new LocalCharacter(1,0,"COUPON",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,1,1,0,0,Hash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,50);
        var source=Asset(Template(Coupon),3,65,now);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Items=[source],Cera=50,BagExpansion=0};
        ImmutableArray<LocalAssetDebit> Debit(LocalAssetsSnapshot assets,ImmutableArray<LocalCashBuySelection> lines,
            ImmutableArray<LocalCashOffer> offers)=>LocalCashCouponRules.Debits(account,assets,lines,offers,now);
        var grouped=Debit(before,[Line(),Line()],[Offer(),Offer()]);Check.Equal(1,grouped.Length);
        Check.Equal(2u,grouped[0].Count);Check.Equal(source.InstanceId,grouped[0].InstanceId);
        Check.True(LocalItemRules.Same(source,grouped[0].Expected!));
        var quickSlot=source with {Slot=3};
        Check.Equal(1u,Debit(before with {Items=[quickSlot]},[Line(slot:3)],[Offer()])[0].Count);
        Check.Equal(2u,Debit(before with {Items=[source with {Count=2}]},[Line(),Line()],[Offer(),Offer()])[0].Count);
        var other=Asset(Template(Alternative),1,66,now);
        var separate=Debit(before with {Items=[source,other]},[Line(),Line(coupon:Alternative,slot:66)],[Offer(),Offer()]);
        Check.Equal(2,separate.Length);Check.True(separate.All(row=>row.Count==1));
        Check.Equal(0,Debit(before,[Line(Original,0,0)],[new(Original,Reward,1,11)]).Length);
        Check.Throws<InvalidDataException>(()=>Debit(before,[Line()],[Offer() with {BonusItems=default}]));
        foreach(var row in new[]{Line(Discount,0,0),Line(coupon:Fake),Line(slot:66),Line(coupon:Alternative),Line(Original,Coupon,65)})
            Check.Throws<InvalidDataException>(()=>Debit(before,[row],[row.Commodity==Original?new(Original,Reward,1,11):Offer()]));
        Check.Throws<InvalidDataException>(()=>Debit(before with {Items=[source with {Count=1}]},[Line(),Line()],[Offer(),Offer()]));
        var expired=Asset(Template(Coupon),1,65,now.AddDays(-1));
        foreach(var invalid in new[]{source with {InstanceId=Guid.Empty},source with {Count=0},source with {Attributes=source.Attributes with {Locked=true}},
            source with {Detail=[1]},source with {Location=2},source with {Slot=97},expired,
            source with {Template=source.Template with {ResourceHash=new('D',64)}},
            source with {Attributes=source.Attributes with {ExpiresAt=null},Raw119=new byte[119].ToImmutableArray()}})
            Check.Throws<InvalidDataException>(()=>Debit(before with {Items=[invalid]},[Line(slot:invalid.Slot)],[Offer()]));
        // Complete frozen resources matter independently of the template ID.
        foreach(var restricted in new[]{Template(Coupon) with {MinimumLevel=2},Template(Coupon) with {UsableJobs=2}})
        {
            var restrictedSource=Asset(restricted,1,65,now);
            Check.Throws<InvalidDataException>(()=>Debit(before with {Items=[restrictedSource]},[Line()],
                [Offer() with {RequiredCouponTemplates=[restricted]}]));
        }
        foreach(var unsafeOffer in new[]{Offer() with {RequiredCouponTemplates=default},Offer() with {OriginalCommodity=0},
            Offer() with {OriginalCommodity=Discount},Offer() with {RequiredCouponTemplates=[Template(Coupon),Template(Coupon)]},
            Offer() with {BonusItems=[new(Reward,1)]},Offer() with {TargetBagExpansion=8},Offer() with {AccountRestriction=1,AccountLimit=1},
            Offer() with {CharacterRestriction=1,CharacterDailyLimit=1}})
            Check.Throws<InvalidDataException>(()=>Debit(before,[Line()],[unsafeOffer]));
        Check.Throws<InvalidDataException>(()=>Debit(before with {Owner=Guid.NewGuid()},[Line()],[Offer()]));
        Check.Equal(3u,source.Count);Check.Equal(50L,before.Cera);return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    private static GameSession CouponOwner(MySqlStateStore store,CashCouponPurchaseTests.Catalog? catalog=null)
        =>new(8,new LocalCommerceExecutor(store,catalog??new(),new CashCouponPurchaseTests.CouponItems(),new LocalEntryExecutor(store,new Characters())));
    private static async Task<LocalItemAsset> SeedCoupons(CommerceTestDatabase path,uint coupons=3,bool full=false)
    {
        await Seed(path);var store=(await path.OpenStoreAsync());LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        var selected=account.Characters.Single();
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=selected,Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);var now=DateTimeOffset.UtcNow;
        // C64's explicit coupon vector uses canonical slot 65. Seed that source
        // independently of the client's quick-slot preference on new rewards.
        var next=LocalAssetMutations.PlanChange(account,before,[],
            [LocalGiftBoxRules.Grant(CashCouponPurchaseTests.Template(CashCouponPurchaseTests.Coupon),coupons,now)],new(),preferQuickSlots:false);
        LocalItemAsset source;
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {
            write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;
            source=LocalItemRules.All(write.ProposedAssets).Single(row=>row.Template.TemplateId==CashCouponPurchaseTests.Coupon);
        }
        if(full)
        {
            // New characters have zero expansion: 32 ordinary positions
            // (65–96) and six quick positions (3–8).
            Check.Equal((ushort)0,before.BagExpansion);
            var filled=LocalAssetMutations.PlanChange(account,before,[],
                [LocalGiftBoxRules.Grant(CashCouponPurchaseTests.Template(CashCouponPurchaseTests.Filler),37,now)],new());
            using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,filled,default);
            write.Commit();account=write.ProposedAccount;
            Check.True(LocalItemRules.All(write.ProposedAssets).Select(row=>(int)row.Slot).Order()
                .SequenceEqual(Enumerable.Range(3,6).Concat(Enumerable.Range(65,32))));
        }
        using(var exit=await store.PrepareSaveAsync(account,account with {OwnerGuid=Guid.Empty,Selected=null,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        Check.Equal((ushort)65,source.Slot);Check.True(source.Attributes.ExpiresAt!.Value>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Check.Equal(source.Attributes.ExpiresAt!.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(source.Raw119.AsSpan()[56..]));return source;
    }
    private static void CouponFacts(LocalAssetsSnapshot assets,uint coupons,int rewards,long cera)
    {
        var rows=LocalItemRules.All(assets);Check.Equal(cera,assets.Cera);Check.Equal(500L,assets.Gold);
        Check.Equal((long)coupons,rows.Where(row=>row.Template.TemplateId==CashCouponPurchaseTests.Coupon).Sum(row=>(long)row.Count));
        Check.Equal(rewards,rows.Count(row=>row.Template.TemplateId==CashCouponPurchaseTests.Reward));
        Check.True(rows.Where(row=>row.Template.TemplateId==CashCouponPurchaseTests.Reward).All(row=>row.Count==1));
    }
    internal static async Task CashCouponStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();var source=await SeedCoupons(path);
        var store=(await path.OpenStoreAsync());ImmutableArray<LocalItemAsset> committed;
        await using(var owner=CouponOwner(store))
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);ushort sequence=2900;
            foreach(var lines in new[]{new[]{CashCouponPurchaseTests.Line(coupon:0,slot:0)},new[]{CashCouponPurchaseTests.Line(coupon:CashCouponPurchaseTests.Fake)},
                new[]{CashCouponPurchaseTests.Line(slot:66)},Enumerable.Repeat(CashCouponPurchaseTests.Line(),4).ToArray()})
            {
                var rejected=await Run(owner,CashCouponPurchaseTests.Command(sequence++,lines));Check.Equal(LocalCommerceStatus.Rejected,rejected.Result);
                Check.Equal(facts,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            }
            Sql(path,"CREATE TRIGGER reject_coupon_reward BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=8011 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='coupon reward rollback'; END IF; END");
            var failed=await Run(owner,CashCouponPurchaseTests.Command(2910,CashCouponPurchaseTests.Line()));
            Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));Sql(path,"DROP TRIGGER reject_coupon_reward");
            var command=CashCouponPurchaseTests.Command(2911,CashCouponPurchaseTests.Line(CashCouponPurchaseTests.Original,0,0),CashCouponPurchaseTests.Line());
            var bought=await Run(owner,command);Check.Equal(LocalCommerceStatus.CashBought,bought.Result);CouponFacts(bought.Assets!,2,2,32);
            var saved=LocalItemRules.All(bought.Assets!).Single(row=>row.Template.TemplateId==CashCouponPurchaseTests.Coupon);
            Check.Equal(source.InstanceId,saved.InstanceId);Check.Equal(source.Attributes.ExpiresAt,saved.Attributes.ExpiresAt);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);Check.Equal(32L,(await store.ReadAssetsAsync(Account(owner),default)).Cera);
            var changed=command with {Selections=[CashCouponPurchaseTests.Line(CashCouponPurchaseTests.Original,0,0),CashCouponPurchaseTests.Line(slot:66)]};
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,changed)).Result);
            committed=LocalItemRules.All(await store.ReadAssetsAsync(Account(owner),default));await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var coldStore=(await path.RestartStoreAsync());await using(var cold=CouponOwner(coldStore))
        {
            await Enter(cold);var restored=await coldStore.ReadAssetsAsync(Account(cold),default);CouponFacts(restored,2,2,32);AssertCartRows(committed,LocalItemRules.All(restored));
            await cold.SubmitAsync(new LocalExitCommand(0));
        }
        foreach(var row in new[]{(Name:"funds",Count:1u,Full:false,Price:60u,Error:(ushort)11,Success:false),
            (Name:"capacity",Count:3u,Full:true,Price:7u,Error:(ushort)4,Success:false),
            (Name:"freed-slot",Count:1u,Full:true,Price:7u,Error:(ushort)0,Success:true)})
        {
            await using var isolated=await CommerceTestDatabase.CreateAsync();await SeedCoupons(isolated,row.Count,row.Full);
            var isolatedStore=(await isolated.OpenStoreAsync());await using var owner=CouponOwner(isolatedStore,new(row.Price));await Enter(owner);
            var before=await isolatedStore.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(isolated);
            var result=await Run(owner,CashCouponPurchaseTests.Command(2920,CashCouponPurchaseTests.Line()));
            if(row.Success)
            {
                Check.Equal(LocalCommerceStatus.CashBought,result.Result);CouponFacts(result.Assets!,0,1,43);
                Check.Equal(38,LocalItemRules.All(result.Assets!).Length);
                Check.Equal((ushort)65,LocalItemRules.All(result.Assets!).Single(item=>item.Template.TemplateId==CashCouponPurchaseTests.Reward).Slot);
            }
            else
            {
                Check.Equal(LocalCommerceStatus.Rejected,result.Result);Check.Equal(row.Error,result.Error);Check.Equal(facts,CashCartFacts(isolated));
                Check.True(LocalItemRules.SameAssets(before,await isolatedStore.ReadAssetsAsync(Account(owner),default)));
            }
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
    }
    private static void CouponBag(byte[] actual,LocalAssetsSnapshot assets,uint coupons,int rewards,long cera)
    {
        CouponFacts(assets,coupons,rewards,cera);var rows=LocalItemRules.All(assets).OrderBy(row=>row.Slot).ToArray();
        byte[] expected=new byte[5+153*(rows.Length+2)];BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(3),checked((ushort)(rows.Length+2)));
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(11),500);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(158),1);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(160),1);
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];int at=5+153*(i+2);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(at),row.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(at+2),row.Template.TemplateId);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(at+6),row.Count);
            if(row.Template.TemplateId==CashCouponPurchaseTests.Coupon)
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(at+56),checked((int)row.Attributes.ExpiresAt!.Value));
        }
        Check.Bytes(expected,actual);
    }
    private static async Task<LocalAssetsSnapshot> CouponPurchase(Fixture fixture,Socket socket,ushort sequence,
        LocalCashBuySelection[] lines,uint coupons,int rewards,long cera)
    {
        await Send(socket,64,CashCouponPurchaseTests.Body(lines),sequence);
        for(int i=0;i<lines.Length;i++)Check.Bytes(CashCartAck(lines[i].Commodity,checked((uint)i),checked((uint)lines.Length-1)),(await Expected(socket,1,64,sequence)).Body);
        byte[] wallet=new byte[13];wallet[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),checked((uint)cera));
        Check.Bytes(wallet,(await Expected(socket,0,53,sequence)).Body);
        var mileage=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body,mileage.Mileage);
        var bag=await Expected(socket,0,13,sequence);var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        CouponBag(bag.Body,saved,coupons,rewards,cera);await CashCartBarrier(socket,checked((ushort)(sequence+1000)));return saved;
    }
    internal static async Task CashCouponTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-coupon-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();var source=await SeedCoupons(path);var catalog=new CashCouponPurchaseTests.Catalog();ImmutableArray<LocalItemAsset> committed;
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog,items:new CashCouponPurchaseTests.CouponItems()))
        {
            using var socket=await fixture.Open();var initial=await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            CouponBag(initial.Body,before,3,0,50);string facts=CashCartFacts(path);ushort sequence=2940;
            foreach(var lines in new[]{new[]{CashCouponPurchaseTests.Line(coupon:0,slot:0)},new[]{CashCouponPurchaseTests.Line(coupon:CashCouponPurchaseTests.Fake)},
                new[]{CashCouponPurchaseTests.Line(slot:66)},Enumerable.Repeat(CashCouponPurchaseTests.Line(),4).ToArray()})
            {
                await Send(socket,64,CashCouponPurchaseTests.Body(lines),sequence);
                Check.Bytes(CashCartFailure(CashCouponPurchaseTests.Discount,20),(await Expected(socket,1,64,sequence)).Body);
                await CashCartBarrier(socket,checked((ushort)(sequence+1000)));sequence++;
                Check.Equal(facts,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            }
            Sql(path,"CREATE TRIGGER reject_coupon_tcp BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=8011 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='coupon TCP rollback'; END IF; END");
            await Send(socket,64,CashCouponPurchaseTests.Body(CashCouponPurchaseTests.Line()),2945);
            Check.Bytes(CashCartFailure(CashCouponPurchaseTests.Discount,20),(await Expected(socket,1,64,2945)).Body);
            await CashCartBarrier(socket,3945);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));Sql(path,"DROP TRIGGER reject_coupon_tcp");
            var pair=new[]{CashCouponPurchaseTests.Line(),CashCouponPurchaseTests.Line()};
            var bought=await CouponPurchase(fixture,socket,2946,pair,1,2,36);
            var remaining=LocalItemRules.All(bought).Single(row=>row.Template.TemplateId==CashCouponPurchaseTests.Coupon);
            Check.Equal(source.InstanceId,remaining.InstanceId);Check.Equal(source.Attributes.ExpiresAt,remaining.Attributes.ExpiresAt);
            facts=CashCartFacts(path);var replay=await CouponPurchase(fixture,socket,2946,pair,1,2,36);
            Check.True(LocalItemRules.SameAssets(bought,replay));Check.Equal(facts,CashCartFacts(path));
            await Send(socket,64,CashCouponPurchaseTests.Body(CashCouponPurchaseTests.Line(slot:66),CashCouponPurchaseTests.Line()),2946);
            Check.Bytes(CashCartFailure(CashCouponPurchaseTests.Discount,20),(await Expected(socket,1,64,2946)).Body);
            await CashCartBarrier(socket,3947);Check.Equal(facts,CashCartFacts(path));
            var final=new[]{CashCouponPurchaseTests.Line()};var exhausted=await CouponPurchase(fixture,socket,2948,final,0,3,29);
            facts=CashCartFacts(path);Check.True(LocalItemRules.SameAssets(exhausted,await CouponPurchase(fixture,socket,2948,final,0,3,29)));
            Check.Equal(facts,CashCartFacts(path));committed=LocalItemRules.All(exhausted);
            await Send(socket,3,[0],2949);Check.Bytes([1,0,0,0,0],(await Expected(socket,1,3,2949)).Body);
        }
        await using(var cold=await Fixture.Create(folder,path,commerce:catalog,items:new CashCouponPurchaseTests.CouponItems()))
        {
            using var socket=await cold.Open();var bag=await Enter(socket);var saved=await cold.Store.ReadAssetsAsync(cold.Account,default);
            CouponBag(bag.Body,saved,0,3,29);AssertCartRows(committed,LocalItemRules.All(saved));string facts=CashCartFacts(path);
            await Send(socket,64,CashCouponPurchaseTests.Body(CashCouponPurchaseTests.Line()),2948);
            Check.Bytes(CashCartFailure(CashCouponPurchaseTests.Discount,20),(await Expected(socket,1,64,2948)).Body);
            await CashCartBarrier(socket,3950);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(saved,await cold.Store.ReadAssetsAsync(cold.Account,default)));
            await Send(socket,3,[0],2950);Check.Bytes([1,0,0,0,0],(await Expected(socket,1,3,2950)).Body);
        }
    }
}
