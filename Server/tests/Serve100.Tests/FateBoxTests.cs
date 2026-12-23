using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Lower-layer synthetic fixtures. Protocol/TCP coverage belongs to the Host tests.
internal static class FateBoxTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B102 fate stage box rejects batch use in an unopened consumable slot",()=>StageSlot(97,0));
        yield return("110CN B102 fate stage box grants shared rewards from an expanded slot",()=>StageSlot(97,8));
        yield return("110CN B102 fate stage box grants shared rewards from a quick slot",()=>StageSlot(3,0));
        yield return("Fate boxes five frozen rewards native6/8 quantity qualification resource and full45 boundaries",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate box actual owner atomic UID debit common reward receipt and bounded exact replay",Replay);
        yield return("Fate box actual MySQL prepare failure and known COMMIT rollback preserve every durable fact",SqlFailures);
        yield return("Fate box uncertain real prepared COMMIT retires owner and restores only actual persisted facts",UnknownCommit);
        yield return("Fate box cancelled prepared owner releases transaction and rejects replaced owner",Cancellation);
        yield return("Fate box committed result lost before reply restores shared UID without automatic regrant",LostReply);
    }
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Source(int index=0)=>new((uint)(490023194+index),LocalItemKind.Stackable,65,120,
        ushort.MaxValue,999,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate Reward=>new(498,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash)
        {AccountCommonInventory=true};
    private static LocalFateDefinition Definition()
    {
        uint[] quantities=[10,10,15,10,5];
        return FateRulesTests.Definition() with {ArchivedEventReactivated=true,
            StageBoxes=Enumerable.Range(0,5).ToImmutableDictionary(i=>Source(i).TemplateId,i=>new LocalFateBoxRule(Source(i),Reward,quantities[i],1))};
    }
    private sealed class Catalog(LocalFateDefinition definition) : ILocalFateCatalog
    {public LocalFateDefinition? Definition {get;set;}=definition;}
    private static LocalFateBoxCommand Command(ushort sequence=10,uint count=1,ushort slot=65,int bytes=6)
    {
        var body=new byte[bytes];BinaryPrimitives.WriteUInt16LittleEndian(body,slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),count);
        return new(sequence,slot,count,body.ToImmutableArray());
    }
    private static LocalItemAsset Item(LocalItemTemplate template,uint count,byte location=0,ushort slot=65)=>new(Guid.NewGuid(),template,count,
        location,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
    private static LocalAccountSnapshot Account()
    {
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,Hash);
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    private static LocalAssetsSnapshot Assets(LocalAccountSnapshot account,params LocalItemAsset[] items)=>new(account.OwnerGuid,account.Epoch,
        account.Selected!.Id,account.Selected.Revision,[]){Items=items.ToImmutableArray()};
    private static Task StageSlot(ushort slot,ushort expansion)
    {
        var account=Account();
        var box=Item(Source(),3,slot:slot);
        var before=Assets(account,box) with{BagExpansion=expansion};
        var command=Command(count:2,slot:slot);
        var definition=Definition();
        LocalAssetsRules.Validate(before,account);
        if(slot==97&&expansion==0)
            Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,before,definition,command));
        else
        {
            var plan=LocalFateBoxRules.Plan(account,before,definition,command);
            Check.Equal(20u,plan.Next.Items.Single(i=>i.Location==45).Count);
            Check.True(LocalItemRules.Same(box with{Count=1},plan.Next.Items.Single(i=>i.Location==0)));
            Check.Equal(1,plan.Next.Receipts.Count);
        }
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var account=Account();var definition=Definition();uint[] quantities=[10,10,15,10,5];
        for(int index=0;index<5;index++)foreach(int length in new[]{6,8})
        {
            var source=Item(Source(index),3);var before=Assets(account,source);var plan=LocalFateBoxRules.Plan(account,before,definition,Command(count:2,bytes:length));
            Check.Equal(quantities[index]*2,plan.Granted);Check.Equal((uint)1,plan.Next.Items.Single(i=>i.Location==0).Count);
            Check.Equal(source.InstanceId,plan.Next.Items.Single(i=>i.Location==0).InstanceId);Check.Equal(1,plan.Next.Receipts.Count);
            Check.Equal((byte)45,plan.Next.Items.Single(i=>i.Location==45).Location);Check.True(plan.Next.Items.Single(i=>i.Location==45).InstanceId==Guid.Empty,"Rule allocated UID before transaction");
        }
        var box=Item(Source(),3);var snapshot=Assets(account,box);var valid=Command();var tail=Command(bytes:8).CompleteBody.ToArray();tail[7]=1;
        foreach(var bad in new[]{valid with {CompleteBody=default},valid with {CompleteBody=[0,0]},Command(bytes:7),Command(bytes:9),
            valid with {Slot=66},valid with {Count=2},valid with {CompleteBody=tail.ToImmutableArray()},Command(count:0),Command(count:4),Command(count:uint.MaxValue)})
            Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,snapshot,definition,bad));
        var raw=box.Raw119.ToArray();raw[50]=7;
        foreach(var bad in new[]{box with {Attributes=box.Attributes with {Locked=true}},box with {Attributes=box.Attributes with {ExpiresAt=1}},
            box with {Detail=[1]},box with {Raw119=raw.ToImmutableArray()},box with {Template=box.Template with {TemplateId=123}},
            box with {Template=box.Template with {ResourceHash=new string('B',64)}},box with {Template=box.Template with {MinimumLevel=101}},
            box with {Template=box.Template with {UsableJobs=2}}})
            Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,Assets(account,bad),definition,valid));
        var sourceRule=definition.StageBoxes[box.Template.TemplateId];
        foreach(var qualified in new[]{box.Template with {MinimumLevel=101},box.Template with {UsableJobs=2}})
        {
            var matching=definition with {StageBoxes=definition.StageBoxes.SetItem(box.Template.TemplateId,sourceRule with {Source=qualified})};
            Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,Assets(account,box with {Template=qualified}),matching,valid));
        }
        var large=box.Template with {StackLimit=int.MaxValue};var largeDefinition=definition with {StageBoxes=definition.StageBoxes.SetItem(box.Template.TemplateId,sourceRule with {Source=large})};
        var largeSnapshot=Assets(account,box with {Template=large,Count=int.MaxValue});
        Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,largeSnapshot,largeDefinition,Command(count:214748365)));
        Check.Throws<OverflowException>(()=>LocalFateBoxRules.Plan(account,largeSnapshot,largeDefinition,Command(count:int.MaxValue)));
        foreach(var changed in new[]{definition with {ArchivedEventReactivated=false},definition with {StageBoxes=ImmutableDictionary<uint,LocalFateBoxRule>.Empty},
            definition with {StageBoxes=definition.StageBoxes.SetItem(box.Template.TemplateId,sourceRule with {Source=box.Template with {MinimumLevel=101}})},
            definition with {StageBoxes=definition.StageBoxes.SetItem(box.Template.TemplateId,sourceRule with {Reward=Reward with {AccountCommonInventory=false}})},
            definition with {StageBoxes=definition.StageBoxes.SetItem(box.Template.TemplateId,sourceRule with {RewardCount=0})}})
            Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,snapshot,changed,valid));
        var full=Assets(account,[box,..Enumerable.Range(0,50).Select(i=>Item(Reward,100,45,(ushort)i))]);
        Check.Throws<InvalidDataException>(()=>LocalFateBoxRules.Plan(account,full,definition,valid));Check.Equal((uint)3,full.Items.Single(i=>i.Location==0).Count);
        return Task.CompletedTask;
    }
    private static async Task Sql(MySqlTestDatabase database,string sql)
    {
        await using var db=await database.Factory.OpenAsync(default);
        using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
    }
    private static async Task<long> Scalar(MySqlTestDatabase database,string sql)
    {
        await using var db=await database.Factory.OpenAsync(default);
        using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
    private static async Task<string> Durable(MySqlTestDatabase database)
    {
        await using var db=await database.Factory.OpenAsync(default);
        var result=new List<string>();
        foreach(string sql in new[]{
            "SELECT owner,epoch,phase,selected_id,asset_revision,cera FROM local_entry_accounts",
            "SELECT id,revision,gold,coin,gameplay_json,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters ORDER BY id",
            "SELECT * FROM local_item_assets ORDER BY instance_id",
            "SELECT character_id,append_no,receipts_json FROM local_character_receipt_appends ORDER BY character_id,append_no",
            "SELECT uid FROM local_asset_uid_registry ORDER BY uid"})
        {
            using var command=db.CreateCommand();command.CommandText=sql;await using var rows=await command.ExecuteReaderAsync();
            while(await rows.ReadAsync())result.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        }
        return string.Join('\n',result);
    }
    private sealed record Boot(int CharacterIndex=0) : SessionCommand;
    private sealed record Refill(uint Count) : SessionCommand;
    private sealed record BootOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {public string Status=>"FateBoxBoot";}
    private sealed class BootExecutor(MySqlStateStore store) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Refill refill)
            {
                var current=context.Snapshot.Get<LocalAccountSnapshot>()!;var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var source=before.Items.Single(i=>i.Location==0);
                var next=LocalAssetsRules.PlanGrant(current,before,new LocalAssetGrant(source.Template,refill.Count,source.Attributes,source.Raw119,source.Detail));
                var write=await store.PrepareGameplayChangeAsync(current,before,current.Selected!,next,token);
                return new("FateBoxRefill",Prepared:new LocalDungeonPreparedEffect(write,new("FateBoxRefill",new BootOutcome([write.ProposedAccount,write.ProposedAssets])),new("FateBoxRefill",new BootOutcome([]))));
            }
            if(command is not Boot boot)return await new FoundationExecutor().ExecuteAsync(command,context,token);
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(context.SessionId,token)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){list.Commit();account=list.Proposed;}
            bool fresh=account.Characters.IsEmpty;
            if(fresh)foreach(string name in new[]{"BoxOne","BoxTwo"})
                using(var create=await store.PrepareCreateAsync(account,name,new CommerceIntegrationTests.Characters().Get(0)!,1,token)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[boot.CharacterIndex],Phase=LocalEntryPhase.TownReady},false,token)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,token);
            if(fresh)
            {
                var raw=new byte[119];BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),Source().TemplateId);
                var next=LocalAssetsRules.PlanGrant(account,assets,new LocalAssetGrant(Source(),4,new(0,0),raw.ToImmutableArray()));
                using var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,token);write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
                Check.Equal((ushort)3,assets.Items.Single().Slot);
            }
            return new("FateBoxBoot",new BootOutcome([account,assets]));
        }
    }
    private enum Fault { None,KnownRollback,BeforeCommit,AfterCommit,Blocked }
    private sealed class FaultStore(MySqlStateStore actual) : ILocalAssetsStore
    {
        public Fault Next;public int CommitCalls,Disposals;
        public IOException Error {get;}=new("Synthetic uncertain box COMMIT");
        public TaskCompletionSource Prepared {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ImmutableArray<Guid> ProposedUids {get;private set;}=[];
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;
            ProposedUids=write.ProposedAssets.Items.Where(i=>i.Location==45).Select(i=>i.InstanceId).ToImmutableArray();
            var guarded=new Write(this,write,fault);
            try{if(fault==Fault.Blocked){Prepared.TrySetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));}return guarded;}
            catch{guarded.Dispose();throw;}
        }
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault) : IPreparedLocalAssetsWrite
        {
            private int _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                owner.CommitCalls++;
                if(fault==Fault.KnownRollback)
                {
                    Dispose();
                    throw new LocalEntryPersistenceException("Commit",new IOException("Known box rollback after disposing the MySQL write"));
                }
                if(fault==Fault.BeforeCommit)throw owner.Error;
                actual.Commit();
                if(fault==Fault.AfterCommit)throw owner.Error;
            }
            public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.Disposals++;actual.Dispose();}}
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store;public required FaultStore Faults;public required Catalog Catalog;public required GameSession Session;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        public static async Task<Fixture> Create(MySqlWriteLease lease,int character=0)
        {
            var store=new MySqlStateStore(lease);var faults=new FaultStore(store);var catalog=new Catalog(Definition());
            var fixture=new Fixture{Store=store,Faults=faults,Catalog=catalog,Session=new(4,new LocalFateBoxExecutor(faults,catalog,new BootExecutor(store)))};
            try{await fixture.Session.SubmitAsync(new Boot(character));return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<LocalFateBoxOutcome> Run(LocalFateBoxCommand command)
        {var result=await Session.SubmitAsync(command);Check.True(result.Outcome is LocalFateBoxOutcome);return(LocalFateBoxOutcome)result.Outcome!;}
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
    private static LocalFateBoxCommand LiveCommand(ushort sequence=10,uint count=1,int bytes=6)
        =>Command(sequence,count,slot:3,bytes:bytes);
    private static async Task Replay()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        await using var f=await Fixture.Create(lease);var source=f.Assets.Items.Single();var before=f.Assets;
        var opened=await f.Run(LiveCommand());Check.Equal(LocalFateBoxStatus.Opened,opened.Result);Check.Equal((uint)10,opened.RewardCount);
        var shared=opened.Assets!.Items.Single(i=>i.Location==45);var box=opened.Assets.Items.Single(i=>i.Location==0);
        Check.Equal(source.InstanceId,box.InstanceId);Check.Bytes(source.Raw119.ToArray(),box.Raw119.ToArray());Check.Equal((uint)3,box.Count);
        Check.True(shared.InstanceId!=Guid.Empty);Check.Equal(before.AccountRevision+1,opened.Assets.AccountRevision);
        var receipt=opened.Assets.Receipts.Single().Value;Check.Equal(shared.InstanceId,receipt.Grants.Single().InstanceId);Check.Equal((uint)10,receipt.Grants.Single().Granted);
        Check.True(LocalItemRules.SameAssets(opened.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));Check.Equal(1L,await Scalar(database,"SELECT COUNT(*) FROM local_item_assets WHERE location=45 AND character_id IS NULL"));
        string committed=await Durable(database);Check.Equal(LocalFateBoxStatus.Replayed,(await f.Run(LiveCommand())).Result);Check.Equal(committed,await Durable(database));
        Check.Equal(LocalFateBoxStatus.Rejected,(await f.Run(LiveCommand(count:2))).Result);Check.Equal(committed,await Durable(database));
        var second=await f.Run(LiveCommand(sequence:11,bytes:8));Check.Equal(LocalFateBoxStatus.Opened,second.Result);Check.Equal(shared.InstanceId,second.Assets!.Items.Single(i=>i.Location==45).InstanceId);
        Check.Equal((uint)20,second.Assets.Items.Single(i=>i.Location==45).Count);Check.Equal((uint)2,second.Assets.Items.Single(i=>i.Location==0).Count);Check.Equal(2,second.Assets.Receipts.Count);
        committed=await Durable(database);Check.Equal(LocalFateBoxStatus.Rejected,(await f.Run(LiveCommand(sequence:12,count:3))).Result);Check.Equal(committed,await Durable(database));
        var definition=Definition();string hash=new('B',64);
        f.Catalog.Definition=definition with {ResourceHash=hash,StageBoxes=definition.StageBoxes.ToImmutableDictionary(p=>p.Key,p=>p.Value with {Source=p.Value.Source with {ResourceHash=hash},Reward=p.Value.Reward with {ResourceHash=hash}})};
        Check.Equal(LocalFateBoxStatus.Rejected,(await f.Run(LiveCommand(sequence:11,bytes:8))).Result);Check.Equal(committed,await Durable(database));
        f.Catalog.Definition=definition;await f.Session.SubmitAsync(new Refill(2));
        Check.Equal(source.InstanceId,f.Assets.Items.Single(i=>i.Location==0).InstanceId);Check.Equal((uint)4,f.Assets.Items.Single(i=>i.Location==0).Count);
        var replenished=await f.Run(LiveCommand(sequence:13));Check.Equal(LocalFateBoxStatus.Opened,replenished.Result);
        Check.Equal((uint)30,replenished.Assets!.Items.Single(i=>i.Location==45).Count);Check.Equal((uint)3,replenished.Assets.Items.Single(i=>i.Location==0).Count);
        Check.Equal(3,replenished.Assets.Receipts.Count);
    }
    private static async Task SqlFailures()
    {
        foreach(bool commit in new[]{false,true})
        {
            await using var database=await MySqlTestDatabase.CreateAsync();
            await using var lease=await MySqlLocalEntryTests.Activate(database);
            await using var f=await Fixture.Create(lease);string before=await Durable(database);var snapshot=f.Session.Snapshot;
            if(commit)
            {
                await Sql(database,"""
                    CREATE TABLE box_fault_marker(id INT PRIMARY KEY) ENGINE=InnoDB;
                    CREATE TRIGGER box_fault AFTER INSERT ON local_item_assets FOR EACH ROW
                    BEGIN IF NEW.location=45 THEN INSERT INTO box_fault_marker VALUES(999); END IF; END
                    """);
                f.Faults.Next=Fault.KnownRollback;
            }
            else await Sql(database,"""
                CREATE TRIGGER box_fault BEFORE INSERT ON local_item_assets FOR EACH ROW
                BEGIN IF NEW.location=45 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='box prepare fault'; END IF; END
                """);
            var failed=await f.Run(LiveCommand());
            Check.Equal(LocalFateBoxStatus.PersistenceFailure,failed.Result);
            Check.Equal(commit?"Activity box COMMIT rolled back":"AssetsPrepare",failed.Reason);
            Check.Equal(before,await Durable(database));
            Check.True(ReferenceEquals(snapshot.Get<LocalAccountSnapshot>(),f.Account));Check.True(ReferenceEquals(snapshot.Get<LocalAssetsSnapshot>(),f.Assets));
            if(commit){Check.Equal(1,f.Faults.CommitCalls);Check.Equal(1,f.Faults.Disposals);Check.Equal(0L,await Scalar(database,"SELECT COUNT(*) FROM box_fault_marker"));}
            else Check.Equal(0,f.Faults.CommitCalls);
            await Sql(database,"DROP TRIGGER box_fault");Check.Equal(LocalFateBoxStatus.Opened,(await f.Run(LiveCommand())).Result);
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.BeforeCommit,Fault.AfterCommit})
        {
            await using var database=await MySqlTestDatabase.CreateAsync();
            await using var lease=await MySqlLocalEntryTests.Activate(database);
            await using var old=await Fixture.Create(lease);var original=old.Assets;old.Faults.Next=fault;
            Exception? error=null;try{await old.Run(LiveCommand());}catch(Exception caught){error=caught;}
            Check.True(ReferenceEquals(old.Faults.Error,error),"Unknown box COMMIT lost original error");await old.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!old.Session.Snapshot.Active);Check.True(ReferenceEquals(error,old.Session.UncertainCommit!.Cause));Check.True(LocalItemRules.SameAssets(original,old.Assets));
            Check.Equal(1,old.Faults.CommitCalls);Check.Equal(1,old.Faults.Disposals);bool committed=fault==Fault.AfterCommit;
            Check.Equal(committed?3L:4L,await Scalar(database,"SELECT count FROM local_item_assets WHERE location=0"));Check.Equal(committed?10L:0L,await Scalar(database,"SELECT COALESCE(SUM(count),0) FROM local_item_assets WHERE location=45"));
            await using var recovered=await Fixture.Create(lease,1);Check.Equal(committed?1L:0L,recovered.Account.AssetRevision);Check.Equal(committed?1:0,recovered.Assets.Items.Length);
            if(committed)Check.Equal(old.Faults.ProposedUids.Single(),recovered.Assets.Items.Single().InstanceId);
            Check.True(recovered.Session.Snapshot.Get<LocalFateBoxReplay>() is null);string restored=await Durable(database);
            Check.Equal(LocalFateBoxStatus.Rejected,(await recovered.Run(LiveCommand())).Result);Check.Equal(restored,await Durable(database));
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await old.Store.ReadAssetsAsync(old.Account,default));
        }
    }
    private static async Task Cancellation()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        await using var old=await Fixture.Create(lease);var original=old.Assets;string before=await Durable(database);old.Faults.Next=Fault.Blocked;
        var pending=old.Run(LiveCommand());try{await old.Faults.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(10));old.Session.Cancel();}
        finally{old.Faults.Release.TrySetResult();}
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await pending);await old.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check.Equal(0,old.Faults.CommitCalls);Check.Equal(1,old.Faults.Disposals);Check.Equal(before,await Durable(database));Check.True(LocalItemRules.SameAssets(original,old.Assets));
        await using var replacement=await Fixture.Create(lease);Check.Equal((uint)4,replacement.Assets.Items.Single().Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await old.Store.ReadAssetsAsync(old.Account,default));
        await using var current=await Fixture.Create(lease,1);string saved=await Durable(database);
        Check.Equal(LocalFateBoxStatus.LeaseLost,(await replacement.Run(LiveCommand())).Result);Check.Equal(saved,await Durable(database));
    }
    private static async Task LostReply()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        await using var old=await Fixture.Create(lease);Guid uid=Guid.Empty;
        await Check.ThrowsAsync<IOException>(async()=>
        {var result=await old.Run(LiveCommand(bytes:8));Check.Equal(LocalFateBoxStatus.Opened,result.Result);uid=result.Assets!.Items.Single(i=>i.Location==45).InstanceId;throw new IOException("Synthetic result delivery lost after actual COMMIT");});
        var revision=old.Account.Selected!.Revision;old.Session.Cancel();await old.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        await using var recovered=await Fixture.Create(lease,1);Check.Equal(1L,recovered.Account.AssetRevision);Check.Equal(uid,recovered.Assets.Items.Single().InstanceId);Check.Equal((uint)10,recovered.Assets.Items.Single().Count);
        Check.True(recovered.Session.Snapshot.Get<LocalFateBoxReplay>() is null,"Bounded transient retry survived new owner");
        Check.Equal(revision,recovered.Account.Characters.Single(c=>c.Id==old.Account.Selected!.Id).Revision);Check.Equal(3L,await Scalar(database,"SELECT count FROM local_item_assets WHERE location=0"));
        Check.Equal(1L,await Scalar(database,"""
            SELECT COUNT(*) FROM (SELECT receipts_json FROM local_character_receipts
                UNION ALL SELECT receipts_json FROM local_character_receipt_appends) r,
                JSON_TABLE(JSON_KEYS(CONVERT(r.receipts_json USING utf8mb4)), '$[*]' COLUMNS(receipt_key VARCHAR(255) PATH '$')) k
            WHERE k.receipt_key LIKE 'fate-box:%'
            """));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var released=await recovered.Store.PrepareLoginAsync(Guid.NewGuid(),deadline.Token);
        Check.Equal(2,released.Proposed.Characters.Length);
    }
}
