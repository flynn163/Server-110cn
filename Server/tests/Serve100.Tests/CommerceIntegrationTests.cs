using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static readonly string Hash=new('A',64);
    internal sealed class Items : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch {10=>new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,ushort.MaxValue,Hash),
            3166=>LocalPvfItemTemplates.Parse(id,false,DisassemblyMaterialTests.Definition,Hash),
            490708126 or 490708133 or 490708134=>LocalPvfItemTemplates.Parse(id,false,CashDisguiseResourceTests.Definitions()[id],Hash),
            490704427=>LocalPvfItemTemplates.Parse(id,false,CashMaterialResourceTests.Definition,Hash),
            20=>new(20,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash),
            490709749=>CommerceTests.FixtureCatalog(cashServices:true).ResolvePackage(490709749).Template,
            490709585=>CommerceTests.FixtureCatalog(cashServices:true,saintPackage:true).ResolvePackage(490709585).Template,
            490709586 or >=490709620 and <=490709628=>LocalPvfItemTemplates.Parse(id,false,CommerceTests.SaintPackageRewardDefinition(id),Hash),
            490709750 or 490709751 or 490709752=>LocalPvfItemTemplates.Parse(id,false,CommerceTests.CashPackageRewardDefinition(id),Hash),_=>null};
    }
    internal sealed class Characters : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>job==0?new(0,new(new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
            .ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:1L)),Hash):null;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Salvage assistant owner preview guards rollback and single receipt",SalvageAssistant);
        yield return("Salvage assistant exchange epics and unidentified gear use validated machine and atomic batch",SalvageSpecial);
        yield return("Epic book gift credits account fragments with source rollback replay and cold projection",EpicBookGiftStorage);
        yield return("110CN NPC epic disassembly transaction preserves ordinary products and restores source on failure",EpicDisassemblyStorage);
        yield return("Shared cube warehouse sale captured slot368 TCP partial batch rollback replay and cold restore",SharedCubeSaleTcp);
        yield return("Golden amplification books MySQL old singleton rows consolidate once and restore native template JSON",GoldenBooksMySql);
        yield return("Inventory sort real TCP atomic rollback compact projection repeat rejection and reconnect",InventorySortTcp);
        yield return("Inventory sort orders real TCP exact categories rollback replay metadata refusal stale owner and reconnect",InventorySortOrdersTcp);
        yield return("Personal cargo native slot2 hint and sort20 TCP rollback scoped ACK no-op and cold restore",()=>CargoSortTcp(2));
        yield return("Account cargo sort20 TCP rollback scoped ACK shared revision no-op and cold restore",()=>CargoSortTcp(12));
        yield return("Magic seal real MySQL atomic gold UID rollback immediate replay and cold restoration",MagicSealStorage);
        yield return("Magic seal real TCP393 absolute NOTI14 before ACK malformed rejection replay and reconnect projection",MagicSealTcp);
        yield return("Inventory sort20 no-op preserves assets then magic seal393 and disassembly26 on same TCP connection",InventorySortThenMagicSealTcp);
        yield return("Magic seal frozen asset exception rejects unpaid unrelated and repeated mutations",MagicSealGuards);
        yield return("Gold expansion MySQL exact eight fees rollback old JSON default replay writer guards and reconnect",GoldExpansionStorage);
        yield return("Gold expansion real TCP938 initial state972 ACK wallet rejection replay and reconnect",GoldExpansionTcp);
        yield return("Commerce real MySQL gold/CERA grant rollback and bounded immediate replay",Storage);
        yield return("Mail real MySQL delivery/claim UID gold receipt rollback deletion and restart",Mail);
        yield return("Commerce real TCP17B NPC purchase171B ACK wallet full bag and reconnect",Tcp);
        yield return("Town commerce real TCP regional buy single batch sale wrong shop replay and reconnect",TownShopTcp);
        yield return("Mail real TCP open153 summary claim95 state134 and committed wallet inventory",MailTcp);
        yield return("Player mail real TCP94/315/324 cross-character debit escrow reconnect and full64bit claim",PlayerMailTcp);
        yield return("Quests real TCP town and completion clearflags retain marker16 and independent native plaintext",QuestProjectionTcp);
        yield return("Commerce ordinary equipment disassembly preserves full batch on reward SQL failure",()=>Disassembly());
        yield return("Commerce fixed NPC disassembly commits both sources and exact rewards once",()=>Disassembly(batch:true,independent:true));
        yield return("Commerce reinforced sealed equipment disassembly retains atomic rewards and exact replay",()=>Disassembly(2));
        yield return("Commerce forged equipment disassembly retains atomic rewards and exact replay",()=>Disassembly(forge:8));
        yield return("Commerce amplified equipment disassembly retains atomic rewards and exact replay",()=>Disassembly(10,amplificationType:3,amplificationValue:120));
        yield return("Commerce legacy amplified equipment disassembly accepts its saved zero base value",()=>Disassembly(10,amplificationType:3));
        yield return("Commerce mixed modified equipment disassembly preserves complete batch on SQL rollback and replay",()=>Disassembly(10,8,3,120,batch:true));
        yield return("Commerce modified equipment disassembly rejects inconsistent core without consuming batch",()=>Disassembly(10,8,3,120,mismatchedCore:true,batch:true));
        yield return("Commerce disassembly rejects out of range forge without consuming source",()=>Disassembly(forge:9,unsupported:true));
        yield return("Commerce disassembly retains unidentified amplification refusal without consuming source",()=>Disassembly(amplificationType:0x80,unsupported:true));
        yield return("Commerce disassembly rejects orphan amplification value without consuming source",()=>Disassembly(amplificationValue:120,unsupported:true));
        yield return("Cash cart real TCP ordered ACK64 batch duplicate rows immediate replay reconnect and cold MySQL",CashCartTcp);
        yield return("Cash cart real TCP later-row rejection total funds capacity and mixed expansion stay atomic",CashCartRejectedTcp);
        yield return("Cash cart shared MySQL preparation second-insert rollback complete grants and revision replay fence",CashCartStorage);
        yield return("Avatar box real TCP atomic nine rewards rollback capacity replay and reconnect",AvatarBoxTcp);
        yield return("Cash avatar real TCP category ACK complete mixed cart replay reconnect and cold UID detail",CashAvatarTcp);
        yield return("Cash avatar real TCP selection model funds and full120 bag rejection preserve complete assets",CashAvatarRejectedTcp);
        yield return("Cash avatar real MySQL mixed-cart second insert abort rolls back wallet profile and ordinary rows",CashAvatarRollbackTcp);
        yield return("Cash products real TCP coin wallet pet egg identity atomic rejection replay and reconnect",CashProductsTcp);
        yield return("Cash products real MySQL mixed coin pet grant failure rolls back serial and wallets",CashProductsRollback);
        yield return("Cash package intact expiry account limit across characters rollback and restart",CashPackageStorage);
        yield return("Cash package real TCP intact inventory expiry and weekly851 snapshot reconnect",CashPackageTcp);
        yield return("Cash Linus mould TCP purchase rollback material slot and replay",CashMouldTcp);
        yield return("Cash weekly gift MySQL purchase lifetime rollback replay opening and restart",CashGiftStorage);
        yield return("Cash package open MySQL debit rewards rollback capacity replay and reconnect",()=>PackageUseStorage());
        yield return("Cash package open real TCP ACK before replacement slot full bag and reconnect",()=>PackageUseTcp());
        yield return("Saint package open MySQL complete ten rewards mixed bags rollback replay and reconnect",()=>PackageUseStorage(true));
        yield return("Saint package open real TCP ACK before ten intact rewards and reconnect",()=>PackageUseTcp(true));
        yield return("Cash disguise purchase complete bonuses rollback capacity replay and TCP",DisguisePurchase);
        yield return("Gift box post-startup row opens through the on-demand owner fallback",GiftOnDemandOpen);
        yield return("Gift box real TCP160 ACK before inventory wrong choice full bag and reconnect",GiftBoxTcp);
        yield return("Gift special MySQL mixed sockets lifetime full detail and pet serial rollback restoration",GiftSpecialStorage);
        yield return("Gift box fixed MySQL all rewards rollback immediate replay and reconnect facts",()=>GiftBoxStorage(-1));
        yield return("Gift box selected MySQL opcode160 all rewards rollback replay and reconnect facts",()=>GiftBoxStorage(2));
        yield return("Gift box complete-category MySQL exact set rollback replay and reconnect facts",()=>GiftBoxStorage(0));
        yield return("Gift upgrade TCP rollback persisted core and reconnect",GiftUpgradeTcp);
        yield return("Gift epic exchange TCP rollback persisted acquisition flag and reconnect",()=>GiftUpgradeTcp(true));
        yield return("Gift legacy missing qualification MySQL TCP upgrade rollback and reconnect",LegacyGiftSourceTcp);
        yield return("Gift random MySQL materials rollback replay without redraw and relative expiry retained on reconnect",RandomGiftStorage);
        yield return("Gift actual10321218 consecutive TCP opens rollback duplicate frame and reconnect",TalismanResetBoxRepeatTcp);
        yield return("Gift random real TCP6B160 ACK before13 and source request-shape rejection",RandomGiftTcp);
        yield return("Gift batch native8 MySQL TCP complete ACK atomic rollback replay receipt and cold restore",GiftBatchTcp);
        yield return("Gift batch unknown MySQL COMMIT retires owner and reloads exact all-or-none batch",GiftBatchUnknownCommit);
        yield return("Gift batch actual570 contracts mixed with equipment TCP rollback complete ACK receipt and replay",GiftBatchContractsTcp);
        yield return("Gift usage MySQL reward rollback wallet replay cooldown daily weekly and frozen lifetime reconnect",GiftUsageStorage);
        yield return("Gift MySQL gross grants include consumed source and material quantities before reward merging",GiftGrossGrantStorage);
        yield return("Gift real TCP160 same source reward ACK reports gross three instead of net two",GiftGrossGrantTcp);
        yield return("Gift weekly material MySQL open rollback replay and reconnect retain frozen expiry",GiftWeeklyMaterialStorage);
        yield return("Gift MySQL timed equipment and sealed weapons rollback wear old JSON and reconnect without renewing expiry",GiftEquipmentLifetimeStorage);
        foreach(var test in GiftRestrictionMySqlCases())yield return test;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        if(File.Exists(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))&&File.Exists(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")))
            yield return("110CN actual PVF native epic piece catalog binds legacy equipment, fragment and recipe",ActualNativeEpicPieceCatalog);
        yield return("Native epic ledger checks mapped identity, overflow, zero and unrelated existing fragments",EpicLedgerRules);
        foreach(var test in MagicSealCases())yield return test;
        yield return("Mail pure capacity identity content conflicts and forbidden asset deletion",Rules);
        foreach(var test in AvatarBoxCases())yield return test;
        foreach(var test in CashAvatarCases())yield return test;
        foreach(var test in CashPackageUseCases())yield return test;
        foreach(var test in GiftBoxCases())yield return test;
    }
    private static MySqlConnection Open(CommerceTestDatabase database)
        =>database.Factory.OpenAsync(default).GetAwaiter().GetResult();
    private static void Sql(CommerceTestDatabase database,string sql){using var db=Open(database);using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    private static string ReadCommerceFacts(CommerceTestDatabase database,params string[] selects)
    {
        using var db=Open(database);using var tx=db.BeginTransaction(System.Data.IsolationLevel.RepeatableRead);
        var facts=new List<List<object?[]>>();
        foreach(string select in selects)
        {
            using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=select;
            using var rows=command.ExecuteReader();var table=new List<object?[]>();
            while(rows.Read())
            {
                var cells=new object?[rows.FieldCount];
                for(int i=0;i<cells.Length;i++)cells[i]=rows.IsDBNull(i)?null:rows.GetValue(i);
                table.Add(cells);
            }
            facts.Add(table);
        }
        tx.Commit();return System.Text.Json.JsonSerializer.Serialize(facts);
    }
    internal static async Task Seed(CommerceTestDatabase database)
    {
        await database.InitializeFreshAsync();var store=await database.OpenStoreAsync();await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(account,"COMMERCE",new Characters().Get(0)!,1,default)){create.Commit();account=create.Proposed;}
        var selected=account.Characters.Single();
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=selected,Characters=[selected],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        // Commerce scenarios seed their own wallet, independently of new-character gifts.
        var before=await store.ReadAssetsAsync(account,default);var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:500,Coin:-before.Coin,Cera:50));
        using(var change=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default)){change.Commit();account=change.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        // Offline synthetic fixture placement; no running owner or player database is modified.
        Sql(database,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
        await database.ReleaseWriterAsync();
    }
    private static GameSession Owner(MySqlStateStore store,bool equipment=false)=>new(8,new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(equipment:equipment),new Items(),new LocalEntryExecutor(store,new Characters())));
    private static async Task Enter(GameSession owner)
    {await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());await owner.SubmitAsync(new LocalSelectCommand(0));await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());}
    private static LocalAccountSnapshot Account(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
    private static async Task<LocalCommerceOutcome> Run(GameSession owner,LocalCommerceCommand command)=>(LocalCommerceOutcome)(await owner.SubmitAsync(command)).Outcome!;
    private static async Task Storage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());await using var owner=Owner(store);await Enter(owner);
        var purchase=await Run(owner,new LocalNpcBuyCommand(30,10,8,1,2));Check.Equal(LocalCommerceStatus.Bought,purchase.Result);
        Check.Equal(460L,purchase.Assets!.Gold);Check.Equal(50L,purchase.Assets.Cera);Check.Equal(8L,LocalItemRules.All(purchase.Assets).Sum(i=>(long)i.Count));
        Check.Equal(2,purchase.Grants.Length);Check.True(purchase.Grants.All(g=>g.InstanceId!=Guid.Empty));long revision=purchase.Assets.Revision;
        var replay=await Run(owner,new LocalNpcBuyCommand(30,10,8,1,2));Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
        Sql(path,"CREATE TRIGGER reject_commerce_grant BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='commerce rollback'");
        var before=await store.ReadAssetsAsync(Account(owner),default);var rejected=await Run(owner,new LocalCashBuyCommand(31,99));
        Check.Equal(LocalCommerceStatus.PersistenceFailure,rejected.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
        var restored=await store.ReadAssetsAsync(Account(owner),default);Check.True(LocalItemRules.SameAssets(before,restored));
        Sql(path,"DROP TRIGGER reject_commerce_grant");var cash=await Run(owner,new LocalCashBuyCommand(31,99));
        Check.Equal(LocalCommerceStatus.CashBought,cash.Result);Check.Equal(43L,cash.Assets!.Cera);Check.Equal(460L,cash.Assets.Gold);
        Check.Equal(11L,LocalItemRules.All(cash.Assets).Sum(i=>(long)i.Count));
        var saved=await store.ReadAssetsAsync(Account(owner),default);Check.True(LocalItemRules.SameAssets(cash.Assets,saved));
        var sold=await Run(owner,new LocalSellCommand(32,1,2,[new(0,65,2)]));Check.Equal(LocalCommerceStatus.Sold,sold.Result);Check.Equal(464L,sold.Assets!.Gold);
        Check.Equal(9L,LocalItemRules.All(sold.Assets).Sum(i=>(long)i.Count));
        var insufficient=await Run(owner,new LocalNpcBuyCommand(33,10,65535,1,2));Check.Equal(LocalCommerceStatus.Rejected,insufficient.Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalSellCommand(34,1,2,default))).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalMailClaimCommand(35,default))).Result);
        Check.Equal(sold.Assets.Revision,Account(owner).Selected!.Revision);
    }
    private static LocalSystemMailDraft Draft()
    {
        byte[] raw=new byte[119];BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),10);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),3);
        return new("系统","补发","邮件测试",123,[new(new Items().Get(10)!,3,new(0,0),raw.ToImmutableArray())]);
    }
    private static async Task Disassembly(byte reinforcement=0,byte forge=0,byte amplificationType=0,ushort amplificationValue=0,
        bool mismatchedCore=false,bool batch=false,bool unsupported=false,bool independent=false)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
        var catalog=CommerceTests.FixtureCatalog(equipment:true,change:(texts,indices)=>
        {
            texts["etc/disjoint.etc"]=texts["etc/disjoint.etc"].Replace("[additional result]\n0 0 0 0 0 0 0 0","[additional result]\n1 3166 0 0 0 0 0 0 0")
                .Replace("[additional result const]\n0 0 0 0 0 0 0 0","[additional result const]\n50 50 8 10 0 0 0 0 0 0 0");
            texts["stackable/crystal.stk"]=DisassemblyMaterialTests.Definition;
            ((Dictionary<long,string>)indices["stackable"])[3166]="stackable/crystal.stk";
            if(independent)texts["etc/disjoint.etc"]+="[independent result]\n[particular item]\n[input index]\n20\n[/input index]\n"
                +"[output index]\n10 1000 6\n[/output index]\n[/particular item]\n[/independent result]\n";
        });
        uint quantity=batch?2u:1u;long expectedGold=500-quantity*100;
        bool modified=reinforcement!=0||forge!=0||amplificationType!=0||amplificationValue!=0;
        if(modified)
        {
            await using(var seedOwner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()))))
            {
                await Enter(seedOwner);
                for(ushort i=0;i<quantity;i++)Check.Equal(LocalCommerceStatus.Bought,
                    (await Run(seedOwner,new LocalNpcBuyCommand((ushort)(60+i),20,0,1,2))).Result);
            }
            using var db=Open(path);
            using var read=db.CreateCommand();read.CommandText="SELECT raw119,attributes_json FROM local_weapon_assets WHERE slot="+(batch?10:9);
            byte[] raw;string attributes;using(var rows=read.ExecuteReader()){Check.True(rows.Read());raw=(byte[])rows.GetValue(0);attributes=Encoding.UTF8.GetString((byte[])rows.GetValue(1));}
            raw[10]=reinforcement;var json=System.Text.Json.Nodes.JsonNode.Parse(attributes)!;json["Reinforcement"]=reinforcement;
            raw[0x57]=mismatchedCore?(byte)0:forge;json["Forge"]=forge;
            raw[19]=amplificationType;json["AmplificationType"]=amplificationType;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),amplificationValue);json["AmplificationValue"]=amplificationValue;
            using var update=db.CreateCommand();update.CommandText="UPDATE local_weapon_assets SET raw119=@raw,attributes_json=@attributes WHERE slot="+(batch?10:9);
            update.Parameters.Add("@raw",MySqlDbType.VarBinary,119).Value=raw;update.Parameters.Add("@attributes",MySqlDbType.LongBlob).Value=Encoding.UTF8.GetBytes(json.ToJsonString());update.ExecuteNonQuery();
        }
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters())));await Enter(owner);
        if(batch&&!modified)Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(59,20,0,1,2))).Result);
        var bought=!modified?await Run(owner,new LocalNpcBuyCommand(60,20,0,1,2)):
            new LocalCommerceOutcome(LocalCommerceStatus.Bought,Account(owner),await store.ReadAssetsAsync(Account(owner),default));Check.Equal(LocalCommerceStatus.Bought,bought.Result);
        Check.Equal((int)quantity,bought.Assets!.Weapons.Length);Check.Equal(expectedGold,bought.Assets.Gold);
        ImmutableArray<ushort> slots=batch?[9,10]:[9];
        if(mismatchedCore||unsupported)
        {
            var refused=await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,slots));
            Check.Equal(LocalCommerceStatus.Rejected,refused.Result);
            Check.Equal(mismatchedCore?"Disassembly equipment upgrade core is inconsistent":"Disassembly equipment upgrade state is unsupported",refused.Reason);
            Check.Equal((ushort)(batch?10:9),refused.DisassemblySource!.Slot);Check.Equal(20u,refused.DisassemblySource.Template);
            Check.Equal(forge,refused.DisassemblySource.Forge);Check.Equal(amplificationType,refused.DisassemblySource.AmplificationType);
            Check.True(LocalItemRules.SameAssets(bought.Assets,await store.ReadAssetsAsync(Account(owner),default)));
            return;
        }
        Sql(path,"CREATE TRIGGER reject_disassembly_reward BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='disassembly rollback'");
        var rejected=await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,slots));Check.Equal(LocalCommerceStatus.PersistenceFailure,rejected.Result);
        var restored=await store.ReadAssetsAsync(Account(owner),default);Check.True(LocalItemRules.SameAssets(bought.Assets,restored));
        Sql(path,"DROP TRIGGER reject_disassembly_reward");var result=await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,slots));Check.Equal(LocalCommerceStatus.Disassembled,result.Result);
        Check.Equal(0,result.Assets!.Weapons.Length);Check.Equal(expectedGold,result.Assets.Gold);
        if(independent)
        {
            Check.True(result.Assets.Items.All(x=>x.Template.TemplateId==10));
            Check.True(result.Assets.Items.OrderByDescending(x=>x.Count).Select(x=>x.Count).SequenceEqual(new uint[]{5,5,2}));
        }
        else
        {
            Check.Equal(2u*quantity,result.Assets.Items.Single(x=>x.Template.TemplateId==10).Count);
            var crystal=result.Assets.Items.Single(x=>x.Template.TemplateId==3166);Check.Equal(quantity,crystal.Count);Check.Equal((ushort)121,crystal.Slot);
        }
        Check.True(LocalItemRules.SameAssets(result.Assets,await store.ReadAssetsAsync(Account(owner),default)));
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalDisassembleCommand(61,0,ushort.MaxValue,1,slots))).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalDisassembleCommand(62,0,ushort.MaxValue,1,slots))).Result);
    }
    private static async Task Mail()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());long mailId,claimId;Guid uid;long revision;
        await using(var owner=Owner(store))
        {
            await Enter(owner);var delivered=await Run(owner,new LocalSystemMailCommand("compensation-1",Draft(),1));Check.Equal(LocalCommerceStatus.MailDelivered,delivered.Result);
            var mail=Account(owner).Selected!.Gameplay.Mailbox.Mails.Single();mailId=mail.MailId;claimId=mail.Attachments.Single().ClaimId;uid=mail.Attachments.Single().Asset.InstanceId;
            Check.True(uid!=Guid.Empty);Check.Equal(0,LocalItemRules.All(delivered.Assets!).Length);
            var delete=await Run(owner,new LocalMailChangeCommand(40,[mailId],0));Check.Equal(LocalCommerceStatus.Rejected,delete.Result);
            revision=Account(owner).Selected!.Revision;
            Sql(path,"CREATE TRIGGER reject_mail_claim BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mail rollback'");
            var failure=await Run(owner,new LocalMailClaimCommand(41,[claimId]));Check.Equal(LocalCommerceStatus.PersistenceFailure,failure.Result);
            Check.Equal(revision,Account(owner).Selected!.Revision);Check.True(!Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().GoldClaimed);
            Check.Equal(500L,(await store.ReadAssetsAsync(Account(owner),default)).Gold);Check.Equal(0,LocalItemRules.All((await store.ReadAssetsAsync(Account(owner),default))).Length);
            Sql(path,"DROP TRIGGER reject_mail_claim");var claimed=await Run(owner,new LocalMailClaimCommand(41,[claimId]));Check.Equal(LocalCommerceStatus.MailClaimed,claimed.Result);
            Check.Equal(623L,claimed.Assets!.Gold);var item=LocalItemRules.All(claimed.Assets).Single();Check.Equal(uid,item.InstanceId);Check.Bytes(Draft().Attachments[0].Raw119.ToArray(),item.Raw119.ToArray());
            Check.True(Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed);
            var duplicate=await Run(owner,new LocalMailClaimCommand(42,[claimId]));Check.Equal(LocalCommerceStatus.Rejected,duplicate.Result);
            await Run(owner,new LocalMailChangeCommand(43,[mailId],0));revision=Account(owner).Selected!.Revision;
            var redelivery=await Run(owner,new LocalSystemMailCommand("compensation-1",Draft(),999));Check.Equal(mailId,redelivery.MailId);
            Check.Equal(revision,Account(owner).Selected!.Revision);Check.True(Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().Deleted);
            var conflict=await Run(owner,new LocalSystemMailCommand("compensation-1",Draft() with {Gold=124},1000));Check.Equal(LocalCommerceStatus.Rejected,conflict.Result);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var restartedStore=(await path.RestartStoreAsync());await restartedStore.InitializeLocalEntryAsync(default);await using(var restarted=Owner(restartedStore))
        {
            await Enter(restarted);var assets=await restartedStore.ReadAssetsAsync(Account(restarted),default);Check.Equal(623L,assets.Gold);Check.Equal(uid,LocalItemRules.All(assets).Single().InstanceId);
            Check.True(Account(restarted).Selected!.Gameplay.Mailbox.Mails.Single().Deleted);revision=Account(restarted).Selected!.Revision;
            var retry=await Run(restarted,new LocalSystemMailCommand("compensation-1",Draft(),1001));Check.Equal(mailId,retry.MailId);Check.Equal(revision,Account(restarted).Selected!.Revision);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(restarted,new LocalMailClaimCommand(44,[claimId]))).Result);
        }
    }
    private static Task Rules()
    {
        var draft=Draft();var delivered=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"k",draft,1);Check.True(delivered.Created);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Change(delivered.Next,[delivered.MailId],0));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,delivered.Next,"k",draft with {Gold=124},2));
        var duplicate=LocalMailboxRules.Deliver(1,delivered.Next,"k",draft,2);Check.True(ReferenceEquals(delivered.Next,duplicate.Next));
        var bad=draft with {Attachments=[draft.Attachments[0] with {Count=6}]};Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"bad",bad,1));
        var special=draft with {Attachments=[draft.Attachments[0] with {Detail=[1]}]};Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"special",special,1));
        byte[] opaque=draft.Attachments[0].Raw119.ToArray();opaque[40]=1;
        var opaqueDraft=draft with {Attachments=[draft.Attachments[0] with {Raw119=opaque.ToImmutableArray()}]};
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"opaque",opaqueDraft,1));
        var defaultDraft=draft with {Attachments=[draft.Attachments[0] with {Raw119=default,Detail=default}]};
        var defaults=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"defaults",defaultDraft,1);
        var normalized=defaultDraft with {Attachments=[defaultDraft.Attachments[0] with {Raw119=new byte[119].ToImmutableArray(),Detail=[]}]};
        Check.True(!LocalMailboxRules.Deliver(1,defaults.Next,"defaults",normalized,2).Created);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplatesProxy());return Task.CompletedTask;
    }
    private static void LocalPvfItemTemplatesProxy()=>Serve100.Infrastructure.Resources.LocalPvfItemTemplates.Parse(10,true,"[equipment type]\n`[hat avatar]`\n[usable job]\n`[all]`\n",Hash);
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"commerce-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        await using(var fixture=await Fixture.Create(folder,path))
        {
            using var socket=await fixture.Open();await Enter(socket);
            byte[] request=Convert.FromHexString("0A00000008000000020000000100000000");Check.Equal(17,request.Length);await Send(socket,21,request,30);
            var ack=await Expected(socket,1,21,30);Check.Equal(171,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);Check.Equal(460u,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1)));
            Check.Equal((ushort)65,BinaryPrimitives.ReadUInt16LittleEndian(ack.Body.AsSpan(17)));
            Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(19)));Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(23)));
            Check.Equal((byte)0,ack.Body[170]);var extra=await Expected(socket,0,14,30);Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(extra.Body.AsSpan(9)));
            var bag=await Expected(socket,0,13,30);AssertBag(bag.Body,460,8);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,21,request,30);Check.Bytes(ack.Body,(await Expected(socket,1,21,30)).Body);await Expected(socket,0,14,30);AssertBag((await Expected(socket,0,13,30)).Body,460,8);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
            await Send(socket,64,Convert.FromHexString("0000010000FF00630000000000000000000000"),31);Check.Equal(24,(await Expected(socket,1,64,31)).Body.Length);
            var wallet=await Expected(socket,0,53,31);AssertMileageSnapshot((await Expected(socket,0,413,31)).Body);Check.Equal(43u,BinaryPrimitives.ReadUInt32LittleEndian(wallet.Body.AsSpan(1)));AssertBag((await Expected(socket,0,13,31)).Body,460,11);
            await Send(socket,21,request[..16],32);Check.Bytes([0,0,0],(await Expected(socket,1,21,32)).Body);
            Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("购买请求无效，请重新选择商品和数量。"),(await Expected(socket,0,488,32)).Body);
        }
        await using(var restarted=await Fixture.Create(folder,path))
        {using var socket=await restarted.Open();var bag=await Enter(socket);AssertBag(bag.Body,460,11);var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);Check.Equal(43L,saved.Cera);}
    }
    private static async Task MailTcp()
    {
        string folder=Path.Combine(Program.Work,"mail-tcp");Directory.CreateDirectory(folder);await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        await using var fixture=await Fixture.Create(folder,database);using var socket=await fixture.Open();await Enter(socket);
        await Run(fixture.Sessions.Last(),new LocalSystemMailCommand("tcp-mail",Draft(),10));
        var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single();long claimId=mail.Attachments[0].ClaimId;Guid uid=mail.Attachments[0].Asset.InstanceId;
        await Send(socket,96,[],50);Check.Bytes([1,0,0],(await Expected(socket,1,96,50)).Body);
        var list=await Expected(socket,0,97,50);ReadMailSummary(list.Body,mail.MailId,claimId);
        await Send(socket,95,new PacketWriter().U32(1).I64(claimId).Bytes(),51);
        var claim=await Expected(socket,1,95,51);Check.Equal(25,claim.Body.Length);Check.Equal(mail.MailId,BinaryPrimitives.ReadInt64LittleEndian(claim.Body.AsSpan(5)));
        Check.Equal(claimId,BinaryPrimitives.ReadInt64LittleEndian(claim.Body.AsSpan(13)));
        var delta=(await Expected(socket,0,14,51)).Body;
        Check.Equal(309,delta.Length);
        Check.Bytes(new PacketWriter().U8(0).U16(2).U16(0).U32(0).U32(623).Bytes(),delta[..13]);
        Check.Bytes(new PacketWriter().U16(65).U32(10).U32(3).Bytes(),delta[156..166]);
        await Expected(socket,0,97,51);
        Check.Equal(uid,LocalItemRules.All((await fixture.Store.ReadAssetsAsync(fixture.Account,default))).Single().InstanceId);
        await Send(socket,134,new PacketWriter().U32(1).I64(mail.MailId).U16(0).Bytes(),52);
        Check.Equal(15,(await Expected(socket,1,134,52)).Body.Length);Check.Bytes(new byte[6],(await Expected(socket,0,97,52)).Body);
        await Send(socket,95,new PacketWriter().U32(1).I64(claimId).Bytes(),53);Check.Bytes([0,4,0],(await Expected(socket,1,95,53)).Body);
    }
    private static async Task QuestProjectionTcp()
    {
        string folder=Path.Combine(Program.Work,"quest-projection-tcp");Directory.CreateDirectory(folder);await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        const string text="[grade]\n`[normal]`\n[type]\n`[meet npc]`\n[sub type]\n-1\n[int data]\n100\n[/int data]\n[level]\n1 90\n[difficulty]\n`10`\n";
        var quests=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(3145,text));
        await using var fixture=await Fixture.Create(folder,database,quests);using var socket=await fixture.Open();await Enter(socket,quests:true);
        await Send(socket,31,Convert.FromHexString("1F00490C"),60);Check.Bytes(Convert.FromHexString("01490C0100000000"),(await Expected(socket,1,31,60)).Body);
        await ReadQuestProjection(socket,60,null);
        await Send(socket,33,Convert.FromHexString("2100490C0000"),61);Check.Bytes(Convert.FromHexString("01490C00000000"),(await Expected(socket,1,33,61)).Body);
        await ReadQuestProjection(socket,61,null);
        await Send(socket,34,Convert.FromHexString("2200490CFFFF0100FFFF"),62);Check.Bytes(Convert.FromHexString("01490C00FA000000000000"),(await Expected(socket,1,34,62)).Body);
        await ReadQuestProjection(socket,62,3145);
        await Expected(socket,0,19,62);await Expected(socket,0,2,62);
        AssertBag((await Expected(socket,0,13,62)).Body,500,0);await Expected(socket,0,14,62);await Expected(socket,0,53,62);AssertMileageSnapshot((await Expected(socket,0,413,62)).Body);await Expected(socket,0,13,62);
        var saved=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Check.Equal((byte)1,saved.Selected!.Gameplay.Quests.Cleared[3145]);Check.Equal(0,saved.Selected.Gameplay.Quests.Active.Count);
    }
    private static async Task ReadQuestProjection(Socket socket,ushort sequence,ushort? cleared)
    {
        var active=await Expected(socket,0,561,sequence);Check.True(!active.Compressed);
        var available=await Expected(socket,0,21,sequence);Check.True(!available.Compressed);
        var packet=await Read(socket);Check.Equal((byte)0,packet.Class);Check.Equal((ushort)356,packet.Opcode);
        // SourceDerived native marker16: class0/op356, marker1, fixed header fields
        // and a zlib member whose plaintext is U32(30000) plus one flag per quest ID.
        Check.True(packet.Compressed,"Quest clearflags must set the on-wire marker16 compression flag");
        Check.Equal((ushort)0,packet.Sequence);
        Check.Equal((byte)1,packet.Raw[15]);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Raw.AsSpan(7)));
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Raw.AsSpan(11)));
        using var input=new MemoryStream(packet.Body);using var zlib=new ZLibStream(input,CompressionMode.Decompress);
        byte[] plain=new byte[30004];zlib.ReadExactly(plain);Check.Equal(-1,zlib.ReadByte());
        byte[] expected=new byte[30004];expected[0]=0x30;expected[1]=0x75;if(cleared is {} id)expected[4+id]=1;
        Check.Bytes(expected,plain);
    }
    private static void ReadMailSummary(byte[] body,long mail,long claim)
    {
        var r=new PacketReader(body);Check.Equal((byte)1,r.U8());Check.Equal((byte)0,r.U8());Check.Equal(claim,r.I64());Check.Equal(0u,r.U32());
        Check.Equal(4,r.Block(30).Length);Check.Equal(123u,r.U32());Check.Equal(10u,r.U32());Check.Equal((byte)1,r.U8());Check.Equal(3u,r.U32());
        Check.Equal((ushort)0,r.U16());Check.Equal((byte)0,r.U8());Check.Equal(0u,r.U32());Check.Equal((byte)0,r.U8());Check.Equal((byte)0,r.U8());Check.Equal((ushort)0,r.U16());
        var raw=r.Raw(153);Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(raw[2..]));Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(raw[6..]));Check.True(raw[119..].IndexOfAnyExcept((byte)0)<0);
        Check.Equal(0u,r.U32());Check.Equal(mail,r.I64());Check.Equal((byte)0,r.U8());Check.Equal((ushort)0,r.U16());Check.Equal((ushort)1,r.U16());
        Check.Equal(mail,r.I64());Check.Equal(0u,r.U32());r.Block(30);r.Block(512);Check.Equal(10u,r.U32());Check.Equal((ushort)1,r.U16());Check.Equal((byte)0,r.U8());r.End();
    }
    private static void AssertBag(byte[] body,uint gold,uint count)
    {
        Check.Equal((byte)0,body[0]);int rows=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));Check.Equal(5+153*rows,body.Length);
        uint total=0;bool wallet=false;for(int i=0;i<rows;i++){var row=body.AsSpan(5+153*i,119);ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(row);uint template=BinaryPrimitives.ReadUInt32LittleEndian(row[2..]),amount=BinaryPrimitives.ReadUInt32LittleEndian(row[6..]);
            if(slot==0){Check.Equal(0u,template);Check.Equal(gold,amount);wallet=true;}else if(template==10)total=checked(total+amount);}
        Check.True(wallet);Check.Equal(count,total);
    }
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence)
    {byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;while(at<frame.Length)at+=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None);}
    private static async Task<WirePacket> Read(Socket socket)
    {
        async Task Exact(Memory<byte> bytes){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException();at+=n;}}
        byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));if(length is <16 or >1048576)throw new IOException("Commerce reply frame length invalid");
        byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));return PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort op,ushort sequence)
    {var p=await Read(socket);Check.Equal(cls,p.Class);Check.Equal(op,p.Opcode);Check.Equal(sequence,p.Sequence);return p;}
    private static async Task<WirePacket> Until(Socket socket,byte cls,ushort op)
    {for(int i=0;i<40;i++){var p=await Read(socket);if(p.Class==cls && p.Opcode==op)return p;}throw new IOException("Commerce expected projection is absent");}
    internal static void AssertMileageSnapshot(byte[] body,LocalMileageWallet? expected=null)
    {
        expected??=LocalMileageWallet.Empty;Check.Equal(13,body.Length);
        var reader=new PacketReader(body);Check.Equal((byte)0,reader.U8());Check.Equal(expected.Balance,reader.I32());
        Check.Equal(expected.ByCashshop,reader.I32());Check.Equal(expected.Today,reader.I32());reader.End();
    }
    private static async Task<WirePacket> Enter(Socket socket,bool quests=false,byte index=0,bool townMail=false,bool cashLimits=false,bool commonInventory=false,LocalMileageWallet? mileage=null,bool accountCargo=false,ushort? nativeSequenceStart=null)
    {
        ushort listSequence=nativeSequenceStart??1;
        ushort selectionSequence=nativeSequenceStart is null?(ushort)10:unchecked((ushort)(listSequence+1));
        ushort inventorySequence=unchecked((ushort)(selectionSequence+1));
        ushort readySequence=unchecked((ushort)(inventorySequence+1));
        await Send(socket,8,[255,255,2],listSequence);await Expected(socket,0,2,listSequence);
        await Send(socket,4,[index,0],selectionSequence);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),inventorySequence);var bag=await Until(socket,0,13);
        Check.Equal((byte)0,bag.Body[0]);
        var worn=await Expected(socket,0,14,inventorySequence);Check.Equal((byte)3,worn.Body[0]);
        var wallet=await Expected(socket,0,53,inventorySequence);Check.Equal(13,wallet.Body.Length);
        AssertMileageSnapshot((await Expected(socket,0,413,inventorySequence)).Body,mileage);
        if(cashLimits)AssertCashLimitSnapshot((await Expected(socket,0,851,inventorySequence)).Body);
        var cargo=await Expected(socket,0,13,inventorySequence);Check.Equal((byte)2,cargo.Body[0]);
        if(accountCargo)Check.Equal((byte)12,(await Expected(socket,0,13,inventorySequence)).Body[0]);
        if(commonInventory)Check.Equal((byte)45,(await Expected(socket,0,13,inventorySequence)).Body[0]);
        // Character entry also clears the two native Weiyang containers, even
        // for these fixtures with no jade or compass. Keep their exact order.
        Check.Bytes([47,0,0],(await Expected(socket,0,13,inventorySequence)).Body);
        Check.Bytes([48,0,0],(await Expected(socket,0,13,inventorySequence)).Body);
        if(quests)
        {
            await ReadQuestProjection(socket,inventorySequence,null);
            // Initial skill projection includes the native 512-byte command-lock
            // configuration before NOTI19; assert it instead of skipping a frame.
            var locks=new byte[516];locks[1]=2;locks.AsSpan(4).Fill(255);locks[190]=locks[191]=0;
            Check.Bytes(locks,(await Expected(socket,0,376,inventorySequence)).Body);
            var movieFlags=await Expected(socket,0,1352,inventorySequence);
            Check.Equal(3754,movieFlags.Body.Length);Check.Equal(3750U,BinaryPrimitives.ReadUInt32LittleEndian(movieFlags.Body));
            Check.True(movieFlags.Body.AsSpan(4).IndexOfAnyExcept((byte)0)<0);
            await Expected(socket,0,19,inventorySequence);
        }
        if(townMail)
        {
            foreach(ushort opcode in new ushort[]{13,13,105,14,14,14})await Expected(socket,0,opcode,inventorySequence);
            Check.Equal((byte)3,(await Expected(socket,0,97,inventorySequence)).Body[0]);
            Check.Bytes([2,0],(await Expected(socket,0,99,inventorySequence)).Body);
        }
        await Send(socket,120,[],readySequence);await Expected(socket,1,120,readySequence);await Expected(socket,0,2,readySequence);return bag;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}public required CommerceTestDatabase Database {get;init;}public required MySqlWriteLease Lease {get;init;}public required TcpServer Server {get;init;}public required LocalEntryModule Entry {get;init;}public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];public LocalAccountSnapshot Account=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null).Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<Fixture> Create(string folder,CommerceTestDatabase database,ILocalQuestCatalog? quests=null,ILocalPlayerMailPolicy? mailPolicy=null,bool townMail=false,ILocalCommerceCatalog? commerce=null,ILocalCashAvatarCatalog? avatars=null,ILocalItemTemplates? items=null,ILocalPotionCatalog? potions=null,ILocalFateCatalog? fate=null,ILocalEquipmentCraftCatalog? craft=null,ILocalExperienceItemCatalog? experienceCatalog=null,bool cashPolicies=false,bool acquisitionProjection=false,LevelTicketTests.Catalog? levelTickets=null,ILocalInventorySortCatalog? sorting=null,Action<IEnumerable<LocalInventorySortSource>>? prepareSort=null)
        {
            var store=await database.RestartStoreAsync(mailPolicy);await store.InitializeLocalEntryAsync(default);var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));TcpServer? server=null;Fixture? fixture=null;
            var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
            var routes=LocalAssetsModule.Routes(entry.Routes(),prepareSort);
            if(townMail)routes=LocalSpecialAssetsModule.Routes(routes);
            if(quests is not null)routes=LocalSkillsModule.Routes(new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).Routes(routes));
            routes=routes.Concat(LocalCommerceModule.Routes()).Concat(potions is null&&experienceCatalog is null?[]:LocalPotionModule.Routes()).Concat(LocalPlayerMailModule.Routes());
            if(experienceCatalog is not null)routes=new LocalExperienceItemModule(experienceCatalog,quests??new LocalGameplayRulesTests.QuestCatalog()).Routes(routes);
            if(levelTickets is not null)routes=routes.Concat(new LocalLevelTicketModule(quests??new LocalGameplayRulesTests.QuestCatalog()).Routes());
            if(craft is not null)routes=routes.Concat(LocalEquipmentCraftModule.Routes());
            if(fate is not null)routes=LocalFateModule.Routes(routes,fate);
            routes=LocalFateBoxModule.Routes(routes);
            if(commerce is not null)routes=routes.Concat(LocalFateExchangeModule.Routes());
            if(cashPolicies)routes=LocalCommerceModule.WithCatalog(routes,commerce??CommerceTests.FixtureCatalog());
            if(acquisitionProjection)routes=LocalInventoryAcquisitionModule.Routes(routes);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,
                ()=>
                {
                    ICommandExecutor executor=new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters()),sortCatalog:sorting);
                    if(townMail)executor=new LocalSpecialAssetsExecutor(store,executor);
                    if(quests is not null)
                    {
                        executor=new LocalSkillsExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),executor);
                        executor=new LocalQuestsExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Items().Get,executor);
                    }
                    executor=new LocalCommerceExecutor(store,commerce??CommerceTests.FixtureCatalog(),items??new Items(),executor,avatars);
                    if(craft is not null)executor=new LocalEquipmentCraftExecutor(store,craft,items??new Items(),executor);
                    if(potions is not null||experienceCatalog is not null)executor=new LocalPotionExecutor(store,potions??new LocalPvfPotionCatalog(),executor,()=>1_000_000);
                    if(experienceCatalog is not null)executor=new LocalExperienceItemExecutor(store,experienceCatalog,
                        new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),
                        new ExperienceItemProtocolTests.Towns(),executor,()=>1_000_000);
                    if(levelTickets is not null)executor=new LocalLevelTicketExecutor(store,levelTickets,levelTickets,
                        new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),
                        new ExperienceItemProtocolTests.Towns(),executor,()=>1_000_000);
                    if(mailPolicy is not null)executor=new LocalPlayerMailExecutor(store,mailPolicy,executor);
                    var owner=new GameSession(8,new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor)));
                    fixture!.Sessions.Add(owner);return owner;
                },entry);
            fixture=new(){Store=store,Database=database,Lease=database.Lease,Server=server,Entry=entry,Sink=sink};
            try{await server.StartAsync();return fixture;}
            catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<Socket> Open(){var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await Expected(socket,1,1,0);return socket;}
        public async ValueTask DisposeAsync()
        {
            try{await Server.DisposeAsync();}
            finally
            {
                try{Entry.Dispose();await Sink.DisposeAsync();}
                finally{await Database.ReleaseWriterAsync(Lease);}
            }
            Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(session=>session.Completion.IsCompleted));
        }
    }
}

// Explicit test-owned schema lifetime. Resource folders are diagnostic output only.
// A restart always releases the real named-lock lease and pins the same logical ID.
internal sealed class CommerceTestDatabase : IAsyncDisposable
{
    private MySqlWriteLease? _lease;
    private Guid? _databaseId;
    private long _lastGeneration;
    private CommerceTestDatabase(MySqlTestDatabase database)=>Database=database;
    internal MySqlTestDatabase Database {get;}
    internal MySqlConnectionFactory Factory=>Database.Factory;
    internal MySqlWriteLease Lease=>_lease??throw new InvalidOperationException("The test writer is closed.");
    internal Guid DatabaseId=>_databaseId??throw new InvalidOperationException("The test database is not initialized.");
    internal static async Task<CommerceTestDatabase> CreateAsync()=>new(await MySqlTestDatabase.CreateAsync());

    internal async Task InitializeFreshAsync()
    {
        if(_databaseId is not null||_lease is not null)throw new InvalidOperationException("The test schema was already initialized.");
        await using(var db=await Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE()";
            if(Convert.ToInt64(await command.ExecuteScalarAsync())!=0)throw new InvalidOperationException("A Commerce seed requires an empty owned schema.");
        }
        _lease=await MySqlLocalEntryTests.Activate(Database);
        await PinIdentityAsync();_lastGeneration=_lease.Generation;
    }

    private async Task PinIdentityAsync()
    {
        await using var db=await Factory.OpenAsync(default);
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default)
            ??throw new InvalidOperationException("The test schema has not been initialized by its seed.");
        if(_databaseId is Guid expected)Check.Equal(expected,state.DatabaseId);
        else {_databaseId=state.DatabaseId;_lastGeneration=state.WriterGeneration;}
    }

    internal async Task<MySqlStateStore> OpenStoreAsync(ILocalAssetCarryPolicy? policy=null)
    {
        await PinIdentityAsync();
        if(_lease is null)
        {
            _lease=await MySqlWriteLease.AcquireAsync(Factory,DatabaseId,default,expectedGeneration:_lastGeneration);
            Check.Equal(_lastGeneration+1,_lease.Generation);_lastGeneration=_lease.Generation;
        }
        var store=new MySqlStateStore(_lease);
        if(policy is not null)store.BindAssetCarryPolicy(policy);
        return store;
    }

    internal async Task<MySqlStateStore> RestartStoreAsync(ILocalAssetCarryPolicy? policy=null)
    {
        await ReleaseWriterAsync();return await OpenStoreAsync(policy);
    }

    internal async ValueTask ReleaseWriterAsync(MySqlWriteLease? expected=null)
    {
        if(expected is not null&&!ReferenceEquals(expected,_lease))
            throw new InvalidOperationException("A fixture tried to release a different test writer.");
        var lease=_lease;_lease=null;
        if(lease is not null)await lease.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try{await ReleaseWriterAsync();}
        finally{await Database.DisposeAsync();}
    }
}
