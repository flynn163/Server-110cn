using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> GiftBoxUsageCases()
    {
        yield return("Gift wallet revival coins credit the wallet without creating physical asset identities",GiftWalletRules);
        yield return("110CN N528 daily uses count up to each configured limit and reject overflow",GiftUsageNotices);
        yield return("110CN N528 mixed counters preserve weekly and accumulated uses across 06:00",GiftUsageBoundaries);
        yield return("110CN N528 pages keep short groups and saturate the wire byte",GiftUsagePages);
        yield return("Gift usage cooldown groups daily weekly CST boundaries and nonconsume identity",GiftUsageRules);
        yield return("Gift accumulated rewards occur once and failed material reward plans retain qualification",GiftAccumulationRules);
    }
    private static LocalGiftBoxReward GiftCoins(uint count)=>new(1,count,null){Wallet=new(Coin:count)};
    private static LocalGiftBoxDefinition UsageGift(LocalGiftBoxUsagePolicy? usage,params LocalGiftBoxReward[] rewards)
        =>new(GiftTemplate(GiftBoxId),-1,[new(rewards.ToImmutableArray(),[])]){Usage=usage};
    private static LocalAccountSnapshot UsageAccount(LocalAccountSnapshot before,LocalGiftBoxPlan plan)
        =>before with {Selected=plan.Character,Characters=before.Characters.Select(c=>c.Id==plan.Character.Id?plan.Character:c).ToImmutableArray()};
    private static Task GiftWalletRules()
    {
        var (account,before)=GiftState();var source=before.Items.Single();
        var plan=LocalGiftBoxRules.Plan(account,before,65,[],UsageGift(null,GiftCoins(3)),GiftNow);
        Check.Equal(3L,plan.Assets.Coin);Check.Equal(0,LocalItemRules.All(plan.Assets).Length);
        Check.Equal(0,LocalAssetMutations.Granted(before,plan.Assets).Length);Check.Equal(0,plan.Character.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(before.Gold,plan.Assets.Gold);Check.Equal(before.Cera,plan.Assets.Cera);Check.Equal(source.InstanceId,before.Items.Single().InstanceId);
        var random=LocalGiftBoxRules.Plan(account,before,65,[],RandomGift(new LocalGiftBoxRandomPool(2,[new(1,GiftCoins(3))])),GiftNow,random:_=>0);
        Check.Equal(6L,random.Assets.Coin);Check.Equal(0,LocalItemRules.All(random.Assets).Length);
        var gold=LocalGiftBoxRules.Plan(account,before,65,[],UsageGift(null,new LocalGiftBoxReward(0,7,null){Wallet=new(Gold:7)}),GiftNow);
        Check.Equal(before.Gold+7,gold.Assets.Gold);Check.Equal(0,LocalItemRules.All(gold.Assets).Length);
        foreach(var invalid in new[]{GiftCoins(3) with {TemplateId=2},GiftCoins(0),GiftCoins(3) with {Wallet=new(Coin:2)},
            GiftCoins(3) with {Wallet=new(Gold:1,Coin:3)},GiftCoins(3) with {Wallet=new(Coin:3,Cera:1)},GiftCoins(3) with {Wallet=new(Coin:-3)}})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],UsageGift(null,invalid),GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before with {Coin=uint.MaxValue},65,[],UsageGift(null,GiftCoins(1)),GiftNow));
        return Task.CompletedTask;
    }
    private static byte[] UsageNotice(LocalGameplayProfile profile, DateTimeOffset now)
    {
        var counts = LocalItemUsageCounts.Read(profile, now);
        return Client110ItemUsagePackets.Snapshot(counts.Daily, counts.Weekly, counts.Accumulated, reset: false).Single();
    }

    private static Task GiftUsageNotices()
    {
        foreach (uint limit in new uint[] { 1, 2, 3, 5, 7, 15 })
        {
            var (account, assets) = GiftState();
            var definition = UsageGift(new(false, DailyLimit: limit), GiftCoins(1));
            Check.Bytes([0, 0, 0], UsageNotice(account.Selected!.Gameplay, GiftNow));
            for (byte used = 1; used <= limit; used++)
            {
                var plan = LocalGiftBoxRules.Plan(account, assets, 65, [], definition, GiftNow);
                account = UsageAccount(account, plan);
                assets = plan.Assets;
                Check.Bytes([1, 0x61, 0xae, 0x0a, 0, used, 0, 0], UsageNotice(plan.Character.Gameplay, GiftNow));
            }
            GiftGuardRefused(LocalGiftFailure.DailyLimit,
                () => LocalGiftBoxRules.Plan(account, assets, 65, [], definition, GiftNow));
            Check.Bytes([1, 0x61, 0xae, 0x0a, 0, (byte)limit, 0, 0], UsageNotice(account.Selected!.Gameplay, GiftNow));
            Check.Equal((long)limit, assets.Coin);
        }
        return Task.CompletedTask;
    }

    private static Task GiftUsageBoundaries()
    {
        var (account, assets) = GiftState();
        var edge = DateTimeOffset.Parse("2026-10-15T06:00:00+08:00");
        var definition = UsageGift(new(false, DailyLimit: 1, WeeklyLimit: 2, WeeklyResetDay: 4)
            { AccumulatedLimit = 10 }, GiftCoins(1));
        var plan = LocalGiftBoxRules.Plan(account, assets, 65, [], definition, edge.AddSeconds(-1));
        var profile = plan.Character.Gameplay;
        profile = profile with
        {
            FatigueItemUses = profile.FatigueItemUses.Add(7005, new(20261014, 3)).Add(7004, new(20261013, 1)),
            CargoTransportUses = profile.CargoTransportUses.Add(400, new(20261014, 1)),
            // This box resets on Monday. A cooldown-only row has no usable count.
            GiftBoxUses = profile.GiftBoxUses.Add(20, new(0, edge.AddDays(-3).ToUnixTimeSeconds(), 0, 2, 0, 0))
                .Add(30, new(0, 0, 0, 0, 0, edge.ToUnixTimeMilliseconds()))
        };
        Check.Bytes([3, 0x90, 1, 0, 0, 1, 0x5d, 0x1b, 0, 0, 3, 0x61, 0xae, 0x0a, 0, 1,
            2, 20, 0, 0, 0, 2, 0x61, 0xae, 0x0a, 0, 1, 1, 0x61, 0xae, 0x0a, 0, 1],
            UsageNotice(profile, edge.AddTicks(-1).ToUniversalTime()));
        Check.Bytes([0, 1, 20, 0, 0, 0, 2, 1, 0x61, 0xae, 0x0a, 0, 1], UsageNotice(profile, edge));
        Check.Bytes([0, 0, 1, 0x61, 0xae, 0x0a, 0, 1], UsageNotice(profile, edge.AddDays(4)));
        var reset = LocalGiftBoxRules.Plan(UsageAccount(account, plan), plan.Assets, 65, [], definition, edge);
        Check.Bytes([1, 0x61, 0xae, 0x0a, 0, 1, 1, 0x61, 0xae, 0x0a, 0, 1, 1, 0x61, 0xae, 0x0a, 0, 2],
            UsageNotice(reset.Character.Gameplay, edge));
        return Task.CompletedTask;
    }

    private static Task GiftUsagePages()
    {
        var daily = Enumerable.Range(1, 256).ToDictionary(id => (uint)id, id => (uint)id);
        var weekly = new Dictionary<uint, uint> { [0x12345678] = 3 };
        var empty = new Dictionary<uint, uint>();
        var pages = Client110ItemUsagePackets.Snapshot(daily, weekly, empty, reset: true).ToArray();
        Check.Equal(3, pages.Length);
        Check.Bytes([0, 0, 0], pages[0]);
        Check.Equal(1283, pages[1].Length);
        Check.Equal((byte)255, pages[1][0]);
        for (int i = 1; i <= 255; i++)
        {
            int at = 1 + (i - 1) * 5;
            Check.Equal((uint)i, BinaryPrimitives.ReadUInt32LittleEndian(pages[1].AsSpan(at)));
            Check.Equal((byte)i, pages[1][at + 4]);
        }
        Check.Bytes([1, 0x78, 0x56, 0x34, 0x12, 3, 0], pages[1][1276..]);
        Check.Bytes([1, 0, 1, 0, 0, 255, 1, 0x78, 0x56, 0x34, 0x12, 3, 0], pages[2]);
        Check.Bytes([0, 0, 0], Client110ItemUsagePackets.Snapshot(empty, empty, empty, reset: true).Single());
        return Task.CompletedTask;
    }

    private static Task GiftUsageRules()
    {
        var (account,before)=GiftState();var source=before.Items.Single();
        var definition=UsageGift(new(false,1000){CooldownGroup=77},GiftCoins(1));
        var first=LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow);var published=UsageAccount(account,first);
        Check.True(LocalItemRules.Same(source,first.Assets.Items.Single()));Check.Equal(1L,first.Assets.Coin);
        Check.Equal(GiftNow.ToUnixTimeMilliseconds()+1000,first.Character.Gameplay.GiftBoxUses[GiftBoxId].NextUseMilliseconds);
        Check.Equal(GiftNow.ToUnixTimeMilliseconds()+1000,first.Character.Gameplay.GiftBoxCooldownGroups[77]);
        GiftGuardRefused(LocalGiftFailure.Cooldown,()=>LocalGiftBoxRules.Plan(published,first.Assets,65,[],definition,GiftNow.AddMilliseconds(999)));
        var next=LocalGiftBoxRules.Plan(published,first.Assets,65,[],definition,GiftNow.AddSeconds(1));Check.Equal(2L,next.Assets.Coin);
        var otherTemplate=GiftTemplate(GiftBoxId) with {TemplateId=700004};var otherSource=GiftRow(otherTemplate,66);
        var other=definition with {Template=otherTemplate};var two=first.Assets with {Items=first.Assets.Items.Add(otherSource)};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(published,two,66,[],other,GiftNow.AddMilliseconds(999)));
        Check.Equal(2L,LocalGiftBoxRules.Plan(published,two,66,[],other,GiftNow.AddSeconds(1)).Assets.Coin);
        // The retained source is not available as its own material requirement.
        GiftGuardRefused(LocalGiftFailure.Materials,()=>LocalGiftBoxRules.Plan(account,before,65,[],definition with {Materials=[new(GiftBoxId,1)]},GiftNow));
        var spare=GiftRow(source.Template,66,2);var paid=LocalGiftBoxRules.Plan(account,before with {Items=[source,spare]},65,[],
            definition with {Materials=[new(GiftBoxId,1)]},GiftNow);
        Check.True(LocalItemRules.Same(source,paid.Assets.Items.Single(row=>row.InstanceId==source.InstanceId)));
        Check.Equal(1u,paid.Assets.Items.Single(row=>row.InstanceId==spare.InstanceId).Count);
        var atBoundary=DateTimeOffset.Parse("2026-10-15T05:59:59+08:00");var daily=UsageGift(new(false,DailyLimit:1),GiftCoins(1));
        var used=LocalGiftBoxRules.Plan(account,before,65,[],daily,atBoundary);var usedAccount=UsageAccount(account,used);
        Check.Equal(DateTimeOffset.Parse("2026-10-14T06:00:00+08:00").ToUnixTimeSeconds(),used.Character.Gameplay.GiftBoxUses[GiftBoxId].Day);
        GiftGuardRefused(LocalGiftFailure.DailyLimit,()=>LocalGiftBoxRules.Plan(usedAccount,used.Assets,65,[],daily,atBoundary));
        var tomorrow=LocalGiftBoxRules.Plan(usedAccount,used.Assets,65,[],daily,atBoundary.AddSeconds(1));
        Check.Equal(1u,tomorrow.Character.Gameplay.GiftBoxUses[GiftBoxId].DailyCount);
        Check.Equal(DateTimeOffset.Parse("2026-10-15T06:00:00+08:00").ToUnixTimeSeconds(),tomorrow.Character.Gameplay.GiftBoxUses[GiftBoxId].Day);
        var wednesday=DateTimeOffset.Parse("2026-10-14T06:00:00+08:00");var weekly=UsageGift(new(false,WeeklyLimit:2,WeeklyResetDay:4),GiftCoins(1));
        var week1=LocalGiftBoxRules.Plan(account,before,65,[],weekly,wednesday);
        var week2=LocalGiftBoxRules.Plan(UsageAccount(account,week1),week1.Assets,65,[],weekly,wednesday.AddSeconds(1));
        Check.Equal(2u,week2.Character.Gameplay.GiftBoxUses[GiftBoxId].WeeklyCount);
        GiftGuardRefused(LocalGiftFailure.WeeklyLimit,()=>LocalGiftBoxRules.Plan(UsageAccount(account,week2),week2.Assets,65,[],weekly,DateTimeOffset.Parse("2026-10-15T05:59:59+08:00")));
        var reset=LocalGiftBoxRules.Plan(UsageAccount(account,week2),week2.Assets,65,[],weekly,DateTimeOffset.Parse("2026-10-15T06:00:00+08:00"));
        Check.Equal(1u,reset.Character.Gameplay.GiftBoxUses[GiftBoxId].WeeklyCount);Check.Equal(3L,reset.Assets.Coin);
        return Task.CompletedTask;
    }
    private static Task GiftAccumulationRules()
    {
        var (account,before)=GiftState();var definition=UsageGift(new(false){AccumulatedRewards=[new(2,[GiftCoins(5)])]},GiftCoins(1));
        var first=LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow);Check.Equal(1L,first.Assets.Coin);
        var second=LocalGiftBoxRules.Plan(UsageAccount(account,first),first.Assets,65,[],definition,GiftNow.AddSeconds(1));Check.Equal(7L,second.Assets.Coin);
        var third=LocalGiftBoxRules.Plan(UsageAccount(account,second),second.Assets,65,[],definition,GiftNow.AddSeconds(2));
        Check.Equal(8L,third.Assets.Coin);Check.Equal(2u,third.Character.Gameplay.GiftBoxUses[GiftBoxId].AccumulatedCount);Check.Equal(1,third.Rewards.Length);
        var badReward=UsageGift(new(false,1000,DailyLimit:1){AccumulatedRewards=[new(1,[new(999,1,null)])]},GiftCoins(1));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],badReward,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition with {Materials=[new(10,1)]},GiftNow));
        Check.Equal(0,account.Selected!.Gameplay.GiftBoxUses.Count);Check.Equal(0,account.Selected.Gameplay.GiftBoxCooldownGroups.Count);
        Check.Equal(0L,before.Coin);Check.Equal(GiftBoxId,before.Items.Single().Template.TemplateId);
        var retried=LocalGiftBoxRules.Plan(account,before,65,[],definition,GiftNow);Check.Equal(1u,retried.Character.Gameplay.GiftBoxUses[GiftBoxId].AccumulatedCount);
        return Task.CompletedTask;
    }
    private static async Task GiftUsageStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());var boundary=new CartAssetStore(store);
        var now=DateTimeOffset.Parse("2026-10-12T06:00:00+08:00");var firstNow=now;
        var timed=GiftTemplate(GiftStackId) with {ResourceExpiration=null,RelativeLifetimeSeconds=3600};
        var definition=UsageGift(new(false,1000,DailyLimit:1,WeeklyLimit:2,WeeklyResetDay:4){CooldownGroup=88,AccumulatedRewards=[new(2,[GiftCoins(5)])]},
            GiftCoins(2),new(GiftStackId,1,timed)) with {Materials=[new(10,1)]};
        var catalog=new GiftCatalog(definition);
        GameSession UsageOwner(MySqlStateStore database,ILocalAssetsStore assets)=>new(8,
            new LocalCommerceExecutor(assets,catalog,new GiftTemplates(),new LocalEntryExecutor(database,new Characters()),clock:()=>now));
        async Task CheckProjection(GameSession session, LocalCommerceOutcome outcome, byte[]? expected)
        {
            var packets = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                packets.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
            await Client110ItemUsage.AfterGiftAsync(context, 17, outcome, now, default);
            if (expected is null) { Check.Equal(0, packets.Count); return; }
            var packet = packets.Single();
            Check.Equal((ushort)528, packet.Opcode);
            Check.Bytes(expected, packet.Body);
        }
        byte[] firstUse = [1, 0x61, 0xae, 0x0a, 0, 1, 1, 0x61, 0xae, 0x0a, 0, 1, 1, 0x61, 0xae, 0x0a, 0, 1];
        LocalAssetsSnapshot committed;LocalItemAsset source;LocalGiftBoxUseState qualification;
        await using(var owner=UsageOwner(store,boundary))
        {
            await Enter(owner);var purchased=await Run(owner,new LocalCashBuyCommand(1010,900001));source=purchased.Assets!.Items.Single();
            string missingFacts=CashCartFacts(path);int initialPreparations=boundary.Preparations;
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashPackageOpenCommand(1011,source.Slot))).Result);
            Check.Equal(missingFacts,CashCartFacts(path));Check.Equal(initialPreparations,boundary.Preparations);Check.Equal(0,Account(owner).Selected!.Gameplay.GiftBoxUses.Count);
            Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(1012,10,3,1,2))).Result);
            var before=await store.ReadAssetsAsync(Account(owner),default);var command=new LocalCashPackageOpenCommand(1013,source.Slot);string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_usage_reward BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')="+GiftStackId+" THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gift usage rollback'; END IF; END");
            var failed = await Run(owner, command);
            Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.Equal(facts,CashCartFacts(path));
            await CheckProjection(owner, failed, null);
            Check.Equal(0,Account(owner).Selected!.Gameplay.GiftBoxUses.Count);Check.Equal(0,Account(owner).Selected!.Gameplay.GiftBoxCooldownGroups.Count);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_usage_reward");var opened=await Run(owner,command);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);committed=opened.Assets!;
            await CheckProjection(owner, opened, firstUse);
            Check.Equal(2L,committed.Coin);Check.Equal(2u,committed.Items.Single(row=>row.Template.TemplateId==10).Count);
            Check.True(LocalItemRules.Same(source,committed.Items.Single(row=>row.Template.TemplateId==GiftBoxId)));
            Check.True(committed.Items.All(row=>row.Template.TemplateId!=1));Check.Equal(1,opened.Grants.Length);Check.Equal(2u,opened.GiftCoins);
            qualification=Account(owner).Selected!.Gameplay.GiftBoxUses[GiftBoxId];Check.Equal(1u,qualification.DailyCount);Check.Equal(1u,qualification.WeeklyCount);
            Check.Equal(firstNow.ToUnixTimeSeconds()+3600,committed.Items.Single(row=>row.Template.TemplateId==GiftStackId).Attributes.ExpiresAt!.Value);
            int prepares=boundary.Preparations;var replay=await Run(owner,command);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
            await CheckProjection(owner, replay, firstUse);
            Check.Equal(prepares,boundary.Preparations);Check.Equal(2L,replay.Assets!.Coin);Check.Equal(qualification,Account(owner).Selected!.Gameplay.GiftBoxUses[GiftBoxId]);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=now.AddMilliseconds(500);var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);
        await using var reconnected=UsageOwner(reopened,reopened);await Enter(reconnected);
        var restored=await reopened.ReadAssetsAsync(Account(reconnected),default);Check.True(LocalItemRules.SameAssets(committed,restored));
        Check.Equal(qualification,Account(reconnected).Selected!.Gameplay.GiftBoxUses[GiftBoxId]);string restoredFacts=CashCartFacts(path);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reconnected,new LocalCashPackageOpenCommand(1014,source.Slot))).Result);Check.Equal(restoredFacts,CashCartFacts(path));
        now=firstNow.AddSeconds(1);
        var dailyRejected = await Run(reconnected, new LocalCashPackageOpenCommand(1015, source.Slot));
        Check.Equal(LocalCommerceStatus.Rejected, dailyRejected.Result);
        Check.Equal(LocalGiftFailure.DailyLimit, dailyRejected.GiftFailure);
        await CheckProjection(reconnected, dailyRejected, firstUse);
        Check.Equal(restoredFacts,CashCartFacts(path));now=firstNow.AddDays(1);
        var second=await Run(reconnected,new LocalCashPackageOpenCommand(1016,source.Slot));Check.Equal(LocalCommerceStatus.PackageOpened,second.Result);Check.Equal(9L,second.Assets!.Coin);
        Check.Equal(2u,Account(reconnected).Selected!.Gameplay.GiftBoxUses[GiftBoxId].AccumulatedCount);
        var timedRows=second.Assets.Items.Where(row=>row.Template.TemplateId==GiftStackId).OrderBy(row=>row.Attributes.ExpiresAt).ToArray();Check.Equal(2,timedRows.Length);
        Check.Equal(firstNow.ToUnixTimeSeconds()+3600,timedRows[0].Attributes.ExpiresAt!.Value);
        Check.Equal(now.ToUnixTimeSeconds()+3600,timedRows[1].Attributes.ExpiresAt!.Value);
        now=firstNow.AddDays(2);
        var weeklyRejected = await Run(reconnected, new LocalCashPackageOpenCommand(1017, source.Slot));
        Check.Equal(LocalCommerceStatus.Rejected, weeklyRejected.Result);
        Check.Equal(LocalGiftFailure.WeeklyLimit, weeklyRejected.GiftFailure);
        await CheckProjection(reconnected, weeklyRejected,
            [0, 1, 0x61, 0xae, 0x0a, 0, 2, 1, 0x61, 0xae, 0x0a, 0, 2]);
        Check.Equal(9L,(await reopened.ReadAssetsAsync(Account(reconnected),default)).Coin);
    }
    private static async Task GiftGrossGrantStorage()
    {
        foreach(bool sourceReward in new[]{false,true})
        {
            await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
            uint id=sourceReward?GiftBoxId:10;var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(id,3,GiftTemplate(id)))]))
                with {Materials=sourceReward?[]:[new(10,1)]};
            await using var owner=new GameSession(8,new LocalCommerceExecutor(store,new GiftCatalog(definition),new GiftTemplates(),new LocalEntryExecutor(store,new Characters())));
            await Enter(owner);
            if(!sourceReward)Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(1020,10,2,1,2))).Result);
            ImmutableArray<uint> cart=sourceReward?[900001u,900001u]:[900001u];
            var bought=await Run(owner,new LocalCashBuyCommand(1021,cart));
            Check.Equal(LocalCommerceStatus.CashBought,bought.Result);var before=bought.Assets!;
            var source=before.Items.Single(row=>row.Template.TemplateId==GiftBoxId);var recipient=before.Items.Single(row=>row.Template.TemplateId==id);
            Check.Equal(2u,recipient.Count);var command=RandomCommand(1022,source.Slot);
            var opened=await Run(owner,command);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
            var actual=opened.Assets!.Items.Single(row=>row.Template.TemplateId==id);Check.Equal(recipient.InstanceId,actual.InstanceId);Check.Equal(4u,actual.Count);
            var grant=opened.Grants.Single();Check.Equal(recipient.InstanceId,grant.InstanceId);Check.Equal(id,grant.TemplateId);Check.Equal(3u,grant.Granted);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);
            Check.True(LocalItemRules.SameAssets(opened.Assets,await store.ReadAssetsAsync(Account(owner),default)));
        }
    }
    private static async Task GiftGrossGrantTcp()
    {
        string folder=Path.Combine(Program.Work,"gift-gross-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(GiftBoxId,3,GiftTemplate(GiftBoxId)))]));
        await using var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        using var socket=await fixture.Open();await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(900001,900001),1030);
        await Expected(socket,1,64,1030);await Expected(socket,1,64,1030);await Expected(socket,0,53,1030);AssertMileageSnapshot((await Expected(socket,0,413,1030)).Body);await Expected(socket,0,13,1030);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var original=before.Items.Single();Check.Equal(2u,original.Count);
        byte[] expected=Convert.FromHexString("010061AE0A0041000100000000000000010061AE0A00030000000000");
        await Send(socket,160,Convert.FromHexString("410001000000"),1031);Check.Bytes(expected,(await Expected(socket,1,160,1031)).Body);
        await Expected(socket,0,13,1031);await CashCartBarrier(socket,1032);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(original.InstanceId,saved.Items.Single().InstanceId);Check.Equal(4u,saved.Items.Single().Count);
        Check.Equal(3u,fixture.Sessions.Last().Snapshot.Get<LocalCommerceReplay>()!.Result.Grants.Single().Granted);string facts=CashCartFacts(path);
        await Send(socket,160,Convert.FromHexString("410001000000"),1031);Check.Bytes(expected,(await Expected(socket,1,160,1031)).Body);
        await Expected(socket,0,13,1031);await CashCartBarrier(socket,1033);Check.Equal(facts,CashCartFacts(path));
    }
}
