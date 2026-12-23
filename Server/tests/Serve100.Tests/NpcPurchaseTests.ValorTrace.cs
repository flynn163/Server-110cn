using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private static Task ValorTraceShop()=>ValorTraceShop(useMySql:false);
    private static Task ValorTraceShopMySql()=>ValorTraceShop(useMySql:true);

    private static LocalCommerceCatalog ValorTraceCatalog(uint traceId)
    {
        const string page = "[NPC]\n1\n[type]\n`[etc shop]`\n[sell info]\n[item list]\n13\n[/item list]\n[/sell info]\n";
        const string material = "[stackable type]\n`[material]` 1\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        LocalCommerceCatalog? catalog = null;
        _ = CommerceTests.FixtureCatalog(prepare:false, change:(texts,indices) =>
        {
            texts["npc/local.npc"] = "[role]\n`[limit trading system]` 0\n[/role]\n";
            texts["itemshop/local.shp"] = page;
            texts["stackable/local.stk"] = material + "[weekly delete item]\n4\n";
            ((Dictionary<long,string>)indices["stackable"])[traceId] = "stackable/local.stk";
            texts["stackable/medal.stk"] = material + $"[need material]\n{traceId} 1\n[/need material]\n";
            texts["stackable/goods.stk"] = material + "[need material]\n12 2\n[/need material]\n[purchase limit]\n`account` `weekly` 2\n[/purchase limit]\n";
            ((Dictionary<long,string>)indices["stackable"])[12] = "stackable/medal.stk";
            ((Dictionary<long,string>)indices["stackable"])[13] = "stackable/goods.stk";
            texts["etc/limittradingsystem.cos"] = $"""
                [limit trading system]
                    [trader]
                        [no] 1
                        [npc index list] 1
                        [tradable item list]
                            [item]
                                [trade item] {traceId}
                                [trade target item] 12
                                [selling price] 75000
                                [shop index] 2
                                [icon img index] 44
                            [/item]
                        [/tradable item list]
                        [weekly character tradable count] -1
                        [weekly total item tradable count] 180
                        [weekly total gold tradable count] 60
                    [/trader]
                [/limit trading system]
                """;
            var client = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
            client.Prepare();
            catalog = client;
            var character = new LocalCharacter(1,0,"test",0,1,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
            var medal = client.ResolveNpc(character,1,uint.MaxValue,12);
            Check.Equal(4,medal.Purchase!.Payments.Single().Template.WeeklyDeletionDay!.Value);
            Check.Equal(180u,medal.Purchase.Limit!.Count);
            var product = client.ResolveNpc(character,1,2,13);
            Check.Equal(new LocalNpcMaterialCost(12,2),product.Materials.Single());
            Check.Equal(DayOfWeek.Thursday,product.Purchase!.Limit!.WeeklyReset!.Value);
            Check.Throws<InvalidDataException>(()=>client.ResolveNpc(character,2,uint.MaxValue,12));
        });
        return catalog ?? throw new InvalidOperationException("Valor trace fixture did not prepare");
    }

    internal static Task ValorTraceSlot()=>ValorTraceShop(false,checkCapacity:true);

    private static async Task ValorTraceShop(bool useMySql, bool fullStack = false, bool? historicalGold = null, bool checkCapacity = false)
    {
        var ready = ValorTraceCatalog(10);
        var now = DateTimeOffset.UtcNow;
        await using var fixture = useMySql ? await QuestCinematicTests.Fixture.CreateMySql()
            : await QuestCinematicTests.Fixture.Create("valor-trace");
        await fixture.Position(38,0,100,100);
        var medalOffer = ready.ResolveNpc(fixture.Account.Selected!,1,uint.MaxValue,12);
        var seeded = LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],
            [LocalGiftBoxRules.Grant(medalOffer.Purchase!.Payments.Single().Template,40,now)],new());
        using (var seed = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,seeded,default))
        {
            seed.Commit();
            fixture.Account = seed.ProposedAccount;
            fixture.Assets = seed.ProposedAssets;
        }
        if(checkCapacity)
        {
            var traceRow=fixture.Assets.Items.Single(item=>item.Template.TemplateId==10);
            var closed=traceRow with {Slot=checked((ushort)(traceRow.Template.FirstBagSlot+32))};
            var before=fixture.Assets with {BagExpansion=0,Items=fixture.Assets.Items.Replace(traceRow,closed)};
            LocalAssetsRules.Validate(before,fixture.Account);
            var proof=new LocalValorTraceGoldProof(new LocalSellCommand(41,1,uint.MaxValue,[new(0,closed.Slot,2)]),now,null);
            var expanded=LocalValorTraceTrade.PlanGold(fixture.Account,before with {BagExpansion=8},proof,ready);
            Check.Equal(before.Gold+150000L,expanded.Assets.Gold);
            Check.Throws<InvalidDataException>(()=>LocalValorTraceTrade.PlanGold(fixture.Account,before,proof,ready));
            Check.Equal((ushort)0,ready.ValorTraceTrade!.Counts(before,now).GoldUsed);
            return;
        }
        var executor = new LocalCommerceExecutor(fixture.AssetsStore,ready,new Items(medalOffer),new FoundationExecutor(),clock:()=>now);
        if(historicalGold is {} exchangeGold)
        {
            var original=fixture.Assets.Items.Single(item=>item.Template.TemplateId==10);
            long originalGold=fixture.Assets.Gold;
            now=DateTimeOffset.FromUnixTimeSeconds(original.Attributes.ExpiresAt!.Value);
            LocalCommerceCommand command=exchangeGold
                ?new LocalSellCommand(48,1,uint.MaxValue,[new(0,original.Slot,2)])
                :new LocalNpcBuyCommand(48,12,2,1,uint.MaxValue);
            bool oldAll=LocalFixedExpirationPolicy.DisableAllItemExpirations,oldFixed=LocalFixedExpirationPolicy.DisableFixedExpirations;
            try
            {
                // A fixed-date exemption alone cannot revive weekly items.
                LocalFixedExpirationPolicy.DisableFixedExpirations=true;
                LocalFixedExpirationPolicy.DisableAllItemExpirations=false;
                var expired=await executor.ExecuteAsync(command,fixture.Context(),default);
                Check.True(expired.Prepared is null&&expired.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
                LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
                var pending=await executor.ExecuteAsync(command,fixture.Context(),default);
                using(var write=pending.Prepared)
                {
                    Check.True(write is not null,(pending.Outcome as LocalCommerceOutcome)?.Reason??"Valor trace did not prepare");
                    Check.True(write!.Commit() is null);
                }
                await fixture.Reconnect(Guid.NewGuid());
                var remaining=fixture.Assets.Items.Single(item=>item.Template.TemplateId==10);
                Check.Equal(original.InstanceId,remaining.InstanceId);
                Check.Equal(38u,remaining.Count);
                Check.Equal(originalGold+(exchangeGold?150000:0),fixture.Assets.Gold);
                Check.Equal(exchangeGold?0:2,fixture.Assets.Items.Where(item=>item.Template.TemplateId==12).Sum(item=>(int)item.Count));
                var used=ready.ValorTraceTrade!.Counts(fixture.Assets,now);
                Check.Equal((ushort)(exchangeGold?2:0),used.GoldUsed);
                Check.Equal((ushort)(exchangeGold?0:2),used.MedalsUsed);
            }
            finally{LocalFixedExpirationPolicy.DisableFixedExpirations=oldFixed;LocalFixedExpirationPolicy.DisableAllItemExpirations=oldAll;}
            return;
        }
        var purchase = await executor.ExecuteAsync(new LocalNpcBuyCommand(40,12,5,1,uint.MaxValue),fixture.Context(),default);
        using (var buying = purchase.Prepared ?? throw new InvalidOperationException("Valor trace purchase did not prepare: "+(purchase.Outcome as LocalCommerceOutcome)?.Reason))
        {
            Check.True(buying.Commit() is null);
            var purchased = (LocalCommerceOutcome)buying.Success.Outcome!;
            fixture.Account = purchased.Account;
            fixture.Assets = purchased.Assets!;
        }
        var counts = ready.ValorTraceTrade!.Counts(fixture.Assets,now);
        Check.Equal((ushort)5,counts.MedalsUsed);
        Check.Equal((ushort)0,counts.GoldUsed);
        var source = LocalItemRules.All(fixture.Assets).Single(item=>item.Template.TemplateId==10);
        Check.Equal(35u,source.Count);
        long gold = fixture.Assets.Gold;
        var sale = new LocalSellCommand(41,1,uint.MaxValue,[new(0,source.Slot,4)]);
        var effect = await executor.ExecuteAsync(sale,fixture.Context(),default);
        using var prepared = effect.Prepared ?? throw new InvalidOperationException("Valor trace sale did not prepare: "+(effect.Outcome as LocalCommerceOutcome)?.Reason);
        Check.True(prepared.Commit() is null);
        var sold = (LocalCommerceOutcome)prepared.Success.Outcome!;
        Check.Equal(LocalCommerceStatus.Sold,sold.Result);
        Check.Equal(gold+300000,sold.Assets!.Gold);
        Check.Equal((ushort)4,sold.ValorTraceCounts!.GoldUsed);
        Check.Equal((ushort)5,sold.ValorTraceCounts.MedalsUsed);
        Check.Equal(31u,LocalItemRules.All(sold.Assets).Single(item=>item.Template.TemplateId==10).Count);
        Check.True(LocalItemRules.SameAssets(sold.Assets,await fixture.AssetsStore.ReadAssetsAsync(sold.Account,default)));
        fixture.Account = sold.Account;
        fixture.Assets = sold.Assets;

        if (fullStack)
        {
            var last = new LocalSellCommand(42, 1, 15, [new(0, source.Slot, 31)]);
            var commit = await executor.ExecuteAsync(last, fixture.Context(), default);
            using var final = commit.Prepared ?? throw new InvalidOperationException("Expected a full-stack exchange");
            Check.True(final.Commit() is null);
            var done = (LocalCommerceOutcome)final.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.Sold, done.Result);
            Check.Equal((ushort)35, done.ValorTraceCounts!.GoldUsed);
            Check.True(LocalItemRules.All(done.Assets!).All(i => i.Template.TemplateId != 10));
            fixture.Account = done.Account;
            fixture.Assets = done.Assets!;
            var retry = fixture.Context();
            retry = retry with { Snapshot = retry.Snapshot with
            {
                Modules = retry.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay), done.Replay!)
            } };
            var replay = await executor.ExecuteAsync(last, retry, default);
            Check.True(replay.Prepared is null && replay.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.Replayed } seen
                && seen.ValorTraceCounts == done.ValorTraceCounts && LocalItemRules.SameAssets(seen.Assets!, done.Assets!));
            foreach (var changed in new[] { last with { Seq = 43 }, last with { Shop = 2 }, last with { Npc = 2 } })
            {
                var denied = await executor.ExecuteAsync(changed, retry, default);
                Check.True(denied.Prepared is null && denied.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.Rejected });
            }
            Check.True(LocalItemRules.SameAssets(fixture.Assets, await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default)));
            return;
        }

        // 实机坑点回归：客户端 UI 0x18e 打开过任意 NPC 商店后，C22 会携带残留 ShopId（如本 NPC 奖章商店 2 或赛丽亚商店 15）而非 uint.MaxValue；
        // 必须仍路由至光迹兑金并正常加金币与计入周限额，严禁跌落普通出售按 0 金币吞材料！
        foreach (uint residualShop in new uint[] { 2u, 15u, 1005u, 1006u, 1007u })
        {
            long beforeResidualGold = fixture.Assets.Gold;
            ushort beforeResidualUsed = ready.ValorTraceTrade.Counts(fixture.Assets, now).GoldUsed;
            uint beforeResidualCount = LocalItemRules.All(fixture.Assets).Single(item => item.Template.TemplateId == 10).Count;
            var residualSale = new LocalSellCommand(checked((ushort)(42 + residualShop)), 1, residualShop, [new(0, source.Slot, 2)]);
            var residualEffect = await executor.ExecuteAsync(residualSale, fixture.Context(), default);
            using var residualPrepared = residualEffect.Prepared
                ?? throw new InvalidOperationException($"Residual-shop ({residualShop}) valor trace sale failed: {(residualEffect.Outcome as LocalCommerceOutcome)?.Reason}");
            Check.True(residualPrepared.Commit() is null);
            var residualSold = (LocalCommerceOutcome)residualPrepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.Sold, residualSold.Result);
            Check.Equal(beforeResidualGold + 150000, residualSold.Assets!.Gold);
            Check.Equal(checked((ushort)(beforeResidualUsed + 2)), residualSold.ValorTraceCounts!.GoldUsed);
            Check.Equal(beforeResidualCount - 2, LocalItemRules.All(residualSold.Assets).Single(item => item.Template.TemplateId == 10).Count);
            fixture.Account = residualSold.Account;
            fixture.Assets = residualSold.Assets;
            var retry = fixture.Context();
            retry = retry with { Snapshot = retry.Snapshot with
            {
                Modules = retry.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay), residualSold.Replay!)
            } };
            var repeated = await executor.ExecuteAsync(residualSale, retry, default);
            Check.True(repeated.Prepared is null && repeated.Outcome is LocalCommerceOutcome
                { Result: LocalCommerceStatus.Replayed, ValorTraceCounts: not null } replayed
                && replayed.ValorTraceCounts == residualSold.ValorTraceCounts
                && LocalItemRules.SameAssets(replayed.Assets!, fixture.Assets));
        }

        // A residual shop ID alone never authorizes an ordinary sale or a gold exchange.
        var medalItem = LocalItemRules.All(fixture.Assets).Single(item => item.Template.TemplateId == 12);
        foreach (uint shop in new uint[] { 1005, 1006, 1007 })
        {
            var invalid = await executor.ExecuteAsync(new LocalSellCommand(63, 1, shop,
                [new(0, medalItem.Slot, 1)]), fixture.Context(), default);
            Check.True(invalid.Prepared is null && invalid.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.Rejected });
        }
        Check.True(LocalItemRules.SameAssets(fixture.Assets, await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default)));

        // 无期限（ExpiresAt == null）勇者光迹同样允许兑金，已过期光迹拒绝
        var timelessTrace = LocalItemRules.All(fixture.Assets).Single(item => item.Template.TemplateId == 10) with
        {
            Attributes = new LocalItemAttributes(0, 0)
        };
        var timelessAssets = LocalItemRules.WithItems(fixture.Assets,
            LocalItemRules.All(fixture.Assets).Select(item => item.InstanceId == timelessTrace.InstanceId ? timelessTrace : item));
        var timelessPlan = LocalValorTraceTrade.PlanGold(fixture.Account, timelessAssets,
            new(new LocalSellCommand(60, 1, 2, [new(0, timelessTrace.Slot, 1)]), now, null), ready);
        Check.Equal(timelessAssets.Gold + 75000, timelessPlan.Assets.Gold);
        var expiredTrace = timelessTrace with { Attributes = new LocalItemAttributes(0, 0) { ExpiresAt = now.ToUnixTimeSeconds() - 1 } };
        var expiredAssets = LocalItemRules.WithItems(fixture.Assets,
            LocalItemRules.All(fixture.Assets).Select(item => item.InstanceId == expiredTrace.InstanceId ? expiredTrace : item));
        Check.Throws<InvalidDataException>(() => LocalValorTraceTrade.PlanGold(fixture.Account, expiredAssets,
            new(new LocalSellCommand(61, 1, 2, [new(0, expiredTrace.Slot, 1)]), now, null), ready));

        // 严禁在普通 NPC 商店以普通出售卖出勇者光迹（防止 0 金吞材料）
        var ordinaryReject = await executor.ExecuteAsync(new LocalSellCommand(62, 2, 15, [new(0, source.Slot, 1)]), fixture.Context(), default);
        Check.Equal(LocalCommerceStatus.Rejected, ((LocalCommerceOutcome)ordinaryReject.Outcome!).Result);

        var wire = Client110CommercePackets.ValorTraceCounts(1,4,5);
        Check.True(wire.SequenceEqual(new byte[]{1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,5,0,4,0}));
        var goldCap = sold.Assets with {CashPurchases=sold.Assets.CashPurchases.SetItem(
            LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.GoldQuotaProduct),new(
                LocalCashPurchaseLimits.WeekStart(now,DayOfWeek.Thursday),59))};
        Check.Throws<InvalidDataException>(()=>LocalValorTraceTrade.PlanGold(sold.Account,goldCap,new(sale,now,null),ready));
        var thursdayReset = new DateTimeOffset(2026,12,3,6,0,0,TimeSpan.FromHours(8));
        long priorThursday = thursdayReset.AddDays(-7).ToUnixTimeSeconds();
        var week = sold.Assets with { CashPurchases = sold.Assets.CashPurchases
            .SetItem(LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.GoldQuotaProduct),new(priorThursday,59))
            .SetItem(LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.MedalQuotaProduct),new(priorThursday,179))
            .SetItem(LocalNpcPurchaseRules.Counter(13),new(priorThursday,2)) };
        var monday = thursdayReset.AddDays(-3);
        Check.Equal(new LocalValorTraceCounts(1,59,179),ready.ValorTraceTrade.Counts(week,monday));
        Check.Equal(new LocalValorTraceCounts(1,59,179),ready.ValorTraceTrade.Counts(week,thursdayReset.AddSeconds(-1)));
        Check.Equal(new LocalValorTraceCounts(1,0,0),ready.ValorTraceTrade.Counts(week,thursdayReset));
        var shopLimit = ready.ResolveNpc(sold.Account.Selected!,1,2,13).Purchase!.Limit!;
        Check.Equal(2u,LocalNpcPurchaseRules.Window(sold.Account.Selected!,week,13,shopLimit,monday).Used);
        Check.Equal(0u,LocalNpcPurchaseRules.Window(sold.Account.Selected!,week,13,shopLimit,thursdayReset).Used);
    }

    private static Task ValorTraceFutureQuotas()
    {
        var trade=new LocalValorTraceTrade(1,ImmutableHashSet.Create(1u),ImmutableDictionary<uint,uint>.Empty,180,60);
        var reset=new DateTimeOffset(2026,12,17,6,0,0,TimeSpan.FromHours(8));
        var earlier=reset.AddSeconds(-1);
        long prior=reset.AddDays(-7).ToUnixTimeSeconds(),current=reset.ToUnixTimeSeconds();
        uint gold=LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.GoldQuotaProduct);
        uint medal=LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.MedalQuotaProduct);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        LocalAssetsSnapshot Ledger(long goldStart,long medalStart)=>assets with
        {
            CashPurchases=assets.CashPurchases.SetItem(gold,new(goldStart,7)).SetItem(medal,new(medalStart,42))
        };
        var goldAhead=Ledger(current,prior);
        Check.True(LocalValorTraceTrade.Window(goldAhead,LocalValorTraceTrade.GoldQuotaProduct,earlier).Future);
        Check.Equal(new LocalValorTraceCounts(1,60,42),trade.Counts(goldAhead,earlier));
        Check.Equal(new LocalValorTraceCounts(1,7,0),trade.Counts(goldAhead,reset));
        Check.Equal(new LocalValorTraceCounts(1,7,180),trade.Counts(Ledger(prior,current),earlier));
        var bothAhead=Ledger(current,current);
        var adjusted=trade with {GoldLimit=37,MedalLimit=120};
        var closed=adjusted.Counts(bothAhead,earlier);
        Check.Equal(new LocalValorTraceCounts(1,37,120),closed);
        Check.True(Client110CommercePackets.ValorTraceCounts(closed.Npc,closed.GoldUsed,closed.MedalsUsed)
            .AsSpan(16).SequenceEqual(new byte[]{120,0,37,0}));
        Check.Equal(new LocalValorTraceCounts(1,7,42),trade.Counts(bothAhead,reset));
        Check.Equal(new LocalValorTraceCounts(1,0,0),trade.Counts(bothAhead,reset.AddDays(7)));
        return Task.CompletedTask;
    }

    private sealed class TraceSession : ICommandExecutor,IConnectionLifecycle
    {
        public QuestCinematicTests.Fixture Fixture=null!;
        public ICommandExecutor Executor=null!;
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SeedTraceInventory"}
                ?ValueTask.FromResult(new CommandEffect("SeedTraceInventory",
                    new LocalAssetsOutcome(LocalAssetsStatus.Projected,Fixture.Account,Fixture.Assets,Apply:true,ApplyAccount:true)))
                :Executor.ExecuteAsync(command,context,token);
    }

    private static async Task ValorTraceRollover()
    {
        const uint id=10350727;
        var originalFixed=LocalFixedExpirationPolicy.DisableFixedExpirations;
        var originalAll=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            var catalog=ValorTraceCatalog(id);
            var bootstrap=new TraceSession();
            await using var session=new GameSession(8,bootstrap);
            await using var f=await QuestCinematicTests.Fixture.Create("valor-rollover",session.Id);
            await f.Position(38,0,100,100);
            var now=DateTimeOffset.UtcNow;
            var offer=catalog.ResolveNpc(f.Account.Selected!,1,uint.MaxValue,12);
            var template=offer.Purchase!.Payments.Single().Template;
            var templates=new Items(offer);
            var seeded=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                LocalGiftBoxRules.Grant(template,14,now.AddDays(-7)),LocalGiftBoxRules.Grant(template,6,now));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
            {
                write.Commit();
                f.Account=write.ProposedAccount;
                f.Assets=write.ProposedAssets;
            }
            var old=f.Assets.Items.Single(row=>row.Count==14);
            var fresh=f.Assets.Items.Single(row=>row.Count==6);
            var expiry=new LocalAssetsExecutor(f.AssetsStore,
                new LocalCommerceExecutor(f.AssetsStore,catalog,templates,new FoundationExecutor(),clock:()=>now),templates);
            bootstrap.Fixture=f;
            bootstrap.Executor=expiry;
            // Abandon a prepared cleanup: neither the inventory nor the weekly receipt may escape.
            var pending=await expiry.ExecuteAsync(new LocalInventoryExpiryCommand(),f.Context(),default);
            using(pending.Prepared??throw new InvalidOperationException("Missing trace cleanup transaction")){}
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            await session.SubmitAsync(new ObserveFrameCommand("SeedTraceInventory"));
            var sent=new List<WirePacket>();
            var refreshed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var context=new RouteContext(session,(frame,_)=>{
                var packet=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
                sent.Add(packet);
                if(packet.Opcode==Client110CommercePackets.ValorTraceCountsOpcode)refreshed.TrySetResult();
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
            var reset=DateTimeOffset.FromUnixTimeSeconds(old.Attributes.ExpiresAt!.Value);
            var clock=new Client110BakalRaidTests.ManualTimeProvider(reset.AddSeconds(-1));
            var lifecycle=new LocalDeathLifecycle(bootstrap,timeProvider:clock,commerce:catalog);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await lifecycle.OpenedAsync(TransportKind.Game,context,timeout.Token);
            try
            {
                clock.AdvanceSeconds(1);
                await refreshed.Task.WaitAsync(timeout.Token);
            }
            finally { await lifecycle.ClosedAsync(TransportKind.Game,session); }
            f.Sync(session);
            Check.True(LocalItemRules.Same(fresh,f.Assets.Items.Single()));
            Check.True(f.Assets.Receipts.ContainsKey("inventory:weekly-expiry:"+old.InstanceId.ToString("N")));
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            Check.Bytes(Client110AssetsPackets.OrdinaryBagDelta(0,[],[old.Slot]),sent.Single(p=>p.Opcode==14).Body);
            Check.Bytes(Client110CommercePackets.ValorTraceCounts(1,0,0),sent.Single(p=>p.Opcode==2269).Body);
            for(ushort i=1;i<=6;i++)
            {
                var result=await session.SubmitAsync(new LocalNpcBuyCommand(i,12,1,1,uint.MaxValue));
                var bought=(LocalCommerceOutcome)result.Outcome!;
                Check.Equal(LocalCommerceStatus.Bought,bought.Result);
                Check.Equal(i,bought.ValorTraceCounts!.MedalsUsed);
                Check.Equal(6-i,bought.Assets!.Items.Where(row=>row.Template.TemplateId==id).Sum(row=>(int)row.Count));
            }
            f.Sync(session);
            var rejected=await session.SubmitAsync(new LocalNpcBuyCommand(7,12,1,1,uint.MaxValue));
            Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)rejected.Outcome!).Result);
            Check.Equal(6u,f.Assets.Items.Single().Count);
            Check.Equal(12u,f.Assets.Items.Single().Template.TemplateId);
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=originalFixed;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=originalAll;
        }
    }

    private static async Task ValorTraceLobby()
    {
        var catalog=ValorTraceCatalog(10338517);
        await using var f=await QuestCinematicTests.Fixture.Create("valor-lobby");
        await f.Position(38,0,100,100);
        var offer=catalog.ResolveNpc(f.Account.Selected!,1,uint.MaxValue,12);
        var trace=offer.Purchase!.Payments.Single().Template;
        var previousWeek=DateTimeOffset.UtcNow.AddDays(-8);
        var seeded=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(trace,3,previousWeek),LocalGiftBoxRules.Grant(trace with {TemplateId=490020105},1,previousWeek));
        seeded=LocalItemRules.WithItems(seeded,seeded.Items.Select(row=>row.Template==trace?row with {Location=2,Slot=0}:row));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var context=f.Context();
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(160,1,900,200,5))
            {SpecialChannelId=84,SelectionGeneration=1};
        var lobby=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.Add(typeof(LocalChannelState),channel)}};
        var executor=new LocalAssetsExecutor(f.AssetsStore,new FoundationExecutor(),new Items(offer));
        var command=new LocalInventoryExpiryCommand {ValorTracesOnly=true};
        Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)(await executor.ExecuteAsync(command,context,default)).Outcome!).Result);
        Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)(await executor.ExecuteAsync(new LocalInventoryExpiryCommand(),lobby,default)).Outcome!).Result);
        var change=await executor.ExecuteAsync(command,lobby,default);
        using var prepared=change.Prepared??throw new InvalidOperationException("Missing lobby expiry: "+(change.Outcome as LocalAssetsOutcome)?.Reason);
        Check.True(prepared.Commit() is null);
        var result=(LocalAssetsOutcome)prepared.Success.Outcome!;
        Check.Equal(490020105u,result.Assets!.Items.Single().Template.TemplateId);
        Check.True(Client110AssetsSkillsModule.BuildCargoChangePacket110(f.Assets,result.Assets,2) is not null);
        Check.True(LocalItemRules.SameAssets(result.Assets,await f.AssetsStore.ReadAssetsAsync(result.Account,default)));
    }

    private static Task ValorTraceByEventPhaseVariants()
    {
        const uint preClearNpc = 100001567;
        const uint postClearNpc = 100001949;
        const string material = "[stackable type]\n`[material]` 1\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        _ = CommerceTests.FixtureCatalog(prepare:false, change:(texts,indices) =>
        {
            var towns = (Dictionary<long,string>)indices["town"];
            var npcs = (Dictionary<long,string>)indices["npc"];
            var stackables = (Dictionary<long,string>)indices["stackable"];
            towns[152] = "town/bakal_raid.twn";
            texts["town/bakal_raid.twn"] = """
                [phase shift]
                [condition]
                `[by event]` 0
                [phase Index]
                0
                [/phase shift]
                [phase shift]
                [condition]
                `[by event]` 1
                [phase Index]
                1
                [/phase shift]
                [area]
                1 `waitroom.map`
                [phase]
                `waitroom.map`
                `waitroom_clear.map`
                [/phase]
                [permission]
                [need level]
                110
                [/permission]
                [/area]
                [area]
                2 `camp1.map`
                [phase]
                `camp1.map`
                `camp1_clear.map`
                [/phase]
                [permission]
                [need level]
                110
                [/permission]
                [/area]
                """;
            texts["map/waitroom.map"] = $"[NPC]\n{preClearNpc} `[left]` 100 100 0\n[/NPC]\n";
            texts["map/waitroom_clear.map"] = $"[NPC]\n{postClearNpc} `[left]` 100 100 0\n[/NPC]\n";
            texts["map/camp1.map"] = "[NPC]\n[/NPC]\n";
            texts["map/camp1_clear.map"] = $"[NPC]\n{postClearNpc} `[left]` 100 100 0\n[/NPC]\n";
            npcs[preClearNpc] = "npc/bakal_pre.npc";
            npcs[postClearNpc] = "npc/bakal_post.npc";
            texts["npc/bakal_pre.npc"] = "[role]\n`[item shop]` 2 `[limit trading system]` 0\n[/role]\n";
            texts["npc/bakal_post.npc"] = "[role]\n`[item shop]` 2 `[limit trading system]` 0\n[/role]\n";
            texts["itemshop/local.shp"] = $"[NPC]\n{preClearNpc}\n[type]\n`[etc shop]`\n[sell info]\n[item list]\n13\n[/item list]\n[/sell info]\n";
            texts["stackable/local.stk"] = material + "[weekly delete item]\n4\n";
            texts["stackable/medal.stk"] = material + "[need material]\n10 1\n[/need material]\n";
            texts["stackable/goods.stk"] = material + "[need material]\n12 2\n[/need material]\n[purchase limit]\n`account` `weekly` 2\n[/purchase limit]\n";
            stackables[12] = "stackable/medal.stk";
            stackables[13] = "stackable/goods.stk";
            texts["etc/limittradingsystem.cos"] = $"""
                [limit trading system]
                    [trader]
                        [no] 1
                        [npc index list] {preClearNpc} {postClearNpc}
                        [tradable item list]
                            [item]
                                [trade item] 10
                                [trade target item] 12
                                [selling price] 75000
                                [shop index] 2
                                [icon img index] 44
                            [/item]
                        [/tradable item list]
                        [weekly character tradable count] -1
                        [weekly total item tradable count] 180
                        [weekly total gold tradable count] 60
                    [/trader]
                [/limit trading system]
                """;
            var client110 = LocalCommerceCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
            client110.Prepare();
            var lobby = new LocalCharacter(1,0,"bakal",0,110,0,1,new(ImmutableDictionary<string,long>.Empty),152,1,0,0,0,0,"");
            var camp = lobby with { Area = 2 };
            Check.Equal(12u, client110.ResolveNpc(lobby, preClearNpc, uint.MaxValue, 12).TemplateId);
            Check.Equal(12u, client110.ResolveNpc(lobby, postClearNpc, uint.MaxValue, 12).TemplateId);
            Check.Equal(13u, client110.ResolveNpc(lobby, preClearNpc, 2, 13).TemplateId);
            client110.RequireNpc(lobby, preClearNpc);
            client110.RequireNpc(lobby, postClearNpc);
            Check.Equal(12u, client110.ResolveNpc(camp, postClearNpc, uint.MaxValue, 12).TemplateId);
            client110.RequireNpc(camp, postClearNpc);
            Check.Throws<InvalidDataException>(() => client110.ResolveNpc(camp, preClearNpc, uint.MaxValue, 12));
            Check.Throws<InvalidDataException>(() => client110.RequireNpc(camp, preClearNpc));

            // 100 级契约保持保守交集：互斥 [by event] 变体仍拒绝。
            var client100 = LocalCommerceCatalog.Parse(texts, indices);
            client100.Prepare();
            Check.Throws<InvalidDataException>(() => client100.RequireNpc(lobby, preClearNpc));
            Check.Throws<InvalidDataException>(() => client100.RequireNpc(camp, postClearNpc));
        });
        return Task.CompletedTask;
    }
}
