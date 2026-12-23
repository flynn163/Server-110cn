using System.Collections.Immutable;
using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class PlayerMailTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B40 mail merges consumables before retaining the remainder in the first free quick slot",QuickSlotRemainder);
        yield return("110CN B40 mail accepts the last quick slot with a full page and falls back only within unlocked slots",QuickSlotCapacity);
        yield return("110CN B40 mail keeps materials and dedicated inventories out of new quick stacks",QuickSlotIsolation);
        yield return("Player mail schema7 empty v6 upgrade is idempotent with the actual capacity default",Migration);
        yield return("Player mail resource policy reads complete gold limits and does not broaden templates",Resources);
        yield return("Player mail weight resolves indexed post-startup items beyond the former cache ceiling",LargeWeightCatalog);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN B45 mail MySQL previous day cannot mint another allowance for either recipient type",QuotaBackwardGold);
        yield return("110CN B45 mail MySQL text and item letters keep the newer quota across cold reads",QuotaBackwardLetter);
        yield return("110CN B45 mail MySQL an obsolete plan cannot reverse a committed quota day",QuotaStalePlan);
        yield return("110CN B45 mail MySQL next 0600 resets once and same day enforces the remaining limit",QuotaForward);
        yield return("110CN B40 mail MySQL preserves quick stack identities and receipt after a cold read",QuickSlotColdRead);
        yield return("Player mail fee quota CP936 attachment permissions and pure plan boundaries",Rules);
        yield return("Player mail shared MySQL sender recipient gold full UID split UID quota and cold claim",SharedTransaction);
        yield return("Timed player mail preserves expiry and split UID through MySQL claim",TimedSharedTransaction);
        yield return("Player mail recipient SQL failure trigger mutation disposal stale owner and writer rollback",Failures);
        yield return("Player mail escrow stack merge target UID residual UID complete receipt and rollback",Merging);
        yield return("Mail committed payload delivery receipts and claimed read deleted states cannot be reversed",MailboxHistory);
        yield return("Expired mail discard commits exact UID and survives cold MySQL read",ExpiredDiscardCommit);
        yield return("110CN B9 trade MySQL rejects an obsolete discard plan after lifetime suppression",SuppressedMailDiscardCommit);
        yield return("Player mail bounded immediate retransmission independent send and unknown COMMIT recovery",Executor);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual mailbox attachment490023501 resolves its indexed authoritative weight without granting transfer permission",ActualWeight);
    }
    private static Task ActualWeight()
    {
        using var config=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        string path=resources.ReadCommerceIndex("stackable").Entries[490023501];
        string text=resources.ReadText(path,1048576);
        // This exact resource omits [weight]. Preserve the existing native scalar
        // default contract; this is not a fallback for absent IDs or parse errors.
        Check.True(!text.Contains("[weight]",StringComparison.Ordinal));
        var policy=new LocalPlayerMailPolicy(resources,new Templates(Stack));
        Check.Equal(0L,policy.ItemWeight(490023501));Check.Equal(1,policy.Prepare([490023501]));
        Check.True(policy.Attachment(490023501) is null);
        Check.Throws<InvalidDataException>(()=>policy.ItemWeight(uint.MaxValue));
        Console.WriteLine("PVF attachment490023501 name="+resources.LocalizedText("<13::chn_name_490023501>"));
        return Task.CompletedTask;
    }
    private static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new string('A',64));
    internal sealed class Policy : ILocalPlayerMailPolicy
    {
        public LocalMailAttachmentRule Rule {get;set;}=LocalMailAttachmentRule.Free;
        public bool Timed {get;set;}
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id is 110 or 120 or 130?new(id,new string('A',64),Rule,Timed):null;
    }
    private sealed class Inner : ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Observed"));}
    private sealed class Initial(LocalAccountSnapshot account,LocalAssetsSnapshot assets,ICommandExecutor next) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Boot?ValueTask.FromResult(new CommandEffect("Boot",new LocalPlayerMailOutcome(LocalPlayerMailStatus.Sent,account,assets,Apply:true))):next.ExecuteAsync(command,context,token);
    }
    private sealed record Boot : SessionCommand;
    private static MySqlStateStore OpenStore(MySqlWriteLease lease,Policy policy)
    {
        var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(policy);return store;
    }
    internal static async Task<(MySqlStateStore Store,LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Policy Policy)> New(MySqlWriteLease lease,Guid? owner=null)
    {
        var policy=new Policy();var store=OpenStore(lease,policy);
        var account=await MySqlLocalEntryTests.Roster(store,owner??Guid.NewGuid());
        for(int index=0;index<2;index++)
            using(var write=await store.PrepareCreateAsync(account,index==0?"MailSender":"MailReceiver",
                new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",10000)),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=5},
            LocalAssetsRules.PlanChange(account,assets,[],[new(Stack,10,new(0,0)),new(Weapon,1,new(77,45))],new(Gold:1000000)),default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        return(store,account,assets,policy);
    }
    private static LocalPlayerMailSendCommand Send(LocalAssetsSnapshot assets,uint count=4,uint gold=500,ushort sequence=1)
        =>new(sequence,"MailReceiver",gold,[new(0,121,Stack.TemplateId,count)],"A player mail");
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalPlayerMailPlan Plan)> SendCommit(ILocalPlayerMailStore store,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,Policy policy,LocalPlayerMailSendCommand? request=null,long now=1770000000)
    {
        var plan=LocalPlayerMailRules.Plan(account,assets,request??Send(assets),policy,now,Guid.NewGuid());
        using var write=await store.PreparePlayerMailAsync(account,assets,plan,default);var proposed=write.ProposedAccount;var next=write.ProposedAssets;
        write.Commit();return(proposed,next,plan);
    }
    private static async Task Sql(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default);
        using var command=db.CreateCommand();command.CommandText=text;await command.ExecuteNonQueryAsync();
    }
    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,int index)
    {
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[index]},false,default)){write.Commit();return write.Proposed;}
    }
    private static async Task Rules()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);var before=f.Assets;var account=f.Account;
        Check.Equal((ushort)0,before.BagExpansion);Check.Equal((ushort)152,LocalItemRules.BagLastSlot(Stack,before));
        Check.Equal(100u,LocalPlayerMailRules.Fee(0,0));Check.Equal(11000u,LocalPlayerMailRules.Fee(200000,1));
        Check.Equal(2000u,LocalPlayerMailRules.Fee(0,2));
        Check.Equal(20251231,LocalPlayerMailRules.DayId(new DateTimeOffset(2026,1,1,5,59,59,TimeSpan.FromHours(8)).ToUnixTimeSeconds()));
        Check.Equal(20260102,LocalPlayerMailRules.DayId(new DateTimeOffset(2026,1,2,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds()));
        Check.Equal(f.Account.Characters[1].Id,LocalPlayerMailRules.Recipient(account,"mailreceiver",0).Id);
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Recipient(account,"MailSender",0));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Recipient(account,"missing",0));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Attachments=default},f.Policy,1770000000,Guid.NewGuid()));
        foreach(var input in new[]{new LocalPlayerMailAttachmentInput(2,121,110,1),new(0,122,110,1),new(0,121,999,1),new(0,121,110,0),new(0,121,110,11)})
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Attachments=[input]},f.Policy,1770000000,Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Attachments=[new(0,121,110,1),new(0,121,110,1)]},f.Policy,1770000000,Guid.NewGuid()));
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before) with {Gold=int.MaxValue},f.Policy,1770000000,Guid.NewGuid()));
        f.Policy.Rule=LocalMailAttachmentRule.Sealed;
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before),f.Policy,1770000000,Guid.NewGuid()));
        f.Policy.Rule=LocalMailAttachmentRule.Free;f.Policy.Timed=true;
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,Send(before),f.Policy,1770000000,Guid.NewGuid()));
        var source=before.Items.Single();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var timedRaw=source.Raw119.ToArray();BinaryPrimitives.WriteInt32LittleEndian(timedRaw.AsSpan(56,4),checked((int)(now+3600)));
        var timed=source with {Template=source.Template with {PvfGiftItem=true,RelativeLifetimeSeconds=3600},
            Attributes=source.Attributes with {ExpiresAt=now+3600},Raw119=timedRaw.ToImmutableArray()};
        var timedBefore=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==source.InstanceId?timed:row));
        var timedPlan=LocalPlayerMailRules.Plan(account,timedBefore,Send(timedBefore),f.Policy,now,Guid.NewGuid());
        Check.Equal(now+3600,timedPlan.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Attributes.ExpiresAt);
        Check.Equal(6u,timedPlan.Assets.Items.Single().Count);
        try { LocalPlayerMailRules.Plan(account,timedBefore,Send(timedBefore),f.Policy,now+3600,Guid.NewGuid());
            throw new Exception("Expired timed attachment was accepted"); }
        catch(LocalPlayerMailRejectedException error) { Check.Equal(LocalPlayerMailError.ExpiredItem,error.Error); }
        var staleRaw=source.Raw119.ToArray();BinaryPrimitives.WriteInt32LittleEndian(staleRaw.AsSpan(56,4),checked((int)(now-1)));
        var stale=timed with {Attributes=timed.Attributes with {ExpiresAt=now-1},Raw119=staleRaw.ToImmutableArray()};
        var staleBefore=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==source.InstanceId?stale:row));
        var stalePlan=LocalPlayerMailRules.Plan(account,staleBefore,Send(staleBefore),f.Policy,now-2,Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailValidation.ValidatePlan(account,staleBefore,stalePlan));
        Check.Equal(10u,f.Assets.Items.Single().Count);Check.Equal(1000000L,f.Assets.Gold);
    }
    private static async Task SharedTransaction()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);var source=f.Assets.Items.Single();var weapon=f.Assets.Weapons.Single().Weapon.InstanceId;
        var result=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,Send(f.Assets) with {Attachments=[new(0,121,110,4),new(0,9,120,1)]});
        var sender=result.Account.Selected!;var receiver=result.Account.Characters[1];var mail=receiver.Gameplay.Mailbox.Mails.Single();
        Check.Equal(f.Assets.Gold-500-2025,result.Assets.Gold);Check.Equal(6u,result.Assets.Items.Single().Count);
        Check.Equal(source.InstanceId,result.Assets.Items.Single().InstanceId);Check.Equal(weapon,mail.Attachments[1].Asset.InstanceId);
        Check.True(mail.Attachments[0].Asset.InstanceId!=Guid.Empty && mail.Attachments[0].Asset.InstanceId!=source.InstanceId);
        Check.Equal(f.Account.Selected!.Revision+1,sender.Revision);Check.Equal(f.Account.Characters[1].Revision+1,receiver.Revision);
        Check.Equal(500L,sender.Gameplay.MailSendQuota.SentGold);Check.Equal(f.Account.AssetRevision,result.Account.AssetRevision);
        var cold=OpenStore(lease,f.Policy);var loaded=await cold.ReadLocalEntryAsync(result.Account.OwnerGuid,result.Account.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(result.Account with {LastSceneTransition=loaded.LastSceneTransition},loaded));
        var selected=await Select(cold,loaded,1);var inventory=await cold.ReadAssetsAsync(selected,default);
        var claimed=LocalMailboxRules.ClaimIntoInventory(selected,inventory,mail.Attachments.Select(a=>a.ClaimId).ToImmutableArray());
        using(var write=await cold.PrepareGameplayChangeAsync(selected,inventory,selected.Selected! with {Gameplay=selected.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}},claimed.Assets,default))
        {write.Commit();Check.Equal(500L,write.ProposedAssets.Gold);Check.Equal(mail.Attachments[0].Asset.InstanceId,write.ProposedAssets.Items.Single().InstanceId);Check.Equal(weapon,write.ProposedAssets.Weapons.Single().Weapon.InstanceId);}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(f.Account,default));
    }
    private static async Task TimedSharedTransaction()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);var at=DateTimeOffset.UtcNow;
        var template=Stack with {TemplateId=130,PvfGiftItem=true,RelativeLifetimeSeconds=3600};
        var grant=LocalGiftBoxRules.Grant(template,2,at);
        LocalAccountSnapshot account;LocalAssetsSnapshot assets;
        var added=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[grant],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var source=LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==130);
        f.Policy.Timed=true;
        var request=new LocalPlayerMailSendCommand(1,"MailReceiver",0,[new(0,source.Slot,130,1)],"timed");
        var result=await SendCommit(f.Store,account,assets,f.Policy,request,at.ToUnixTimeSeconds());
        var attachment=result.Account.Characters[1].Gameplay.Mailbox.Mails.Single().Attachments.Single();
        Check.Equal(source.Attributes.ExpiresAt,attachment.Asset.Attributes.ExpiresAt);
        Check.Equal(BinaryPrimitives.ReadInt32LittleEndian(source.Raw119.AsSpan(56,4)),
            BinaryPrimitives.ReadInt32LittleEndian(attachment.Asset.Raw119.AsSpan(56,4)));
        Check.True(attachment.Asset.InstanceId!=source.InstanceId);
        var cold=OpenStore(lease,f.Policy);
        var loaded=await cold.ReadLocalEntryAsync(result.Account.OwnerGuid,result.Account.Epoch,default);
        var selected=await Select(cold,loaded,1);
        var receiverAssets=await cold.ReadAssetsAsync(selected,default);
        var claimed=LocalMailboxRules.ClaimIntoInventory(selected,receiverAssets,[attachment.ClaimId]);
        using(var write=await cold.PrepareGameplayChangeAsync(selected,receiverAssets,
            selected.Selected! with {Gameplay=selected.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}},claimed.Assets,default))
        {write.Commit();selected=write.ProposedAccount;receiverAssets=write.ProposedAssets;}
        var received=LocalItemRules.All(receiverAssets).Single(row=>row.Template.TemplateId==130);
        Check.Equal(attachment.Asset.InstanceId,received.InstanceId);
        Check.Equal(attachment.Asset.Attributes.ExpiresAt,received.Attributes.ExpiresAt);
        Check.Equal(1u,received.Count);
    }
    private static async Task Failures()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);var plan=LocalPlayerMailRules.Plan(f.Account,f.Assets,Send(f.Assets),f.Policy,1770000000,Guid.NewGuid());
        using(var abandoned=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default))Check.True(abandoned.ProposedAccount.Characters[1].Gameplay.ReservedAssets().Single().InstanceId!=Guid.Empty);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Sql(database,"""
            CREATE TRIGGER reject_receiver BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.id=2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mail recipient failure'; END IF;
            END
            """);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
        await Sql(database,"DROP TRIGGER reject_receiver");
        var unchanged=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(0,unchanged.Characters[1].Gameplay.Mailbox.Mails.Length);Check.Equal(0L,unchanged.Selected!.Gameplay.MailSendQuota.SentGold);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Sql(database,"""
            CREATE TRIGGER mutate_unrelated BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.id=2 THEN SET NEW.x=OLD.x+1; END IF;
            END
            """);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
        await Sql(database,"DROP TRIGGER mutate_unrelated");
        var afterMutation=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(f.Account.Selected!.X,afterMutation.Selected!.X);
        Check.Equal(f.Account.Characters[1].X,afterMutation.Characters[1].X);
        await using(var writer=await database.Factory.OpenAsync(default))
        await using(var held=await writer.BeginTransactionAsync())
        {
            using var rowLock=writer.CreateCommand();rowLock.Transaction=held;
            rowLock.CommandText="SELECT id FROM local_entry_characters WHERE id=2 FOR UPDATE";
            Check.Equal(2L,Convert.ToInt64(await rowLock.ExecuteScalarAsync()));
            Check.Equal(f.Account.Selected.Revision,(await f.Store.ReadPlayerMailContextAsync(f.Account,default)).Assets.Revision);
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
            await held.RollbackAsync();
        }
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Sql(database,"UPDATE local_entry_characters SET revision=revision+1 WHERE id=2");
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
        await Sql(database,"UPDATE local_entry_characters SET revision=revision-1 WHERE id=2");
        var unrelated=plan with {Recipient=plan.Recipient with {Gameplay=plan.Recipient.Gameplay with {Initialized=true}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,unrelated,default);});
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(f.Account,f.Assets,plan,default);});
    }
    private static async Task Merging()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);var send=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,Send(f.Assets,10,0));
        var account=await Select(f.Store,send.Account,1);var before=await f.Store.ReadAssetsAsync(account,default);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected!,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,6,new(0,0))),default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var target=before.Items.Single();var source=account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        var transfer=LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]);
        Check.Equal(10u,transfer.Assets.Items.Single(a=>a.InstanceId==target.InstanceId).Count);
        Check.Equal(6u,transfer.Assets.Items.Single(a=>a.InstanceId==source.Asset.InstanceId).Count);
        Check.Equal(2,transfer.Claim.Mailbox.ClaimTransfers[source.ClaimId].Targets.Length);
        await Sql(database,"""
            CREATE TRIGGER reject_claim BEFORE INSERT ON local_item_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='merge claim fault'
            """);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=transfer.Claim.Mailbox}},transfer.Assets,default);});
        await Sql(database,"DROP TRIGGER reject_claim");
        Check.Equal(6u,(await f.Store.ReadAssetsAsync(account,default)).Items.Single().Count);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=transfer.Claim.Mailbox}},transfer.Assets,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(16L,before.Items.Sum(a=>(long)a.Count));Check.Equal(1,account.Selected!.Gameplay.Mailbox.ClaimTransfers.Count);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]));
        var forged=account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=account.Selected.Gameplay.Mailbox with {ClaimTransfers=ImmutableDictionary<long,LocalMailTransferReceipt>.Empty}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(account,before,forged,before,default);});
        await using var secondDatabase=await MySqlTestDatabase.CreateAsync();
        await using var secondLease=await MySqlLocalEntryTests.Activate(secondDatabase);
        var second=await New(secondLease);var delivered=await SendCommit(second.Store,second.Account,second.Assets,second.Policy,Send(second.Assets,4,0));
        var selected=await Select(second.Store,delivered.Account,1);var inventory=await second.Store.ReadAssetsAsync(selected,default);
        using(var write=await second.Store.PrepareGameplayChangeAsync(selected,inventory,selected.Selected!,LocalAssetsRules.PlanGrant(selected,inventory,new LocalAssetGrant(Stack,6,new(0,0))),default))
        {write.Commit();selected=write.ProposedAccount;inventory=write.ProposedAssets;}
        var escrow=selected.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();var merged=LocalMailboxRules.ClaimIntoInventory(selected,inventory,[escrow.ClaimId]);
        using(var write=await second.Store.PrepareGameplayChangeAsync(selected,inventory,selected.Selected with {Gameplay=selected.Selected.Gameplay with {Mailbox=merged.Claim.Mailbox}},merged.Assets,default))
        {write.Commit();selected=write.ProposedAccount;inventory=write.ProposedAssets;}
        Check.Equal(1,inventory.Items.Length);Check.Equal(10u,inventory.Items.Single().Count);
        Check.True(inventory.Items.Single().InstanceId!=escrow.Asset.InstanceId);
        var restored=await OpenStore(secondLease,second.Policy).ReadLocalEntryAsync(selected.OwnerGuid,selected.Epoch,default);
        Check.Equal(escrow.Asset.InstanceId,restored.Selected!.Gameplay.Mailbox.ClaimTransfers[escrow.ClaimId].Source.InstanceId);
        var resurrected=LocalItemRules.WithItems(inventory,inventory.Items.Append(escrow.Asset with {Slot=122,Count=1}));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await second.Store.PrepareGameplayChangeAsync(selected,inventory,selected.Selected!,resurrected,default);});
        // A later claim in the same batch may merge into the first claim's newly retained source UID.
        await using var batchDatabase=await MySqlTestDatabase.CreateAsync();
        await using var batchLease=await MySqlLocalEntryTests.Activate(batchDatabase);
        var batch=await New(batchLease);var draft=new LocalSystemMailDraft("System","","batch",0,
            [new(Stack,5,new(0,0)),new(Stack,5,new(0,0))]);
        var delivery=LocalMailboxRules.Deliver(batch.Account.Selected!.Id,batch.Account.Selected.Gameplay.Mailbox,"batch",draft,1);
        var batchCharacter=batch.Account.Selected with {Gameplay=batch.Account.Selected.Gameplay with {Mailbox=delivery.Next}};
        LocalAccountSnapshot batchAccount;LocalAssetsSnapshot batchAssets;
        using(var write=await batch.Store.PrepareGameplayChangeAsync(batch.Account,batch.Assets,batchCharacter,batch.Assets,default))
        {write.Commit();batchAccount=write.ProposedAccount;batchAssets=write.ProposedAssets;}
        var batchMail=batchAccount.Selected!.Gameplay.Mailbox.Mails.Single();var retainedUid=batchMail.Attachments[0].Asset.InstanceId;
        var consumedUid=batchMail.Attachments[1].Asset.InstanceId;
        var batchTransfer=LocalMailboxRules.ClaimIntoInventory(batchAccount,batchAssets,batchMail.Attachments.Select(a=>a.ClaimId).ToImmutableArray());
        Check.Equal(10u,batchTransfer.Assets.Items.Single(a=>a.InstanceId==retainedUid).Count);
        Check.Equal(retainedUid,batchTransfer.Claim.Mailbox.ClaimTransfers[batchMail.Attachments[1].ClaimId].Targets.Single().InstanceId);
        using(var write=await batch.Store.PrepareGameplayChangeAsync(batchAccount,batchAssets,
            batchAccount.Selected with {Gameplay=batchAccount.Selected.Gameplay with {Mailbox=batchTransfer.Claim.Mailbox}},batchTransfer.Assets,default))
        {write.Commit();batchAccount=write.ProposedAccount;batchAssets=write.ProposedAssets;}
        Check.Equal(20L,batchAssets.Items.Sum(a=>(long)a.Count));Check.True(batchAssets.Items.All(a=>a.InstanceId!=consumedUid));
        var batchCold=await OpenStore(batchLease,batch.Policy).ReadLocalEntryAsync(batchAccount.OwnerGuid,batchAccount.Epoch,default);
        Check.Equal(2,batchCold.Selected!.Gameplay.Mailbox.ClaimTransfers.Count);
    }
    private static async Task SuppressedMailDiscardCommit()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);
        bool oldAll=LocalFixedExpirationPolicy.DisableAllItemExpirations,oldFixed=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=LocalFixedExpirationPolicy.DisableFixedExpirations=false;
            var grant=LocalGiftBoxRules.Grant(Stack with {TemplateId=130,PvfGiftItem=true,ResourceExpiration=100},1,DateTimeOffset.FromUnixTimeSeconds(50));
            var delivery=LocalMailboxRules.Deliver(f.Account.Selected!.Id,f.Account.Selected.Gameplay.Mailbox,
                "suppressed-discard",new("System","title","body",0,[grant]),50);
            LocalAccountSnapshot account;LocalAssetsSnapshot assets;
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
                f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=delivery.Next}},f.Assets,default))
            {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
            var buyer=account.Selected!;
            var source=buyer.Gameplay.Mailbox.Mails.Single().Attachments.Single();
            var discarded=LocalMailboxRules.ChangeVisible(buyer.Gameplay.Mailbox,[delivery.MailId],0);
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            await Check.ThrowsAsync<InvalidDataException>(async()=>{
                using var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
                    buyer with {Gameplay=buyer.Gameplay with {Mailbox=discarded}},assets,default);
            });
            var cold=await OpenStore(lease,f.Policy).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            var retained=cold.Selected!.Gameplay.Mailbox;
            Check.True(retained.ExpiredDiscards.IsEmpty&&!retained.Mails.Single().Deleted);
            Check.Equal(source.Asset.InstanceId,retained.Mails.Single().Attachments.Single().Asset.InstanceId);
            Check.Equal(1,LocalMailboxRules.Claim(retained,[source.ClaimId]).Grants.Length);
        }
        finally{LocalFixedExpirationPolicy.DisableFixedExpirations=oldFixed;LocalFixedExpirationPolicy.DisableAllItemExpirations=oldAll;}
    }

    private static async Task ExpiredDiscardCommit()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);
        var template=Stack with {TemplateId=130,PvfGiftItem=true,ResourceExpiration=100};
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.FromUnixTimeSeconds(50));
        var delivery=LocalMailboxRules.Deliver(f.Account.Selected!.Id,f.Account.Selected.Gameplay.Mailbox,
            "expired-discard",new("System","title","body",0,[grant]),50);
        LocalAccountSnapshot account;LocalAssetsSnapshot assets;
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
            f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=delivery.Next}},f.Assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var attachment=account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        Check.True(attachment.Asset.InstanceId!=Guid.Empty);
        var discarded=LocalMailboxRules.ChangeVisible(account.Selected.Gameplay.Mailbox,[delivery.MailId],0);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=discarded}},assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var cold=await OpenStore(lease,f.Policy).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var receipt=cold.Selected!.Gameplay.Mailbox.ExpiredDiscards[attachment.ClaimId];
        Check.Equal(attachment.Asset.InstanceId,receipt.Source.InstanceId);
        Check.True(cold.Selected.Gameplay.Mailbox.Mails.Single().Deleted);
        Check.True(LocalItemRules.All(await f.Store.ReadAssetsAsync(cold,default)).All(row=>row.InstanceId!=attachment.Asset.InstanceId));
        var forged=cold.Selected with {Gameplay=cold.Selected.Gameplay with {Mailbox=cold.Selected.Gameplay.Mailbox with
            {ExpiredDiscards=ImmutableDictionary<long,LocalMailExpiredDiscardReceipt>.Empty}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(cold,assets,forged,assets,default);});

        var goldDelivery=LocalMailboxRules.Deliver(cold.Selected.Id,cold.Selected.Gameplay.Mailbox,
            "expired-gold",new("System","title","body",7,[grant]),50);
        using(var write=await f.Store.PrepareGameplayChangeAsync(cold,assets,
            cold.Selected with {Gameplay=cold.Selected.Gameplay with {Mailbox=goldDelivery.Next}},assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var goldMail=account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==goldDelivery.MailId);
        var goldClaim=LocalMailboxRules.ClaimIntoInventory(account,assets,[goldMail.Attachments.Single().ClaimId]);
        Check.True(goldClaim.Claim.Grants.IsEmpty);
        Check.Equal(7L,goldClaim.Claim.Gold);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=goldClaim.Claim.Mailbox}},goldClaim.Assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var goldCold=await OpenStore(lease,f.Policy).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(f.Assets.Gold+7,(await f.Store.ReadAssetsAsync(goldCold,default)).Gold);
        Check.True(goldCold.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==goldDelivery.MailId).FullyClaimed);
        Check.Equal(goldMail.Attachments.Single().Asset.InstanceId,
            goldCold.Selected.Gameplay.Mailbox.ExpiredDiscards[goldMail.Attachments.Single().ClaimId].Source.InstanceId);
    }

    private static async Task MailboxHistory()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);var delivery=LocalMailboxRules.Deliver(f.Account.Selected!.Id,f.Account.Selected.Gameplay.Mailbox,
            "history",new("System","title","body",123,[new(Stack,1,new(0,0))]),1);
        LocalAccountSnapshot account;LocalAssetsSnapshot assets;
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
            f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=delivery.Next}},f.Assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var claim=LocalMailboxRules.ClaimIntoInventory(account,assets,[account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().ClaimId]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=claim.Claim.Mailbox}},claim.Assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(f.Assets.Gold+123,assets.Gold);
        var mailbox=LocalMailboxRules.Change(account.Selected!.Gameplay.Mailbox,[delivery.MailId],0);
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=mailbox}},assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var mail=mailbox.Mails.Single();
        var mutations=new[]
        {
            mailbox with {Mails=[]},
            mailbox with {Mails=[mail with {Body="forged"}]},
            mailbox with {Mails=[mail with {Gold=999}]},
            mailbox with {Mails=[mail with {Read=false}]},
            mailbox with {Mails=[mail with {Deleted=false}]},
            mailbox with {Mails=[mail with {GoldClaimed=false,Deleted=false}]},
            mailbox with {Mails=[mail with {Attachments=[mail.Attachments[0] with {Claimed=false}],Deleted=false}]},
            mailbox with {Mails=[mail with {Attachments=[mail.Attachments[0] with {Asset=mail.Attachments[0].Asset with {Count=2}}]}]},
            mailbox with {DeliveryReceipts=ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty},
            mailbox with {DeliveryReceipts=mailbox.DeliveryReceipts.SetItem("history",new("forged",delivery.MailId))}
        };
        foreach(var mutation in mutations)
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(account,assets,
                account.Selected! with {Gameplay=account.Selected!.Gameplay with {Mailbox=mutation}},assets,default);});
        var cold=OpenStore(lease,f.Policy);var loaded=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(assets.Gold,(await cold.ReadAssetsAsync(loaded,default)).Gold);
        Check.True(LocalItemRules.SameProfile(account.Selected!.Gameplay,loaded.Selected!.Gameplay));
        var historical=loaded.Selected.Gameplay.Mailbox.Mails.Single();
        Check.True(historical.GoldClaimed && historical.Attachments.Single().Claimed && historical.Read && historical.Deleted);
    }
    private static async Task Executor()
    {
        LocalAccountSnapshot? account=null;LocalAssetsSnapshot? assets=null;ILocalPlayerMailStore? real=null;var policy=new Policy();
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        await using var owner=new GameSession(8,new Dispatch());
        var f=await New(lease,owner.Id);account=f.Account;assets=f.Assets;real=f.Store;
        var executor=new Initial(account,assets,new LocalPlayerMailExecutor(real,policy,new Inner()));Dispatch.Current=executor;
        await owner.SubmitAsync(new Boot());var request=Send(assets,1,0);
        var first=(LocalPlayerMailOutcome)(await owner.SubmitAsync(request)).Outcome!;Check.Equal(LocalPlayerMailStatus.Sent,first.Result);
        var repeated=(LocalPlayerMailOutcome)(await owner.SubmitAsync(request)).Outcome!;Check.Equal(LocalPlayerMailStatus.Replayed,repeated.Result);Check.Equal(first.Assets!.Gold,repeated.Assets!.Gold);
        var another=(LocalPlayerMailOutcome)(await owner.SubmitAsync(request with {Seq=2})).Outcome!;Check.Equal(LocalPlayerMailStatus.Sent,another.Result);
        Check.Equal(2,another.Account.Characters[1].Gameplay.Mailbox.Mails.Length);
        var old=another.Account;var fault=new IOException("mail commit response was lost");
        Dispatch.Current=new LocalPlayerMailExecutor(new Unknown(f.Store,fault),policy,new Inner());
        Exception? observed=null;try{await owner.SubmitAsync(request with {Seq=3});}catch(Exception ex){observed=ex;}
        Check.True(ReferenceEquals(fault,observed),"Mail commit lost the original exception");
        Check.True(!owner.Snapshot.Active,"Mail commit fault reached the caller before owner retirement");
        Check.True(ReferenceEquals(fault,owner.UncertainCommit!.Cause),"Mail commit uncertainty lost its cause");
        Check.Equal(old.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        var recovered=await f.Store.ReadLocalEntryAsync(old.OwnerGuid,old.Epoch,default);Check.Equal(3,recovered.Characters[1].Gameplay.Mailbox.Mails.Length);
        await using var beforeDatabase=await MySqlTestDatabase.CreateAsync();
        await using var beforeLease=await MySqlLocalEntryTests.Activate(beforeDatabase);
        await using var beforeOwner=new GameSession(8,new Dispatch());var notCommitted=await New(beforeLease,beforeOwner.Id);
        Dispatch.Current=new Initial(notCommitted.Account,notCommitted.Assets,new LocalPlayerMailExecutor(
            new Unknown(notCommitted.Store,fault,false),notCommitted.Policy,new Inner()));
        await beforeOwner.SubmitAsync(new Boot());observed=null;
        try{await beforeOwner.SubmitAsync(Send(notCommitted.Assets,1,0));}catch(Exception ex){observed=ex;}
        Check.True(ReferenceEquals(fault,observed));Check.True(!beforeOwner.Snapshot.Active);
        var uncommitted=await notCommitted.Store.ReadLocalEntryAsync(notCommitted.Account.OwnerGuid,notCommitted.Account.Epoch,default);
        Check.Equal(0,uncommitted.Characters[1].Gameplay.Mailbox.Mails.Length);
        Check.True(LocalItemRules.SameAssets(notCommitted.Assets,await notCommitted.Store.ReadAssetsAsync(uncommitted,default)));
    }
    private sealed class Dispatch : ICommandExecutor
    {
        public static ICommandExecutor? Current;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>Current!.ExecuteAsync(command,context,token);
    }
    private sealed class Unknown(ILocalPlayerMailStore inner,Exception fault,bool committed=true) : ILocalPlayerMailStore
    {
        public Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadPlayerMailContextAsync(expected,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPlayerMailPlan plan,CancellationToken token)
            =>new UnknownWrite(await inner.PreparePlayerMailAsync(expected,before,plan,token),fault,committed);
    }
    private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,Exception fault,bool committed) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
        public void Commit(){if(committed)inner.Commit();else inner.Dispose();throw fault;}public void Dispose()=>inner.Dispose();
    }
    private static async Task Migration()
    {
        string path=Path.Combine(Program.Work,"player-mail-v6-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(path);await store.InitializeAsync(default);
        // Build exactly the published v6 chain, independent of later tables.
        using(var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
        {
            fixture.Open();using var transaction=fixture.BeginTransaction();
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Where(step=>step.Version<=6))
                await step.Apply(fixture,transaction,default);
            using var marker=fixture.CreateCommand();marker.Transaction=transaction;
            marker.CommandText="INSERT INTO next_schema_modules(module,version) VALUES('local-entry',6)";
            marker.ExecuteNonQuery();transaction.Commit();
        }
        await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var read=db.CreateCommand();
        read.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count,Convert.ToInt64(read.ExecuteScalar()));
        read.CommandText="SELECT COUNT(*) FROM pragma_table_info('local_entry_characters') WHERE name='bag_expansion' AND dflt_value='24'";Check.Equal(1L,Convert.ToInt64(read.ExecuteScalar()));
    }
    private static Task LargeWeightCatalog()
    {
        string gold="[gold limit from level]\n"+string.Join("\n",Enumerable.Range(0,101).Select(level=>$"{level} {level*1000}"))+"\n[/gold limit from level]";
        const string ordinary="[weight]\n12\n[attach type]\n`[free]`\n";
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ordinary)));
        var texts=new Dictionary<string,string>{{"etc/goldlimitbylevel.etc",gold},{"stackable/ordinary.stk",ordinary}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",ImmutableDictionary<long,string>.Empty},
            {"stackable",Enumerable.Range(1,33359).ToDictionary(id=>(long)id,_=>"stackable/ordinary.stk")}};
        var policy=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));
        Check.Equal(33358,policy.Prepare(Enumerable.Range(1,33358).Select(id=>(uint)id)));
        var weights=new long[64];Parallel.For(0,weights.Length,i=>weights[i]=policy.ItemWeight(33359));
        Check.True(weights.All(weight=>weight==12));Check.Equal(12L,policy.ItemWeight(33359));
        Check.True(policy.Attachment(33359) is null);
        Check.Throws<InvalidDataException>(()=>policy.ItemWeight(0));
        foreach(uint id in Enumerable.Range(33360,64).Select(id=>(uint)id).Append(uint.MaxValue))
            Check.Throws<InvalidDataException>(()=>policy.ItemWeight(id));
        Check.Equal(33359,policy.Prepare([]));
        var newTexts=new Dictionary<string,string>(texts){["stackable/ordinary.stk"]=ordinary.Replace("12","27")};
        var switched=LocalPlayerMailPolicy.Parse(newTexts,indices,new Templates(Stack with {ResourceHash=hash}));
        Check.Equal(27L,switched.ItemWeight(33359));Check.Equal(12L,policy.ItemWeight(33359));
        var malformed=LocalPlayerMailPolicy.Parse(new Dictionary<string,string>(texts){["stackable/ordinary.stk"]="[weight]\n-1\n"},indices,new Templates(Stack));
        Check.Throws<InvalidDataException>(()=>malformed.ItemWeight(33359));Check.Equal(0,malformed.Prepare([]));
        // Exercise two mail attachments through the real pure claim planner. Failure
        // of the second weight check must leave both original entitlements intact.
        var template=Stack with {TemplateId=33359,ResourceHash=hash};
        var delivered=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"large-weight",new("System","","",0,
            [new(template,1,new(0,0)),new(template,1,new(0,0))]),1);
        var mailbox=delivered.Next with {Mails=delivered.Next.Mails.Select(mail=>mail with
            {Attachments=mail.Attachments.Select(a=>a with {Asset=a.Asset with {InstanceId=Guid.NewGuid()}}).ToImmutableArray()}).ToImmutableArray()};
        var character=new LocalCharacter(1,0,"weight-mail",0,5,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,hash)
            {Gameplay=LocalGameplayProfile.Empty with {Mailbox=mailbox}};
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(owner,1,1,0,[]){CarryLimits=new(policy,23)};
        var claims=mailbox.Mails.Single().Attachments.Select(a=>a.ClaimId).ToImmutableArray();
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,before,claims));
        Check.True(mailbox.Mails.Single().Attachments.All(a=>!a.Claimed));Check.True(before.Items.IsEmpty);
        var allowed=before with {CarryLimits=new(policy,24)};
        var plan=LocalMailboxRules.ClaimIntoInventory(account,allowed,claims);
        Check.Equal(24L,LocalAssetCarryingRules.Weight(plan.Assets));Check.Equal(2L,plan.Assets.Items.Sum(item=>(long)item.Count));
        Check.True(plan.Claim.Mailbox.Mails.Single().FullyClaimed);Check.Equal(2,plan.Claim.Mailbox.ClaimTransfers.Count);
        LocalMailboxRules.Validate(plan.Claim.Mailbox);
        var afterCharacter=character with {Gameplay=character.Gameplay with {Mailbox=plan.Claim.Mailbox}};
        var after=account with {Selected=afterCharacter,Characters=[afterCharacter]};
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(after,plan.Assets,claims));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,allowed,[claims[0],claims[0]]));
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        string gold="[gold limit from level]\n"+string.Join("\n",Enumerable.Range(0,101).Select(level=>$"{level} {level*1000}"))+"\n[/gold limit from level]";
        Check.Equal(5000L,LocalPlayerMailPolicy.ParseGold(gold)[5]);Check.Equal(12L,LocalPlayerMailPolicy.ParseWeight("[weight]\n12\n[attach type]\n`[free]`"));
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseGold(gold.Replace("5 5000","4 5000",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseWeight("[weight]\n-1"));
        Check.Equal(0L,LocalPlayerMailPolicy.ParseWeight("[weight]\n1\n[weight]\n0\n"));
        Check.Equal(12L,LocalPlayerMailPolicy.ParseWeight("[weight]\n12\n[explain]\n`Text\n[weight]\n0\n`\n"));
        foreach(string invalid in new[]{"-1","2147483648","1 2",""})
            Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseWeight("[weight]\n"+invalid+"\n[weight]\n0\n"));
        string ordinary="[weight]\n12\n[attach type]\n`[free]`\n",unsupported="[weight]\n15\n[attach type]\n`[free]`\n[creature]\n1\n";
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ordinary)));
        var texts=new Dictionary<string,string>{{"etc/goldlimitbylevel.etc",gold},{"stackable/ordinary.stk",ordinary},{"stackable/unsupported.stk",unsupported}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",ImmutableDictionary<long,string>.Empty},{"stackable",new Dictionary<long,string>{{110,"stackable/ordinary.stk"},{111,"stackable/unsupported.stk"}}}};
        var policy=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));policy.Prepare([110,111]);
        Check.Equal(12L,policy.ItemWeight(110));Check.Equal(15L,policy.ItemWeight(111));Check.Equal(LocalMailAttachmentRule.Free,policy.Attachment(110)!.Rule);
        Check.True(policy.Attachment(111) is null);Check.Throws<InvalidDataException>(()=>policy.ItemWeight(999));
        // A post-startup gift reward can be weighed from its single frozen row.
        var lazy=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));
        Check.Equal(12L,lazy.ItemWeight(110));Check.Equal(15L,lazy.ItemWeight(111));Check.True(lazy.Attachment(110) is null);
        foreach(var (tail,rule) in new[]{("[trade limit max]\n1\n",LocalMailAttachmentRule.TradeLimit),
            ("[trade limit]\n1 `[account]`\n",LocalMailAttachmentRule.TradeLimit),
            ("[explain]\n`Localized prose\n[trade limit max]\n1\n`\n",LocalMailAttachmentRule.Free)})
        {
            string definition=ordinary+tail;texts["stackable/ordinary.stk"]=definition;
            string fullHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(definition)));
            var limited=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=fullHash}));limited.Prepare([110]);
            Check.Equal(rule,limited.Attachment(110)!.Rule);Check.Equal(fullHash,limited.Attachment(110)!.ResourceHash);
        }
        // Full acquisition catalogs can exceed fixed quotas; authoritative indices bound accepted IDs.
        texts["stackable/ordinary.stk"]=ordinary;
        indices["stackable"]=Enumerable.Range(1,32769).ToDictionary(id=>(long)id,_=>"stackable/ordinary.stk");
        var expanded=LocalPlayerMailPolicy.Parse(texts,indices,new Templates(Stack with {ResourceHash=hash}));
        Check.Equal(8193,expanded.Prepare(Enumerable.Range(1,8193).Select(id=>(uint)id)));
        Check.Equal(32768,expanded.Prepare(Enumerable.Range(8194,32768-8193).Select(id=>(uint)id)));
        Check.Equal(32768,expanded.Prepare([110,32768]));
        Check.Equal(12L,expanded.ItemWeight(32768));Check.True(expanded.Attachment(32768) is null);
        Check.Equal(LocalMailAttachmentRule.Free,expanded.Attachment(110)!.Rule);
        Check.Equal(32769,expanded.Prepare([32769]));
        Check.Equal(12L,expanded.ItemWeight(32769));
        Check.Throws<InvalidDataException>(()=>expanded.ItemWeight(32770));
        Check.Equal(32769,expanded.Prepare([]));
        return Task.CompletedTask;
    }
    private sealed class Templates(LocalItemTemplate template) : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
}
