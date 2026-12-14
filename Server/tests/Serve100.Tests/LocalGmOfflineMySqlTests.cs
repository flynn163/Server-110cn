using System.Buffers.Binary;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGmOfflineMySqlTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM offline MySQL edits reread crafted weapons and counts and reject stale or changed requests", ItemEdits);
        yield return ("GM offline MySQL credits wallet and mail without login with durable replay and preserved assets", DirectDelivery);
        yield return ("GM offline MySQL rejects owner conflicts and rolls back failed receipt atomically", BusyAndRollback);
        yield return ("GM offline MySQL permanent receipts replay across online and offline delivery", OnlineReceiptCompatibility);
        yield return ("GM offline MySQL login contention cancellation cannot overwrite the new owner", LoginContention);
        yield return ("GM offline MySQL committed but unconfirmed grant stops writer and recovers from cold receipt", UnknownCommit);
        yield return ("GM offline MySQL rejects absent and uninitialized target without claiming an owner", InvalidTargets);
    }

    private static LocalGmWalletGrantCommand Wallet(ushort id)
    {
        byte[] bytes=Guid.NewGuid().ToByteArray();BinaryPrimitives.WriteUInt16LittleEndian(bytes,id);bytes[2]=0x57;bytes[3]=0x31;
        return new("local",id,123,0,new(bytes),"离线验证");
    }
    private static readonly LocalItemTemplate Item=new(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,1,new('A',64));
    private static ILocalGmOfflineGrantStore Offline(LocalGmGameTests.Fixture f)=>(ILocalGmOfflineGrantStore)(object)new MySqlStateStore(f.Lease!);

    private static async Task ItemEdits()
    {
        await using var f=await LocalGmGameTests.NewMySql();
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new("//item 110",Guid.NewGuid().ToString("N")))).Result);
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new("//item 120",Guid.NewGuid().ToString("N")))).Result);
        var id=f.Account.Selected!.Id;
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var before=f.Assets;
        var item=before.Items.Single();
        var edit=new LocalGmItemEdit(item.InstanceId,item.Template.TemplateId,item.Location,item.Slot,
            before.Revision.ToString(),before.AccountRevision.ToString(),"Count",Count:3);
        var command=new LocalGmMaintenanceCommand("local",id,LocalGmMaintenanceKind.EditItem,Guid.NewGuid(),"GM edit"){ItemEdit=edit};
        var saved=await Offline(f).ExecuteMaintenanceAsync(command,default);
        Check.True(saved.ReadBack,saved.Reason??saved.Status.ToString());
        Check.Equal(3u,saved.Assets!.Items.Single().Count);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,(await Offline(f).ExecuteMaintenanceAsync(command,default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await Offline(f).ExecuteMaintenanceAsync(
            command with {ItemEdit=edit with {Count=4}},default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await Offline(f).ExecuteMaintenanceAsync(
            command with {OperationId=Guid.NewGuid(),ItemEdit=edit with {Count=4}},default)).Status);
        var weapon=LocalItemRules.All(saved.Assets).Single(r=>r.Template.Kind==LocalItemKind.Weapon);
        var craft=new LocalGmItemEdit(weapon.InstanceId,weapon.Template.TemplateId,weapon.Location,weapon.Slot,
            saved.Assets.Revision.ToString(),saved.Assets.AccountRevision.ToString(),"Craft",
            Reinforcement:15,Forge:8,AmplificationType:4,AmplificationValue:12);
        var upgrade=command with {OperationId=Guid.NewGuid(),ItemEdit=craft};
        var receipt=await Offline(f).ExecuteMaintenanceAsync(upgrade,default);
        Check.True(receipt.ReadBack,receipt.Reason??receipt.Status.ToString());
        var cold=LocalItemRules.All(receipt.Assets!).Single(r=>r.InstanceId==weapon.InstanceId);
        Check.Equal((byte)15,cold.Attributes.Reinforcement);
        Check.Equal((byte)8,cold.Attributes.Forge);
        Check.Equal((ushort)12,cold.Attributes.AmplificationValue);
        Check.Equal(3u,receipt.Assets!.Items.Single().Count);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,(await Offline(f).ExecuteMaintenanceAsync(upgrade,default)).Status);
        var decrease=command with {OperationId=Guid.NewGuid(),ItemEdit=edit with {Count=2,
            Revision=receipt.Assets.Revision.ToString(),AccountRevision=receipt.Assets.AccountRevision.ToString()}};
        var reduced=await Offline(f).ExecuteMaintenanceAsync(decrease,default);
        Check.True(reduced.ReadBack,reduced.Reason??reduced.Status.ToString());
        Check.Equal(2u,reduced.Assets!.Items.Single().Count);
        var original=await Offline(f).ExecuteMaintenanceAsync(command,default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,original.Status);
        Check.Equal(2u,original.Assets!.Items.Single().Count);
    }

    private static async Task DirectDelivery()
    {
        await using var f=await LocalGmGameTests.NewMySql();
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Item,1,new(0,0))));
        var original=f.Account;var before=f.Assets;var wallet=Wallet(original.Selected!.Id);
        await f.EntryStore.ReleaseOwnerAsync(original.OwnerGuid,default);
        var result=await Offline(f).GrantWalletAsync(wallet,default);
        Check.Equal(LocalGmOfflineGrantStatus.Granted,result.Status);Check.True(result.ReadBack);
        Check.Equal(before.Cera+123,result.Assets!.Cera);Check.Equal(Guid.Empty,result.Account!.OwnerGuid);
        Check.Equal(LocalEntryPhase.Exited,result.Account.Phase);Check.Equal(original.Epoch,result.Account.Epoch);
        Check.True(LocalItemRules.SameAssets(before,result.Assets with {Cera=before.Cera,Revision=before.Revision,
            AccountRevision=before.AccountRevision,Receipts=before.Receipts}));
        var retry=await Offline(f).GrantWalletAsync(wallet,default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,retry.Status);Check.True(retry.ReadBack);
        Check.Equal(result.Assets.Revision,retry.Assets!.Revision);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await Offline(f).GrantWalletAsync(wallet with {CeraAmount=124},default)).Status);
        var mail=new LocalGmMailGrantCommand("local",wallet.Character,Item.TemplateId,3,Guid.NewGuid(),"离线邮件验证");
        var delivered=await Offline(f).GrantMailAsync(mail,Item,default);
        Check.Equal(LocalGmOfflineGrantStatus.Granted,delivered.Status);Check.True(delivered.ReadBack);
        var attachment=delivered.Account!.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
        Check.True(attachment.InstanceId!=Guid.Empty);Check.Equal(3U,attachment.Count);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,(await Offline(f).GrantMailAsync(mail,Item,default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await Offline(f).GrantMailAsync(mail with {Count=2},Item,default)).Status);
        var login=MySqlLocalEntryTests.Commit(await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default));
        Check.Equal(before.Cera+123,login.Cera);Check.Equal(1,login.Characters.Single().Gameplay.Mailbox.Mails.Length);
        Check.Equal(LocalGmOfflineGrantStatus.Busy,(await Offline(f).GrantWalletAsync(Wallet(wallet.Character),default)).Status);
        await using var db=await f.OpenMySqlAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT COUNT(*) FROM local_entry_accounts WHERE owner IS NULL OR phase=5";
        Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync()));
    }

    private static async Task OnlineReceiptCompatibility()
    {
        await using var f=await LocalGmGameTests.NewMySql();var wallet=Wallet(f.Account.Selected!.Id);
        var mail=new LocalGmMailGrantCommand("local",wallet.Character,Item.TemplateId,2,Guid.NewGuid(),"原在线邮件");
        var granted=f.Apply(await f.Executor().ExecuteAsync(wallet,f.Context,default));
        Check.Equal(LocalGmStatus.Granted,((LocalGmOutcome)granted.Outcome!).Result);
        var mailGranted=f.Apply(await f.Executor().ExecuteAsync(mail,f.Context,default));
        Check.Equal(LocalGmStatus.Granted,((LocalGmOutcome)mailGranted.Outcome!).Result);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,(await Offline(f).GrantWalletAsync(wallet,default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,(await Offline(f).GrantMailAsync(mail,Item,default)).Status);
        var offline=Wallet(wallet.Character);
        var result=await Offline(f).GrantWalletAsync(offline,default);Check.Equal(LocalGmOfflineGrantStatus.Granted,result.Status);
        var offlineMail=mail with{OperationId=Guid.NewGuid(),Count=1};
        Check.Equal(LocalGmOfflineGrantStatus.Granted,(await Offline(f).GrantMailAsync(offlineMail,Item,default)).Status);
        f.Account=MySqlLocalEntryTests.Commit(await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default));
        f.Account=MySqlLocalEntryTests.Commit(await f.EntryStore.PrepareSaveAsync(f.Account,
            f.Account with{Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default));
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var replay=f.Apply(await f.Executor().ExecuteAsync(offline,f.Context,default));
        Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)replay.Outcome!).Result);
        var mailReplay=f.Apply(await f.Executor().ExecuteAsync(offlineMail,f.Context,default));
        Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)mailReplay.Outcome!).Result);
        Check.Equal(result.Assets!.Cera,f.Assets.Cera);
    }

    private static async Task BusyAndRollback()
    {
        await using var f=await LocalGmGameTests.NewMySql();var wallet=Wallet(f.Account.Selected!.Id);
        Check.Equal(LocalGmOfflineGrantStatus.Busy,(await Offline(f).GrantWalletAsync(wallet,default)).Status);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await LocalGmGameTests.ExecuteMySql(f,"CREATE TRIGGER fail_offline_receipt BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='offline rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(()=>Offline(f).GrantWalletAsync(wallet,default));
        var mail=new LocalGmMailGrantCommand("local",wallet.Character,Item.TemplateId,2,Guid.NewGuid(),"回滚邮件");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(()=>Offline(f).GrantMailAsync(mail,Item,default));
        await LocalGmGameTests.ExecuteMySql(f,"DROP TRIGGER fail_offline_receipt");
        var result=await Offline(f).GrantWalletAsync(wallet,default);
        Check.Equal(LocalGmOfflineGrantStatus.Granted,result.Status);Check.Equal(f.Assets.Cera+123,result.Assets!.Cera);
        Check.Equal(f.Assets.Revision+1,result.Assets.Revision);
        Check.Equal(0,result.Account!.Selected!.Gameplay.Mailbox.Mails.Length);
        await using var db=await f.OpenMySqlAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry";Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync()));
    }

    private static async Task LoginContention()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));var token=deadline.Token;
        await using var f=await LocalGmGameTests.NewMySql();var command=Wallet(f.Account.Selected!.Id);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,token);
        Guid owner=Guid.NewGuid();
        using var login=await f.EntryStore.PrepareLoginAsync(owner,token);
        using(var cancelled=new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Check.ThrowsAsync<OperationCanceledException>(()=>Offline(f).GrantWalletAsync(command,cancelled.Token));
        var pending=Offline(f).GrantWalletAsync(command,token);
        Check.True(!pending.IsCompleted);login.Commit();
        Check.Equal(LocalGmOfflineGrantStatus.Busy,(await pending).Status);
        var current=await f.EntryStore.ReadLocalEntryAsync(owner,login.Proposed.Epoch,token);
        Check.Equal(owner,current.OwnerGuid);Check.Equal(f.Assets.Cera,current.Cera);
        await f.EntryStore.ReleaseOwnerAsync(owner,token);
        Check.Equal(LocalGmOfflineGrantStatus.Granted,(await Offline(f).GrantWalletAsync(command,token)).Status);
    }

    private static async Task UnknownCommit()
    {
        await using var f=await LocalGmGameTests.NewMySql();var command=Wallet(f.Account.Selected!.Id);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using var scope=new Activity("OfflineGrantCommitConfirmationLoss").SetIdFormat(ActivityIdFormat.W3C).Start();
        var trace=scope.TraceId;var sentinel=new IOException("synthetic lost COMMIT confirmation");int fired=0;
        var operations=new HashSet<string>();
        using(var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> options)=>options.TraceId==trace?ActivitySamplingResult.AllData:ActivitySamplingResult.None,
            ActivityStopped=activity=>
            {
                if(activity.TraceId!=trace)return;
                operations.Add(activity.OperationName);
                string? sql=(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string;
                if((activity.OperationName=="Commit"||sql?.Trim().Equals("COMMIT",StringComparison.OrdinalIgnoreCase)==true)
                    &&Interlocked.CompareExchange(ref fired,1,0)==0)throw sentinel;
            }
        })
        {
            ActivitySource.AddActivityListener(listener);
            Exception? observed=null;
            try{await Offline(f).GrantWalletAsync(command,default);}catch(Exception error){observed=error;}
            Check.True(fired==1,"Commit tracing operations: "+string.Join(",",operations));
            Check.True(ReferenceEquals(sentinel,observed));
        }
        await Check.ThrowsAsync<InvalidOperationException>(()=>f.Lease!.BeginWriteAsync(default));
        await using var db=await f.OpenMySqlAsync();
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default);
        await using var recovered=await MySqlWriteLease.AcquireAsync(f.Database!.Factory,state!.DatabaseId,default);
        var result=await new MySqlStateStore(recovered).GrantWalletAsync(command,default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,result.Status);Check.True(result.ReadBack);
        Check.Equal(f.Assets.Cera+command.CeraAmount,result.Assets!.Cera);Check.Equal(f.Assets.Revision+1,result.Assets.Revision);
    }

    private static async Task InvalidTargets()
    {
        await using var f=await LocalGmGameTests.NewMySql();var command=Wallet(f.Account.Selected!.Id);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await Offline(f).GrantWalletAsync(Wallet(ushort.MaxValue),default)).Status);
        await LocalGmGameTests.ExecuteMySql(f,"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Initialized',CAST('false' AS JSON))");
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await Offline(f).GrantWalletAsync(command,default)).Status);
    }
}
