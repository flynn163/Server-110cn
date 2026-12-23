using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Isolated synthetic databases. No player saves, PVF or client process is used.
internal static partial class GameplayAssetsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gameplay weekly expiry preserves original deadline and rejects unknown resources or inconsistent core",WeeklyExpiry);
        yield return("110CN valor trace weekly reset retires only the old stacks across bag and all cargo",ValorTraceWeeklyReset);
        yield return("Gameplay quantity checks skip unchanged large inventory while preserving exact changed frozen totals",QuantityChangedRows);
        yield return("Gameplay receipt delta binds immutable roots and rejects history rewrite removal or forged identity",ReceiptDeltaProof);
        yield return("Gameplay pickup receipt partitions retain each object's exact shared stack UID and reject duplicated grants",PickupReceiptPartitions);
        yield return("Gameplay complete profile and asset equality preserves rejection semantics without mutable JSON trees",CompleteEquality);
        yield return("Gameplay item equality preserves reordered weapons, opaque bytes and repeated pending identities",ItemEquality);
        yield return("Gameplay item equality cost for ordered and reversed independent inventories",ItemEqualityCost);
        yield return("Gameplay profile pooled JSON preserves object order independence array order and full integer precision",ProfileBufferSemantics);
        yield return("Gameplay profile pooled JSON clears every growth and exception lease without caching mutable backing arrays",ProfileBufferFailureAndMutation);
        yield return("Gameplay cargo explicit empty drag merges across all three containers with bounded spill and no same-container collapse",CargoDragRules);
        yield return("110CN B50 cargo redirects full locked stacks without touching their UID or lock",()=>FullLockedCargo(false));
        yield return("110CN B50 cargo fills compatible stacks before spilling around full locked stacks",()=>FullLockedCargo(true));
        yield return("110CN B50 cargo keeps full destinations, stale requests and locked sources rejected",FullLockedCargoLimits);
        yield return("Gameplay cargo occupied native drag selects compatible or free slot without swapping",CargoOccupiedDrag);
        yield return("Gameplay complete inventory153 projects wallet stack equipment and saved known attributes",Wire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Gameplay inventory-only grant preserves exact unchanged profile stats bytes and atomic replay rollback",UnchangedProfileBytes);
        yield return("Mailbox legacy history migrates atomically and changing one letter preserves unrelated stored bytes",MailboxHistoryRows);
        yield return("Mailbox schema5 local upgrade preserves the active database and rejects marked table loss",MailboxUpgrade);
        yield return("Gameplay assets atomic profile wallet reward UID and exact permanent receipt restart",GrantAndReceipt);
        yield return("Gameplay assets SQL fault disposal and zero-change read preserve every fact",RollbackAndNoChange);
        yield return("Gameplay daily inventory expiry is atomic audited and stable across restart",DailyExpiry);
        yield return("Gameplay account cargo has one account owner across two characters and rejects stale owner",SharedCargo);
        yield return("Gameplay mailbox allocates attachment identity once and claims that exact instance",MailboxIdentity);
        yield return("Gameplay batch mail claim validates current mailbox identity without reloading its full history",BatchMailboxClaim);
        yield return("Gameplay unknown stored asset fields survive moves and new opaque creation is rejected",OpaqueAndSplit);
        yield return("Gameplay unknown root JSON survives bag cargo save rollback and cold reconnect",GameplayUnknownRoot);
        yield return("Gameplay unknown root JSON never restores removed known dictionary entries or omitted nullable state",GameplayKnownReplacement);
        yield return("Gameplay JSON memo rechecks durable text after rollback same-length edits and oversized opaque roots",GameplayJsonMemoProof);
        yield return("Gameplay receipt JSON memo preserves legacy Unicode rollback and rejects changed durable content",ReceiptJsonIntegrity);
        yield return("Gameplay receipt JSON memo remains lossless beyond its byte budget",ReceiptJsonBudget);
        yield return("Gameplay receipt JSON append boundaries preserve durable history and detect same-length edits",ReceiptJsonAppendBoundaries);
        yield return("110CN B50 cargo MySQL full locked target survives rollback and a cold read",FullLockedCargoPersistence);
        yield return("Gameplay cargo native source-slot hint merges compatible stacks and preserves exact quantities",CargoHint);
        yield return("Gameplay cargo explicit empty drag SQL partial identity rollback and restart",CargoDragPersistence);
    }
    private static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('A',64));
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new string('A',64)){WeaponQualification=LocalWeaponQualification.None};
    private static void Assert(bool condition,string reason){if(!condition)throw new InvalidDataException(reason);}
    private static async Task Throws<T>(Func<Task> run) where T:Exception
    {try{await run();}catch(T){return;}throw new InvalidDataException("Expected "+typeof(T).Name);}
    private static async Task<(MySqlStateStore Store,LocalAccountSnapshot Account)> NewMySql(MySqlWriteLease lease,int count=1)
    {
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        for(int i=0;i<count;i++)
            account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"Asset"+(char)('A'+i),
                new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default));
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default));
        return(store,account);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Write(ILocalAssetsStore store,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalGameplayProfile? profile=null)
    {
        using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Gameplay=profile??account.Selected.Gameplay},next,default);
        var proposed=write.ProposedAccount;var assets=write.ProposedAssets;write.Commit();return(proposed,assets);
    }
    private static async Task GrantAndReceipt()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        var receipt=new LocalRewardReceipt("quest:7:completion","{\"quest\":7,\"choice\":0}","{\"gold\":100,\"template\":110,\"count\":12}");
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(Stack,12,new(0,0)),new(Weapon,1,new(78,45))],new(100,1,3),receipt);
        Assert(LocalItemRules.All(next).All(x=>x.InstanceId==Guid.Empty),"Planner allocated durable identities");
        var profile=account.Selected!.Gameplay with {Initialized=true,Progression=account.Selected.Gameplay.Progression with {Hp=90,Mp=40}};
        var result=await Write(store,account,before,next,profile);account=result.Account;
        var cold=new MySqlStateStore(lease);var restored=await cold.ReadAssetsAsync(account,default);
        Assert(LocalItemRules.SameAssets(result.Assets,restored)&&LocalItemRules.All(restored).All(x=>x.InstanceId!=Guid.Empty),"Committed reward did not restore exactly");
        var saved=restored.Receipts[receipt.Key];Assert(saved.Input==receipt.Input&&saved.Result==receipt.Result&&saved.Revision==1&&saved.Grants.Length==2,"Complete receipt missing materialized results");
        Assert(saved.Grants.All(g=>LocalItemRules.All(restored).Any(x=>x.InstanceId==g.InstanceId&&x.Template.TemplateId==g.TemplateId)),"Receipt uses a temporary identity");
        var replay=LocalAssetsRules.PlanChange(account,restored,[],[new(Stack,12,new(0,0))],new(100),receipt);
        Assert(ReferenceEquals(replay,restored),"Permanent receipt replay grants twice");
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.PlanChange(account,restored,[],[],new(),receipt with {Result="different"})));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){select.Commit();account=select.Proposed;}
        Assert(account.Selected!.Gameplay.Progression.Hp==90&&LocalItemRules.SameAssets(restored,await store.ReadAssetsAsync(account,default)),"Replacement owner did not restore the aggregate");
    }
    private static async Task RollbackAndNoChange()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(Stack,8,new(0,0))],new(50),new("reward:a","source:a","frozen:a"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Assert(abandoned.ProposedAssets.Items.Single().InstanceId!=Guid.Empty,"Prepare omitted actual identity");
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Dispose leaked a partial grant");
        await using var db=await database.Factory.OpenAsync(default);
        using var command=db.CreateCommand();
        command.CommandText="""
            CREATE TRIGGER reject_item BEFORE INSERT ON local_item_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='asset fault'
            """;
        await command.ExecuteNonQueryAsync();
        await Throws<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"SQL failure changed receipt or wallet");
        Assert((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Revision==0,"SQL failure changed profile revision");
        await using var held=await db.BeginTransactionAsync();
        command.Transaction=held;
        command.CommandText="SELECT 1 FROM local_entry_accounts WHERE account='local' FOR UPDATE";
        Assert(Convert.ToInt64(await command.ExecuteScalarAsync())==1,"Test writer did not lock the account row");
        // Keep the row locked through preparation and commit. A zero-change read
        // can complete while the exclusive account lock is held elsewhere.
        using(var unchanged=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before,default))
        {Assert(unchanged.ProposedAssets.Revision==before.Revision,"No-change increased revision");unchanged.Commit();}
        await held.RollbackAsync();
        using(var replacement=await store.PrepareLoginAsync(Guid.NewGuid(),default)){replacement.Commit();}
        await Throws<LocalEntryLeaseException>(async()=>
        {using var stale=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before,default);});
    }
    private static LocalAssetMove Move(LocalItemAsset source,byte list,ushort slot,uint count=0,uint destination=0,uint destinationCount=0)
        =>new(1,source.Location,source.Slot,source.Template.TemplateId,count,list,slot,destination,destinationCount,uint.MaxValue,0,0);
    private static async Task SharedCargo()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease,2);
        await using var db=await database.Factory.OpenAsync(default);
        using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_accounts SET cargo_capacity=2 WHERE account='local'";
        Assert(await command.ExecuteNonQueryAsync()==1,"Fixture could not seed account cargo capacity");
        var before=await store.ReadAssetsAsync(account,default);
        var first=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,9,new(0,0))));
        account=first.Account;before=first.Assets;var source=before.Items.Single();
        var planned=LocalAssetsRules.Plan(account,before,Move(source,12,0)).Next;
        using(var move=await store.PrepareAssetsAsync(account,before,planned,default)){move.Commit();account=move.ProposedAccount;before=move.ProposedAssets;}
        Assert(account.AssetRevision==1&&before.Items.Single().InstanceId==source.InstanceId,"Shared cargo failed account CAS or identity preservation");
        command.CommandText="SELECT COUNT(*) FROM local_item_assets WHERE account='local' AND character_id IS NULL AND location=12";
        Assert(Convert.ToInt32(await command.ExecuteScalarAsync())==1,"Account cargo is owned by a character");
        var stale=account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,default)){select.Commit();account=select.Proposed;}
        var second=await store.ReadAssetsAsync(account,default);Assert(second.Items.Single().InstanceId==source.InstanceId,"Second character did not see the shared identity");
        await Throws<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(stale,default));
        using(var move=await store.PrepareAssetsAsync(account,second,LocalAssetsRules.Plan(account,second,Move(second.Items.Single(),0,57)).Next,default))
        {move.Commit();Assert(move.ProposedAssets.Items.Single().InstanceId==source.InstanceId,"Cargo withdrawal replaced the instance");}
        command.CommandText="SELECT character_id FROM local_item_assets WHERE account='local' AND location=0";
        Assert(Convert.ToInt32(await command.ExecuteScalarAsync())==account.Selected!.Id,"Withdrawal did not transfer owner to selected character");
    }
    private static async Task MailboxIdentity()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        var delivery=LocalMailboxRules.Deliver(account.Selected!.Id,LocalMailboxState.Empty,"system:7",new("SYSTEM","Reward","Body",8,[new(Weapon,1,new(73,45),ImmutableArray.CreateRange(new byte[119]),[])]),10);
        var profile=account.Selected.Gameplay with {Mailbox=delivery.Next};
        var sent=await Write(store,account,before,before,profile);account=sent.Account;before=sent.Assets;
        var attachment=account.Selected!.Gameplay.ReservedAssets().Single();Assert(attachment.InstanceId!=Guid.Empty,"Delivery did not allocate a reserved identity");
        var mailbox=account.Selected.Gameplay.Mailbox;
        var claim=LocalMailboxRules.Claim(mailbox,[mailbox.Mails.Single().Attachments.Single().ClaimId]);
        var next=LocalAssetsRules.PlanChange(account,before,[],claim.Grants,new(claim.Gold),new("mail:claim:7","claim:7","frozen:claim:7"));
        var claimed=await Write(store,account,before,next,account.Selected.Gameplay with {Mailbox=claim.Mailbox});
        Assert(claimed.Assets.Weapons.Single().Weapon.InstanceId==attachment.InstanceId&&claimed.Assets.Gold==8
            &&claimed.Account.Selected!.Gameplay.ReservedAssets().IsEmpty,"Claim changed identity or separated wallet from mail state");
        var restored=await new MySqlStateStore(lease).ReadLocalEntryAsync(claimed.Account.OwnerGuid,claimed.Account.Epoch,default);
        Assert(restored.Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed,"Mailbox claimed state did not persist");
    }
    private static async Task OpaqueAndSplit()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        var created=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,10,new(0,0))));account=created.Account;
        await using(var db=await database.Factory.OpenAsync(default))
        using(var command=db.CreateCommand())
        {
            var raw=new byte[119];raw[50]=0xB7;
            command.CommandText="UPDATE local_item_assets SET raw119=@raw,detail=X'ABCDEF' WHERE account='local'";
            command.Parameters.AddWithValue("@raw",raw);
            Assert(await command.ExecuteNonQueryAsync()==1,"Fixture could not seed opaque core and detail bytes");
        }
        before=await store.ReadAssetsAsync(account,default);var source=before.Items.Single();
        var forged=LocalItemRules.WithItems(before,LocalItemRules.All(before).Append(source with {InstanceId=Guid.Empty,Slot=58,Count=1}));
        await Throws<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,forged,default);});
        var split=LocalAssetsRules.Plan(account,before,Move(source,0,58,4)).Next;
        using(var move=await store.PrepareAssetsAsync(account,before,split,default))
        {move.Commit();Assert(move.ProposedAssets.Items.Sum(x=>(long)x.Count)==10&&move.ProposedAssets.Items.All(x=>x.Raw119[50]==0xB7&&x.Detail.SequenceEqual(new byte[]{0xAB,0xCD,0xEF})),"Stack split discarded opaque source bytes");}
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,1,new(0,0),source.Raw119,source.Detail))));
    }
    private static Task Wire()
    {
        var raw=new byte[119];raw[50]=0xA7;
        byte[] body=LocalAssetsPackets.OrdinaryBag(700,2,[new(9,120,78,40,raw,true,7,3,2,31,1),new(57,110,12,0,new byte[119])]);
        Assert(body.Length==5+4*153&&BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3))==4,"Mixed inventory omitted wallet or item row");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11))==700&&BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11+153))==2,"Wallet row fields shifted");
        var equipment=body.AsSpan(5+2*153,119);Assert(equipment[10]==7&&equipment[13]==1&&equipment[19]==2&&equipment[0x57]==3
            &&equipment[50]==0xA7&&raw[10]==0,"Saved known attributes or opaque bytes projection changed");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5+3*153+6))==12,"Stack projected quality instead of quantity");
        Assert(LocalAssetsPackets.Cargo(2,152,[]).SequenceEqual(new byte[]{2,152,0,0,0,0})
            &&LocalAssetsPackets.Cargo(12,2,[]).SequenceEqual(new byte[]{12,2,0,0,0,0,0,0,0}),"Independent cargo header/trailer grammar shifted");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(LocalAssetsPackets.OrdinaryBag(uint.MaxValue,0,[]).AsSpan(11))==int.MaxValue,
            "Native signed gold checkout received a negative wallet view");
        return Task.CompletedTask;
    }
}
