using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic shop/resource facts and isolated SQLite. Clear/result qualification
// is produced by the actual combat and settlement executors before commerce.
internal static partial class DungeonCommerceTests
{
    // A real resource catalog may already have registered low IDs as contracts.
    // This fixture must insert an ordinary item to exercise the rollback trigger.
    private const uint MaterialPurchaseProduct=990_831_030;
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon commerce synthetic map NPC rows are explicit and unsupported placement stays closed",MapNpc);
        yield return("Dungeon commerce actual Infrastructure catalog requires clear-visible simple role shop binding and room placement",CatalogResources);
        yield return("Dynamic cleared boss Delilah sale uses prepared shop and preserves uncleared refusals",DynamicBossSale);
        yield return("Dungeon commerce cleared living owner gates and exact NPC shop scope reject without mutation",Gates);
        yield return("110CN cash mall purchases in loaded dungeon preserve NPC gates rollback replay and owner scope",CashMallInDungeon);
        yield return("Dungeon personal discard and bag movement work before clear with exact replay rollback and scene fencing",PersonalDiscard);
        yield return("Placed dungeon merchants and party one-click repair use the current loaded room",PlacedAndPartyRepair);
        yield return("Shared dungeon merchant trades debit only personal assets and require a current cleared shop",SharedShop);
        yield return("Solo one-click repair uses only the current loaded living room",SoloOneClickRepair);
        yield return("Delilah single and full repair debit damaged equipment in cleared merchant room",Repair);
        yield return("110CN C26 pet equipment batch commits exact special instances and materials together", PetArtifactDisassembly);
        yield return("110CN cleared Delilah disassembly preserves personal transaction rollback replay and shared-scene guards",DelilahDisassembly);
        yield return("Summoned Delilah buys, sells, repairs and answers shop queries after C44 commit in the authorized room",SummonedDelilah);
        yield return("Dungeon commerce actual SQLite buy sale immediate replay preserve run and settlement through return",Storage);
        yield return("Dungeon commerce actual SQL purchase and sale rollback preserve full assets and scene facts",Rollback);
        yield return("Dungeon commerce actual SQLite material purchase multistack debit rollback insufficiency and exact replay",MaterialPayments);
        yield return("Dungeon commerce synthetic cleared Oculus NPC placement cannot bypass formal admission and rescue",RecoveryPurchases);
        yield return("Town commerce with a stale Ready run uses the town merchant instead of the dungeon gate",TownWithStaleReadyRun);
        yield return("Dungeon settlement ignores duplicate death reports for already dead actors",SettlementDuplicateDeath);
        yield return("Dungeon settlement replay tolerates a different opaque play-result body",SettlementReplayBody);
        yield return("Dungeon commerce allows one-click repair Delilah repair and sale in cleared boss combat or cinematic layer",BossLayeredCommerce);
    }
    public static void ActualResources(PvfResourceProvider provider,LocalDungeonCatalog dungeons)
    {
        // Full owns this already opened provider; commerce does not load a
        // second archive or start any game session for resource verification.
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var dungeon=dungeons.PreparedDefinitions().Single(d=>d.Id==6 && d.QuestConnections.Contains(3147));
        Check.Equal((byte)1,dungeon.MazeIndex);
        var room=LocalDungeonNavigation.OrderedRooms(dungeon).Single(r=>r.MapId==76146);
        Check.True(room.NpcTemplates.Contains(1000U),"Actual map76146 must declare Delilah NPC1000");
        var character=new LocalCharacter(1,0,"资源核对",0,15,1,1,new(ImmutableDictionary<string,long>.Empty),38,2,80,211,0,0,dungeon.ResourceHash);
        catalog.RequireDungeonShop(character,dungeon,room,1000,1000);
        Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,dungeon,room,1000,1001));
        var ordinary=dungeons.Get(2,6,255)??throw new InvalidDataException("Actual ordinary dungeon6 definition is absent");
        Check.Equal((byte)0,ordinary.MazeIndex);Check.True(ordinary.QuestConnections.IsEmpty);
        var ordinaryBoss=LocalDungeonNavigation.OrderedRooms(ordinary).Single(r=>r.MapId==58568);
        Check.True(ordinaryBoss.NpcTemplates.Contains(1000U),"Actual ordinary boss map58568 must declare Delilah NPC1000");
        catalog.RequireDungeonShop(character,ordinary,ordinaryBoss,1000,1000);
        Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,ordinary,ordinaryBoss,1000,1001));
        var offer=catalog.ResolveDungeonNpc(character,dungeon,room,1000,1000,2600655);
        Check.Equal(2600655U,offer.TemplateId);Check.Equal(0U,offer.UnitPrice);Check.True(!offer.Equipment);
        Check.True(offer.Materials.SequenceEqual(new[]{new LocalNpcMaterialCost(3037,20)}));
        var summonRoom=ordinaryBoss with {NpcTemplates=[]};
        var summonDungeon=ordinary with {Id=9650,Start=summonRoom,Rooms=[summonRoom]};
        Check.Throws<InvalidDataException>(()=>catalog.ResolveDungeonNpc(character,summonDungeon,summonRoom,1000,1000,2600655));
        Check.Equal(offer,catalog.ResolveSummonedDelilah(character,summonDungeon,summonRoom,2600655));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveSummonedDelilah(character,summonDungeon,summonRoom,2600656));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveSummonedDelilah(character,ordinary,ordinaryBoss,2600655));
        var templates=new LocalPvfItemTemplates(provider);Check.Equal(2,templates.Prepare([2600655U,3037U]));
        Check.Equal(LocalItemKind.Stackable,templates.Get(2600655)!.Kind);Check.Equal(LocalItemKind.Stackable,templates.Get(3037)!.Kind);
        Check.Equal((byte)3,templates.Get(2600655)!.MinimumLevel);Check.Equal(ushort.MaxValue,templates.Get(2600655)!.UsableJobs);
        var skyTower=dungeons.PreparedDefinitions().FirstOrDefault(d=>d.Id==100000326);
        if(skyTower is not null)
        {
            var bossBase=LocalDungeonNavigation.OrderedRooms(skyTower).Single(r=>r.X==skyTower.BossX&&r.Y==skyTower.BossY);
            Check.True(bossBase.CinematicLayer is {MapId:100001178});
            var highChar=new LocalCharacter(1,0,"资源核对",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),38,2,80,211,0,0,skyTower.ResourceHash);
            catalog.RequireDelilahRepair(highChar,skyTower,bossBase.CinematicLayer!);
            catalog.RequireDungeonShop(highChar,skyTower,bossBase.CinematicLayer!,1000,1000);
        }
    }
    public static void ActualGolemShop(PvfResourceProvider provider,LocalDungeonCatalog dungeons)
    {
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var golem=dungeons.PreparedDefinitions().Single(d=>d.Id==13 && d.MazeIndex==2);
        var boss=LocalDungeonNavigation.OrderedRooms(golem).Single(r=>r.MapId==57918);
        var character=new LocalCharacter(1,0,"资源核对",0,27,1,1,new(ImmutableDictionary<string,long>.Empty),40,7,884,254,0,0,golem.ResourceHash);
        Check.True(boss.NpcTemplates.IsEmpty,"Actual quest3170 endpoint has no static NPC placement");
        var offer=catalog.ResolveDungeonNpc(character,golem,boss,1000,1000,2600655);
        Check.Equal(2600655U,offer.TemplateId);Check.Equal(0U,offer.UnitPrice);
        Check.True(offer.Materials.SequenceEqual(new[]{new LocalNpcMaterialCost(3037,20)}));
        foreach(var other in LocalDungeonNavigation.OrderedRooms(golem).Where(r=>r.MapId!=57918 && !r.NpcTemplates.Contains(1000)))
            Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,golem,other,1000,1000));
    }
    private static Task MapNpc()
    {
        const string dungeon="[minimum required level]\n1\n[maze info]\n[size]\n1 1\n[greed]\n`P`\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n0 0\n[/boss map]\n"
            +"[map specification]\n`boss` 0 0 76146\n[/map specification]\n";
        LocalDungeonDefinition Parse(string placement)=>LocalDungeonCatalog.ParseDefinition(6,dungeon,
            _=>"[NPC]\n"+placement+"\n[/NPC]\n",_=>true)!;
        var supported=Parse("1000 `[left]` 0 0 0");
        Check.True(supported.Start.NpcTemplates.SetEquals(new uint[]{1000}));
        Check.True(Parse("").Start.NpcTemplates.IsEmpty);
        foreach(string unknown in new[]{"1000 `[left]` 0 0 0\n[need quest]\n3145", "1000 `[left]` 0 0", "1000 `[conditional]` 0 0 0"})
            Check.True(Parse(unknown).Start.NpcTemplates.IsEmpty,"Unsupported NPC placement must not grant commerce");
        foreach(string malformed in new[]{"[NPC]\n1000 `[left]` 0 0 0\n", "[NPC]\n1000 `[left]` 0 0 0\n[/NPC]\n[NPC]\n1001 `[right]` 0 0 0\n[/NPC]\n"})
            Check.True(LocalDungeonCatalog.ParseDefinition(6,dungeon,_=>malformed,_=>true)!.Start.NpcTemplates.IsEmpty,
                "Incomplete or repeated NPC blocks must not grant commerce");
        var request=LocalCommercePackets.ReadSale(Convert.FromHexString("E8030000E803000001000A000100000017000000"));
        Check.Equal(1000U,request.Npc);Check.Equal(1000U,request.Shop);Check.Equal((ushort)10,request.Rows.Single().Slot);
        Check.Equal(1U,request.Rows.Single().Count);return Task.CompletedTask;
    }
    private static Task CatalogResources()
    {
        var character=new LocalCharacter(1,0,"目录夹具",0,1,1,1,new(ImmutableDictionary<string,long>.Empty),38,2,80,211,0,0,Hash);
        var room=new LocalDungeonRoom(0,0,76146,[]){NpcTemplates=ImmutableHashSet.Create(1000U)};
        var dungeon=new LocalDungeonDefinition(6,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        var catalog=Prepare();
        catalog.RequireDungeonShop(character,dungeon,room,1000,1000);
        Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(character,1000));
        Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,dungeon,room,1001,1000));
        Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,dungeon,room,1000,1001));
        foreach(string resourceHash in new[]{"", " "})
            Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,dungeon with {ResourceHash=resourceHash},room,1000,1000));
        var absent=room with {NpcTemplates=ImmutableHashSet<uint>.Empty};
        Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,dungeon with {Start=absent,Rooms=[absent],BossX=1},absent,1000,1000));
        Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(character,dungeon,room with {MapId=76147},1000,1000));
        var dynamicBoss=dungeon with {Start=absent,Rooms=[absent]};
        catalog.RequireDelilahRepair(character,dynamicBoss,absent);
        catalog.RequireDungeonShop(character,dynamicBoss,absent,1000,1000);
        Check.Throws<InvalidDataException>(()=>catalog.RequireDelilahRepair(character,dynamicBoss with {BossX=1},absent));
        Check.Throws<InvalidDataException>(()=>Prepare(clearFlag:"0").RequireDelilahRepair(character,dynamicBoss,absent));
        foreach(var invalid in new[]{Prepare(role:"`[item shop]` 1000"),Prepare(role:"`[simple shop]` 1001"),
            Prepare(clearFlag:"0"),Prepare(clearFlag:""),Prepare(clearFlag:"1 0"),Prepare(boundNpc:"1001"),
            Prepare(boundNpc:"1000 1000"),Prepare(shopSuffix:"[purchase limit]\n1\n"),
            Prepare(shopSuffix:"[phase]\n1\n"),Prepare(productList:"20 `material` 1"),Prepare(includeNpc:false)})
            Check.Throws<InvalidDataException>(()=>invalid.RequireDungeonShop(character,dungeon,room,1000,1000));
        // These matching IDs are synthetic text vectors, separate from ActualResources.
        var material=Prepare(productList:"2600655",materialCost:"3037 20");
        var offer=material.ResolveDungeonNpc(character,dungeon,room,1000,1000,2600655);
        Check.Equal(0U,offer.UnitPrice);Check.True(!offer.Equipment);
        Check.True(offer.Materials.SequenceEqual(new[]{new LocalNpcMaterialCost(3037,20)}));
        Check.True(material.TemplateIds.Contains(2600655U) && material.TemplateIds.Contains(3037U));
        var golemRoom=new LocalDungeonRoom(2,0,57918,[]);
        var golem=new LocalDungeonDefinition(13,20,2,2,0,golemRoom)
            {Rooms=[golemRoom],ResourceHash=Hash,QuestConnections=ImmutableHashSet.Create((ushort)3170)};
        Check.Equal(offer,material.ResolveDungeonNpc(character,golem,golemRoom,1000,1000,2600655));
        foreach(var invalid in new[]{golem with {BossX=1},golem with {BossY=1},golem with {ResourceHash=""}})
            Check.Throws<InvalidDataException>(()=>material.RequireDungeonShop(character,invalid,golemRoom,1000,1000));
        var otherRoom=golemRoom with {MapId=57917};
        Check.Throws<InvalidDataException>(()=>material.RequireDungeonShop(character,golem with {Rooms=[otherRoom],BossX=1},otherRoom,1000,1000));
        Check.Throws<InvalidDataException>(()=>material.RequireDungeonShop(character,golem,golemRoom with {X=1},1000,1000));
        Check.Throws<InvalidDataException>(()=>material.RequireDungeonShop(character,golem,golemRoom,1001,1000));
        Check.Throws<InvalidDataException>(()=>material.RequireDungeonShop(character,golem,golemRoom,1000,1001));
        Check.Throws<InvalidDataException>(()=>Prepare(includeNpc:false).RequireDungeonShop(character,golem,golemRoom,1000,1000));
        foreach(string unsupported in new[]{"3038 20", "3037 19", "3037 0", "3037", "3037 20 3038 1", "3037 20 3037 20"})
        {
            var unavailable=Prepare(productList:"2600655",materialCost:unsupported);
            unavailable.RequireDungeonShop(character,dungeon,room,1000,1000);
            Check.Throws<InvalidDataException>(()=>unavailable.ResolveDungeonNpc(character,dungeon,room,1000,1000,2600655));
        }
        var unknownProduct=Prepare(productList:"2600656",materialCost:"3037 20");
        Check.Throws<InvalidDataException>(()=>unknownProduct.ResolveDungeonNpc(character,dungeon,room,1000,1000,2600656));
        var limited=Prepare(productList:"2600655",materialCost:"3037 20",materialSuffix:"[purchase limit]\n1\n");
        Check.Throws<InvalidDataException>(()=>limited.ResolveDungeonNpc(character,dungeon,room,1000,1000,2600655));
        return Task.CompletedTask;

    }
    private static LocalCommerceCatalog Prepare(string role="`[simple shop]` 1000",string clearFlag="1",string boundNpc="1000",
            string shopSuffix="",string productList="20",bool includeNpc=true,string? materialCost=null,string materialSuffix="",bool client110=false)
        {
            var texts=new Dictionary<string,string>
            {
                ["town/catalog.twn"]="[area]\n0 `catalog.map`\n[permission]\n[need level]\n1\n[/permission]\n[/area]\n",
                ["map/catalog.map"]="[NPC]\n[/NPC]\n",
                ["npc/delilah.npc"]="[role]\n"+role+"\n[/role]\n[visible on dungeon clear]\n"+clearFlag+"\n",
                ["itemshop/delilah.shp"]="[NPC]\n"+boundNpc+"\n[type]\n`[weapon shop]`\n[sell info]\n[item list]\n"
                    +productList+"\n[/item list]\n[/sell info]\n"+shopSuffix,
                ["stackable/catalog.stk"]="[price]\n5\n[value]\n10\n[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n",
                ["equipment/catalog.equ"]="[price]\n100\n[value]\n100\n[rarity]\n0\n[minimum level]\n1\n[usable job]\n`[all]`\n[equipment type]\n`[weapon]`\n[durability]\n45\n",
                ["equipment/pricetable.tbl"]="[rate]\n200\n",
                ["etc/chn_coupon.etc"]="",["etc/disjoint.etc"]="",
                ["etc/(r)cerashop.etc"]="[recoveryitem]\n99 10 3 0 0 7 `ordinary` 0 0\n[/recoveryitem]\n",
                ["etc/chn_cerashop_multibonus.etc"]=""
            };
            var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
            {
                ["town"]=new Dictionary<long,string>{{38,"town/catalog.twn"}},
                ["npc"]=includeNpc?new Dictionary<long,string>{{1000,"npc/delilah.npc"}}:new Dictionary<long,string>(),
                ["itemshop"]=new Dictionary<long,string>{{1000,"itemshop/delilah.shp"}},
                ["stackable"]=new Dictionary<long,string>{{10,"stackable/catalog.stk"}},
                ["equipment"]=new Dictionary<long,string>{{20,"equipment/catalog.equ"}}
            };
            if(materialCost is not null)
            {
                texts["stackable/materialproduct.stk"]="[value]\n10\n[stackable type]\n`[waste]` 0\n[need material]\n"+materialCost+"\n"+materialSuffix;
                texts["stackable/payment.stk"]="[value]\n10\n[stackable type]\n`[material]` 0\n";
                indices["stackable"]=new Dictionary<long,string>{{10,"stackable/catalog.stk"},{2600655,"stackable/materialproduct.stk"},
                    {2600656,"stackable/materialproduct.stk"},{3037,"stackable/payment.stk"},{3038,"stackable/payment.stk"}};
            }
            var prepared=LocalCommerceCatalog.Parse(texts.ToDictionary(p=>p.Key,p=>p.Value.Replace("\n","\r\r\n")),indices,
                client110?ResourceBudgetPolicy.Client110:ResourceBudgetPolicy.Default100);
            prepared.Prepare();return prepared;
    }
    private static async Task DynamicBossSale()
    {
        foreach(uint dungeonId in new uint[]{6,LocalWisdomRules.Dungeon})
        {
            var f=await Create();
            var room=f.Run.Room! with {NpcTemplates=[]};
            var run=f.Run with {Room=room,Definition=f.Run.Definition! with {Id=dungeonId,Start=room,Rooms=[room]}};
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run);
            f.Commerce=new(f.Store,Prepare(),new Items(),new FoundationExecutor());
            var source=LocalItemRules.All(f.Assets).First(row=>row.Template.TemplateId==20&&row.Location==0);
            var request=new LocalSellCommand(991,1000,1000,[new(0,source.Slot,1)]);
            string before=Facts(f.Database);
            foreach(var invalid in new[]{run with {DungeonCleared=false},run with {ClearedRooms=[]},
                run with {DeadActors=[]},run with {InitializedRooms=[]}})
            {
                var rejected=await f.Commerce.ExecuteAsync(request,f.Context(run:invalid),default);
                Check.True(rejected.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
                Check.True(rejected.Prepared is null);Check.Equal(before,Facts(f.Database));
            }
            foreach(var wrong in new[]{request with {Npc=1001},request with {Shop=1001}})
            {
                Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(wrong)).Result);
                Check.Equal(before,Facts(f.Database));
            }
            long gold=f.Assets.Gold;
            Check.Equal(LocalCommerceStatus.Sold,(await f.Execute(request)).Result);
            Check.True(f.Assets.Gold>gold);Check.True(ReferenceEquals(run,f.Run));
            Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(request)).Result);
        }
    }
    private sealed class Catalog(bool materials=false,ILocalCommerceCatalog? disassemblyScene=null) : ILocalCommerceCatalog
    {
        public uint PlacedRepairMerchant(LocalDungeonRoom room)=>room.NpcTemplates.FirstOrDefault(npc=>npc is 100000610 or 1051);
        public int QuickRepairPercent=>150;
        public void RequireSummonedDelilah(LocalDungeonDefinition dungeon,LocalDungeonRoom room)
        {
            Check.Equal(9650u,dungeon.Id);
            Check.True(LocalDungeonNavigation.OrderedRooms(dungeon).Contains(room));
        }
        public LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint template)
        {
            RequireSummonedDelilah(dungeon,room);
            return template==2600655?new(2600655,0,false){Materials=[new(3037,20)]}
                :throw new InvalidDataException("Synthetic Delilah offer is absent");
        }
        public LocalEquipmentRepairDefinition? FindRepair(uint id)=>new EquipmentRepairTests.Catalog().FindRepair(id);
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException("Synthetic town NPC is absent");
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException("Synthetic town shop is absent");
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>new(commodity,10,1,7);
        public uint SalePrice(uint template)=>template switch {10=>2,20=>20,_=>throw new InvalidDataException("Synthetic sale price is absent")};
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>new Dictionary<uint,uint>{{10,2}};
        public void RequireDisassembly(LocalCharacter character,uint npc)
        {
            if(disassemblyScene is null)throw new InvalidDataException("Synthetic disassembly service is absent");
            disassemblyScene.RequireDisassembly(character,npc);
        }
        public void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
        {
            if(disassemblyScene is not null){disassemblyScene.RequireDungeonShop(character,dungeon,room,npc,shop);return;}
            if(dungeon.Id!=6 || dungeon.ResourceHash!=Hash || !LocalDungeonNavigation.OrderedRooms(dungeon).Contains(room)
                || !room.NpcTemplates.Contains(npc) || npc!=1000 || shop!=1000)
                throw new InvalidDataException("Synthetic dungeon NPC/shop binding is absent");
        }
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
        {
            RequireDungeonShop(character,dungeon,room,npc,shop);
            if(materials && template==MaterialPurchaseProduct)return new(MaterialPurchaseProduct,3,false){Materials=[new(10,6)]};
            return template==10?new(10,5,false):throw new InvalidDataException("Synthetic dungeon product is absent");
        }
    }
    private sealed class Items : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            2600655 or MaterialPurchaseProduct=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash),
            3037=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash),
            _=>new CommerceIntegrationTests.Items().Get(id)
        };
    }
    private sealed class RecoveryItems(LocalItemTemplate template):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:new Items().Get(id);}
    private sealed class RecoveryCatalog(uint id):ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException("No synthetic town offer");
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("No synthetic cash offer");
        public uint SalePrice(uint template)=>throw new InvalidDataException("No synthetic sale offer");
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException("No synthetic disassembly");
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException("No synthetic town NPC");
        public void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
        {
            bool normal=id==10312870;
            if(!room.NpcTemplates.Contains(npc)||npc!=(normal?100000277u:400001123u)||shop!=(normal?100000075u:400000105u))
                throw new InvalidDataException("Synthetic merchant binding differs");
        }
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
        {RequireDungeonShop(character,dungeon,room,npc,shop);return template==id?new(id,5000,false):throw new InvalidDataException("Synthetic recovery product differs");}
    }
    private static async Task RecoveryPurchases()
    {
        // Preserve the former synthetic permission as an explicit bypass
        // refusal. Positive purchases now require the formal Oculus fixture.
        foreach(uint dungeon in new uint[]{100000007,100002669,400000389})
        {
            bool normal=dungeon!=400000389;uint id=normal?10312870u:490015880u,npc=normal?100000277u:400001123u,shop=normal?100000075u:400000105u;
            var f=await Create(settle:false);var account=f.Account;var assets=f.Assets;
            var funded=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:50000));
            using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,account.Selected!,funded,default))
            {write.Commit();f.Modules=f.Modules.SetItem(typeof(LocalAccountSnapshot),write.ProposedAccount).SetItem(typeof(LocalAssetsSnapshot),write.ProposedAssets);}
            var room=f.Run.Room! with {NpcTemplates=ImmutableHashSet.Create(npc)};
            var run=f.Run with {Definition=f.Run.Definition! with {Id=dungeon,Start=room,Rooms=[room]},Room=room};
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run);
            var template=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,ushort.MaxValue,Hash)
                {PvfGiftItem=true,WeeklyDeletionDay=4};
            var boundary=new DateTimeOffset(2026,10,22,6,0,0,TimeSpan.FromHours(8));
            f.Commerce=new(f.Store,new RecoveryCatalog(id),new RecoveryItems(template),new FoundationExecutor(),clock:()=>boundary.AddSeconds(-1));
            var request=new LocalNpcBuyCommand(801,id,2,npc,shop);string before=Facts(f.Database);long gold=f.Assets.Gold;
            var wrong=await f.Commerce.ExecuteAsync(request,f.Context(run:run with {Definition=run.Definition! with {Id=1}}),default);
            Check.True(wrong.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});Check.Equal(before,Facts(f.Database));
            Check.True(LocalDungeonCommerceRules.CurrentRoom(f.Account,run) is null);
            Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(request)).Result);Check.Equal(before,Facts(f.Database));
            Check.Equal(gold,f.Assets.Gold);
        }
    }
    private static async Task TownWithStaleReadyRun()
    {
        var f=await Create(settle:false);
        var run=f.Run with {Room=null,InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty,DungeonCleared=false};
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run);
        f.Commerce=new(f.Store,new TownCatalog(),new Items(),new FoundationExecutor());
        var source=LocalItemRules.All(f.Assets).First(row=>row.Location==0&&row.Template.TemplateId==20);
        var outcome=(LocalCommerceOutcome)f.Apply(await f.Commerce.ExecuteAsync(
            new LocalSellCommand(31,1000,1000,[new(0,source.Slot,1)]),f.Context(run:run),default)).Outcome!;
        Check.True(outcome.Result==LocalCommerceStatus.Sold,outcome.Reason??"no reason");
    }
    private static async Task SettlementDuplicateDeath()
    {
        var f=await Create(settle:true);
        byte[] death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,402);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Account.Selected!.Id);
        var combat=new LocalDungeonCombatExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        var outcome=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(
            new LocalDungeonDeathCommand(402,f.Account.Selected.Id,death.ToImmutableArray()),f.Context(),default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
    }
    private static async Task SettlementReplayBody()
    {
        var f=await Create(settle:true);
        var body=new byte[42];body[10]=23;body[20]=1;
        var outcome=(LocalDungeonSettlementOutcome)f.Apply(await f.SettlementExecutor.ExecuteAsync(
            new LocalDungeonPlayResultCommand(23,body.ToImmutableArray()){Sequence=24},f.Context(),default)).Outcome!;
        Check.True(outcome.Result==LocalDungeonSettlementStatus.ResultReplay,outcome.Reason??outcome.Result.ToString());
    }
    private sealed class TownCatalog : ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter character,uint npc)
        {if(npc!=1000)throw new InvalidDataException("Synthetic town NPC differs");}
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
            =>template==10?new(10,5,false):throw new InvalidDataException("Synthetic town product is absent");
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("Synthetic cash offer is absent");
        public uint SalePrice(uint template)=>template switch {10=>2,20=>20,_=>throw new InvalidDataException("Synthetic sale price is absent")};
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)
            =>throw new InvalidDataException("Synthetic disassembly is absent");
        public void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
            =>throw new InvalidDataException("Synthetic dungeon shop is absent");
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
            =>throw new InvalidDataException("Synthetic dungeon product is absent");
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>DungeonCommerceTests.Hash;public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    private sealed class Fixture
    {
        public required string Database;
        public required SqliteStateStore Store;
        public required ImmutableDictionary<Type,IModuleState> Modules;
        public required LocalCommerceExecutor Commerce;
        public required LocalDungeonSettlementExecutor SettlementExecutor;
        public LocalAccountSnapshot Account=>(LocalAccountSnapshot)Modules[typeof(LocalAccountSnapshot)];
        public LocalAssetsSnapshot Assets=>(LocalAssetsSnapshot)Modules[typeof(LocalAssetsSnapshot)];
        public LocalDungeonState Run=>(LocalDungeonState)Modules[typeof(LocalDungeonState)];
        public LocalDungeonSettlementState Settlement=>(LocalDungeonSettlementState)Modules[typeof(LocalDungeonSettlementState)];
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalDungeonState? run=null,LocalTownRecovery? recovery=null,Guid? session=null)
            =>new(session??Account.OwnerGuid,new(true,0,null,Modules.SetItem(typeof(LocalAccountSnapshot),account??Account)
                .SetItem(typeof(LocalDungeonState),run??Run).SetItem(typeof(LocalTownRecovery),
                    recovery??Modules.GetValueOrDefault(typeof(LocalTownRecovery)) as LocalTownRecovery??LocalTownRecovery.Empty)));
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;
            var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)Modules=Modules.SetItem(state.GetType(),state);
            return actual;
        }
        public async Task<LocalCommerceOutcome> Execute(LocalCommerceCommand command)
            =>(LocalCommerceOutcome)Apply(await Commerce.ExecuteAsync(command,Context(),default)).Outcome!;
    }
    private static async Task<Fixture> Create(bool settle=true,bool materials=false,ushort durability=45)
    {
        string path=Path.Combine(Program.Work,"dungeon-commerce-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new CommerceIntegrationTests.Characters().Get(0)! with
            {Gameplay=new([],new(0,13,3,0,144,156,20261012,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"副本商务",template,1,default)){write.Commit();account=write.Proposed;}
        // Selection preserves the persisted character revision. Only an
        // already selected TownReady owner can commit a separate town motion.
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var character=account.Selected! with {Town=38,Area=2,X=80,Y=211,State=0,RoomReturnPoint=new(38,0,699,284,5),Revision=account.Selected!.Revision+1};
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=character,Characters=[character]},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);var items=new Items();var item=items.Get(20)!;
        ImmutableArray<LocalAssetGrant> grants=[new(item,1,new(1234567,durability)),new(item,1,new(2345678,durability))];
        if(materials)grants=grants.Add(new(items.Get(10)!,13,new(0,0)));
        var planned=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:500,Cera:50));
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,planned,default)){write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,76146,[new(77,1,3)]){NpcTemplates=ImmutableHashSet.Create(1000U)};
        var other=new LocalDungeonRoom(1,0,76147,[]);
        var definition=new LocalDungeonDefinition(6,1,0,0,0,room){Rooms=[room,other],ResourceHash=Hash};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[6],definition,123)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var f=new Fixture {Database=path,Store=store,Commerce=new(store,new Catalog(materials),items,new FoundationExecutor()),
            SettlementExecutor=new(store,store,new LocalRevivalExecutor(store,new FoundationExecutor())),
            Modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)
                .Add(typeof(LocalDungeonState),run).Add(typeof(LocalDungeonSettlementState),LocalDungeonSettlementState.Empty)
                .Add(typeof(LocalDungeonActorSpace),new LocalDungeonActorSpace(account.OwnerGuid,403))};
        var combat=new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        ushort actor=account.Selected!.Id;
        byte[] death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,402);BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),actor);
        var killed=f.Apply(await combat.ExecuteAsync(new LocalDungeonDeathCommand(402,actor,death.ToImmutableArray()),f.Context(),default));
        Check.True(killed.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
        Check.True(f.Run.DungeonCleared && f.Run.ClearedRooms.Contains((0,0)));
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402).DungeonCleared);
        if(settle)
        {
            byte[] boss=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(boss,f.Account.Selected!.Id);BinaryPrimitives.WriteUInt16LittleEndian(boss.AsSpan(2),402);
            Check.Equal("Entered",f.Apply(await f.SettlementExecutor.ExecuteAsync(new LocalDungeonBossConfirmationCommand(402,f.Account.Selected.Id,boss.ToImmutableArray()),f.Context(),default)).Outcome!.Status);
            byte[] result=new byte[42];result[10]=23;
            Check.Equal("Completed",f.Apply(await f.SettlementExecutor.ExecuteAsync(new LocalDungeonPlayResultCommand(23,result.ToImmutableArray()),f.Context(),default)).Outcome!.Status);
        }
        return f;
    }
    private static async Task Gates()
    {
        var f=await Create();string saved=Facts(f.Database);var run=f.Run;
        var buy=new LocalNpcBuyCommand(30,10,2,1000,1000);
        foreach(var invalid in new[]{run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1},run with {CharacterId=0},
            run with {Phase=LocalDungeonPhase.Selecting},run with {Phase=LocalDungeonPhase.Loading},run with {RunId=Guid.Empty},run with {Definition=null},
            run with {Definition=run.Definition! with {ResourceHash=""}},run with {DungeonCleared=false},
            run with {ClearedRooms=ImmutableHashSet<(byte,byte)>.Empty},run with {DeadActors=ImmutableHashSet<ushort>.Empty},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},run with {Room=run.Room! with {MapId=76147}},
            run with {Death=new(1,1,0,Stopwatch.GetTimestamp(),"synthetic")}})
            await Reject(buy,f.Context(run:invalid));
        var selected=f.Account.Selected!;
        var dead=selected with {Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with {Hp=0}}};
        await Reject(buy,f.Context(account:f.Account with {Selected=dead,Characters=[dead]}));
        var uninitialized=selected with {Gameplay=selected.Gameplay with {Initialized=false}};
        await Reject(buy,f.Context(account:f.Account with {Selected=uninitialized,Characters=[uninitialized]}));
        await Reject(buy,f.Context(recovery:new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,run.RunId)));
        await Reject(buy with {Npc=1001},f.Context());await Reject(buy with {Shop=1001},f.Context());
        await Reject(buy with {Template=999},f.Context());
        foreach(var command in new LocalCommerceCommand[]{new LocalSellCommand(31,1000,1001,[new(0,10,1)]),
            new LocalCashBuyCommand(32,99),new LocalMailReadCommand(),new LocalMailClaimCommand(33,[1]),
            new LocalDisassembleCommand(34,0,ushort.MaxValue,1000,[9])})await Reject(command,f.Context());
        var old=await f.Commerce.ExecuteAsync(buy,f.Context(session:Guid.NewGuid()),default);
        Check.True(old.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.LeaseLost});Check.True(old.Prepared is null);
        Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(run,f.Run));
        Check.Equal(LocalCommerceStatus.Bought,(await f.Execute(buy)).Result);
        // An ImmediateReplay from a foreign scene (including the legacy empty
        // scope) cannot suppress another authorized transaction with equal seq.
        foreach(string foreignScene in new[]{"", "other-run-other-room"})
        {
            var replay=(LocalCommerceReplay)f.Modules[typeof(LocalCommerceReplay)];
            f.Modules=f.Modules.SetItem(typeof(LocalCommerceReplay),replay with {Scene=foreignScene});
            long gold=f.Assets.Gold,revision=f.Account.Selected!.Revision;
            Check.Equal(LocalCommerceStatus.Bought,(await f.Execute(buy)).Result);
            Check.Equal(gold-10,f.Assets.Gold);Check.Equal(revision+1,f.Account.Selected!.Revision);
            Check.True(ReferenceEquals(run,f.Run));
        }
        async Task Reject(LocalCommerceCommand command,CommandContext context)
        {
            var result=await f.Commerce.ExecuteAsync(command,context,default);
            Check.True(result.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected},$"Expected refusal: {command.GetType().Name}, got {result.Outcome?.Status}");
            Check.True(result.Prepared is null);Check.True(result.Outcome!.StateChanges.IsEmpty);Check.Equal(saved,Facts(f.Database));
        }
    }
    private static async Task PlacedAndPartyRepair()
    {
        foreach(var (merchant,quick) in new[]{(100000610u,false),(1051u,false),(0u,false),(0u,true)})
        {
            var f=await Create(settle:false,durability:10);
            var room=f.Run.Room! with {NpcTemplates=merchant==0?[]:[merchant]};
            var run=f.Run with {Room=room,Definition=f.Run.Definition! with {Start=room,Rooms=[room]},DungeonCleared=false,
                SharedPartyGeneration=Guid.NewGuid()};
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run)
                .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true));
            var guard=new LocalPartyDungeonGuardExecutor(f.Commerce);
            var request=new LocalEquipmentRepairCommand(90,0,ushort.MaxValue,ushort.MaxValue,0,0);
            if(merchant==0)
            {
                var refused=await guard.ExecuteAsync(request,f.Context(),default);
                Check.True(refused.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
                request=quick?request with {Quick=1}:request with {OneClick=true};
            }
            var stale=await guard.ExecuteAsync(request,f.Context(run:run with {Epoch=run.Epoch+1}),default);
            Check.True(stale.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
            var loading=await guard.ExecuteAsync(request,f.Context(run:run with {Phase=LocalDungeonPhase.Loading}),default);
            Check.True(loading.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
            var accepted=f.Apply(await guard.ExecuteAsync(request,f.Context(),default));
            Check.True(accepted.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.EquipmentRepaired},accepted.Outcome?.ToString()??"Missing repair outcome");
            long gold=500-2*LocalEquipmentRepairRules.Cost(new Catalog().FindRepair(20)!,10,quick?150:100);
            Check.Equal(gold,f.Assets.Gold);
            Check.True(LocalItemRules.All(f.Assets).All(row=>row.Attributes.Durability==45));
            var receipt=f.Assets.Receipts.Values.Single(row=>row.Key.StartsWith("equipment-repair:",StringComparison.Ordinal));
            Check.Equal(merchant,JsonSerializer.Deserialize<LocalEquipmentRepairInput>(receipt.Input)!.DungeonSource!.Merchant);
            var replay=f.Apply(await guard.ExecuteAsync(request,f.Context(),default));
            Check.True(replay.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Replayed});
            Check.Equal(gold,f.Assets.Gold);Check.True(ReferenceEquals(run,f.Run));
        }
    }
    private static async Task SharedShop()
    {
        var f=await Create(settle:false);
        var run=f.Run with {SharedPartyGeneration=Guid.NewGuid()};
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run)
            .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true));
        var guard=new LocalPartyDungeonGuardExecutor(f.Commerce);
        var buy=new LocalNpcBuyCommand(30,10,2,1000,1000);
        var sell=new LocalSellCommand(31,1000,1000,[new(0,10,1)]);
        foreach(var invalid in new[]{run with {Phase=LocalDungeonPhase.Selecting},run with {Phase=LocalDungeonPhase.Loading},
            run with {Epoch=run.Epoch+1},run with {DungeonCleared=false},run with {InitializedRooms=[]}})
        {
            foreach(var command in new LocalCommerceCommand[]{buy,sell})
            {
                var denied=await guard.ExecuteAsync(command,f.Context(run:invalid),default);
                Check.True(denied.Prepared is null&&denied.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
            }
        }
        async Task<LocalCommerceStatus> Trade(LocalCommerceCommand command)
            =>((LocalCommerceOutcome)f.Apply(await guard.ExecuteAsync(command,f.Context(),default)).Outcome!).Result;
        Check.Equal(LocalCommerceStatus.Rejected,await Trade(buy with {Shop=1001}));
        Check.Equal(LocalCommerceStatus.Rejected,await Trade(sell with {Shop=1001}));
        Check.Equal(500L,f.Assets.Gold);
        Check.Equal(LocalCommerceStatus.Bought,await Trade(buy));
        Check.Equal(LocalCommerceStatus.Replayed,await Trade(buy));
        Check.Equal(LocalCommerceStatus.Sold,await Trade(sell));
        Check.Equal(LocalCommerceStatus.Replayed,await Trade(sell));
        Check.Equal(510L,f.Assets.Gold);
        Check.True(ReferenceEquals(run,f.Run));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task SoloOneClickRepair()
    {
        var f=await Create(settle:false,durability:10);
        var room=f.Run.Room! with {NpcTemplates=ImmutableHashSet<uint>.Empty};
        var run=f.Run with {Room=room,Definition=f.Run.Definition! with {Start=room,Rooms=[room]},DungeonCleared=false};
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run);
        var request=new LocalEquipmentRepairCommand(91,0,ushort.MaxValue,ushort.MaxValue,0,0){OneClick=true};
        string before=Facts(f.Database);
        var ordinary=await f.Commerce.ExecuteAsync(request with {OneClick=false},f.Context(),default);
        Check.True(ordinary.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        Check.True(ordinary.Prepared is null);Check.Equal(before,Facts(f.Database));
        foreach(var invalid in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {RunId=Guid.Empty},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},run with {Epoch=run.Epoch+1}})
        {
            var rejected=await f.Commerce.ExecuteAsync(request,f.Context(run:invalid),default);
            Check.True(rejected.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
            Check.True(rejected.Prepared is null);Check.Equal(before,Facts(f.Database));
        }
        var pending=new LocalTownRecovery(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,run.RunId);
        var recovering=await f.Commerce.ExecuteAsync(request,f.Context(recovery:pending),default);
        Check.True(recovering.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        Check.Equal(before,Facts(f.Database));
        var accepted=await f.Execute(request);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,accepted.Result);
        Check.Equal(324L,f.Assets.Gold);
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Attributes.Durability==45));
        var receipt=f.Assets.Receipts.Values.Single(row=>row.Key.StartsWith("equipment-repair:",StringComparison.Ordinal));
        var input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(receipt.Input)!;
        Check.True(input.Request.OneClick);Check.Equal(0U,input.DungeonSource!.Merchant);
        Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(request)).Result);
        Check.Equal(324L,f.Assets.Gold);
    }
    private static async Task SummonedDelilah()
    {
        var f=await Create(settle:false,durability:10);
        var template=PotionTests.Template(2600154) with {MinimumLevel=45};
        var items=new Items();
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            [new LocalAssetGrant(template,2,new(0,0)),new LocalAssetGrant(items.Get(3037)!,40,new(0,0))]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=45},granted,default))
        {
            write.Commit();
            f.Modules=f.Modules.SetItem(typeof(LocalAccountSnapshot),write.ProposedAccount).SetItem(typeof(LocalAssetsSnapshot),write.ProposedAssets);
        }
        var room=f.Run.Room! with {NpcTemplates=[]};
        var nearby=new LocalDungeonRoom(1,0,76147,[]);
        var dungeon=f.Run.Definition! with {Id=9650,Start=room,Rooms=[room,nearby]};
        var run=f.Run with {RunId=Guid.NewGuid(),Definition=dungeon,Room=room,DungeonCleared=false,DeadActors=[],ClearedRooms=[]};
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run);
        const string permit="400000147 400000148 400000149 400000150 400000151 400000152 400000153 400000154 400000155 400000156 "
            +"400000157 400000158 400000159 400000160 9650 400000897 400000898 400000899 400000900 400000901 400000902 400000903 "
            +"400000904 400000905 400000906 400000907 400000908 400000909 400000910 400000911 400000912 400000913 400000914 400000915 400000916";
        string resource="[name]\n`Fixture Delilah`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n45\n[attach type]\n`[free]`\n"
            +"[stackable type]\n`[waste]` 0\n[expert type]\n`[doll_controller]`\n[sub type]\n2\n[cool time]\n300000\n[cooltime group]\n100\n"
            +"[summon npc]\n1000\n[limit dungeon]\n"+permit+"\n[/limit dungeon]\n[item category]\n`disible limit dungeon`\n[/item category]\n";
        var potionCatalog=new LocalPvfPotionCatalog();
        Check.True(potionCatalog.Prepare(template,resource));
        Check.True(!new LocalPvfPotionCatalog().Prepare(template,resource.Replace("9650","9660")));
        Check.True(!new LocalPvfPotionCatalog().Prepare(template,resource.Replace("[/limit dungeon]\n","")));
        long now=1_000_000;
        f.Commerce=new(f.Store,new Catalog(),new Items(),new FoundationExecutor(),clock:()=>DateTimeOffset.FromUnixTimeMilliseconds(now));
        var potions=new LocalPotionExecutor(f.Store,potionCatalog,new FoundationExecutor(),()=>now,true);
        var source=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==2600154);
        var summon=new LocalPotionUseCommand(25,source.Slot,0,1234,2600154);
        var sale=new LocalSellCommand(26,1000,1000,[new(0,10,1)]);
        var repair=new LocalEquipmentRepairCommand(27,0,9,ushort.MaxValue,0,0);
        var buy=new LocalNpcBuyCommand(28,2600655,1,1000,1000);
        async Task<LocalFateExchangeQueryOutcome> Query(uint npc,LocalDungeonState? current=null)
            => (LocalFateExchangeQueryOutcome)(await f.Commerce.ExecuteAsync(new LocalFateExchangeQueryCommand(npc),f.Context(run:current),default)).Outcome!;
        Check.Equal(LocalFateExchangeQueryStatus.Rejected,(await Query(1000)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(buy)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(sale)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(repair)).Result);
        foreach(var ineligible in new[]{run with {Definition=dungeon with {Id=6}},run with {SharedPartyGeneration=Guid.NewGuid()},
            run with {Phase=LocalDungeonPhase.Loading}})
        {
            var failed=await potions.ExecuteAsync(summon,f.Context(run:ineligible),default);
            Check.True(failed.Prepared is null&&failed.Outcome is LocalPotionOutcome {Result:LocalPotionStatus.Rejected});
        }
        string before=Facts(f.Database);
        var discarded=await potions.ExecuteAsync(summon,f.Context(),default);
        Check.True(discarded.Prepared is not null);
        discarded.Prepared!.Dispose();
        Check.Equal(before,Facts(f.Database));
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(sale)).Result);
        var used=(LocalPotionOutcome)f.Apply(await potions.ExecuteAsync(summon,f.Context(),default)).Outcome!;
        Check.True(used.Result==LocalPotionStatus.Used,used.Reason??used.Result.ToString());
        Check.True(f.Run.NativeSummon is null);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==source.InstanceId).Count);
        Check.Equal(1_300_000L,f.Account.Selected!.Gameplay.PotionCooldowns["group:100"]);
        Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)(await potions.ExecuteAsync(summon,f.Context(),default)).Outcome!).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(sale with {Shop=1001})).Result);
        var moved=f.Run with {Room=nearby,InitializedRooms=f.Run.InitializedRooms.Add((1,0))};
        var wrongRoom=await f.Commerce.ExecuteAsync(sale,f.Context(run:moved),default);
        Check.True(wrongRoom.Prepared is null&&wrongRoom.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        var wrongRoomBuy=await f.Commerce.ExecuteAsync(buy,f.Context(run:moved),default);
        Check.True(wrongRoomBuy.Prepared is null&&wrongRoomBuy.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        Check.Equal(LocalFateExchangeQueryStatus.Rejected,(await Query(1000,moved)).Result);
        Check.Equal(LocalFateExchangeQueryStatus.Rejected,(await Query(1001)).Result);
        var current=await Query(1000);
        Check.Equal(LocalFateExchangeQueryStatus.Projected,current.Result);
        Check.True(current.Counts.IsEmpty);
        string beforeBuy=Facts(f.Database);
        foreach(var invalid in new[]{buy with {Shop=1001},buy with {Npc=1001},buy with {Template=10},buy with {Count=3}})
        {
            Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(invalid)).Result);
            Check.Equal(beforeBuy,Facts(f.Database));
        }
        Sql(f.Database,"CREATE TRIGGER reject_delilah_buy BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'delilah buy rollback'); END;");
        try
        {
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await f.Execute(buy)).Result);
            Check.Equal(beforeBuy,Facts(f.Database));
        }
        finally { Sql(f.Database,"DROP TRIGGER reject_delilah_buy"); }
        Check.Equal(LocalCommerceStatus.Bought,(await f.Execute(buy)).Result);
        Check.Equal(20u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==3037).Count);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==2600655).Count);
        string purchased=Facts(f.Database);
        Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(buy)).Result);
        Check.Equal(purchased,Facts(f.Database));
        Check.Equal(500L,f.Assets.Gold);
        Check.Equal(LocalCommerceStatus.Sold,(await f.Execute(sale)).Result);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,(await f.Execute(repair)).Result);
        Check.Equal(432L,f.Assets.Gold);
        Check.Equal((ushort)45,LocalItemRules.All(f.Assets).Single(row=>row.Slot==9).Attributes.Durability);
        now=1_300_000;
        Check.Equal(LocalFateExchangeQueryStatus.Rejected,(await Query(1000)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(buy)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(sale)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await f.Execute(repair)).Result);
    }

    private static async Task Repair()
    {
        var f=await Create(durability:10);
        var single=new LocalEquipmentRepairCommand(40,0,9,ushort.MaxValue,0,0);
        var all=single with {Seq=41, Slot=ushort.MaxValue};
        var run=f.Run;
        var denied=await f.Commerce.ExecuteAsync(single,f.Context(run:run with {DungeonCleared=false}),default);
        Check.True(denied.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        var active=run with {DungeonCleared=false};
        var quick=all with {Quick=1};
        var quickEffect=await f.Commerce.ExecuteAsync(quick,f.Context(run:active),default);
        using(var prepared=quickEffect.Prepared)
        {
            Check.True(prepared is not null,"Paid quick repair must work in the living loaded room");
            var preview=(LocalCommerceOutcome)prepared!.Success.Outcome!;
            Check.Equal(236L,preview.Assets!.Gold);
        }
        var first=await f.Execute(single);
        Check.True(first.Result==LocalCommerceStatus.EquipmentRepaired,first.Reason??first.Result.ToString());
        Check.Equal(412L,f.Assets.Gold);
        Check.Equal((ushort)45,LocalItemRules.All(f.Assets).Single(row=>row.Slot==9).Attributes.Durability);
        Check.Equal((ushort)10,LocalItemRules.All(f.Assets).Single(row=>row.Slot==10).Attributes.Durability);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,(await f.Execute(all)).Result);
        Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(all)).Result);
        Check.Equal(324L,f.Assets.Gold);
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Attributes.Durability==45));
        Check.True(ReferenceEquals(run,f.Run));
    }

    private static async Task PersonalDiscard()
    {
        foreach(bool shared in new[]{false,true})
        {
            var f=await Create(settle:false,materials:true);
            var run=f.Run with {DungeonCleared=false,ClearedRooms=[],DeadActors=[],
                SharedPartyGeneration=shared?Guid.NewGuid():Guid.Empty};
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run)
                .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true));
            f.Commerce=new(f.Store,new Catalog(),new InventoryDiscardTests.Items(),new FoundationExecutor());
            var executor=new LocalPartyDungeonGuardExecutor(f.Commerce);
            var source=LocalItemRules.All(f.Assets).First(r=>r.Template.TemplateId==10);
            var weapon=LocalItemRules.All(f.Assets).First(r=>r.Template.TemplateId==20);
            var request=new LocalInventoryDiscardCommand(71,0,0,0,[new(1,source.Slot,10,2),new(1,weapon.Slot,20,1)]);
            string saved=Facts(f.Database);var original=f.Assets;
            var abandoned=await executor.ExecuteAsync(request,f.Context(),default);
            using(abandoned.Prepared)Check.True(abandoned.Prepared is not null,abandoned.Outcome?.Status??"Prepared discard is absent");
            Check.Equal(saved,Facts(f.Database));
            foreach(var invalid in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {InitializedRooms=[]},
                run with {InCinematicLayer=true},run with {Death=new(0,0,0,1,"test")},
                run with {Room=run.Room! with {MapId=999}},run with {Owner=Guid.NewGuid()}})
                await Reject(f.Context(run:invalid));
            await Reject(f.Context(recovery:new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,run.RunId)));
            var dead=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with
                {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}};
            await Reject(f.Context(account:f.Account with {Selected=dead,Characters=[dead]}));
            // Abandoning a prepared write never publishes or consumes assets.
            Sql(f.Database,"CREATE TRIGGER reject_personal_discard BEFORE DELETE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'discard rollback'); END;");
            var failed=await executor.ExecuteAsync(request,f.Context(),default);
            Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
            Check.Equal(saved,Facts(f.Database));Sql(f.Database,"DROP TRIGGER reject_personal_discard");
            var result=(LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context(),default)).Outcome!;
            Check.Equal(LocalCommerceStatus.InventoryDiscarded,result.Result);
            Check.True(LocalItemRules.Same(source with {Count=source.Count-2},LocalItemRules.All(f.Assets).Single(r=>r.InstanceId==source.InstanceId)));
            Check.True(LocalItemRules.All(f.Assets).All(r=>r.InstanceId!=weapon.InstanceId));
            Check.Equal(original.Gold,f.Assets.Gold);Check.Equal(original.Cera,f.Assets.Cera);
            Check.True(ReferenceEquals(run,f.Run));saved=Facts(f.Database);
            Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context(),default)).Outcome!).Result);
            Check.Equal(saved,Facts(f.Database));
            await Reject(f.Context(run:run with {Phase=LocalDungeonPhase.Loading}));
            var mover=new LocalPartyDungeonGuardExecutor(new LocalAssetsExecutor(f.Store,new FoundationExecutor()));
            var survivor=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==20);
            var move=new LocalAssetsMoveCommand(new(72,0,survivor.Slot,20,0,0,weapon.Slot,0,0,uint.MaxValue,0,0));
            Sql(f.Database,"CREATE TRIGGER reject_personal_move BEFORE UPDATE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'move rollback'); END;");
            var moveFailed=await mover.ExecuteAsync(move,f.Context(),default);
            Check.Equal(LocalAssetsStatus.PersistenceFailure,((LocalAssetsOutcome)moveFailed.Outcome!).Result);
            Check.Equal(saved,Facts(f.Database));Sql(f.Database,"DROP TRIGGER reject_personal_move");
            Check.Equal(LocalAssetsStatus.Moved,((LocalAssetsOutcome)f.Apply(await mover.ExecuteAsync(move,f.Context(),default)).Outcome!).Result);
            Check.True(LocalItemRules.Same(survivor with {Slot=weapon.Slot},LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==survivor.InstanceId)));
            saved=Facts(f.Database);
            Check.Equal(LocalAssetsStatus.Replayed,((LocalAssetsOutcome)f.Apply(await mover.ExecuteAsync(move,f.Context(),default)).Outcome!).Result);
            Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(run,f.Run));
            var cold=new SqliteStateStore(f.Database);await cold.InitializeLocalEntryAsync(default);
            Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));
            async Task Reject(CommandContext context)
            {
                var effect=await executor.ExecuteAsync(request,context,default);
                Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)effect.Outcome!).Result);
                Check.True(effect.Prepared is null&&effect.Outcome.StateChanges.IsEmpty);Check.Equal(saved,Facts(f.Database));
            }
        }
    }
    private static async Task Storage()
    {
        var f=await Create();var run=f.Run;var settlement=f.Settlement;var space=f.Modules[typeof(LocalDungeonActorSpace)];
        var selected=f.Account.Selected!;var profile=selected.Gameplay;var point=LocalTownRules.Point(selected);var returnPoint=selected.RoomReturnPoint;
        string receipts=JsonSerializer.Serialize(f.Assets.Receipts.OrderBy(p=>p.Key));var originals=LocalItemRules.All(f.Assets).ToArray();
        var request=new LocalNpcBuyCommand(30,10,2,1000,1000);
        var bought=await f.Execute(request);Check.Equal(LocalCommerceStatus.Bought,bought.Result);Check.Equal(490L,f.Assets.Gold);
        Check.Equal(2U,LocalItemRules.All(f.Assets).Single(a=>a.Template.TemplateId==10).Count);long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(request)).Result);Check.Equal(revision,f.Account.Selected!.Revision);
        var noShop=run.Definition!.Rooms.Single(r=>r.X==1);
        var changed=run with {Room=noShop,InitializedRooms=run.InitializedRooms.Add((noShop.X,noShop.Y)),ClearedRooms=run.ClearedRooms.Add((noShop.X,noShop.Y))};
        var refused=await f.Commerce.ExecuteAsync(request,f.Context(run:changed),default);
        Check.True(refused.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});Check.True(refused.Prepared is null);
        var sale=new LocalSellCommand(31,1000,1000,[new(0,10,1)]);
        Check.Equal(LocalCommerceStatus.Sold,(await f.Execute(sale)).Result);Check.Equal(510L,f.Assets.Gold);revision=f.Account.Selected!.Revision;
        Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(sale)).Result);Check.Equal(revision,f.Account.Selected!.Revision);
        Check.True(LocalItemRules.All(f.Assets).All(a=>a.InstanceId!=originals.Single(a=>a.Slot==10).InstanceId));
        Check.True(LocalItemRules.Same(originals.Single(a=>a.Slot==9),LocalItemRules.All(f.Assets).Single(a=>a.Slot==9)));
        Check.Equal(50L,f.Assets.Cera);Check.True(LocalItemRules.SameProfile(profile,f.Account.Selected!.Gameplay));
        Check.Equal(point,LocalTownRules.Point(f.Account.Selected!));Check.Equal(returnPoint,f.Account.Selected!.RoomReturnPoint);
        Check.Equal(receipts,JsonSerializer.Serialize(f.Assets.Receipts.OrderBy(p=>p.Key)));Check.True(ReferenceEquals(run,f.Run));
        Check.True(ReferenceEquals(settlement,f.Settlement));Check.True(ReferenceEquals(space,f.Modules[typeof(LocalDungeonActorSpace)]));
        Check.True(f.Settlement.Current(f.Account,f.Run));
        Check.Equal("Scroll",f.Apply(await f.SettlementExecutor.ExecuteAsync(new LocalDungeonCardScrollCommand(),f.Context(),default)).Outcome!.Status);
        Check.Equal("Layout",f.Apply(await f.SettlementExecutor.ExecuteAsync(new LocalDungeonCardLayoutCommand(),f.Context(),default)).Outcome!.Status);
        Check.Equal("FreeCard",f.Apply(await f.SettlementExecutor.ExecuteAsync(new LocalDungeonFreeCardCommand(0,false,[0,0]),f.Context(),default)).Outcome!.Status);
        // Native action1 confirms option2 (return to town); action2 would only
        // preview the exit choice and cannot release the active dungeon.
        Check.Equal("Exited",f.Apply(await f.SettlementExecutor.ExecuteAsync(new LocalDungeonSettlementExitCommand(1,2,[1,2]),f.Context(),default)).Outcome!.Status);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.Equal(510L,f.Assets.Gold);
        Check.True(f.Modules.GetValueOrDefault(typeof(LocalTownRecovery)) is LocalTownRecovery recovery && recovery.Current(f.Account));
        var durable=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(f.Assets,durable));
    }
    private static async Task Rollback()
    {
        var f=await Create(settle:false);var modules=f.Modules;string saved=Facts(f.Database);
        Sql(f.Database,"CREATE TRIGGER reject_dungeon_buy BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'dungeon buy rollback'); END;");
        var buy=new LocalNpcBuyCommand(40,10,2,1000,1000);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await f.Execute(buy)).Result);Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(modules,f.Modules));
        Sql(f.Database,"DROP TRIGGER reject_dungeon_buy");Check.Equal(LocalCommerceStatus.Bought,(await f.Execute(buy)).Result);
        saved=Facts(f.Database);modules=f.Modules;
        Sql(f.Database,"CREATE TRIGGER reject_dungeon_sale BEFORE DELETE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'dungeon sale rollback'); END;");
        var sale=new LocalSellCommand(41,1000,1000,[new(0,10,1)]);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await f.Execute(sale)).Result);Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(modules,f.Modules));
        Sql(f.Database,"DROP TRIGGER reject_dungeon_sale");Check.Equal(LocalCommerceStatus.Sold,(await f.Execute(sale)).Result);
        Check.Equal(510L,f.Assets.Gold);Check.True(ReferenceEquals(modules[typeof(LocalDungeonState)],f.Run));
        Check.True(ReferenceEquals(modules[typeof(LocalDungeonSettlementState)],f.Settlement));
        var reopened=new SqliteStateStore(f.Database);await reopened.InitializeLocalEntryAsync(default);
        var durable=await reopened.ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(f.Assets,durable));
    }
    private static async Task MaterialPayments()
    {
        var f=await Create(materials:true);var run=f.Run;var settlement=f.Settlement;var profile=f.Account.Selected!.Gameplay;
        var originals=LocalItemRules.All(f.Assets).ToArray();var payments=originals.Where(r=>r.Template.TemplateId==10).OrderBy(r=>r.Slot).ToArray();
        Check.True(payments.Select(r=>r.Count).SequenceEqual(new uint[]{5,5,3}));
        string receipts=JsonSerializer.Serialize(f.Assets.Receipts.OrderBy(p=>p.Key));var modules=f.Modules;string saved=Facts(f.Database);
        Check.True(!LocalContractRegistry.TryGet(MaterialPurchaseProduct,out _),"Material purchase fixture requires a non-contract product");
        var buy=new LocalNpcBuyCommand(50,MaterialPurchaseProduct,2,1000,1000);
        // The grant fails after the same prepared transaction has planned the
        // gold and three source-stack changes. All durable rows must roll back.
        Sql(f.Database,"CREATE TRIGGER reject_dungeon_material_grant BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'dungeon material rollback'); END;");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await f.Execute(buy)).Result);
        Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(modules,f.Modules));
        Sql(f.Database,"DROP TRIGGER reject_dungeon_material_grant");
        var purchased=await f.Execute(buy);Check.Equal(LocalCommerceStatus.Bought,purchased.Result);Check.Equal(494L,f.Assets.Gold);
        var after=LocalItemRules.All(f.Assets);var remaining=after.Single(r=>r.Template.TemplateId==10);
        Check.True(LocalItemRules.Same(payments[2] with {Count=1},remaining));
        Check.True(after.All(r=>r.InstanceId!=payments[0].InstanceId && r.InstanceId!=payments[1].InstanceId));
        var product=after.Single(r=>r.Template.TemplateId==MaterialPurchaseProduct);Check.Equal(2U,product.Count);
        Check.True(product.InstanceId!=Guid.Empty && originals.All(r=>r.InstanceId!=product.InstanceId));
        foreach(var untouched in originals.Where(r=>r.Template.TemplateId!=10))
            Check.True(LocalItemRules.Same(untouched,after.Single(r=>r.InstanceId==untouched.InstanceId)));
        Check.Equal(2U,purchased.Grants.Single().Granted);Check.Equal(product.InstanceId,purchased.Grants.Single().InstanceId);
        saved=Facts(f.Database);long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalCommerceStatus.Replayed,(await f.Execute(buy)).Result);Check.Equal(saved,Facts(f.Database));Check.Equal(revision,f.Account.Selected!.Revision);
        modules=f.Modules;
        var insufficient=await f.Commerce.ExecuteAsync(buy with {Seq=51,Count=1},f.Context(),default);
        Check.True(insufficient.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});Check.True(insufficient.Prepared is null);
        Check.True(insufficient.Outcome!.StateChanges.IsEmpty);Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(modules,f.Modules));
        Check.Equal(50L,f.Assets.Cera);Check.True(LocalItemRules.SameProfile(profile,f.Account.Selected!.Gameplay));
        Check.Equal(receipts,JsonSerializer.Serialize(f.Assets.Receipts.OrderBy(p=>p.Key)));
        Check.True(ReferenceEquals(run,f.Run));Check.True(ReferenceEquals(settlement,f.Settlement));Check.True(f.Settlement.Current(f.Account,f.Run));
        var reopened=new SqliteStateStore(f.Database);await reopened.InitializeLocalEntryAsync(default);
        Check.True(LocalItemRules.SameAssets(f.Assets,await reopened.ReadAssetsAsync(f.Account,default)));

        var protectedSources=await Create(materials:true);
        ushort paymentSlot=LocalItemRules.All(protectedSources.Assets).Where(r=>r.Template.TemplateId==10).Min(r=>r.Slot);
        // Fixture-only annotations model persisted locked/expired ordinary
        // materials. Clear/result receipts still come from the real executors.
        foreach(string attributes in new[]{"json_set(attributes_json,'$.Locked',json('true'))",
            "json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',0)"})
        {
            Sql(protectedSources.Database,"UPDATE local_item_assets SET attributes_json="+attributes+" WHERE location=0 AND slot="+paymentSlot);
            protectedSources.Modules=protectedSources.Modules.SetItem(typeof(LocalAssetsSnapshot),await protectedSources.Store.ReadAssetsAsync(protectedSources.Account,default));
            string before=Facts(protectedSources.Database);var prior=protectedSources.Modules;
            var denied=await protectedSources.Commerce.ExecuteAsync(buy,protectedSources.Context(),default);
            Check.True(denied.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});Check.True(denied.Prepared is null);
            Check.True(denied.Outcome!.StateChanges.IsEmpty);Check.Equal(before,Facts(protectedSources.Database));Check.True(ReferenceEquals(prior,protectedSources.Modules));
        }
    }
    private static string Facts(string path)=>Rows(path,"SELECT revision,gameplay_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id),town,area,x,y,state FROM local_entry_characters")
        +Rows(path,"SELECT cera,asset_revision FROM local_entry_accounts")+Rows(path,"SELECT instance_id,template_json,count,location,slot,attributes_json,hex(raw119),hex(detail) FROM local_item_assets ORDER BY instance_id")
        +Rows(path,"SELECT instance_id,template_id,quality_seed,durability,slot,attributes_json,hex(raw119),hex(detail) FROM local_weapon_assets ORDER BY instance_id");
    private static string Rows(string path,string sql)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<object[]>();
        while(reader.Read()){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}return JsonSerializer.Serialize(rows);
    }
    private static void Sql(string path,string sql)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
    }
    private static async Task BossLayeredCommerce()
    {
        var f=await Create(durability:10);
        var stageLayer=new LocalDungeonRoom(0,0,100001178,[new(77,1,3)]);
        var baseBoss=f.Run.Room! with {NpcTemplates=[],CinematicLayer=stageLayer};
        var definition=f.Run.Definition! with {Id=100000326,Start=baseBoss,Rooms=[baseBoss]};
        var combatStageRun=f.Run with {Room=stageLayer,Definition=definition,InCinematicLayer=false};
        var cinematicStageRun=f.Run with {Room=baseBoss,Definition=definition,InCinematicLayer=true,
            InitializedLayers=ImmutableHashSet.Create((baseBoss.X,baseBoss.Y))};
        var unclearedCinematic=cinematicStageRun with {DungeonCleared=false};
        Check.True(LocalDungeonCommerceRules.LoadedRoom(f.Account,combatStageRun,null) is {MapId:100001178});
        Check.True(LocalDungeonCommerceRules.CurrentRoom(f.Account,combatStageRun) is {MapId:100001178});
        Check.True(LocalDungeonCommerceRules.LoadedRoom(f.Account,cinematicStageRun,null) is {MapId:76146});
        Check.True(LocalDungeonCommerceRules.CurrentRoom(f.Account,cinematicStageRun) is {MapId:76146});
        Check.True(LocalDungeonCommerceRules.LoadedRoom(f.Account,unclearedCinematic,null) is null);
        Check.True(LocalDungeonCommerceRules.CurrentRoom(f.Account,unclearedCinematic) is null);
        f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),combatStageRun);
        var quickRepairCmd=new LocalEquipmentRepairCommand(950,0,ushort.MaxValue,ushort.MaxValue,0,0){OneClick=true};
        var repaired=(LocalCommerceOutcome)f.Apply(await f.Commerce.ExecuteAsync(quickRepairCmd,f.Context(run:combatStageRun),default)).Outcome!;
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,repaired.Result);
        f.Commerce=new(f.Store,Prepare(),new Items(),new FoundationExecutor());
        var source=LocalItemRules.All(f.Assets).First(row=>row.Template.TemplateId==20&&row.Location==0);
        var sold=(LocalCommerceOutcome)f.Apply(await f.Commerce.ExecuteAsync(new LocalSellCommand(951,1000,1000,[new(0,source.Slot,1)]),f.Context(run:cinematicStageRun),default)).Outcome!;
        Check.Equal(LocalCommerceStatus.Sold,sold.Result);
        var rejected=await f.Commerce.ExecuteAsync(quickRepairCmd with {Seq=952},f.Context(run:unclearedCinematic),default);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)rejected.Outcome!).Result);
    }
}
