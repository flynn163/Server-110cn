using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashMonthlyPurchaseIntegrationTests
{
    internal const uint MonthlySku=700501,OtherMonthlySku=700502,WeeklySku=700503,DailySku=700504;
    internal const uint Monthly=950,OtherMonthly=951,Weekly=940,Daily=941;
    internal sealed class Catalog:ILocalCommerceCatalog
    {
        public IReadOnlyDictionary<uint,uint> CashPurchaseLimits=>new Dictionary<uint,uint>{{Monthly,1},{OtherMonthly,1},{Weekly,1}};
        public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies=>new Dictionary<uint,LocalCashPurchasePolicy>
        {
            [Monthly]=new(1,LocalCashPurchasePeriod.Monthly),[OtherMonthly]=new(1,LocalCashPurchasePeriod.Monthly),[Weekly]=new(1,LocalCashPurchasePeriod.Weekly)
        };
        public IReadOnlyDictionary<uint,uint> CharacterCashPurchaseLimits=>new Dictionary<uint,uint>{{Daily,1}};
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity switch
        {
            MonthlySku=>new(commodity,10,1,7){AccountRestriction=Monthly,AccountLimit=1,AccountPeriod=LocalCashPurchasePeriod.Monthly},
            OtherMonthlySku=>new(commodity,10,1,9){AccountRestriction=OtherMonthly,AccountLimit=1,AccountPeriod=LocalCashPurchasePeriod.Monthly},
            WeeklySku=>new(commodity,10,1,5){AccountRestriction=Weekly,AccountLimit=1},
            DailySku=>new(commodity,10,1,3){CharacterRestriction=Daily,CharacterDailyLimit=1},
            _=>throw new InvalidDataException("Unknown synthetic monthly product")
        };
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN B6 trade MySQL mixed cart rolls back at character day reset",()=>RequireSameWindow([MonthlySku,DailySku],19,1,true));
        yield return("Monthly account MySQL cart atomicity rollback replay character sharing cold load boundary history and future rejection",CommerceIntegrationTests.MonthlyCashStorage);
        yield return("Monthly real TCP64 first-town complete851 keeps month week character-day snapshots on replay and reconnect",CommerceIntegrationTests.MonthlyCashTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B6 trade legacy Thursday checkout cannot roll back past the Monday transition",LegacyTransition);
        yield return("110CN B6 trade account month reset cannot commit a previous month checkout",()=>RequireSameWindow([MonthlySku],1,1));
        yield return("110CN B6 trade mixed cart rolls back at character day reset",()=>RequireSameWindow([MonthlySku,DailySku],19,1));
        yield return("110CN B6 trade account weekly checkout rejects clock rollback to previous week",()=>RequireSameWindow([WeeklySku],19,-1));
        yield return("110CN B6 trade monthly checkout survives an unrelated day reset",()=>RequireSameWindow([MonthlySku],19,1,shouldCommit:true));
    }

    private static async Task LegacyTransition()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("cash-legacy-clock");
        var transition=new DateTimeOffset(2026,10,22,6,0,0,TimeSpan.FromHours(8));
        long legacy=transition.AddDays(-7).ToUnixTimeSeconds();
        f.Sql($"UPDATE local_entry_accounts SET cera=50; INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',{Weekly},{legacy},1)");
        await f.Reconnect(Guid.NewGuid());
        var now=transition;
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new CommerceIntegrationTests.Items(),
            new FoundationExecutor(),clock:()=>now);
        var request=new LocalCashBuyCommand(71,WeeklySku);
        CommandEffect? failure;
        using(var prepared=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
        {
            Check.True(prepared is not null);
            now=transition.AddSeconds(-1);
            failure=prepared!.Commit();
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(50L,f.Assets.Cera);
        Check.Equal(new LocalCashPurchaseCount(legacy,1),f.Assets.CashPurchases[Weekly]);
        Check.True(failure?.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.PersistenceFailure});
        Check.True((await executor.ExecuteAsync(request,f.Context(),default)).Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        now=transition;
        using(var retry=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
            Check.True(retry is not null&&retry.Commit() is null);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(45L,f.Assets.Cera);
        Check.Equal(new LocalCashPurchaseCount(LocalCashPurchaseLimits.WeekStart(now),1),f.Assets.CashPurchases[Weekly]);
    }

    private static async Task RequireSameWindow(ImmutableArray<uint> products,int day,int direction,
        bool mysql=false,bool shouldCommit=false)
    {
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql():await QuestCinematicTests.Fixture.Create("cart-window");
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:50));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // 2026-10-19 is a Monday. Cross exactly one second in either direction.
        var reset=new DateTimeOffset(2026,10,day,6,0,0,TimeSpan.FromHours(8));
        var now=direction>0?reset.AddSeconds(-1):reset;
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new CommerceIntegrationTests.Items(),
            new FoundationExecutor(),clock:()=>now);
        var request=new LocalCashBuyCommand(70,products);
        long original=f.Assets.Cera;
        CommandEffect? failure;
        using(var prepared=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
        {
            Check.True(prepared is not null);
            now=now.AddSeconds(direction);
            failure=prepared!.Commit();
        }
        await f.Reconnect(Guid.NewGuid());
        if(!shouldCommit)
        {
            Check.Equal(original,f.Assets.Cera);
            Check.True(failure?.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.PersistenceFailure});
            Check.True(f.Assets.CashPurchases.IsEmpty&&f.Account.Selected!.Gameplay.CharacterCashPurchases.IsEmpty);
            Check.True(!f.Assets.Items.Any(item=>item.Template.TemplateId==10));
            using var retry=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared;
            Check.True(retry is not null&&retry.Commit() is null);
            await f.Reconnect(Guid.NewGuid());
        }
        else Check.True(failure is null);
        Check.Equal(original-(products.Contains(WeeklySku)?5:7)-(products.Contains(DailySku)?3:0),f.Assets.Cera);
        Check.Equal(products.Length,f.Assets.Items.Where(item=>item.Template.TemplateId==10).Sum(item=>(int)item.Count));
        if(products.Contains(DailySku))
            Check.Equal(new LocalCashPurchaseCount(LocalCashPurchaseLimits.DayStart(now),1),f.Account.Selected!.Gameplay.CharacterCashPurchases[Daily]);
        if(products.Contains(WeeklySku))
            Check.Equal(new LocalCashPurchaseCount(LocalCashPurchaseLimits.WeekStart(now),1),f.Assets.CashPurchases[Weekly]);
        else Check.Equal(new LocalCashPurchaseCount(LocalCashPurchaseLimits.MonthStart(now),1),f.Assets.CashPurchases[Monthly]);
    }
}

internal static partial class CommerceIntegrationTests
{
    private static async Task MonthlyCashSeed(CommerceTestDatabase path)
    {
        await Seed(path);var store=(await path.OpenStoreAsync());LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(account,"MONTHLYALT",new Characters().Get(0)!,1,default)){create.Commit();account=create.Proposed;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        Sql(path,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
    }
    private static string MonthlyCashFacts(CommerceTestDatabase path)
    =>ReadCommerceFacts(path,
        "SELECT cera,asset_revision FROM local_entry_accounts",
        "SELECT id,revision,gameplay_json FROM local_entry_characters ORDER BY id",
        "SELECT instance_id,count,location,slot,raw119 FROM local_item_assets ORDER BY instance_id",
        "SELECT restriction_id,period_start,count FROM local_cash_purchases ORDER BY restriction_id,period_start");
    internal static async Task MonthlyCashStorage()
    {
        const uint sku=CashMonthlyPurchaseIntegrationTests.MonthlySku,otherSku=CashMonthlyPurchaseIntegrationTests.OtherMonthlySku;
        const uint restriction=CashMonthlyPurchaseIntegrationTests.Monthly,other=CashMonthlyPurchaseIntegrationTests.OtherMonthly;
        await using var path=await CommerceTestDatabase.CreateAsync();await MonthlyCashSeed(path);
        var catalog=new CashMonthlyPurchaseIntegrationTests.Catalog();var store=(await path.OpenStoreAsync());
        var offset=TimeSpan.FromHours(8);var now=new DateTimeOffset(2026,10,1,5,59,58,offset);
        long september=new DateTimeOffset(2026,9,1,6,0,0,offset).ToUnixTimeSeconds();Guid firstUid;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);string original=MonthlyCashFacts(path);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(2500,[sku,sku]))).Result);Check.Equal(original,MonthlyCashFacts(path));
            Sql(path,"CREATE TRIGGER reject_monthly_grant BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='monthly rollback'");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,new LocalCashBuyCommand(2501,sku))).Result);Check.Equal(original,MonthlyCashFacts(path));
            Sql(path,"DROP TRIGGER reject_monthly_grant");var bought=await Run(owner,new LocalCashBuyCommand(2502,sku));
            Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(43L,bought.Assets!.Cera);firstUid=bought.Assets.Items.Single().InstanceId;
            Check.Equal(new LocalCashPurchaseCount(september,1),bought.Assets.CashPurchases[restriction]);string paid=MonthlyCashFacts(path);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(2502,sku))).Result);Check.Equal(paid,MonthlyCashFacts(path));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(2503,sku))).Result);Check.Equal(paid,MonthlyCashFacts(path));
            // A fresh first line must also roll back when a later line exhausts another account limit.
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(2504,[otherSku,sku]))).Result);Check.Equal(paid,MonthlyCashFacts(path));
            Check.True(!(await store.ReadAssetsAsync(Account(owner),default)).CashPurchases.ContainsKey(other));
            await owner.SubmitAsync(new LocalReturnCommand());await SelectMonthly(owner,1);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(2505,sku))).Result);
            Check.True((await store.ReadAssetsAsync(Account(owner),default)).Items.IsEmpty);
            var alternate=await Run(owner,new LocalCashBuyCommand(2506,otherSku));Check.Equal(LocalCommerceStatus.CashBought,alternate.Result);Check.Equal(34L,alternate.Assets!.Cera);
            Check.Equal(new LocalCashPurchaseCount(september,1),alternate.Assets.CashPurchases[other]);
            await owner.SubmitAsync(new LocalReturnCommand());await SelectMonthly(owner,0);
            Check.Equal(firstUid,(await store.ReadAssetsAsync(Account(owner),default)).Items.Single().InstanceId);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=now.AddSeconds(1);var coldStore=(await path.RestartStoreAsync());await coldStore.InitializeLocalEntryAsync(default);
        await using(var cold=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,new Items(),new LocalEntryExecutor(coldStore,new Characters()),clock:()=>now)))
        {
            await Enter(cold);var saved=await coldStore.ReadAssetsAsync(Account(cold),default);Check.Equal(34L,saved.Cera);
            Check.Equal(firstUid,saved.Items.Single().InstanceId);Check.Equal(new LocalCashPurchaseCount(september,1),saved.CashPurchases[restriction]);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalCashBuyCommand(2510,sku))).Result);
            now=new(2026,10,1,6,0,0,offset);var next=await Run(cold,new LocalCashBuyCommand(2511,sku));
            Check.Equal(LocalCommerceStatus.CashBought,next.Result);Check.Equal(27L,next.Assets!.Cera);Check.Equal(2u,next.Assets.Items.Single().Count);
            Check.Equal(new LocalCashPurchaseCount(now.ToUnixTimeSeconds(),1),next.Assets.CashPurchases[restriction]);
            Check.Equal(new LocalCashPurchaseCount(september,1),next.Assets.CashPurchases[other]);
            using(var db=Open(path))using(var query=db.CreateCommand())
            {query.CommandText="SELECT count(*) FROM local_cash_purchases WHERE restriction_id=950";Check.Equal(2L,(long)query.ExecuteScalar()!);}
            await cold.SubmitAsync(new LocalExitCommand(0));
        }
        // Corrupt/future calendar input is seeded only after both test-owned sessions have exited.
        long future=new DateTimeOffset(2026,11,1,6,0,0,offset).ToUnixTimeSeconds();
        Sql(path,$"INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',950,{future},1)");
        var futureStore=(await path.RestartStoreAsync());await futureStore.InitializeLocalEntryAsync(default);
        await using var futureOwner=new GameSession(8,new LocalCommerceExecutor(futureStore,catalog,new Items(),new LocalEntryExecutor(futureStore,new Characters()),clock:()=>now));
        await Enter(futureOwner);string before=MonthlyCashFacts(path);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(futureOwner,new LocalCashBuyCommand(2512,sku))).Result);Check.Equal(before,MonthlyCashFacts(path));
        Check.Equal(future,(await futureStore.ReadAssetsAsync(Account(futureOwner),default)).CashPurchases[restriction].PeriodStart);
    }
    private static async Task SelectMonthly(GameSession owner,ushort index)
    {await owner.SubmitAsync(new LocalSelectCommand(index));await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());}

    private static void MonthlyCash851(byte[] body,bool monthly=false,bool weekly=false,bool daily=false)
    {
        Check.Equal(52,body.Length);Check.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(body));
        var rows=new Dictionary<uint,(uint Reset,uint Remaining)>();
        for(int i=0;i<4;i++)
        {
            int at=4+12*i;Check.True(rows.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)),
                (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+4)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)))));
        }
        var local=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));var month=new DateTimeOffset(local.Year,local.Month,1,6,0,0,local.Offset);
        if(local>=month)month=month.AddMonths(1);uint reset=checked((uint)month.ToUnixTimeSeconds());
        Check.Equal((reset,monthly?0u:1u),rows[CashMonthlyPurchaseIntegrationTests.Monthly]);
        Check.Equal((reset,1u),rows[CashMonthlyPurchaseIntegrationTests.OtherMonthly]);
        Check.Equal((checked((uint)(LocalCashPurchaseLimits.WeekStart(local)+604800)),weekly?0u:1u),rows[CashMonthlyPurchaseIntegrationTests.Weekly]);
        Check.Equal((checked((uint)(LocalCashPurchaseLimits.DayStart(local)+86400)),daily?0u:1u),rows[CashMonthlyPurchaseIntegrationTests.Daily]);
    }
    private static async Task MonthlyCashEnter(Fixture fixture,Socket socket,bool bought)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);Check.Equal((byte)0,(await Until(socket,0,13)).Body[0]);
        Check.Equal((byte)3,(await Expected(socket,0,14,11)).Body[0]);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);
        MonthlyCash851((await Expected(socket,0,851,11)).Body,bought,bought,bought);
        Check.Equal((byte)2,(await Expected(socket,0,13,11)).Body[0]);
        // Entry clears the two Weiyang containers even when both are empty.
        Check.Bytes([47,0,0],(await Expected(socket,0,13,11)).Body);
        Check.Bytes([48,0,0],(await Expected(socket,0,13,11)).Body);
        await Send(socket,120,[],12);
        await Expected(socket,1,120,12);await Expected(socket,0,2,12);await CashCartBarrier(socket,13);
        Check.Equal(bought?35L:50L,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Cera);
    }
    internal static async Task MonthlyCashTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-monthly-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var catalog=new CashMonthlyPurchaseIntegrationTests.Catalog();
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog,cashPolicies:true))
        {
            using var socket=await fixture.Open();await MonthlyCashEnter(fixture,socket,false);
            await Buy(CashMonthlyPurchaseIntegrationTests.WeeklySku,2520,false,true,false,45);
            await Buy(CashMonthlyPurchaseIntegrationTests.DailySku,2521,false,true,true,42);
            await Buy(CashMonthlyPurchaseIntegrationTests.MonthlySku,2522,true,true,true,35);
            string committed=MonthlyCashFacts(path);await Buy(CashMonthlyPurchaseIntegrationTests.MonthlySku,2522,true,true,true,35);Check.Equal(committed,MonthlyCashFacts(path));
            await Send(socket,64,CommerceTests.CashCartBody(CashMonthlyPurchaseIntegrationTests.MonthlySku),2523);
            Check.Bytes(CashCartFailure(CashMonthlyPurchaseIntegrationTests.MonthlySku,20),(await Expected(socket,1,64,2523)).Body);await CashCartBarrier(socket,2524);
            Check.Equal(committed,MonthlyCashFacts(path));await Send(socket,3,[0],2525);await Expected(socket,1,3,2525);

            async Task Buy(uint sku,ushort sequence,bool monthly,bool weekly,bool daily,long cera)
            {
                await Send(socket,64,CommerceTests.CashCartBody(sku),sequence);Check.Bytes(CashCartAck(sku,0,0),(await Expected(socket,1,64,sequence)).Body);
                var wallet=(await Expected(socket,0,53,sequence)).Body;AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body);Check.Equal(checked((uint)cera),BinaryPrimitives.ReadUInt32LittleEndian(wallet.AsSpan(1)));
                Check.Equal((byte)0,(await Expected(socket,0,13,sequence)).Body[0]);MonthlyCash851((await Expected(socket,0,851,sequence)).Body,monthly,weekly,daily);
                await CashCartBarrier(socket,checked((ushort)(sequence+100)));Check.Equal(cera,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Cera);
            }
        }
        await using var restored=await Fixture.Create(folder,path,commerce:catalog,cashPolicies:true);using var reconnect=await restored.Open();
        await MonthlyCashEnter(restored,reconnect,true);
        var assets=await restored.Store.ReadAssetsAsync(restored.Account,default);Check.Equal(35L,assets.Cera);
        Check.Equal(3u,assets.Items.Single().Count);Check.Equal(1u,assets.CashPurchases[CashMonthlyPurchaseIntegrationTests.Monthly].Count);
    }
}
