using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

// 110CN etc/tradingsystem.etc（南瓜球 609 / 红尾乔纳森 476）商店闭环：
// C885/ACK885、C21 金币与材料两种购买、底部“物品交换”、C22 收购与日限。
internal static class Client110TradingSystemTests
{
    private static readonly DateTimeOffset Now=new(2026,12,20,16,0,0,TimeSpan.FromHours(8));

    private const string Stack="""
        [stackable type]
        `[material]` 1
        [attach type]
        `[trade]`
        [minimum level]
        1
        [usable job]
        `[all]`
        [/usable job]
        [stack limit]
        1000
        """;

    private const string ShopPage="""
        [NPC]
        2
        [type]
        `[etc shop]`
        [sell info]
        [use category]
        `basic job`
        [category entry]
        [id]
        0
        [item list]
        10
        [/item list]
        [/category entry]
        [/sell info]
        """;

    private static string TradingSystemEtc()=>"""
        [trade item list]
        609 
        [shop title]
        `南瓜球的杂货箱` 
        [item list]
        10158700 6666 1.25 1 
        [/item list]
        [shop item]
        10306130 10158964 10158700 
        [/shop item]
        [/trade item list]

        [trade item list]
        476 
        [shop title]
        `红尾乔纳森礼包` 
        [item list]
        10158700 6666 1.25 1 
        [/item list]
        [shop item]
        10158964 10158700 
        [/shop item]
        [/trade item list]

        [particular trade item list]
        609 6 10306807 -1 10306806 -1 10306344 -1 10306342 -1 10306343 -1 
        [/particular trade item list]

        [particular trade item list]
        476 6 10160299 -1 
        [/particular trade item list]

        [is enable only gold or material]
        10158700 
        [/is enable only gold or material]
        """;

    private static LocalCommerceCatalog Catalog()
    {
        LocalCommerceCatalog? catalog=null;
        _=CommerceTests.FixtureCatalog(prepare:false,change:(texts,indices)=>
        {
            // 城镇同时摆放赛丽亚(2/商店 15) 与南瓜球(609)，用于验证残留 ShopId 不能改写商人身份。
            texts["map/local.map"]="[NPC]\n1 `[left]` 100 100 0\n2 `[left]` 300 300 0\n476 `[left]` 400 400 0\n609 `[left]` 500 500 0\n[/NPC]\n";
            texts["npc/seria.npc"]="[role]\n`[item shop]` 15\n[/role]\n";
            texts["itemshop/seria.shp"]=ShopPage;
            texts["npc/ball.npc"]="[name]\n`南瓜球`\n";
            texts["npc/jonathan.npc"]="[name]\n`红尾乔纳森`\n";
            var npcIndex=(Dictionary<long,string>)indices["npc"];
            npcIndex[2]="npc/seria.npc";
            npcIndex[476]="npc/jonathan.npc";
            npcIndex[609]="npc/ball.npc";
            ((Dictionary<long,string>)indices["itemshop"])[15]="itemshop/seria.shp";

            texts["etc/tradingsystem.etc"]=TradingSystemEtc();

            void Item(uint id,string definition)
            {
                string path=$"stackable/trading-{id}.stk";
                texts[path]=definition;
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
            Item(10312876,Stack);
            Item(10158700,Stack+"\n"+"""
                [need material]
                10312876 1 
                [/need material]
                [sale limit]
                `account` `daily` 80 
                [daily purchase limit]
                `account` 2800 
                [reset daily purchase item]
                [impossible contents]
                `ban redeemitem` 
                [/impossible contents]
                """);
            Item(10158964,Stack+"\n"+"""
                [need material]
                10158700 10 
                [/need material]
                """);
            Item(10306130,Stack+"\n"+"""
                [need material]
                10158700 5 
                [/need material]
                """);
            uint[] particular=[10306807,10306806,10306344,10306342,10306343];
            foreach(uint id in particular)
                Item(id,Stack+"\n"+"""
                    [need material]
                    10306130 12 
                    [/need material]
                    [daily purchase limit]
                    `account` 2 
                    [reset daily purchase item]
                    """);
            Item(10160299,Stack+"\n"+"""
                [need material]
                10158964 9 
                [/need material]
                [daily purchase limit]
                `account` 30 
                [reset daily purchase item]
                """);

            var client=LocalCommerceCatalog.Parse(texts,indices,ResourceBudgetPolicy.Client110);
            client.Prepare();
            catalog=client;
        });
        return catalog??throw new InvalidOperationException("110CN trading system fixture did not prepare");
    }

    private sealed class Templates(Dictionary<uint,LocalItemTemplate> map) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>map.GetValueOrDefault(template);
    }

    private static async Task<QuestCinematicTests.Fixture> Ready(LocalCommerceCatalog catalog)
    {
        var fixture=await QuestCinematicTests.Fixture.Create("trading-system");
        await fixture.Position(38,0,100,100);
        return fixture;
    }

    private static async Task Seed(QuestCinematicTests.Fixture fixture,LocalCommerceCatalog catalog,DateTimeOffset now,
        params (uint Id,uint Count)[] items)
    {
        var templates=catalog.NpcPurchaseTemplates.ToDictionary(template=>template.TemplateId);
        var grants=items.Select(item=>LocalGiftBoxRules.Grant(templates[item.Id],item.Count,now)).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],grants,new(Gold:1000000));
        using var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default);
        write.Commit();
        fixture.Account=write.ProposedAccount;
        fixture.Assets=write.ProposedAssets;
    }

    private static LocalCommerceExecutor Executor(QuestCinematicTests.Fixture fixture,LocalCommerceCatalog catalog,DateTimeOffset now)
        =>new(fixture.AssetsStore,catalog,
            new Templates(catalog.NpcPurchaseTemplates.ToDictionary(template=>template.TemplateId)),
            new FoundationExecutor(),clock:()=>now);

    private static async Task<LocalCommerceOutcome> Run(QuestCinematicTests.Fixture fixture,LocalCommerceExecutor executor,LocalCommerceCommand command)
    {
        var effect=await executor.ExecuteAsync(command,fixture.Context(),default);
        using var prepared=effect.Prepared;
        if(prepared is null)return (LocalCommerceOutcome)effect.Outcome!;
        Check.True(prepared.Commit() is null);
        var outcome=(LocalCommerceOutcome)prepared.Success.Outcome!;
        if(outcome.Result is LocalCommerceStatus.Bought or LocalCommerceStatus.Sold)
        {
            fixture.Account=outcome.Account;
            fixture.Assets=outcome.Assets!;
        }
        return outcome;
    }

    private static uint Count(QuestCinematicTests.Fixture fixture,uint template)
        =>(uint)fixture.Assets.Items.Where(item=>item.Location==0&&item.Template.TemplateId==template).Sum(item=>item.Count);

    private static void Codec()
    {
        uint[] ids=[10306807,10306806,10306344,10306342,10306343];
        byte[] accepted=Client110CommercePackets.TradingSystemOpenAccepted(609,ids);
        Check.Equal(Client110CommercePackets.TradingSystemAcceptedBytes,accepted.Length);
        Check.Equal(193,accepted.Length);
        Check.Equal((byte)1,accepted[0]);
        Check.Equal(609u,BinaryPrimitives.ReadUInt32LittleEndian(accepted.AsSpan(1)));
        Check.Equal(ids.Length,BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(5)));
        for(int index=0;index<Client110CommercePackets.TradingSystemSlotBytes;index++)
            Check.Equal(index<ids.Length?(int)ids[index]:0,BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(9+4*index)));
        Check.True(accepted.AsSpan(129).IndexOfAnyExcept((byte)0)<0);

        byte[] rejected=Client110CommercePackets.TradingSystemOpenRejected(4);
        Check.Equal(3,rejected.Length);
        Check.Equal((byte)0,rejected[0]);

        byte[] padded=new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(padded,609u);
        byte[] logical=Client110PacketCodec.TrimKnownC2SPadding(1,Client110CommercePackets.TradingSystemOpcode,padded);
        Check.Equal(Client110CommercePackets.TradingSystemRequestBytes,logical.Length);
        Check.Equal(609u,Client110CommercePackets.ReadTradingSystem110(logical));

        Check.Throws<ProtocolException>(()=>Client110CommercePackets.ReadTradingSystem110(new byte[3]));
        Check.Throws<ProtocolException>(()=>Client110CommercePackets.TradingSystemOpenAccepted(609,Enumerable.Range(1,31).Select(value=>(uint)value).ToArray()));
        Check.Throws<ProtocolException>(()=>Client110CommercePackets.ReadBuy110(BuildBuy(10158700,1,uint.MaxValue,609,7)));
    }

    private static byte[] BuildBuy(uint item,uint count,uint shop,uint npc,byte kind)
        =>new PacketWriter(17).U32(item).U32(count).U32(shop).U32(npc).U8(kind).Bytes();

    private static void ReadsBuyKind()
    {
        var request=Client110CommercePackets.ReadBuy110(BuildBuy(10158700,3,uint.MaxValue,609,2));
        Check.Equal((byte)2,request.BuyKind);
        Check.Equal(609u,request.Npc);
        Check.Equal(uint.MaxValue,request.Shop);
        Check.Equal((byte)0,Client110CommercePackets.ReadBuy110(BuildBuy(10158700,3,15,609,0)).BuyKind);
    }

    private static void ResolvesTradingMerchant()
    {
        var catalog=Catalog();
        var trade=catalog.TradingSystemTrade??throw new InvalidOperationException("110CN trading system is unavailable");
        Check.True(trade.Merchants.Contains(609));
        Check.True(trade.Merchants.Contains(476));
        Check.Equal(5,trade.ParticularItemIds(609).Length);
        Check.True(trade.ParticularItemIds(609).SequenceEqual(new uint[]{10306807,10306806,10306344,10306342,10306343}));
        Check.True(trade.IsOwned(10158700));
        Check.True(catalog.ProductGaps.IsEmpty,
            string.Join("; ",catalog.ProductGaps.Select(gap=>$"{gap.Npc}/{gap.Item}: {gap.Reason}")));

        var character=new LocalCharacter(1,0,"test",0,1,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        // 残留 ShopId 15 属于赛丽亚；时空石商人必须仍然按 609 解析。
        Check.Equal(2u,catalog.ResolveShopOwnerNpc(15));
        var gold=catalog.ResolveNpc(character,609,uint.MaxValue,10158700);
        Check.True(gold.TradingSystem);
        Check.Equal(8332u,gold.UnitPrice);
        Check.Equal(new LocalNpcMaterialCost(10312876,1),gold.Materials.Single());
        Check.Equal(10158700u,catalog.ResolveNpc(character,609,15,10158700).TemplateId);
        Check.Equal(10u,catalog.ResolveNpc(character,609,15,10158964).Materials.Single().Count);
        Check.Equal(5u,catalog.ResolveNpc(character,609,uint.MaxValue,10306130).Materials.Single().Count);
        Check.Equal(0u,catalog.ResolveNpc(character,609,uint.MaxValue,10306130).UnitPrice);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(character,609,uint.MaxValue,10));
    }

    private static async Task GoldBuy()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now);
        var executor=Executor(fixture,catalog,Now);
        long gold=fixture.Assets.Gold;

        // 客户端不改写 g_shopId：残留 Shop=15 与 0xFFFFFFFF 都必须按 npc=609 处理。
        var residual=new LocalNpcBuyCommand(1,10158700,2,609,15){BuyKind=0};
        var bought=await Run(fixture,executor,residual);
        Check.True(bought.Result==LocalCommerceStatus.Bought,bought.Reason??"purchase rejected");
        Check.Equal(gold-2*8332,fixture.Assets.Gold);
        Check.Equal(2u,Count(fixture,10158700));
        Check.Equal(0u,Count(fixture,10312876));

        var native=new LocalNpcBuyCommand(2,10158700,1,609,uint.MaxValue){BuyKind=1};
        Check.True((await Run(fixture,executor,native)).Result==LocalCommerceStatus.Bought);
        Check.Equal(gold-3*8332,fixture.Assets.Gold);
        Check.Equal(3u,Count(fixture,10158700));
    }

    private static async Task MaterialBuy()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now,(10312876u,5u));
        var executor=Executor(fixture,catalog,Now);
        long gold=fixture.Assets.Gold;

        // buyKind=2 走 [need material] 1 个堇青石，0 金币。
        var exchanged=await Run(fixture,executor,new LocalNpcBuyCommand(1,10158700,3,609,15){BuyKind=2});
        Check.True(exchanged.Result==LocalCommerceStatus.Bought,exchanged.Reason??"exchange rejected");
        Check.Equal(gold,fixture.Assets.Gold);
        Check.Equal(2u,Count(fixture,10312876));
        Check.Equal(3u,Count(fixture,10158700));

        var starved=await Run(fixture,executor,new LocalNpcBuyCommand(2,10158700,4,609,uint.MaxValue){BuyKind=2});
        Check.Equal(LocalCommerceStatus.Rejected,starved.Result);
        Check.Equal(2u,Count(fixture,10312876));
    }

    private static async Task RefinedExchange()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now,(10158700u,20u));
        var executor=Executor(fixture,catalog,Now);
        var refined=await Run(fixture,executor,new LocalNpcBuyCommand(1,10158964,1,609,15){BuyKind=2});
        Check.True(refined.Result==LocalCommerceStatus.Bought,refined.Reason??"refined exchange rejected");
        Check.Equal(10u,Count(fixture,10158700));
        Check.Equal(1u,Count(fixture,10158964));
        // 红尾乔纳森同样只依赖 NPC，不依赖 C21 的 Shop。
        Check.True((await Run(fixture,executor,new LocalNpcBuyCommand(2,10158964,1,476,uint.MaxValue){BuyKind=2})).Result==LocalCommerceStatus.Bought);
        Check.Equal(0u,Count(fixture,10158700));
        Check.Equal(2u,Count(fixture,10158964));
    }

    private static async Task PentagramExchange()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now,(10158700u,10u));
        var executor=Executor(fixture,catalog,Now);
        var coins=await Run(fixture,executor,new LocalNpcBuyCommand(1,10306130,2,609,uint.MaxValue){BuyKind=2});
        Check.True(coins.Result==LocalCommerceStatus.Bought,coins.Reason??"coin exchange rejected");
        Check.Equal(0u,Count(fixture,10158700));
        Check.Equal(2u,Count(fixture,10306130));
    }

    private static async Task ParticularExchange()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now,(10306130u,40u));
        var executor=Executor(fixture,catalog,Now);
        var box=await Run(fixture,executor,new LocalNpcBuyCommand(1,10306807,1,609,uint.MaxValue){BuyKind=2});
        Check.True(box.Result==LocalCommerceStatus.Bought,box.Reason??"particular exchange rejected");
        Check.Equal(28u,Count(fixture,10306130));
        Check.Equal(1u,Count(fixture,10306807));
        Check.True(box.ExchangeCounts.Any(row=>row.Product==10306807&&row.Purchased==1),(box.ExchangeCounts.Length.ToString()));

        Check.True((await Run(fixture,executor,new LocalNpcBuyCommand(2,10306807,1,609,15){BuyKind=2})).Result==LocalCommerceStatus.Bought);
        var limited=await Run(fixture,executor,new LocalNpcBuyCommand(3,10306807,1,609,uint.MaxValue){BuyKind=2});
        Check.Equal(LocalCommerceStatus.Rejected,limited.Result);
        Check.True((limited.Reason??"").Contains("limit",StringComparison.OrdinalIgnoreCase),limited.Reason??"");
        Check.Equal(2u,Count(fixture,10306807));
        Check.Equal(16u,Count(fixture,10306130));
    }

    private static async Task Sale()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now,(10158700u,150u));
        var executor=Executor(fixture,catalog,Now);
        long gold=fixture.Assets.Gold;
        var row=fixture.Assets.Items.Single(item=>item.Location==0&&item.Template.TemplateId==10158700);

        var sold=await Run(fixture,executor,new LocalSellCommand(1,609,15,[new(0,row.Slot,50)])
        {
            AllowClient110Lists=true,NativeRequestPosition=1,NativeRequestIsNew=true
        });
        Check.True(sold.Result==LocalCommerceStatus.Sold,sold.Reason??"sale rejected");
        Check.Equal(gold+50*6666,fixture.Assets.Gold);
        Check.Equal(100u,Count(fixture,10158700));
        // ban redeemitem：不写入回购记录。
        Check.Equal(0,Client110RepurchaseLedger.Current(fixture.Context().Snapshot,fixture.Account).Entries.Length);

        var over=await Run(fixture,executor,new LocalSellCommand(2,609,uint.MaxValue,[new(0,row.Slot,40)])
        {
            AllowClient110Lists=true,NativeRequestPosition=2,NativeRequestIsNew=true
        });
        Check.Equal(LocalCommerceStatus.Rejected,over.Result);
        Check.Equal(100u,Count(fixture,10158700));
    }

    private static async Task OrdinarySaleGuard()
    {
        var catalog=Catalog();
        await using var fixture=await Ready(catalog);
        await Seed(fixture,catalog,Now,(10158700u,3u));
        var executor=Executor(fixture,catalog,Now);
        var row=fixture.Assets.Items.Single(item=>item.Location==0&&item.Template.TemplateId==10158700);
        // 普通商人不得把时空石按 0 金币卖掉吞掉材料。
        var ordinary=await Run(fixture,executor,new LocalSellCommand(1,1,2,[new(0,row.Slot,3)])
        {
            AllowClient110Lists=true,NativeRequestPosition=1,NativeRequestIsNew=true
        });
        Check.Equal(LocalCommerceStatus.Rejected,ordinary.Result);
        Check.Equal(3u,Count(fixture,10158700));
    }

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN trading system C885/ACK885 codec keeps 193B particular-item list and 3B rejection",()=>{Codec();ReadsBuyKind();return Task.CompletedTask;});
        yield return("110CN trading system merchants resolve from tradingsystem.etc instead of the residual shop id",()=>{ResolvesTradingMerchant();return Task.CompletedTask;});
        yield return("110CN NPC 609 buys space-time stones with gold under a residual shop id",GoldBuy);
        yield return("110CN NPC 609 buys space-time stones with cinderglass when buyKind is 2",MaterialBuy);
        yield return("110CN NPC 609 and 476 exchange space-time stones for refined stones",RefinedExchange);
        yield return("110CN NPC 609 exchanges space-time stones for pentagram coins",PentagramExchange);
        yield return("110CN NPC 609 bottom particular exchange honours its daily purchase limit",ParticularExchange);
        yield return("110CN NPC 609 buys space-time stones back at 6666 gold within the daily 80 limit",Sale);
        yield return("110CN trading system items cannot be sold as ordinary zero-gold items",OrdinarySaleGuard);
    }
}
