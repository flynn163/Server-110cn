using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    internal static readonly DateTimeOffset Now=new(2026,10,23,16,0,0,TimeSpan.FromHours(8));
    internal static LocalCommerceCatalog Catalog(string quota="",bool common=true,string suffix="",bool commonProduct=false)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["stackable/local.stk"]+="[stack limit]\n5\n[usable period]\n3\n[need material]\n11 3"+(common?" 12 2":"")+"\n[/need material]\n"+quota+suffix;
            if(commonProduct)texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("`[waste]` 0","`[material]` 0")+"[attach type]\n`[account]`\n[stack in account common item inventory]\n";
            foreach(var (id,definition) in new[]{(11L,"[stack limit]\n5\n"),(12L,"[stack limit]\n1000\n[stack in account common item inventory]\n")})
            {
                string path=$"stackable/payment-{id}.stk";
                texts[path]="[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"+definition;
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
        });
    internal static string Quota(bool account,string period)=>$"[purchase limit]\n`{(account?"account":"character")}` `{period}` 3\n[/purchase limit]\n";
    internal sealed class Items(LocalNpcOffer offer):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==offer.TemplateId?offer.Purchase!.Product:
            offer.Purchase!.Payments.FirstOrDefault(p=>p.Template.TemplateId==id)?.Template;
    }
    internal static LocalNpcOffer Offer(LocalCommerceCatalog catalog,LocalCharacter character)=>catalog.ResolveNpc(character,1,2,10);
    internal static async Task Seed(QuestCinematicTests.Fixture f,LocalCommerceCatalog catalog,DateTimeOffset now,uint material=30)
    {
        await f.Position(38,0,100,100);var offer=Offer(catalog,f.Account.Selected!);
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            offer.Purchase!.Payments.Select(p=>LocalGiftBoxRules.Grant(p.Template,material,now)).ToImmutableArray(),new(Gold:500));
        using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    internal static LocalCommerceExecutor Executor(QuestCinematicTests.Fixture f,LocalCommerceCatalog catalog,Func<DateTimeOffset> clock)
        =>new(f.AssetsStore,catalog,new Items(Offer(catalog,f.Account.Selected!)),new FoundationExecutor(),clock:clock);
    internal static async Task<LocalCommerceOutcome> Buy(QuestCinematicTests.Fixture f,LocalCommerceExecutor executor,LocalNpcBuyCommand request)
    {
        var effect=await executor.ExecuteAsync(request,f.Context(),default);using var prepared=effect.Prepared;
        Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
        var outcome=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.Bought,outcome.Result);
        f.Account=outcome.Account;f.Assets=outcome.Assets!;return outcome;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B43 shop dragon flame exchange consumes a traded crystal and preserves the residual stack",()=>DragonFlameExchange(false));
        yield return("110CN B43 shop dragon flame exchange combines bag and traded cargo crystals and checks their identity",()=>DragonFlameExchange(true));
        yield return("110CN B97 shop repurchase skips a closed original stack in favor of an open stack",()=>ReturnCapacity(0,false));
        yield return("110CN B97 shop repurchase cannot use closed space when the bag is full",()=>ReturnCapacity(0,true));
        yield return("110CN B97 shop repurchase checks the actual grant slot before publication",ReturnProof);
        yield return("110CN B97 shop repurchase prefers the original stack after expansion",()=>ReturnCapacity(8,false));
        yield return("110CN B97 shop repurchase still prefers a usable quick slot",()=>ReturnCapacity(0,false,3));
        yield return("110CN B33 shop repurchase merges into the original sort-locked stack without clearing its lock",
            ()=>RepurchaseFlow(false,false,layout:SaleLayout.Partial,sortLock:true));
        yield return("110CN B33 shop upgraded weapon repurchase drops only the old bag sorting lock",
            ()=>RepurchaseFlow(false,false,layout:SaleLayout.Weapon,sortLock:true));
        yield return("110CN B17 shop C310 holds a failed repurchase for retry and preserves owner identity",()=>RepurchaseFlow(false,true));
        yield return("110CN B17 shop mixed sale preserves line prices and stale C310 cannot buy the next row",()=>RepurchaseFlow(false,false));
        yield return("110CN B17 shop repurchase prefers the original high slot over a nearly full lower slot",()=>RepurchaseFlow(false,false,layout:SaleLayout.Partial));
        yield return("110CN B17 shop split repurchase synchronizes both stacks and charges once",()=>RepurchaseFlow(false,false,layout:SaleLayout.Split));
        yield return("110CN B17 shop weapon buyback restores the original upgraded core and clears the retired UID",()=>RepurchaseFlow(false,false,layout:SaleLayout.Weapon));
        yield return("110CN B9 trade valor trace medal exchange honors suppressed weekly source expiry",()=>ValorTraceShop(false,historicalGold:false));
        yield return("110CN B9 trade valor trace gold exchange honors suppressed weekly source expiry",()=>ValorTraceShop(false,historicalGold:true));
        yield return("110CN B6 trade legacy Thursday NPC quota keeps its live week over Monday reset",()=>LegacyNpcWeek(true));
        yield return("110CN B6 trade legacy Thursday NPC quota rejects rollback from the first Monday bucket",()=>LegacyNpcWeek(false));
        yield return("NPC checkout fills matching bag and empty bag before quick stacks without moving player items",PurchasePlacement);
        yield return("110CN NPC equipment purchase ignores equip minimum level when purchase minimum level is unset",NpcEquipmentPurchaseLevel);
        yield return("110CN GaeBolg 125 energy core exchanges preserve both super-core box costs quotas and opening rewards",GaeBolgExchangeRules);
        yield return("110CN GaeBolg direct rewards and entry publish the same inventory44 core quantity",GaeBolgInventory44Projection);
        yield return("Raid shop converters native slots reply widths and strict resource group",OzmaConverterWire);
        yield return("NPC purchase707 independent four-group bytes validation and legacy quota meaning",WireAndResources);
        yield return("NPC shop original hidden tab indices flat job pages and nonproduct markers preserve qualification",ShopPages);
        yield return("110CN valor trace exchanges and merit shop come from the native trader resource",ValorTraceShop);
        yield return("110CN valor trace full-stack C22 retries with a residual shop replay only the exact committed exchange",
            () => ValorTraceShop(useMySql:false,fullStack:true));
        yield return("110CN valor trace N2269 keeps future weekly quotas closed independently across clock rollback",ValorTraceFutureQuotas);
        yield return("NPC raid refund prepared before a clock rollback preserves daily and weekly source quotas in SQLite",
            () => RaidRefund(useMySql:false));
        yield return("NPC raid refund prepared before a clock rollback preserves a weekly-only source quota in SQLite",
            () => RaidRefund(useMySql:false,weeklyOnly:true));
        yield return("110CN valor trace rollover clears stale slots and spends six fresh traces exactly once",ValorTraceRollover);
        yield return("110CN valor trace expiry in a ready legion lobby removes only expired cargo traces",ValorTraceLobby);
        yield return("110CN valor trace merchants in mutually exclusive by-event raid phases stay reachable",ValorTraceByEventPhaseVariants);
        yield return("NPC shop EOF completed tabs retain exact boundaries eligibility and expired-product refusal",ShopEof);
    }
    private static Task DragonFlameExchange(bool useCargo)
    {
        const uint npc=100001774,shop=100000694,box=10343709,crystal=10340904;
        var catalog=CommerceTests.FixtureCatalog(budgetPolicy:ResourceBudgetPolicy.Client110,change:(texts,indices)=>
        {
            texts["map/local.map"]=$"[NPC]\n{npc} `[left]` 100 100 0\n[/NPC]\n";
            texts["npc/crystal.npc"]=$"[role]\n`[item shop]` {shop}\n[/role]\n";
            ((Dictionary<long,string>)indices["npc"])[npc]="npc/crystal.npc";
            texts["itemshop/crystal.shp"]=$"[NPC]\n{npc}\n[type]\n`[weapon shop]`\n[sell info]\n[tab]\n`exchange`\n[item list]\n{box}\n[/item list]\n[/tab]\n[/sell info]\n";
            ((Dictionary<long,string>)indices["itemshop"])[shop]="itemshop/crystal.shp";
            var stackables=(Dictionary<long,string>)indices["stackable"];
            const string common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
            texts[stackables[crystal]="stackable/crystal.stk"]=common+"[stackable type]\n`[town and dungeon]` 0\n"
                +"[action type]\n`[bakal weapon upgrade cube]` 1\n[trade limit]\n1 `[account]`\n";
            texts[stackables[box]="stackable/box.stk"]=common+"[stackable type]\n`[booster]` 0\n"
                +$"[attach type]\n`[account]`\n[need material]\n{crystal} 1\n[/need material]\n";
        });
        var buyer=CashOwlPurchaseTests.Character;
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var payment=catalog.ResolveNpc(buyer,npc,shop,box).Purchase!.Payments.Single();
        Check.True(payment is {Count:1,Template.TradePolicy:{Limit:1,AccountAfterTrade:true}});
        var grant=LocalGiftBoxRules.Grant(payment.Template,2,Now);
        var fresh=new LocalItemAsset(Guid.NewGuid(),payment.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
        var traded=LocalItemTradeRules.AdvanceTransfer(fresh with {InstanceId=Guid.NewGuid(),Count=2});
        if(useCargo)traded=traded with {Location=12,Slot=0};
        var trade=traded.Attributes.TradeState!;
        Check.Equal(1,trade.Completed);
        uint count=useCargo?2u:1u;
        var proof=new LocalNpcPurchaseProof(new(1,box,count,npc,shop),Now,0);
        LocalAssetsSnapshot Before(LocalItemAsset row)=>new(account.OwnerGuid,1,buyer.Id,0,[])
            {AccountCargoCapacity=8,Items=useCargo?[fresh,row]:[row]};
        var before=Before(traded);
        var plan=LocalNpcPurchaseRules.Plan(account,before,proof,catalog);
        LocalNpcPurchaseRules.Validate(account,before,buyer,plan.Assets,proof,catalog);
        Check.Equal(count,plan.Assets.Items.Single(r=>r.Template.TemplateId==box).Count);
        Check.True(LocalItemRules.Same(traded with {Count=1},plan.Assets.Items.Single(r=>r.Template.TemplateId==crystal)));
        Check.Equal(before.Gold,plan.Assets.Gold);
        Check.Throws<InvalidDataException>(()=>LocalItemTradeRules.AdvanceTransfer(plan.Assets.Items.Single(r=>r.Template.TemplateId==crystal)));
        foreach(var invalid in new[]{
            traded with {Attributes=traded.Attributes with {Locked=true}},
            traded with {Attributes=traded.Attributes with {TradeState=trade with {Completed=2}}},
            traded with {Attributes=traded.Attributes with {TradeState=trade with {ResourceHash=new string('C',64)}}},
            traded with {Template=traded.Template with {TemplateId=10340903,AccountAfterFirstTrade=false,TradePolicy=null},Attributes=traded.Attributes with {TradeState=null}}})
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,Before(invalid),proof,catalog));
        return Task.CompletedTask;
    }
    private static Task PurchasePlacement()
    {
        var buyer=CashOwlPurchaseTests.Character;
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var catalog=Catalog();
        var rule=Offer(catalog,buyer).Purchase!;
        var proof=new LocalNpcPurchaseProof(new(10,10,2,1,2),Now,0);
        LocalItemAsset Stack(LocalItemTemplate template,uint count,ushort slot)
        {
            var grant=LocalGiftBoxRules.Grant(template,count,Now);
            return new(Guid.NewGuid(),template,count,template.AccountCommonInventory?(byte)45:(byte)0,slot,grant.Attributes,grant.Raw119,[]);
        }
        var quick=Stack(rule.Product,4,3);
        var bag=Stack(rule.Product,4,66);
        var payment=rule.Payments.Single(p=>!p.Template.AccountCommonInventory).Template;
        var common=rule.Payments.Single(p=>p.Template.AccountCommonInventory).Template;
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,buyer.Id,0,[])
        {
            Gold=500,BagExpansion=0,Items=[quick,bag,Stack(payment,5,121),Stack(payment,1,122),Stack(common,6,0)]
        };
        LocalAssetsSnapshot Buy(LocalAssetsSnapshot snapshot)
        {
            var plan=LocalNpcPurchaseRules.Plan(account,snapshot,proof,catalog);
            LocalNpcPurchaseRules.Validate(account,snapshot,buyer,plan.Assets,proof,catalog);
            return plan.Assets;
        }
        var after=Buy(before);
        Check.True(LocalItemRules.Same(quick,after.Items.Single(item=>item.Slot==3)));
        Check.True(LocalItemRules.Same(bag with {Count=5},after.Items.Single(item=>item.Slot==66)));
        Check.Equal(1u,after.Items.Single(item=>item.Slot==65).Count);
        Check.Equal(490L,after.Gold);Check.Equal(2u,after.Items.Single(item=>item.Location==45).Count);
        Check.True(!after.Items.Any(item=>item.Template==payment));
        var tampered=after with {Items=after.Items.Select(item=>item.Slot==65?item with {Slot=4}:item).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Validate(account,before,buyer,tampered,proof,catalog));

        var full=before with {Items=before.Items.Where(item=>item.Slot!=66)
            .Concat(Enumerable.Range(65,32).Select(slot=>Stack(rule.Product,5,(ushort)slot))).ToImmutableArray()};
        var fallback=Buy(full);
        Check.True(LocalItemRules.Same(quick with {Count=5},fallback.Items.Single(item=>item.Slot==3)));
        Check.Equal(1u,fallback.Items.Single(item=>item.Slot==4).Count);
        var packed=full with {Items=full.Items.AddRange(Enumerable.Range(4,5).Select(slot=>Stack(rule.Product,5,(ushort)slot)))};
        Check.Throws<InvalidDataException>(()=>Buy(packed));
        Check.Equal(500L,packed.Gold);Check.Equal(4u,packed.Items.Single(item=>item.Slot==3).Count);
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN B33 shop MySQL partial repurchase retains the original bag sorting lock after reconnect",
            ()=>RepurchaseFlow(true,false,layout:SaleLayout.Partial,sortLock:true));
        yield return("110CN B17 shop MySQL C310 restores only the sold quantity and persists gold and fresh identity",()=>RepurchaseFlow(true,false));
        yield return("110CN B12 trade MySQL spring exchange rechecks a cold character and replays only the exact last payment",
            Client110ExchangePaymentItemTests.PaymentMySql);
        yield return("110CN B12 trade MySQL repeated C2100 after quest acceptance preserves both the quest and the payment",
            ()=>Client110ExchangePaymentItemTests.PaymentHostReplay(false));
        yield return("110CN B12 trade MySQL C2100 after a full sequence wrap performs a new exchange",
            ()=>Client110ExchangePaymentItemTests.PaymentHostReplay(true));
        yield return("110CN B12 trade MySQL C2100 rejects changed retry quantities, replays the original ACK and accepts the next sequence",
            ()=>Client110ExchangePaymentItemTests.PaymentHostReplay(false,conflictingRetry:true));
        yield return("110CN B9 trade MySQL valor trace medal exchange honors suppressed weekly source expiry",()=>ValorTraceShop(true,historicalGold:false));
        yield return("110CN B9 trade MySQL valor trace gold exchange honors suppressed weekly source expiry",()=>ValorTraceShop(true,historicalGold:true));
        yield return("110CN GaeBolg MySQL selected lobby exchanges and box opening preserve rollback replay and reconnect",GaeBolgExchangeMySql);
        yield return("Challenge shop MySQL selected lobby exchange preserves position quotas rollback replay and reconnect",ChallengeShopFlow);
        yield return("Challenge shop real TCP21 and707 publish committed counts and inventory in the selected lobby",ChallengeShopTcp);
        yield return("Raid shop MySQL refund restores only current quota with rollback replay and cold reconnect",RaidRefund);
        yield return("110CN valor trace MySQL gold and medal counters survive committed inventory changes",ValorTraceShopMySql);
        yield return("NPC MySQL purchase mixed gold, material stacks, common currency, expiry and eligibility",Payments);
        yield return("NPC MySQL guild coin classification debits character inventory and rejects changed duplicate types",GuildPayment);
        yield return("NPC MySQL account and character daily weekly monthly lifetime quotas persist independently",Quotas);
        yield return("NPC MySQL simultaneous character daily and account weekly quotas share one commit",CombinedQuotas);
        yield return("NPC MySQL purchase SQL rollback, cold grant identity, stale owner, replay and period cancellation",Transactions);
        yield return("NPC purchase real TCP common currency without quota and character quota cold reconnect",CommerceIntegrationTests.NpcPurchasesTcp);
        yield return("NPC purchase real TCP account common product ACK row and45 snapshot cold reconnect",CommerceIntegrationTests.NpcCommonProductTcp);
        yield return("NPC purchase rejection diagnostics correlate shop product and rule failures to TCP requests",CommerceIntegrationTests.NpcPurchaseRejectionDiagnostics);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("NPC actual regional PVF material costs and period quotas retain complete templates",Actual);
        yield return("Operation Hope conversion book exchange and return pot restore eight mutated fragments",HopeConversionExchange);
    }
    private static Task ShopPages()
    {
        const string pages="[NPC]\n1\n[type]\n`[etc shop]`\n[hide tab list]\n1\n[show account common inventory item on itemshop]\n12\n[sell info]\n[use category]\n`basic job`\n[tab]\n`flat`\n[item list]\n10 -1 -2 11\n[/item list]\n[/tab]\n[tab]\n`hidden`\n[item list]\n99\n[/item list]\n[/tab]\n[tab]\n`job`\n[category entry]\n[id]\n0\n[item list]\n20\n[/item list]\n[/category entry]\n[category entry]\n[id]\n1\n[item list]\n21\n[/item list]\n[/category entry]\n[/tab]\n[/sell info]\n";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(pages,0).SetEquals(new long[]{10,11,20}));
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(pages,1).SetEquals(new long[]{10,11,21}));
        foreach(string invalid in new[]{pages.Replace("[hide tab list]\n1","[hide tab list]\n3"),pages.Replace("-2","-3"),
            pages.Replace("`basic job`","`expert job`"),pages.Replace("[/tab]\n","")})
            Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.ParseProducts(invalid,0));
        return Task.CompletedTask;
    }
    private static async Task GuildPayment()
    {
        LocalCommerceCatalog Guild(string last="quest")=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["stackable/local.stk"]+="[need material]\n490011648 3\n[/need material]\n";
            ((Dictionary<long,string>)indices["stackable"])[490011648]="stackable/guild.stk";
            texts["stackable/guild.stk"]="[stackable type]\n`[material]` 0\n[stackable type]\n`["+last+"]` 0\n[attach type]\n`[trade]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        });
        var catalog=Guild();await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,catalog,Now,12);
        var payment=Offer(catalog,f.Account.Selected!).Purchase!.Payments.Single().Template;
        Check.Equal((ushort)177,payment.FirstBagSlot);Check.True(!payment.AccountCommonInventory);
        await Buy(f,Executor(f,catalog,()=>Now),new(20,10,2,1,2));
        var remaining=f.Assets.Items.Single(row=>row.Template.TemplateId==490011648);
        Check.Equal((byte)0,remaining.Location);Check.Equal(6u,remaining.Count);
        Check.Throws<InvalidDataException>(()=>Offer(Guild("material"),f.Account.Selected!));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static Task NpcEquipmentPurchaseLevel()
    {
        const uint npc=486,shop=247,staff=106030639;
        var baseProduct=Offer(Catalog(),CashOwlPurchaseTests.Character).Purchase!.Product;
        var equip=baseProduct with {TemplateId=staff,Kind=LocalItemKind.Weapon,FirstBagSlot=9,LastBagSlot=64,MinimumLevel=95,StackLimit=1,UsableJobs=ushort.MaxValue,WornSlot=12,MaximumDurability=38,TradePolicy=null};
        var offer=new LocalNpcOffer(staff,1,true){Purchase=new(equip,[],null,0)};
        var restrictedOffer=new LocalNpcOffer(staff,1,true){Purchase=new(equip,[],null,95)};
        LocalAccountSnapshot AccountFor(byte level)
        {
            var character=CashOwlPurchaseTests.Character with {Level=level};
            return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        }
        var account90=AccountFor(90);
        var before=new LocalAssetsSnapshot(account90.OwnerGuid,1,account90.Selected!.Id,0,[]){Gold=10000};
        var proof=new LocalNpcPurchaseProof(new(1,staff,1,npc,shop),Now,500000000);

        // 未配置 [purchase minimum level] 时装备不再受穿戴等级 95 限制；显式配置后按购买门槛拦截。
        var plan=LocalNpcPurchaseRules.Plan(account90,before,proof,new FixedOfferCatalog(offer));
        Check.Equal(9999L,plan.Assets.Gold);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account90,before,proof,new FixedOfferCatalog(restrictedOffer)));
        var account95=AccountFor(95);
        var before95=before with {Owner=account95.OwnerGuid,CharacterId=account95.Selected!.Id};
        Check.Equal(9999L,LocalNpcPurchaseRules.Plan(account95,before95,proof,new FixedOfferCatalog(restrictedOffer)).Assets.Gold);

        // 非装备商品仍取 [minimum level] 与 [purchase minimum level] 的较大值。
        var stack=baseProduct with {MinimumLevel=95,StackLimit=99};
        var stackOffer=new LocalNpcOffer(stack.TemplateId,1,false){Purchase=new(stack,[],null,0)};
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account90,before,proof with {QualitySeed=0,Request=proof.Request with {Template=stack.TemplateId}},new FixedOfferCatalog(stackOffer)));
        return Task.CompletedTask;
    }
    private sealed class FixedOfferCatalog(LocalNpcOffer offer):ILocalCommerceCatalog
    {
        public bool AllowsAccountCargoPurchaseMaterials=>false;
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>offer;
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)=>offer;
        public LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint template)=>throw new NotImplementedException();
        public void RequireNpc(LocalCharacter character,uint npc){}
        public void RequireSale(LocalCharacter character,uint npc,uint shop){}
        public void RequireDisassembly(LocalCharacter character,uint npc){}
        public uint SalePrice(uint template)=>10;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>ImmutableDictionary<uint,uint>.Empty;
        public IReadOnlyDictionary<uint,uint> NpcDisassemblyRewards(uint template)=>ImmutableDictionary<uint,uint>.Empty;
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotImplementedException();
        public LocalCashPackageOffer ResolvePackage(uint template)=>throw new NotImplementedException();
        public LocalAccountCargoDefinition? AccountCargo=>null;
    }
    private static async Task Payments()
    {
        var catalog=Catalog();await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,catalog,Now,12);
        var offer=Offer(catalog,f.Account.Selected!);var proof=new LocalNpcPurchaseProof(new(10,10,2,1,2),Now,0);
        var before=f.Assets;var plan=LocalNpcPurchaseRules.Plan(f.Account,before,proof,catalog);
        Check.Equal(490L,plan.Assets.Gold);Check.Equal(6L,plan.Assets.Items.Where(r=>r.Template.TemplateId==11).Sum(r=>(long)r.Count));
        Check.Equal(8u,plan.Assets.Items.Single(r=>r.Location==45).Count);
        var product=plan.Assets.Items.Single(r=>r.Template.TemplateId==10);
        Check.Equal(2u,product.Count);Check.Equal(Now.AddDays(3).ToUnixTimeSeconds(),product.Attributes.ExpiresAt!.Value);
        Check.Equal(offer.Purchase!.Product,product.Template);Check.Equal(Guid.Empty,product.InstanceId);Check.Equal(119,product.Raw119.Length);
        // A purchase may consume several bag stacks, but not locked, expired or warehouse rows.
        foreach(string invalid in new[]{"missing","locked","expired","warehouse"})
        {
            var rows=before.Items.Select(r=>r.Template.TemplateId!=11?r:invalid switch
            {"missing"=>r with {Count=1},"locked"=>r with {Attributes=r.Attributes with {Locked=true}},
                "expired"=>r with {Attributes=r.Attributes with {ExpiresAt=Now.ToUnixTimeSeconds()}},_=>r with {Location=2,Slot=(ushort)(r.Slot-121)}}).ToImmutableArray();
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before with {Items=rows},proof,catalog));
        }
        foreach(var request in new[]{proof.Request with {Count=0},proof.Request with {Count=65536},proof.Request with {Npc=2},proof.Request with {Shop=1}})
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before,new(request,Now,0),catalog));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before with {Gold=9},proof,catalog));
        var grant=LocalGiftBoxRules.Grant(offer.Purchase.Product,5,Now);
        var occupied=Enumerable.Range(65,56).Concat(Enumerable.Range(3,6)).Select(slot=>new LocalItemAsset(Guid.NewGuid(),grant.Template,5,0,(ushort)slot,grant.Attributes,grant.Raw119,grant.Detail));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before with {Items=before.Items.AddRange(occupied)},proof,catalog));
        var bought=await Buy(f,Executor(f,catalog,()=>Now),proof.Request);Check.True(bought.RefreshCommonInventory);
        Check.True(f.Assets.Items.Single(row=>row.Template.TemplateId==10).InstanceId!=Guid.Empty);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task LegacyNpcWeek(bool crossMonday)
    {
        var catalog=Catalog(Quota(true,"weekly"),common:false);
        await using var f=await QuestCinematicTests.Fixture.Create("npc-legacy-clock");
        var transition=new DateTimeOffset(2026,10,22,6,0,0,TimeSpan.FromHours(8));
        var monday=transition.AddDays(-3);
        var now=crossMonday?monday.AddSeconds(-1):transition;
        await Seed(f,catalog,now);
        uint key=LocalNpcPurchaseRules.Counter(10);
        long legacy=transition.AddDays(-7).ToUnixTimeSeconds();
        f.Sql($"INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',{key},{legacy},2)");
        await f.Reconnect(Guid.NewGuid());
        var executor=Executor(f,catalog,()=>now);
        var request=new LocalNpcBuyCommand(71,10,1,1,2);
        CommandEffect? failure;
        using(var prepared=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
        {
            Check.True(prepared is not null);
            now=crossMonday?monday:transition.AddSeconds(-1);
            failure=prepared!.Commit();
        }
        await f.Reconnect(Guid.NewGuid());
        if(crossMonday)
        {
            Check.True(failure is null);
            Check.Equal(new LocalCashPurchaseCount(legacy,3),f.Assets.CashPurchases[key]);
        }
        else
        {
            Check.Equal(new LocalCashPurchaseCount(legacy,2),f.Assets.CashPurchases[key]);
            Check.True(failure?.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.PersistenceFailure});
            now=transition;
            await Buy(f,executor,request);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(new LocalCashPurchaseCount(monday.ToUnixTimeSeconds(),1),f.Assets.CashPurchases[key]);
        }
        Check.Equal(1u,f.Assets.Items.Single(item=>item.Template.TemplateId==10).Count);
    }

    private static async Task Quotas()
    {
        foreach(bool accountLimit in new[]{false,true})foreach(var (name,period) in new[]{("daily",LocalCashPurchasePeriod.Daily),("weekly",LocalCashPurchasePeriod.Weekly),("monthly",LocalCashPurchasePeriod.Monthly),("accumulate",LocalCashPurchasePeriod.Lifetime)})
        {
            var catalog=Catalog(Quota(accountLimit,name));await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,catalog,Now);
            var executor=Executor(f,catalog,()=>Now);await Buy(f,executor,new(10,10,2,1,2));
            var limit=Offer(catalog,f.Account.Selected!).Purchase!.Limit!;Check.Equal(period,limit.Period);Check.Equal(accountLimit,limit.Account);
            Check.Equal(2u,LocalNpcPurchaseRules.Window(f.Account.Selected!,f.Assets,10,limit,Now).Used);
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(11,10,2,1,2),Now,0),catalog));
            await Buy(f,executor,new(12,10,1,1,2));await f.Reconnect(Guid.NewGuid());
            Check.Equal(3u,LocalNpcPurchaseRules.Window(f.Account.Selected!,f.Assets,10,limit,Now).Used);
            Check.Equal(3L,f.Assets.Items.Where(r=>r.Template.TemplateId==10).Sum(r=>(long)r.Count));
            var other=f.Account.Selected! with {Id=2,Gameplay=f.Account.Selected.Gameplay with {NpcPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty}};
            Check.Equal(accountLimit?3u:0u,LocalNpcPurchaseRules.Window(other,f.Assets with {CharacterId=2},10,limit,Now).Used);
            var later=Now.AddMonths(2);Check.Equal(period==LocalCashPurchasePeriod.Lifetime?3u:0u,LocalNpcPurchaseRules.Window(f.Account.Selected!,f.Assets,10,limit,later).Used);
            var counts=LocalNpcPurchaseRules.Counts(f.Account.Selected!,f.Assets,[Offer(catalog,f.Account.Selected!)],Now);
            Check.Equal(accountLimit?(byte)2:(byte)0,counts.Single().Group);Check.Equal(3,counts.Single().Purchased);
            Check.True(accountLimit?f.Account.Selected.Gameplay.NpcPurchases.IsEmpty:!f.Assets.CashPurchases.ContainsKey(LocalNpcPurchaseRules.Counter(10)));
        }
    }
    private static async Task Transactions()
    {
        var now=Now;var catalog=Catalog(Quota(true,"daily"));await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,catalog,now);
        var before=f.Assets;var request=new LocalNpcBuyCommand(11,10,2,1,2);var proof=new LocalNpcPurchaseProof(request,now,0);
        var plan=LocalNpcPurchaseRules.Plan(f.Account,before,proof,catalog);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(f.Account,before,plan.Character,plan.Assets));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Validate(f.Account,before,plan.Character,plan.Assets with {Gold=before.Gold},proof,catalog));
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_npc_quota BEFORE INSERT ON local_cash_purchases FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='NPC quota rollback'
            """);
        var executor=Executor(f,catalog,()=>now);string facts=await f.ReadFactsAsync();
        var failed=await executor.ExecuteAsync(request,f.Context(),default);Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_npc_quota");
        var purchased=await Buy(f,executor,request);var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalCommerceReplay),purchased.Replay!);
        var replay=await executor.ExecuteAsync(request,new(f.Account.OwnerGuid,new(true,0,null,states)),default);
        Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
        var oldAccount=f.Account;var oldAssets=f.Assets;await f.Reconnect(Guid.NewGuid());
        Check.Equal(oldAssets.Gold,f.Assets.Gold);
        Check.Equal(oldAssets.Items.Single(row=>row.Template.TemplateId==10).InstanceId,
            f.Assets.Items.Single(row=>row.Template.TemplateId==10).InstanceId);
        Check.Equal(oldAssets.CashPurchases[LocalNpcPurchaseRules.Counter(10)],f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(10)]);
        Check.Equal(oldAssets.Receipts.Count,f.Assets.Receipts.Count);
        var stale=await executor.ExecuteAsync(request with {Sequence=12},new(oldAccount.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),oldAccount).Add(typeof(LocalAssetsSnapshot),oldAssets))),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
        now=now.AddDays(1);var boundary=await executor.ExecuteAsync(request with {Sequence=13},f.Context(),default);
        using(var prepared=boundary.Prepared){Check.True(prepared is not null);now=now.AddDays(1);Check.True(prepared!.Commit() is not null);}
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static Task RaidRefund()=>RaidRefund(useMySql:true);
    private static async Task RaidRefund(bool useMySql,bool weeklyOnly=false)
    {
        var catalog=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/additionalraidreward.etc"]="[shop list]\n[shop]\n[item shop]\n2\n[npc index]\n1\n[/shop]\n[/shop list]\n";
            texts["itemshop/local.shp"]="[type]\n`[etc shop]`\n[sell info]\n[tab]\n`shop`\n[item list]\n10 11\n[/item list]\n[/tab]\n[/sell info]\n";
            const string stack="[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n10\n";
            string scope=weeklyOnly?"":"`character` `daily` 3 ";
            texts["stackable/local.stk"]=stack+"[price]\n5\n[purchase limit]\n"+scope+"`account` `weekly` 4\n[/purchase limit]\n";
            ((Dictionary<long,string>)indices["stackable"])[11]="stackable/refund.stk";
            texts["stackable/refund.stk"]=stack+"[refund purchase item]\n10\n[need material]\n10 1\n[/need material]\n";
        });
        await using var f=useMySql ? await QuestCinematicTests.Fixture.CreateMySql()
            : await QuestCinematicTests.Fixture.Create("raid-refund-rollback");
        await f.Position(38,0,100,100);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:50));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var now=Now;var executor=Executor(f,catalog,()=>now);uint key=LocalNpcPurchaseRules.Counter(10);
        await Buy(f,executor,new(1,10,2,1,2));
        if(!weeklyOnly)Check.Equal(2u,f.Account.Selected!.Gameplay.NpcPurchases[10].Count);
        Check.Equal(2u,f.Assets.CashPurchases[key].Count);
        var request=new LocalNpcBuyCommand(2,11,1,1,2);
        var rollback=DateTimeOffset.FromUnixTimeSeconds((weeklyOnly
            ?LocalCashPurchaseLimits.WeekStart(now):LocalCashPurchaseLimits.DayStart(now))-1);
        // Re-planning at the earlier instant already rejects the future source quota.
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(request,rollback,0),catalog));
        var priorGold=f.Assets.Gold;
        var priorQuota=f.Assets.CashPurchases[key];
        CommandEffect? rolledBack;
        using(var prepared=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
        {
            var proposed=(LocalCommerceOutcome)prepared!.Success.Outcome!;
            Check.Equal(1u,proposed.Assets!.CashPurchases[key].Count);
            if(!weeklyOnly)Check.Equal(1u,proposed.Account.Selected!.Gameplay.NpcPurchases[10].Count);
            now=rollback;
            rolledBack=prepared.Commit();
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(priorQuota,f.Assets.CashPurchases[key]);
        if(!weeklyOnly)Check.Equal(2u,f.Account.Selected!.Gameplay.NpcPurchases[10].Count);
        Check.Equal(priorGold,f.Assets.Gold);
        Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==10).Count);
        Check.True(!f.Assets.Items.Any(r=>r.Template.TemplateId==11));
        Check.True(rolledBack?.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.PersistenceFailure});
        now=Now;
        if(weeklyOnly)
        {
            await Buy(f,executor,request);
            Check.Equal(1u,f.Assets.CashPurchases[key].Count);
            return;
        }
        using(var prepared=(await executor.ExecuteAsync(request,f.Context(),default)).Prepared)
        {
            Check.True(prepared is not null);now=now.AddDays(1);
            Check.True(prepared!.Commit() is not null);
        }
        var refunded=await Buy(f,executor,request);
        Check.Equal(0,refunded.ExchangeCounts.Single(r=>r.Product==10&&r.Group==0).Purchased);
        Check.Equal(1,refunded.ExchangeCounts.Single(r=>r.Product==10&&r.Group==2).Purchased);
        var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),refunded.Replay!)}};
        var replayed=await executor.ExecuteAsync(request,context,default);
        Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replayed.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(1u,f.Assets.CashPurchases[key].Count);
        Check.Equal(1u,f.Assets.Items.Single(r=>r.Template.TemplateId==11).Count);
        await Buy(f,executor,request with {Seq=3});
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(0u,f.Assets.CashPurchases[key].Count);
        Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==11).Count);
    }
    private static async Task CombinedQuotas()
    {
        var now=Now;var catalog=Catalog("[purchase limit]\n`character` `daily` 2 `account` `weekly` 3\n[/purchase limit]\n");
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,catalog,now);
        var rule=Offer(catalog,f.Account.Selected!).Purchase!;Check.Equal(1,rule.AdditionalLimits.Length);
        var executor=Executor(f,catalog,()=>now);await Buy(f,executor,new(10,10,2,1,2));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(11,10,1,1,2),now,0),catalog));
        Check.Equal(2u,f.Account.Selected!.Gameplay.NpcPurchases[10].Count);Check.Equal(2u,f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(10)].Count);
        now=now.AddDays(1);await Buy(f,executor,new(12,10,1,1,2));await f.Reconnect(Guid.NewGuid());
        Check.Equal(1u,f.Account.Selected!.Gameplay.NpcPurchases[10].Count);Check.Equal(3u,f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(10)].Count);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(13,10,1,1,2),now,0),catalog));
        var counts=LocalNpcPurchaseRules.Counts(f.Account.Selected!,f.Assets,[Offer(catalog,f.Account.Selected!)],now);
        Check.Equal(2,counts.Length);Check.Equal(1,counts.Single(row=>row.Group==0).Purchased);Check.Equal(3,counts.Single(row=>row.Group==2).Purchased);
    }
    private static Task OzmaConverterWire()
    {
        var siroco=Convert.FromHexString("0000000000000000000000000011001200130041000500");
        var equip=LocalSirocoConverterPackets.Read(siroco);
        Check.Equal((ushort)65,equip.DeviceSlot);Check.Equal((ushort)5,equip.Set);
        Check.True(equip.MaterialSlots.SequenceEqual(new ushort[]{17,18,19}));
        Check.Throws<ProtocolException>(()=>LocalSirocoConverterPackets.Read(siroco[..^1]));
        siroco[12]=1;Check.Throws<ProtocolException>(()=>LocalSirocoConverterPackets.Read(siroco));
        siroco[12]=0;siroco[21]=6;Check.Throws<ProtocolException>(()=>LocalSirocoConverterPackets.Read(siroco));
        Check.Bytes(Convert.FromHexString("010E00443322110500"),LocalSirocoConverterPackets.Success(14,0x11223344,5));
        Check.Bytes(Convert.FromHexString("000100"),LocalSirocoConverterPackets.Failure(1));
        var bytes=Convert.FromHexString("00000000000000000000000000410042004200000000007B00");
        var command=LocalOzmaPatternConverterPackets.Read(bytes);
        Check.Equal((ushort)123,command.DeviceSlot);Check.True(command.MaterialSlots.SequenceEqual(new ushort[]{65,66,66}));
        Check.Throws<ProtocolException>(()=>LocalOzmaPatternConverterPackets.Read(bytes[..^1]));
        foreach(int field in new[]{0,12,19,22})
        {
            var altered=bytes.ToArray();altered[field]=1;
            Check.Throws<ProtocolException>(()=>LocalOzmaPatternConverterPackets.Read(altered));
        }
        Check.Bytes(Convert.FromHexString("0142004433221103"),LocalOzmaPatternConverterPackets.Success(66,0x11223344));
        Check.Bytes(Convert.FromHexString("000100"),LocalOzmaPatternConverterPackets.Failure(1));
        const string table="[epic item converter table][group][index] 3[material count] 3[type] `stackable`[item list]1 2 3[/item list][/group][/epic item converter table]";
        Check.True(LocalOzmaPatternConverterCatalog.Parse(table).SequenceEqual(new uint[]{1,2,3}));
        foreach(string bad in new[]{table.Replace("1 2 3","1 2 2"),table.Replace("count] 3","count] 4"),table+"[group]"})
            Check.Throws<InvalidDataException>(()=>LocalOzmaPatternConverterCatalog.Parse(bad));
        return Task.CompletedTask;
    }
    private static Task WireAndResources()
    {
        Check.Bytes(Convert.FromHexString("01010000000A00000002000000010000000B00000003000000010000000C00000004000000010000000D00000005000000"),
            LocalFateExchangePackets.NpcCounts707([(3,13,5),(1,11,3),(0,10,2),(2,12,4)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.NpcCounts707([(4,10,0)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.NpcCounts707([(0,10,-1)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.NpcCounts707([(0,10,0),(0,10,1)]));
        var c=TownRouteCatalogTests.Character(100) with {Town=38,Area=0};
        foreach(var (reset,period) in new[]{("",LocalCashPurchasePeriod.Lifetime),("[reset daily purchase item]\n",LocalCashPurchasePeriod.Daily),("[reset monthly purchase item]\n",LocalCashPurchasePeriod.Monthly)})
        {
            var offer=Offer(Catalog("[daily purchase limit]\n`account` 3\n"+reset),c);
            Check.Equal(period,offer.Purchase!.Limit!.Period);Check.True(!offer.Purchase.Limit.Legacy);
        }
        foreach(string invalid in new[]{"[purchase limit]\n`account` `mystery` 3\n[/purchase limit]\n","[purchase limit]\n`account` `daily` 0\n[/purchase limit]\n","[need material]\n11 1\n[/need material]\n"})
            Check.Throws<InvalidDataException>(()=>Offer(Catalog(suffix:invalid),c));
        const string material="[stackable type]\n`[material]` 2\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n100\n";
        var template=LocalPvfGiftItemTemplates.Parse(812345,false,material,new string('A',64));
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);Check.Equal(100u,template.StackLimit);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(812345,false,material.Replace("`[material]` 2","`[material]` 3"),new string('A',64)));
        string common=material.Replace("`[material]` 2","`[material]` 0")+"[stack in account common item inventory]\n";
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(812345,false,common,new string('A',64)));
        Check.True(LocalPvfGiftItemTemplates.Parse(812345,false,common,new string('A',64)).AccountCommonInventory);
        // Mixed shop roots must not turn repeated unrelated types into specialized use permissions.
        var texts=new Dictionary<string,string>();
        var stackables=new Dictionary<long,string>();
        string[] families=["`[material]` 0","`[dye]` 0","`[upgradable legacy]` 1","`[enchant waste]` 0"];
        for(int i=0;i<families.Length;i++)
        {
            string path="mixed/"+i;stackables[9000+i]=path;
            texts[path]="[stackable type]\n"+families[i]+"\n[stackable type]\n`[quest]` 0\n";
        }
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",stackables}};
        uint[] roots=[9000,9001,9002,9003];
        var dyes=LocalAvatarDyeCatalog.Parse(texts,indices);Check.Equal(0,dyes.Prepare(roots));
        Check.True(dyes.UnavailableReasons.ContainsKey(9001));Check.True(!dyes.UnavailableReasons.ContainsKey(9000));
        var lottery=new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts,indices));Check.Equal(0,lottery.Prepare(roots));
        Check.True(lottery.Unavailable.ContainsKey(9002));Check.True(!lottery.Unavailable.ContainsKey(9000));
        var craft=LocalEquipmentCraftCatalog.Parse(texts,indices);Check.Equal(0,craft.PrepareEnchant(roots));
        Check.True(roots.All(id=>craft.FindEnchant(id) is null));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        // Match the startup combination: all commerce roots enter both specialized catalogs.
        var random=new LocalPvfRandomBoxCatalog(provider);random.Prepare(catalog.TemplateIds.Prepend(490708133u));items.RegisterGiftTemplates(random.Templates);
        var lucky=new LocalPvfAncientHeroLuckyBoxCatalog(provider);lucky.Prepare(catalog.TemplateIds.Prepend(490708135u));items.RegisterGiftTemplates(lucky.Templates);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);
        catalog.PrepareDyes(catalog.TemplateIds.Concat(catalog.GiftTemplateIds),items);
        catalog.PrepareAvatarAbilityChanges(catalog.TemplateIds.Concat(catalog.GiftTemplateIds),items);
        items.Prepare(catalog.TemplateIds);
        catalog.PrepareLottery(catalog.TemplateIds.Concat(catalog.GiftTemplateIds),items);
        var craft=new LocalEquipmentCraftCatalog(provider);craft.Prepare(items.PreparedTemplateIds);
        var carry=new LocalPlayerMailPolicy(provider,items);carry.Prepare(items.PreparedTemplateIds.Append(2682272u));
        Check.Equal(0L,carry.ItemWeight(2682272));
        foreach(var template in catalog.NpcPurchaseTemplates)Check.Equal(template,items.Get(template.TemplateId));
        var c=TownRouteCatalogTests.Character(100,3149) with {Town=38,Area=1};
        foreach(var (id,cost,limit) in new[]{(490709559u,8u,2u),(490708128u,15u,1u)})
        {
            var rule=catalog.ResolveNpc(c,2,15,id).Purchase!;Check.True(rule is not null);Check.Equal(id,rule!.Product.TemplateId);
            Check.Equal(cost,rule.Payments.Single().Count);Check.Equal(490709560u,rule.Payments.Single().Template.TemplateId);
            Check.True(rule.Payments.Single().Template.AccountCommonInventory);Check.Equal(LocalCashPurchasePeriod.Weekly,rule.Limit!.Period);Check.Equal(limit,rule.Limit.Count);
        }
        // Locate real visible placements from this same archive, rather than inventing a town ID.
        var scenes=provider.ReadIndex("town",1048576).Entries.SelectMany(town=>
            System.Text.RegularExpressions.Regex.Matches(provider.ReadText(town.Value,1048576),@"\[area\]\s*(\d+)\s+`")
                .Select(area=>((ushort)town.Key,ushort.Parse(area.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture)))).ToArray();
        foreach(var (npc,shop,id,material,cost) in new[]{(12u,16u,3299u,3300u,10u),(72u,50u,8219u,3314u,1u)})
        {
            LocalNpcOffer? found=null;
            foreach(var (town,area) in scenes)
            {
                var buyer=TownRouteCatalogTests.Character(100,3156,3159,3161,3194) with {Town=town,Area=area};
                try{found=catalog.ResolveNpc(buyer,npc,shop,id);break;}catch(InvalidDataException){ }
            }
            if(found?.Purchase is not {} rule)throw new InvalidDataException($"Actual NPC {npc} shop {shop} product {id} material purchase is unavailable");
            Check.Equal(id,rule.Product.TemplateId);Check.Equal(material,rule.Payments.Single().Template.TemplateId);Check.Equal(cost,rule.Payments.Single().Count);
        }
        return Task.CompletedTask;
    }
}
