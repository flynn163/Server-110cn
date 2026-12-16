using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Protocol;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalAdventureEconomyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Adventure real PVF shop costs, account EXP and capsule remainder match 100CN",Resources);
        yield return ("Adventure 110CN shop stores a proficiency capsule with the cap-level sentinel",ProficiencyCapsule);
        yield return ("Adventure four-stat rows preserve separate attributes and reject ambiguous levels",FourStatRows);
        yield return ("Adventure shop prioritizes bag and revalidates the same purchased slots",PurchaseSlots);
        yield return ("Adventure shop rolls back then atomically spends monthly points and restores inventory after login",Purchase);
    }
    private static Task PurchaseSlots()
    {
        const uint item=CashCouponPurchaseTests.Reward;
        var buyer=CashOwlPurchaseTests.Character;
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer)
        {
            Adventure=new() {Points0=5},
            AdventureEconomy=new(40,ImmutableDictionary<int,ulong>.Empty,1,1,1,1,1,100,1,1,
                ImmutableDictionary<byte,LocalAdventureShop>.Empty.Add(0,new(99999,false)),
                ImmutableDictionary<(byte,uint),LocalAdventureOffer>.Empty.Add((0,item),new(0,item,1,2,4)))
        };
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,buyer.Id,0,[]);
        var rules=new LocalAdventurePurchaseRules(new CashCouponPurchaseTests.CouponItems(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new LocalGameplayRulesTests.SkillsCatalog());
        var plan=rules.Plan(account,before,new(false,0,item,2,17,17,true),NpcPurchaseTests.Now,out var error)!;
        Check.Equal((ushort)0,error);
        Check.Equal(1u,plan.State.Points0);
        Check.True(plan.Assets.Items.Select(row=>row.Slot).Order().SequenceEqual(new ushort[]{65,66}));
        rules.Validate(account,before,plan);
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=LocalAdventureEconomyResources.Read(pvf);
        Check.Equal(40,catalog.MaximumLevel);Check.Equal(63_531_206_797UL,catalog.NextExperience(40));
        int[] bonuses=[0,10,30,50,70,90,110,125,140,155,170,185,185,185,185,200,200,215,215,230,
            230,230,230,230,245,245,245,245,245,260,260,260,260,260,275,275,275,275,275,290];
        for(int i=0;i<bonuses.Length;i++)
        {
            int n=bonuses[i];
            Check.Equal(new LocalAdventureFourStats(n,n,n,n),catalog.FourStatsAt(i+1));
        }
        Check.Throws<InvalidDataException>(()=>catalog.FourStatsAt(0));
        Check.Throws<InvalidDataException>(()=>catalog.FourStatsAt(41));
        var month=new LocalAdventureState {PurchaseMonth=202610,Points1=22};
        var reset=new DateTimeOffset(2026,11,1,6,0,0,TimeSpan.FromHours(8));
        Check.Equal(22u,catalog.ForMonth(month,reset.AddSeconds(-1)).Points1);Check.Equal(0u,catalog.ForMonth(month,reset).Points1);
        Check.Equal(3,catalog.Offers.Keys.Select(x=>x.Item1).Distinct().Count());
        Check.Equal(35,catalog.Offers.Count);
        var gifts=new LocalPvfGiftBoxCatalog(pvf);
        gifts.Prepare([10312671,10312672]);
        Check.True(gifts.Get(10312671)?.RandomPools.Length==1);
        var pools=gifts.Get(10312672)?.RandomPools??[];
        Check.Equal(3,pools.Length);
        Check.True(pools.All(pool=>pool.DrawCount==1&&pool.Entries.Length==12120));
        Check.True(pools.All(pool=>pool.Entries==pools[0].Entries));
        Check.True(pools[0].Entries.All(entry=>entry.Reward.SpecialProduct!=null));
        Check.Equal(1u,catalog.Offers[(0,10304122)].Price);
        var earned=catalog.Earn(LocalAdventureState.Empty,100,catalog.ExchangeExperience);
        Check.Equal(1u,earned.Points0);Check.Equal(0UL,earned.ShopExperienceRemainder);
        Check.Equal((ulong)catalog.ExchangeExperience,earned.CapsuleCharge);
        Check.Equal(4_500_000UL,earned.LevelExperience);
        Check.Equal(1_000_000u,catalog.CapsulePreview(earned.CapsuleCharge));
        Check.Equal(0u,catalog.CapsulePreview(catalog.MinimumCharge-1));
        var capped=catalog.Earn(LocalAdventureState.Empty,100,(ulong)catalog.FullCharge*catalog.CapsuleCount*2);
        Check.Equal((ulong)catalog.FullCharge*catalog.CapsuleCount,capped.CapsuleCharge);
        Check.Equal(10_000_000u,catalog.CapsulePreview(capped.CapsuleCharge));
        var nonCap=catalog.Earn(LocalAdventureState.Empty,99,1_000);
        Check.Equal(0UL,nonCap.CapsuleCharge);Check.Equal(1_000UL,nonCap.LevelExperience);
        var max=catalog.Earn(LocalAdventureState.Empty with {Level=40},100,catalog.MinimumCharge);
        Check.Equal(40,max.Level);Check.Equal(0UL,max.LevelExperience);Check.Equal((ulong)catalog.MinimumCharge,max.CapsuleCharge);
        return Task.CompletedTask;
    }

    private static Task ProficiencyCapsule()
    {
        const string source="""
            [name]
            `proficiency capsule`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            -1
            [maximum level]
            110
            [stackable type]
            `[etc]` 0
            [increase status type]
            `[honorExpUp]` 10000000
            [/increase status type]
            [fatiguetime monthly delete]
            """;
        string hash=new('A',64);
        var capsule=LocalAdventureEconomyResources.ParseShopProduct(10332975,source,hash,isClient110:true);
        Check.Equal((byte)110,capsule.MinimumLevel);
        Check.True(capsule.FatigueTimeMonthlyDeletion);
        Check.Equal(LocalItemKind.Stackable,capsule.Kind);
        Check.Equal(hash,capsule.ResourceHash);
        Check.Throws<InvalidDataException>(()=>LocalAdventureEconomyResources.ParseShopProduct(10332975,source,hash,isClient110:false));
        Check.Throws<InvalidDataException>(()=>LocalAdventureEconomyResources.ParseShopProduct(
            10332975,source.Replace("[honorExpUp]","[unknownEffect]",StringComparison.Ordinal),hash,isClient110:true));
        Check.Throws<InvalidDataException>(()=>LocalAdventureEconomyResources.ParseShopProduct(
            10332975,source.Replace("[/increase status type]","",StringComparison.Ordinal),hash,isClient110:true));
        return Task.CompletedTask;
    }

    private static Task FourStatRows()
    {
        const string source="""
            [attribute list]
            [attribute]
            2
            [stat]
            1 `wis` 4 `+%d` 0
            [stat]
            1 `str` 8 `+%d` 0
            [grow]
            1 `clear result exp up` 99 `+%.2f%%` 0
            [stat]
            1 `con` 6 `+%d` 1
            [stat]
            1 `int` 7 `+%d` 0
            [/attribute]
            [attribute]
            1
            [/attribute]
            [/attribute list]
            """;
        var rows=LocalAdventureEconomyResources.ReadFourStats(source,2);
        Check.Equal(default(LocalAdventureFourStats),rows[0]);Check.Equal(new LocalAdventureFourStats(8,7,6,4),rows[1]);
        Check.Throws<InvalidDataException>(()=>LocalAdventureEconomyResources.ReadFourStats(source,3));
        Check.Throws<InvalidDataException>(()=>LocalAdventureEconomyResources.ReadFourStats(source.Replace("`wis`","`str`"),2));
        Check.Throws<InvalidDataException>(()=>LocalAdventureEconomyResources.ReadFourStats(source.Replace("`str` 8","`str` 1.5"),2));
        return Task.CompletedTask;
    }

    private static async Task Purchase()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=LocalAdventureEconomyResources.Read(pvf);
        var items=new LocalPvfItemTemplates(pvf);const uint item=10304122;LocalAdventureEconomyResources.PrepareProducts(pvf,catalog,items);
        Check.True(catalog.Offers.Values.All(offer=>items.Get(offer.ItemId)!=null));
        Check.True(items.GetLevelTicket(10303908)!=null);
        var rules=new LocalAdventurePurchaseRules(items,new LocalGameplayRulesTests.ProgressionCatalog(),new LocalGameplayRulesTests.SkillsCatalog());
        await using var db=await MySqlTestDatabase.CreateAsync();
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql(database:db);
        var store=(MySqlStateStore)fixture.AssetsStore;store.BindAdventureEconomy(catalog);
        var at=new DateTimeOffset(2026,11,19,9,0,0,TimeSpan.FromHours(8));
        var seeded=new LocalAdventureState {Level=3,Points0=5,PurchaseMonth=202611,CapsuleCharge=catalog.MinimumCharge};
        await using(var connection=await db.Factory.OpenAsync(default))
        {
            using var command=connection.CreateCommand();
            command.CommandText="INSERT INTO local_account_adventure(account,name_key,state_json) VALUES(@account,NULL,@data)";
            command.Parameters.AddWithValue("@account",fixture.Account.Account);
            command.Parameters.AddWithValue("@data",JsonSerializer.SerializeToUtf8Bytes(seeded));await command.ExecuteNonQueryAsync();
        }
        await fixture.Reconnect(Guid.NewGuid());
        var before=fixture.Assets;var account=fixture.Account;
        Check.Equal(5u,account.Adventure.Points0);
        var buy=new LocalAdventurePurchaseCommand(false,0,item,2,17,17,true);
        var plan=rules.Plan(account,before,buy,at,out var error)!;
        Check.Equal((ushort)0,error);Check.Equal(3u,plan.State.Points0);Check.Equal(2u,plan.State.Purchases[item]);
        using(var rolledBack=await store.PrepareAdventurePurchaseAsync(account,before,plan,rules,default)){}
        var countBefore=LocalItemRules.All(before).Where(i=>i.Template.TemplateId==item).Sum(i=>(long)i.Count);
        Check.Equal(countBefore,LocalItemRules.All(await store.ReadAssetsAsync(account,default)).Where(i=>i.Template.TemplateId==item).Sum(i=>(long)i.Count));
        using(var write=await store.PrepareAdventurePurchaseAsync(account,before,plan,rules,default))write.Commit();
        await fixture.Reconnect(Guid.NewGuid());
        Check.Equal(3u,fixture.Account.Adventure.Points0);Check.Equal(2u,fixture.Account.Adventure.Purchases[item]);
        Check.Equal(countBefore+2,LocalItemRules.All(fixture.Assets).Where(i=>i.Template.TemplateId==item).Sum(i=>(long)i.Count));
        Check.True(rules.Plan(fixture.Account,fixture.Assets,buy with {Count=4},at,out error)==null);Check.Equal((ushort)22,error);
        Check.True(rules.Plan(fixture.Account,fixture.Assets,buy with {Count=19},at,out error)==null);Check.Equal((ushort)19,error);
        var acquired=fixture.Assets.Items.First(row=>row.Template.TemplateId==item);
        var occupied=fixture.Assets.Items.Where(row=>row.Location==0).Select(row=>(int)row.Slot).ToHashSet();
        var filler=LocalItemQuickSlots.AcquisitionSlots(acquired.Template,fixture.Assets).Where(slot=>!occupied.Contains(slot))
            .Select(slot=>acquired with {Slot=(ushort)slot,InstanceId=Guid.NewGuid()});
        var full=fixture.Assets with {Items=fixture.Assets.Items.AddRange(filler)};
        Check.True(rules.Plan(fixture.Account,full,buy with {Count=1},at,out error)==null);
        Check.Equal((ushort)204,error);Check.Equal(3u,fixture.Account.Adventure.Points0);
        var claim=new LocalAdventurePurchaseCommand(true,0,0,0,18,18,true);
        Check.True(rules.Plan(fixture.Account,fixture.Assets,claim,at,out error)==null);Check.Equal((ushort)14,error);
        await fixture.Apply(new LocalQuestAcceptCommand(3158),LocalGameplayStatus.Accepted);
        await fixture.Apply(new LocalQuestTriggerCommand(3158,0,0),LocalGameplayStatus.Progressed);
        await fixture.Apply(new LocalQuestCompleteCommand(3158),LocalGameplayStatus.Completed);
        await fixture.Reconnect(Guid.NewGuid());
        Check.Equal(250UL,fixture.Account.Adventure.LevelExperience);
        await fixture.Apply(new LocalQuestCompleteCommand(3158),LocalGameplayStatus.Completed);
        Check.Equal(250UL,fixture.Account.Adventure.LevelExperience);
        await fixture.Save(fixture.Account.Selected! with {Level=catalog.MinimumCharacterLevel});
        var capsule=rules.Plan(fixture.Account,fixture.Assets,claim,at,out error)!;
        Check.Equal((ushort)0,error);Check.True(capsule.Character.Level>catalog.MinimumCharacterLevel);
        using(var rollback=await store.PrepareAdventurePurchaseAsync(fixture.Account,fixture.Assets,capsule,rules,default)){}
        await fixture.Reconnect(Guid.NewGuid());
        Check.Equal((ulong)catalog.MinimumCharge,fixture.Account.Adventure.CapsuleCharge);
        Check.Equal((byte)catalog.MinimumCharacterLevel,fixture.Account.Selected!.Level);
        capsule=rules.Plan(fixture.Account,fixture.Assets,claim,at,out error)!;
        using(var spend=await store.PrepareAdventurePurchaseAsync(fixture.Account,fixture.Assets,capsule,rules,default))spend.Commit();
        await fixture.Reconnect(Guid.NewGuid());Check.Equal(0UL,fixture.Account.Adventure.CapsuleCharge);
        Check.Equal(capsule.Character.Level,fixture.Account.Selected!.Level);
        Check.Equal(250UL,fixture.Account.Adventure.LevelExperience);
        Check.True(rules.Plan(fixture.Account,fixture.Assets,claim,at,out error)==null);
        var reset=catalog.ForMonth(fixture.Account.Adventure with {Points1=5},at.AddMonths(1));
        Check.Equal(0,reset.Purchases.Count);Check.Equal(0u,reset.Points1);Check.Equal(3u,reset.Points0);
        await PurchaseTcp(fixture,store,rules,item);
    }

    private sealed record TestState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"Ready";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }

    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor purchases):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"AdventureShopTest"}
                ?ValueTask.FromResult(new CommandEffect("AdventureShopTest",new TestState(fixture.Account,fixture.Assets)))
                :purchases.ExecuteAsync(command,context,token);
    }

    private static async Task PurchaseTcp(QuestCinematicTests.Fixture fixture,MySqlStateStore store,LocalAdventurePurchaseRules rules,uint item)
    {
        var executor=new LocalAdventurePurchaseExecutor(store,store,rules,new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(fixture,executor));
        await fixture.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("AdventureShopTest"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},
            new RouteRegistry(LocalAdventureEconomyModule.Routes(LocalAdventureDirectory.Empty,fixture.Catalog)),
            new MemorySink(),NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        var buy=new PacketWriter().U8(0).U32(item).U32(1).Raw(new byte[7]).Bytes();
        await LocalEntryTests.Send(socket,1406,buy,20);
        var changed=await LocalEntryTests.ReadExpected(socket,0,14,20);Check.True(changed.Body.Length>4);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1406,20)).Body);
        await LocalEntryTests.Send(socket,1406,buy,20);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1406,20)).Body);
        await LocalEntryTests.Send(socket,1491,[],21);
        var rejected=await LocalEntryTests.ReadExpected(socket,1,1491,21);Check.Equal((byte)0,rejected.Body[0]);
        Check.Equal(2u,owner.Snapshot.Get<LocalAccountSnapshot>()!.Adventure.Points0);
    }
}
