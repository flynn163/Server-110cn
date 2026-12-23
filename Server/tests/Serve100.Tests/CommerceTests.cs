using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceTests
{
    internal const string CashPackageDefinition="[stackable type]\n`[usable cera package]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[expiration date]\n`2030-10-14 06:00:00`\n[package data]\n490709750 1 490709751 2 490709752 1\n[/package data]\n";
    internal static string CashPackageRewardDefinition(uint id)=>"[stackable type]\n`["+(id==490709750?"waste":"expert town potion")+"]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n"+(id==490709751?100:1)+"\n[stack limit]\n1000\n[expiration date]\n`2030-10-"+(id==490709750?14:28)+" 06:00:00`\n";
    internal const string SaintPackageDefinition="[stackable type]\n`[usable cera package]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[expiration date]\n`2030-12-09 06:00:00`\n[package data]\n490709620 1 490709621 1 490709622 1 490709623 1 490709624 1 490709625 1 490709626 1 490709627 1 490709628 5 490709586 1\n[/package data]\n";
    internal static string SaintPackageRewardDefinition(uint id)=>"[stackable type]\n"+
        (id==490709586?"`[coupon]` 81 0":id==490709628?"`[material]` 0":"`[booster selection]` 0")+
        "\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[expiration date]\n`"+
        (id==490709586?"2030-04-14":"2030-12-09")+" 06:00:00`\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in DisassemblyMaterialTests.Cases())yield return test;
        foreach(var test in CashGiftCatalogTests.Cases())yield return test;
        yield return("Commerce independent100 request and native153 ACK vectors",()=>Run(Wire));
        yield return("Inventory sort20 independent protobuf success rejection and malformed envelope bounds",()=>Run(InventorySortWire));
        yield return("Commerce closed PVF NPC/shop/job/price and recovery restrictions",()=>Run(Catalog));
        yield return("110CN B96 shop sale rejects a partial stack in an unopened slot",()=>SaleCapacity(97,0,false));
        yield return("110CN B96 shop mixed sale refuses the whole batch before adding buyback rows",()=>SaleCapacity(97,0,true));
        yield return("110CN B96 shop valor trace rejects an unopened source before credit and quota",NpcPurchaseTests.ValorTraceSlot);
        yield return("110CN B96 shop expanded sale applies both credits and buyback entries",()=>SaleCapacity(97,8,true));
        yield return("110CN B96 shop quick slot remains eligible for sale and buyback",()=>SaleCapacity(3,0,false));
        yield return("110CN C22 requires a resolved shop owner even for explicit NPC roles",()=>Run(Client110SaleIdentity));
        yield return("110CN C21 keeps unknown awakening shop limits closed on preparation and fallback",()=>Run(Client110AwakeningLimits));
        yield return("110CN B38 shop incomplete bonus rows close only the affected products",()=>Run(Client110BonusEligibility));
        yield return("110CN B38 shop mixed basket rejects missing bonuses and complete checkout persists every grant",Client110BonusCheckout);
        yield return("Commerce native sale quotes cover unlisted equipment and stackables",()=>Run(NativeSale));
        yield return("Commerce equipment monetary value excludes skill container values",()=>Run(EquipmentValue));
        yield return("Commerce zero-price disposal keeps purchase prices and forbidden sale closed",()=>Run(ZeroSaleValue));
        yield return("Player mail independent94/315/324 native fields and explicit reference padding",()=>Run(PlayerMailWire));
        yield return("Mailbox97 full64bit IDs text-only rows and continuation page boundaries",()=>Run(MailboxWire));
        yield return("Cash cart independent native ordinary rows and final-index24B ACK vectors",()=>Run(CashCartWire));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static LocalCommerceCatalog Client110BonusCatalog()
    {
        var rows=Enumerable.Range(61001,6).Select(id=>$"{id} 10 1 0 0 7 `bundle` 0 0");
        return FixtureCatalog(cashSuffix:"[item event third category]\n"+string.Join("\n",rows)+"\n[/item event third category]\n",
            budgetPolicy:ResourceBudgetPolicy.Client110,change:(texts,indices)=>
            {
                string[] bundles=["61001 62001 1 62002 2","61002 62003 1 62999 1","61003 62001 1 62002 0",
                    "61004 62001 1 62002","61005 62001 1","61005 62002 2","61006 62001 65536"];
                texts["etc/chn_cerashop_multibonus.etc"]="[one plus one bonus item info ipg]\n"
                    +string.Concat(bundles.Select(row=>$"[bonus item]\n{row}\n[/bonus item]\n"))+"[/one plus one bonus item info ipg]\n";
                foreach(uint id in new uint[]{62001,62002,62003})
                {
                    string path=$"stackable/bonus-{id}.stk";
                    ((Dictionary<long,string>)indices["stackable"])[id]=path;
                    texts[path]=CashGiftCatalogTests.Definition(CashGiftCatalogTests.Permanent);
                }
            });
    }
    private static void Client110BonusEligibility()
    {
        var catalog=Client110BonusCatalog();
        var buyer=CashOwlPurchaseTests.Character;
        Check.True(catalog.ResolveCash(buyer,61001).BonusItems.SequenceEqual(new LocalCashBonus[]{new(62001,1),new(62002,2)}));
        Check.True(catalog.ResolveCash(buyer,99).BonusItems.IsEmpty);
        foreach(uint sku in new uint[]{61002,61003,61004,61005,61006})
            Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(buyer,sku));
        Check.False(catalog.Client110CashTemplates.Any(item=>item.TemplateId==62003));
    }
    private sealed class BonusItems(LocalCommerceCatalog catalog):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>catalog.Client110CashTemplates.SingleOrDefault(template=>template.TemplateId==id);
    }
    private static async Task Client110BonusCheckout()
    {
        var catalog=Client110BonusCatalog();
        await using var f=await QuestCinematicTests.Fixture.Create("cash-bonuses");
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:14));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        long original=f.Assets.Cera;
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new BonusItems(catalog),new FoundationExecutor());
        var rejected=await executor.ExecuteAsync(new LocalCashBuyCommand(41,[61001,61002]),f.Context(),default);
        using(rejected.Prepared)Check.True(rejected.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(original,f.Assets.Cera);
        Check.False(f.Assets.Items.Any(item=>item.Template.TemplateId is 10 or 62001 or 62002 or 62003));
        using(var prepared=(await executor.ExecuteAsync(new LocalCashBuyCommand(42,61001),f.Context(),default)).Prepared)
            Check.True(prepared is not null&&prepared.Commit() is null);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(original-7,f.Assets.Cera);
        foreach(var (id,count) in new (uint,int)[]{(10,1),(62001,1),(62002,2)})
            Check.Equal(count,f.Assets.Items.Where(item=>item.Template.TemplateId==id).Sum(item=>(int)item.Count));
    }
    private static void Client110SaleIdentity()
    {
        var c=new LocalCharacter(1,0,"test",0,20,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,"");
        var catalog=FixtureCatalog(budgetPolicy:ResourceBudgetPolicy.Client110,change:(texts,indices)=>
        {
            var shops=(Dictionary<long,string>)indices["itemshop"];
            texts["npc/local.npc"]="[role]\n`[item shop]` 2 `[item shop]` 18 `[item shop 2nd]` 1209 `[item shop]` 30 `[limit trading system]` 0\n[/role]\n";
            // 18 has no index entry, 1209 has no script, 30 has no wire owner.
            shops[1209]="itemshop/missing.shp";
            shops[30]="itemshop/empty-owner.shp";texts[shops[30]]="[NPC]\n0\n[sell info]\n[/sell info]\n";
            shops[31]="itemshop/aggregate.shp";texts[shops[31]]="[NPC]\n123\n[sell info]\n[/sell info]\n";
        });
        catalog.RequireSale(c,1,2);
        catalog.RequireSale(c,0,2);
        catalog.RequireSale(c,1,31);
        foreach(var (shop,stage) in new (uint,string)[]{(18,"ShopIndex"),(1209,"ShopScript"),(30,"ShopOwner")})
        {
            Check.True(catalog.MerchantGaps.Any(g=>g.Npc==1&&g.Shop==shop&&g.Stage==stage));
            Check.Equal(0u,catalog.ResolveShopOwnerNpc(shop));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,1,shop));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,0,shop));
        }
    }
    private static void Client110AwakeningLimits()
    {
        var c=new LocalCharacter(1,0,"test",0,20,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,"");
        var catalog=FixtureCatalog(budgetPolicy:ResourceBudgetPolicy.Client110,change:(texts,_)=>
        {
            texts["itemshop/local.shp"]=texts["itemshop/local.shp"].Replace("`basic job`","`2awaakening job`")
                +"[mulit buy limit]\n1\n[not redeem page]\n1\n";
        });
        Check.True(catalog.MerchantGaps.Any(g=>g.Npc==1&&g.Shop==2&&g.Stage=="ShopRules"));
        Check.True(catalog.NpcPurchaseOffers(c,1).IsEmpty);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,1,2,10));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,0,2,10));
    }
    private static async Task SaleCapacity(ushort slot,ushort expansion,bool mixed)
    {
        await using var f=await QuestCinematicTests.Fixture.Create("sale-capacity");
        await f.Position(38,0,100,100);
        var catalog=FixtureCatalog(budgetPolicy:ResourceBudgetPolicy.Client110,change:(texts,_)=>
            texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("[value]\n10\n","[value]\n1000\n"));
        var template=new LocalItemTemplate(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64));
        var source=LocalPlayerTradeTests.Item(5,slot) with {Template=template};
        var open=LocalPlayerTradeTests.Item(3,96) with {Template=template};
        var before=f.Assets with {BagExpansion=expansion,Items=f.Assets.Items.Add(open).Add(source)};
        LocalAssetsRules.Validate(before,f.Account);
        f.Assets=before;
        var store=new Client110BakalRaidTests.InMemoryBakalMailStore();
        store.Seed(f.Account,before);
        var executor=new LocalCommerceExecutor(store,catalog,new CommerceIntegrationTests.Items(),new FoundationExecutor());
        var request=new LocalSellCommand(40,0,2,mixed?[new(0,96,1),new(0,slot,2)]:[new(0,slot,2)])
            {AllowClient110Lists=true,NativeRequestIsNew=true,NativeRequestPosition=40};
        var result=await executor.ExecuteAsync(request,f.Context(),default);
        using var write=result.Prepared;
        if(slot==97&&expansion==0)
        {
            Check.True(write is null&&result.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected,Repurchase:null});
            Check.True(LocalItemRules.SameAssets(before,store.CurrentAssets));
            return;
        }
        Check.True(write is not null&&write.Commit() is null);
        var sold=(LocalCommerceOutcome)write!.Success.Outcome!;
        Check.Equal(LocalCommerceStatus.Sold,sold.Result);
        Check.Equal(mixed?2:1,sold.Repurchase!.Entries.Length);
        Check.True(catalog.SalePrice(source)>0);
        Check.Equal(before.Gold+catalog.SalePrice(source)*(mixed?3L:2L),store.CurrentAssets.Gold);
        Check.Equal(3u,store.CurrentAssets.Items.Single(x=>x.InstanceId==source.InstanceId).Count);
    }
    private static void NativeSale()
    {
        var catalog=FixtureCatalog(change:(texts,indices)=>
        {
            texts["equipment/pricetable.tbl"]="[rate]\n200 150 30\n";
            ((Dictionary<long,string>)indices["equipment"])[2270113]="equipment/jacket.equ";
            texts["equipment/jacket.equ"]="[equipment type]\n`[coat]` 18\n[durability]\n33\n[random option]\n0\n[value]\n42880\n[item group name]\n`lt coat`\n[rarity]\n5\n[grade]\n65\n";
            var stackables=(Dictionary<long,string>)indices["stackable"];
            stackables[11]="stackable/material.stk";
            texts[stackables[11]]="[stackable type]\n`[material]` 0\n[value]\n400\n[add value]\n4\n";
            stackables[12]="stackable/potion.stk";
            texts[stackables[12]]="[stackable type]\n`[waste]` 4\n[price]\n250\n[add price]\n-50\n";
            texts["etc/basicequipmentparameterformula.etc"]="[upgrade linear ability]\n[part]\n`lt coat`\n[rarity]\n5\n[grade section]\n60 70\n[value]\n1000 11000\n[/upgrade linear ability]\n";
            texts["etc/chn_undeletable_item.etc"]="[undeletable item]\n13 \n[/undeletable item]\n";
            foreach(var (id,suffix) in new[]{(13,""),(14,"[attach type]\n`[trade delete]`\n"),(15,"[finish point price]\n5\n"),(16,"[stackable type]\n`[avatar emblem]` 0\n")})
            {stackables[id]=$"stackable/{id}.stk";texts[stackables[id]]="[value]\n500\n"+suffix;}
        });
        var template=new LocalItemTemplate(2270113,LocalItemKind.Equipment,9,64,14,1,33,55,ushort.MaxValue,new string('A',64));
        var jacket=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(0,33),new byte[119].ToImmutableArray(),[]);
        Check.Equal(1157u,catalog.SalePrice(2270113));
        foreach(var (durability,gold) in new (ushort,uint)[]{(33,1157),(16,560),(0,0),(44,1157)})
            Check.Equal(gold,catalog.SalePrice(jacket with {Attributes=new(0,durability)}));
        foreach(var (offset,gold) in new (sbyte,uint)[]{(-10,1157),(1,1184),(6,0)})
            Check.Equal(gold,catalog.SalePrice(jacket with {Raw119=jacket.Raw119.SetItem(88,unchecked((byte)offset))}));
        Check.Equal(80u,catalog.SalePrice(11));
        Check.Equal(40u,catalog.SalePrice(12));
        Check.Throws<InvalidDataException>(()=>catalog.SalePrice(13));
        foreach(uint id in new uint[]{14,15,16})Check.Equal(0u,catalog.SalePrice(id));
    }
    private static void ZeroSaleValue()
    {
        foreach(string suffix in new[]{"","[not for sale]\n1\n","[cannot sell]\n1\n","[price]\n-1\n"})
        {
            var catalog=FixtureCatalog(change:(texts,indices)=>
            {
                texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("[value]\n10\n","").Replace("[price]\n5\n","")+suffix;
            });
            catalog.PreheatItem(10);
            if(suffix.Length==0)Check.Equal(0u,catalog.SalePrice(10));
            else Check.Throws<InvalidDataException>(()=>catalog.SalePrice(10));
        }
    }
    private static void EquipmentValue()
    {
        // Matched 100070719 uses item value136960 and skill-level value2 in this container.
        const string skill="[all skill item container]\n[all skill item]\n[skill apply condition]\n[value]\n2\n[/skill apply condition]\n[/all skill item]\n[/all skill item container]\n";
        var catalog=FixtureCatalog(equipment:true,equipmentSuffix:skill);
        Check.Equal(18u,catalog.SalePrice(20));
        Check.Equal(2u,catalog.DisassemblyRewards(20,new Random(1))[10]);
        var fallback=FixtureCatalog(equipment:true,equipmentSuffix:skill,change:(texts,_)=>
            texts["equipment/local.equ"]=texts["equipment/local.equ"].Replace("[value]\n100\n",""));
        Check.Equal(18u,fallback.SalePrice(20));
        Check.Equal(2u,fallback.DisassemblyRewards(20,new Random(1))[10]);
        Check.Equal(18u,FixtureCatalog(equipment:true,equipmentSuffix:"[detail explain]\n`description\n[value]\n999999\n`\n"+skill).SalePrice(20));
        Check.Equal(36u,FixtureCatalog(equipment:true,equipmentSuffix:skill+"[value]\n200\n").SalePrice(20));
        foreach(string suffix in new[]{skill.Replace("[/all skill item container]\n",""),"[/all skill item container]\n","[all skill item container]\n"+skill+"[/all skill item container]\n"})
            Check.Throws<InvalidDataException>(()=>FixtureCatalog(equipment:true,equipmentSuffix:suffix).PreheatItem(20));
    }
    private static void InventorySortWire()
    {
        Check.Equal(new LocalInventorySortRequest(0,1,0),LocalInventorySortPackets.Read(Convert.FromHexString("06000000100018012000")));
        Check.Equal(new LocalInventorySortRequest(0,300,255),LocalInventorySortPackets.Read(Convert.FromHexString("08000000100018AC0220FF01")));
        Check.Bytes(Convert.FromHexString("010400000008001000"),LocalInventorySortPackets.Accepted());
        Check.Bytes(Convert.FromHexString("0000000400000008001000"),LocalInventorySortPackets.Rejected());
        Check.Equal(new LocalInventorySortRequest(2,20,0),LocalInventorySortPackets.Read(Convert.FromHexString("06000000100218142000")));
        Check.Bytes(Convert.FromHexString("010400000008021000"),LocalInventorySortPackets.Accepted(2));
        Check.Bytes(Convert.FromHexString("0000000400000008021000"),LocalInventorySortPackets.Rejected(2));
        Check.Equal(new LocalInventorySortRequest(12,20,0),LocalInventorySortPackets.Read(Convert.FromHexString("06000000100C18142000")));
        Check.Bytes(Convert.FromHexString("0104000000080C1000"),LocalInventorySortPackets.Accepted(12));
        Check.Bytes(Convert.FromHexString("00000004000000080C1000"),LocalInventorySortPackets.Rejected(12));
        Check.Throws<ProtocolException>(()=>LocalInventorySortPackets.Rejected(uint.MaxValue));
        foreach(string hex in new[]{"","0600000010001801","05000000100018012000","0700000010001801200000",
            "06000000102F18012000","06000000100018011800","06000000100018012080",
            "0A000000100018FFFFFFFF102000","0B0000001000188080808080002000"})
            Check.Throws<ProtocolException>(()=>LocalInventorySortPackets.Read(Convert.FromHexString(hex)));
    }
    private static void Wire()
    {
        var buy=LocalCommercePackets.ReadBuy(Convert.FromHexString("7856341201000000020000000100000000"));
        Check.Equal(0x12345678u,buy.TemplateId);Check.Equal(2u,buy.Shop);Check.Equal(1u,buy.Npc);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadBuy(new byte[21]));
        var bad=Convert.FromHexString("7856341201000000020000000100000001");Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadBuy(bad));
        byte[] raw=Enumerable.Range(0,119).Select(n=>(byte)n).ToArray();
        byte[] ack=LocalCommercePackets.Bought(uint.MaxValue,7,11,new(9,0x12345678,13,17,raw));
        Check.Equal(171,ack.Length);Check.Equal(0x7FFFFFFFu,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(1)));
        Check.Equal(7u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(5)));Check.Equal(11u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(13)));
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(17)));Check.Equal(13u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(23)));
        Check.Equal(raw[118],ack[135]);Check.True(ack.AsSpan(136,35).IndexOfAnyExcept((byte)0)<0);
        Check.Bytes([0,4,0],LocalCommercePackets.Rejected());
        var sale=LocalCommercePackets.ReadSale(Convert.FromHexString("0100000002000000010009000200000016000000"));
        Check.Equal(2u,sale.Rows[0].Count);Check.Equal(16,LocalCommercePackets.Sold(100,sale.Rows).Length);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(Convert.FromHexString("0100000002000000010009000200000015000000")));
        var cubeSale=LocalCommercePackets.ReadSale(Convert.FromHexString("020000000F000000010070010A000000F5020000"));
        Check.Equal(2u,cubeSale.Npc);Check.Equal(15u,cubeSale.Shop);Check.Equal(new LocalSaleRow(0,368,10,757),cubeSale.Rows.Single());
        byte[] SaleSlot(ushort slot,byte list=0,uint count=1,uint? checksum=null)=>new PacketWriter().U32(2).U32(15).U8(1)
            .U8(list).U16(slot).U32(count).U32(checksum??unchecked(((uint)list+slot+count)*2)).Bytes();
        foreach(ushort slot in Enumerable.Range(363,12).Select(x=>(ushort)x))Check.Equal(slot,LocalCommercePackets.ReadSale(SaleSlot(slot)).Rows.Single().Slot);
        foreach(ushort slot in new ushort[]{0,2,345,362,375,ushort.MaxValue})Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(SaleSlot(slot)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(SaleSlot(368,list:2)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(SaleSlot(368,count:0)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(SaleSlot(368,checksum:757)));
        byte[] duplicate=new PacketWriter().U32(2).U32(15).U8(2).Raw(SaleSlot(368).AsSpan(9)).Raw(SaleSlot(368).AsSpan(9)).Bytes();
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSale(duplicate));
        var dis=LocalCommercePackets.ReadDisassembly(Convert.FromHexString("00FFFF010000000209000A00"));Check.Equal((ushort)65535,dis.ToolSlot);
        Check.Equal(20,LocalCommercePackets.Disassembled(0,65535,dis.Slots,[(121,10,5)]).Length);
        byte[] cash=Convert.FromHexString("0000010000FF00329E01000000000000000000");Check.Equal(106034u,LocalCommercePackets.ReadCash(cash));
        cash[6]=255;Check.Equal(106034u,LocalCommercePackets.ReadCash(cash));cash[6]=1;Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCash(cash));
        Check.Equal(24,LocalCommercePackets.CashBought(10).Length);Check.Equal(24,LocalCommercePackets.CashRejected(10,11).Length);
        var mail=LocalCommercePackets.ReadMail(Convert.FromHexString("0100000001000000010000000200"),true);Check.Equal(4294967297L,mail.Ids[0]);Check.Equal((ushort)2,mail.State);
        Check.Equal(25,LocalCommercePackets.Claimed([(mail.Ids[0],2)]).Length);Check.Equal(15,LocalCommercePackets.MailChanged(mail.Ids,2).Length);
    }
    internal static LocalCommerceCatalog FixtureCatalog(string shopSuffix="",string priceSuffix="",string cashSuffix="",bool equipment=false,string equipmentSuffix="",string disassemblySuffix="",string? recoveryRows=null,bool cashServices=false,bool saintPackage=false,
        Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>? change=null,bool prepare=true,
        ResourceBudgetPolicy? budgetPolicy=null)
    {
        var texts=new Dictionary<string,string>
        {
            ["town/local.twn"]="[area]\n0 `local.map`\n[permission]\n[need level]\n1\n[/permission]\n[/area]\n",
            ["map/local.map"]="[NPC]\n1 `[left]` 100 100 0\n[/NPC]\n",
            ["npc/local.npc"]="[role]\n`[item shop]` 2 `[disjoint item]` 0\n[/role]\n",
            ["itemshop/local.shp"]="[NPC]\n1\n[type]\n`[etc shop]`\n[sell info]\n[use category]\n`basic job`\n[category entry]\n[id]\n0\n[item list]\n10\n[/item list]\n[/category entry]\n[/sell info]\n"+shopSuffix,
            ["stackable/local.stk"]="[price]\n5\n[value]\n10\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n"+priceSuffix,
            ["equipment/pricetable.tbl"]="[rate]\n200\n",
            ["etc/disjoint.etc"]="",
            ["etc/(r)cerashop.etc"]="[recoveryitem]\n"+(recoveryRows??"99 10 3 0 0 7 `ordinary` 0 0")+"\n[/recoveryitem]\n"+cashSuffix,
            ["etc/chn_cerashop_multibonus.etc"]="",
            ["etc/chn_coupon.etc"]=""
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        { ["town"]=new Dictionary<long,string>{{38,"town/local.twn"}},["npc"]=new Dictionary<long,string>{{1,"npc/local.npc"}},
          ["itemshop"]=new Dictionary<long,string>{{2,"itemshop/local.shp"}},["equipment"]=new Dictionary<long,string>(),["stackable"]=new Dictionary<long,string>{{10,"stackable/local.stk"}} };
        if(cashServices)
        {
            texts["etc/(r)cerashop.etc"]+="\n"+CashMaterialResourceTests.Catalog+"\n";
            texts["stackable/mould.stk"]=CashMaterialResourceTests.Definition;
            ((Dictionary<long,string>)indices["stackable"])[490704427]="stackable/mould.stk";
            texts["etc/(r)cerashop.etc"]+="\n"+CashDisguiseResourceTests.Catalog+"\n";
            texts["etc/chn_cerashop_multibonus.etc"]=CashDisguiseResourceTests.Bonuses;
            foreach(var (id,definition) in CashDisguiseResourceTests.Definitions())
            {
                string path="stackable/disguise-"+id+".stk";texts[path]=definition;
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
            texts["etc/(r)cerashop.etc"]+="[coin]\n100000 1 10 0 0 880 `10` 0 0 100001 1 30 0 0 2480 `30` 0 0 100004 1 1 0 0 100 `countdown` 0 0\n[/coin]\n[discount list]\n100001 2640\n[/discount list]\n[creature]\n105016 63022 1 0 0 19800 `1` 0 0\n[/creature]\n";
            texts["stackable/coin.stk"]="[stackable type]\n`[etc]` 0\n[attach type]\n`[trade delete]`\n[usable job]\n`[all]`\n";
            ((Dictionary<long,string>)indices["stackable"])[1]="stackable/coin.stk";
            texts["equipment/egg.equ"]="[equipment type]\n`[creature]` 0\n[sub type]\n1\n[attach type]\n`[sealing trade]`\n[minimum level]\n1\n[usable job]\n`[all]`\n";
            ((Dictionary<long,string>)indices["equipment"])[63022]="equipment/egg.equ";
            texts["etc/(r)cerashop.etc"]+="[package]\n106036 490709749 0 0 666 `` 2 0 -1 -1 255\n108750 490709749 0 0 100 `` 2 0 -1 -1 255\n[/package]\n[buy restrict item]\n310 106036 101 1 1\n[/buy restrict item]\n";
            texts["etc/chn_coupon.etc"]="[coupon]\n80 106036 108750\n[/coupon]\n";
            texts["stackable/package.stk"]=CashPackageDefinition;
            ((Dictionary<long,string>)indices["stackable"])[490709749]="stackable/package.stk";
            foreach(uint id in new uint[]{490709750,490709751,490709752})
            {
                string path="stackable/package-"+id+".stk";texts[path]=CashPackageRewardDefinition(id);
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
            if(saintPackage)
            {
                texts["etc/(r)cerashop.etc"]=texts["etc/(r)cerashop.etc"].Replace("[package]\n","[package]\n106034 490709585 0 0 33800 `` 2 0 -1 -1 255\n");
                texts["stackable/saint-package.stk"]=SaintPackageDefinition;
                ((Dictionary<long,string>)indices["stackable"])[490709585]="stackable/saint-package.stk";
                foreach(uint id in new uint[]{490709620,490709621,490709622,490709623,490709624,490709625,490709626,490709627,490709628,490709586})
                {
                    string path="stackable/saint-"+id+".stk";texts[path]=SaintPackageRewardDefinition(id);
                    ((Dictionary<long,string>)indices["stackable"])[id]=path;
                }
            }
        }
        if(equipment)
        {
            texts["itemshop/local.shp"]=texts["itemshop/local.shp"].Replace("10\n[/item list]","10 20\n[/item list]");
            texts["equipment/local.equ"]="[price]\n100\n[value]\n100\n[rarity]\n0\n[minimum level]\n1\n[usable job]\n`[all]`\n[equipment type]\n`[weapon]`\n[durability]\n45\n"+equipmentSuffix;
            indices["equipment"]=new Dictionary<long,string>{{20,"equipment/local.equ"}};
            texts["etc/disjoint.etc"]="[cube creation const]\n100 2 2 2 2 2 2 2 2\n[cube index]\n`[no element]` 10\n[/cube index]\n[additional result]\n0 0 0 0 0 0 0 0\n[additional result const]\n0 0 0 0 0 0 0 0\n[additional result expand]\n0 0 0 0 0 0 0 0\n[additional result expand const]\n0 0 0 0 0 0 0 0\n"+disassemblySuffix;
        }
        change?.Invoke(texts,indices);
        var catalog=LocalCommerceCatalog.Parse(texts.ToDictionary(p=>p.Key,p=>p.Value.Replace("\n","\r\r\n")),indices,budgetPolicy);if(prepare)catalog.Prepare();return catalog;
    }
    private static void Catalog()
    {
        var c=new LocalCharacter(1,0,"test",0,1,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");var catalog=FixtureCatalog();
        Check.Equal(5u,catalog.ResolveNpc(c,1,2,10).UnitPrice);Check.Equal(2u,catalog.SalePrice(10));Check.Equal(7u,catalog.ResolveCash(c,99).Cera);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,2,2,10));Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,1,3,10));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c with {Job=1},1,2,10));Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c with {Area=1},1,2,10));
        Check.Throws<InvalidDataException>(()=>FixtureCatalog("[purchase limit]\n1\n").ResolveNpc(c,1,2,10));
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(priceSuffix:"[expiration date]\n2021 12 9\n").ResolveNpc(c,1,2,10));
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(cashSuffix:"[discount list]\n99 50\n[/discount list]\n").ResolveCash(c,99));
        var sameLine=FixtureCatalog(recoveryRows:"99 10 3 0 0 7 `ordinary` 0 0 100 10 2 0 0 9 `second` 0 0 101 10 1 0 0 11 `special` 1 0 102 10 1 0 0 13 `bonus` 0 0",
            change:(texts,_)=>texts["etc/chn_cerashop_multibonus.etc"]="102");
        Check.Equal(2u,sameLine.ResolveCash(c,100).Count);Check.Equal(9u,sameLine.ResolveCash(c,100).Cera);
        Check.Throws<InvalidDataException>(()=>sameLine.ResolveCash(c,101));
        Check.Throws<InvalidDataException>(()=>sameLine.ResolveCash(c,102));
        CashRecoveryPolicyOrder(c);
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(recoveryRows:"99 10 3 0 0 7 `ordinary` 0 0 99 10 2 0 0 9 `duplicate` 0 0"));
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(recoveryRows:"99 10 3 0 0 7 `ordinary` 0 0 truncated"));
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(recoveryRows:""));
        Check.Equal(2u,FixtureCatalog(equipment:true).DisassemblyRewards(20,new Random(1))[10]);
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(equipment:true,equipmentSuffix:"[impossible contents]\n`disjoint`\n[/impossible contents]\n").DisassemblyRewards(20));
        Check.Throws<InvalidDataException>(()=>FixtureCatalog(equipment:true,disassemblySuffix:"[event result]\n20 10 100\n[/event result]\n").DisassemblyRewards(20));
        const string cube="[stackable type]\n`[material]` 2\n[attach type]\n`[free]`\n[item group name]\n`cube stuff`\n[minimum level]\n1\n[usable job]\n`[all]`\n";
        var cubeTemplate=LocalPvfItemTemplates.Parse(3037,false,cube,new string('A',64));
        Check.Equal(LocalItemKind.Stackable,cubeTemplate.Kind);Check.Equal((ushort)121,cubeTemplate.FirstBagSlot);Check.Equal((ushort)176,cubeTemplate.LastBagSlot);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(3038,false,cube,new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(3037,false,cube.Replace("cube stuff","special"),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(3037,false,cube.Replace("[free]","[account]"),new string('A',64)));
    }

    private static void CashRecoveryPolicyOrder(LocalCharacter character)
    {
        var resources=new CommerceResourceTexts(new Dictionary<string,string>
        {
            ["etc/(r)cerashop.etc"]="[recoveryitem]\n99 10 1 0 0 7 `limited` 0 0 100 11 1 0 0 7 `points` 0 0 "
                +"101 10 1 0 0 7 `special` 1 0 102 10 1 0 0 7 `discount` 0 0\n[/recoveryitem]\n"
                +"[buy restrict item]\n7 99 101 1 1\n[/buy restrict item]\n[buy only cera point]\n11\n[/buy only cera point]\n"
                +"[discount list]\n102\n[/discount list]\n"
        },ImmutableDictionary<string,IReadOnlyDictionary<long,string>>.Empty);
        var catalog=new LocalPvfCashShopCatalog(resources);
        for(int pass=0;pass<2;pass++)
        {
            Reject(99,"Cash commodity requires unsupported limits or point payment");
            Reject(100,"Cash commodity requires unsupported limits or point payment");
            Reject(101,"Cash commodity has unsupported currency, limits or delivery flags");
            Reject(102,"Cash commodity discount rules are unsupported");
        }
        void Reject(uint commodity,string reason)
        {
            try{catalog.Resolve(character,commodity);}
            catch(InvalidDataException error){Check.Equal(reason,error.Message);return;}
            throw new InvalidOperationException("Expected cash recovery policy to reject the commodity");
        }
    }
}
