using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class CartCatalog : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog _ordinary=CommerceTests.FixtureCatalog(recoveryRows:
            "99 10 3 0 0 7 `first` 0 0 100 10 2 0 0 9 `second` 0 0 "+
            "101 10 1 0 0 1 `unsupported` 1 0 102 10 190 0 0 1 `capacity` 0 0 104 10 1 0 0 44 `funds` 0 0");
        public LocalCashOffer ResolveCash(LocalCharacter c,uint commodity)=>commodity==101098
            ?new(101098,2660296,1,500){TargetBagExpansion=8}:_ordinary.ResolveCash(c,commodity);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint template)=>_ordinary.ResolveNpc(c,npc,shop,template);
        public void RequireNpc(LocalCharacter c,uint npc)=>_ordinary.RequireNpc(c,npc);
        public uint SalePrice(uint template)=>_ordinary.SalePrice(template);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>_ordinary.DisassemblyRewards(template,random);
    }
    private static async Task CashCartTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-cart-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        // Test-owned offline wallet, before any server owner connects.
        Sql(path,"UPDATE local_entry_accounts SET cera=200,asset_revision=asset_revision+1");
        var catalog=new CartCatalog();ImmutableArray<LocalItemAsset> committed;
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog))
        {
            using(var socket=await fixture.Open())
            {
                await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                var first=await CashCartPurchase(fixture,socket,[99,100],500,184,5);
                Check.Equal(before.Revision+1,first.Revision);Check.Equal(before.AccountRevision+1,first.AccountRevision);
                var replay=await CashCartPurchase(fixture,socket,[99,100],500,184,5);
                Check.True(LocalItemRules.SameAssets(first,replay));
                // Same sequence and multiset in a different order is a new purchase.
                var reordered=await CashCartPurchase(fixture,socket,[100,99],500,168,10);
                Check.Equal(first.Revision+1,reordered.Revision);Check.Equal(first.AccountRevision+1,reordered.AccountRevision);
                var duplicate=await CashCartPurchase(fixture,socket,[99,100,99],501,145,18);
                Check.Equal(reordered.Revision+1,duplicate.Revision);Check.Equal(23L,reordered.Cera-duplicate.Cera);
                committed=LocalItemRules.All(duplicate);Check.Equal(4,committed.Length);
            }
            using(var reconnect=await fixture.Open())
            {
                var bag=await Enter(reconnect);AssertBag(bag.Body,500,18);
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(145L,saved.Cera);
                AssertCartRows(committed,LocalItemRules.All(saved));
                var purchased=await CashCartPurchase(fixture,reconnect,[99,100,99],501,122,26);
                Check.Equal(saved.Revision+1,purchased.Revision);Check.Equal(saved.AccountRevision+1,purchased.AccountRevision);
                committed=LocalItemRules.All(purchased);
            }
        }
        // Recreate server, session and repository, retaining only the independent file database.
        await using(var cold=await Fixture.Create(folder,path,commerce:catalog))
        {
            using var socket=await cold.Open();var bag=await Enter(socket);AssertBag(bag.Body,500,26);
            var saved=await cold.Store.ReadAssetsAsync(cold.Account,default);Check.Equal(122L,saved.Cera);
            AssertCartRows(committed,LocalItemRules.All(saved));
            var purchased=await CashCartPurchase(cold,socket,[99,100,99],501,99,34);
            Check.Equal(saved.Revision+1,purchased.Revision);Check.Equal(saved.AccountRevision+1,purchased.AccountRevision);
            Check.True(committed.All(row=>LocalItemRules.All(purchased).Any(next=>next.InstanceId==row.InstanceId)));
        }
    }
    private static async Task CashCartRejectedTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-cart-rejected");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        await using var fixture=await Fixture.Create(folder,path,commerce:new CartCatalog());
        using var socket=await fixture.Open();await Enter(socket);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);string facts=CashCartFacts(path);
        ushort sequence=520;
        foreach(var (cart,error) in new (uint[],ushort)[]{([99,101],20),([99,999],20),([99,104],11),([99,102],4),
            ([99,101098],20),([101098,99],20),([101098,101098],20)})
        {
            await Send(socket,64,CommerceTests.CashCartBody(cart),sequence);
            Check.Bytes(CashCartFailure(cart[0],error),(await Expected(socket,1,64,sequence)).Body);
            // Reading the ping next proves no partial ACK, wallet or bag was queued.
            await CashCartBarrier(socket,++sequence);
            Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            Check.Equal(before.Revision,fixture.Account.Selected!.Revision);sequence++;
        }
        byte[] malformed=CommerceTests.CashCartBody(99,100);malformed[21]=1;
        await Send(socket,64,malformed,sequence);Check.Bytes(CashCartFailure(99,20),(await Expected(socket,1,64,sequence)).Body);
        await CashCartBarrier(socket,++sequence);Check.Equal(facts,CashCartFacts(path));
        Sql(path,"CREATE TRIGGER reject_second_cart_tcp BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF NEW.location=0 AND NEW.slot=66 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cart TCP second insert rollback'; END IF; END");
        await Send(socket,64,CommerceTests.CashCartBody(99,99),++sequence);
        Check.Bytes(CashCartFailure(99,20),(await Expected(socket,1,64,sequence)).Body);
        await CashCartBarrier(socket,++sequence);Check.Equal(facts,CashCartFacts(path));
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(path,"DROP TRIGGER reject_second_cart_tcp");
        await CashCartPurchase(fixture,socket,[99,100],++sequence,34,5);
    }
    private sealed class CartAssetStore(MySqlStateStore actual) : ILocalAssetsStore
    {
        public int Preparations {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {Preparations++;return actual.PrepareGameplayChangeAsync(expected,before,character,next,token);}
    }
    private static async Task CashCartStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());var boundary=new CartAssetStore(store);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(boundary,new CartCatalog(),new Items(),new LocalEntryExecutor(store,new Characters())));
        await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);
        foreach(var input in new[]{default(ImmutableArray<uint>),ImmutableArray<uint>.Empty,ImmutableArray.Create(99u,0u),
            ImmutableArray.Create(99u,uint.MaxValue),Enumerable.Repeat(99u,256).ToImmutableArray()})
        {
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(550,input))).Result);
            Check.Equal(0,boundary.Preparations);Check.Equal(facts,CashCartFacts(path));
        }
        // The first row has already been inserted, and wallet/profile updated, before row two aborts.
        Sql(path,"CREATE TRIGGER reject_second_cart_row BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF NEW.location=0 AND NEW.slot=66 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cart second insert rollback'; END IF; END");
        var failed=await Run(owner,new LocalCashBuyCommand(551,[99,99]));
        Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.Equal("AssetsPrepare",failed.Reason);
        Check.Equal(1,boundary.Preparations);Check.Equal(facts,CashCartFacts(path));
        Check.Equal(before.Revision,Account(owner).Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        Sql(path,"DROP TRIGGER reject_second_cart_row");
        var success=await Run(owner,new LocalCashBuyCommand(551,[99,99]));Check.Equal(LocalCommerceStatus.CashBought,success.Result);
        var saved=success.Assets??throw new InvalidDataException("Cart success omitted assets");
        Check.Equal(2,boundary.Preparations);Check.Equal(before.Revision+1,saved.Revision);Check.Equal(before.AccountRevision+1,saved.AccountRevision);
        Check.Equal(36L,saved.Cera);Check.Equal(500L,saved.Gold);Check.Equal(6L,LocalItemRules.All(saved).Sum(row=>(long)row.Count));
        Check.Equal(2,success.Grants.Length);Check.Equal(6L,success.Grants.Sum(row=>(long)row.Granted));
        Check.True(LocalItemRules.SameAssets(saved,await store.ReadAssetsAsync(Account(owner),default)));
        var replay=await Run(owner,new LocalCashBuyCommand(551,[99,99]));Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
        Check.Equal(2,boundary.Preparations);Check.True(LocalItemRules.SameAssets(saved,replay.Assets!));
        // A different shared-asset revision invalidates the cached cart even with the old sequence.
        Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(552,10,1,1,2))).Result);
        var repeated=await Run(owner,new LocalCashBuyCommand(551,[99,99]));Check.Equal(LocalCommerceStatus.CashBought,repeated.Result);
        Check.Equal(22L,repeated.Assets!.Cera);Check.Equal(13L,LocalItemRules.All(repeated.Assets).Sum(row=>(long)row.Count));
        Check.Equal(4,boundary.Preparations);
    }
    private static async Task<LocalAssetsSnapshot> CashCartPurchase(Fixture fixture,Socket socket,uint[] cart,ushort sequence,long cera,uint count)
    {
        await Send(socket,64,CommerceTests.CashCartBody(cart),sequence);
        for(int i=0;i<cart.Length;i++)Check.Bytes(CashCartAck(cart[i],(uint)i,(uint)(cart.Length-1)),(await Expected(socket,1,64,sequence)).Body);
        var wallet=await Expected(socket,0,53,sequence);byte[] expectedWallet=new byte[13];expectedWallet[0]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expectedWallet.AsSpan(1),checked((uint)cera));Check.Bytes(expectedWallet,wallet.Body);
        var mileage=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body,mileage.Mileage);
        AssertBag((await Expected(socket,0,13,sequence)).Body,500,count);
        await CashCartBarrier(socket,checked((ushort)(sequence+1000)));
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(cera,saved.Cera);Check.Equal(500L,saved.Gold);
        Check.Equal((long)count,LocalItemRules.All(saved).Sum(row=>(long)row.Count));Check.Equal((ushort)0,saved.BagExpansion);
        Check.True(LocalItemRules.All(saved).All(row=>row.InstanceId!=Guid.Empty && row.Template.TemplateId==10 && row.Count<=5));
        Check.Equal(LocalItemRules.All(saved).Length,LocalItemRules.All(saved).Select(row=>row.InstanceId).Distinct().Count());
        return saved;
    }
    private static async Task CashCartBarrier(Socket socket,ushort sequence)
    {
        byte[] body=new byte[17];uint tick=0xC0000000u+sequence;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),tick);
        await Send(socket,1715,body,sequence);var reply=await Expected(socket,1,1715,sequence);
        byte[] expected=new byte[5];expected[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),tick);Check.Bytes(expected,reply.Body);
    }
    private static byte[] CashCartAck(uint commodity,uint index,uint last)
    {
        byte[] body=new byte[24];body[0]=1;body.AsSpan(2,4).Fill(255);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6),commodity);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(10),index);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(14),last);return body;
    }
    private static byte[] CashCartFailure(uint commodity,ushort error)
    {
        byte[] body=new byte[24];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),error);body.AsSpan(4,4).Fill(255);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),commodity);return body;
    }
    private static string CashCartFacts(CommerceTestDatabase path)
    =>ReadCommerceFacts(path,
        "SELECT cera,asset_revision FROM local_entry_accounts",
        "SELECT revision,gold,coin,bag_expansion,gameplay_json FROM local_entry_characters ORDER BY id",
        "SELECT receipts_json FROM local_character_receipts ORDER BY character_id",
        "SELECT instance_id,count,location,slot,raw119 FROM local_item_assets ORDER BY location,slot");
    private static void AssertCartRows(ImmutableArray<LocalItemAsset> expected,ImmutableArray<LocalItemAsset> actual)
    {
        Check.Equal(expected.Length,actual.Length);
        foreach(var row in expected)Check.True(actual.Any(saved=>LocalItemRules.Same(row,saved)));
    }
}
