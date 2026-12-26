using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AccountCargoGoldTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("Account cargo gold atomic two wallets rollback replay forged proof and cold cross-character restore",Storage);
        yield return ("Account cargo gold unknown COMMIT retires owner and recovers conserved actual balances",Unknown);
        yield return ("Account cargo gold307/308 real TCP ACK before absolute wallets rejection replay reconnect",CommerceIntegrationTests.AccountCargoGoldTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Account cargo gold native U32 request delta ACK absolute balance and range guards",WireAndRules);
    }
    private sealed class Policy:ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>100;public long ItemWeight(uint templateId)=>0;}
    private static Task WireAndRules()
    {
        Check.Equal(2300792u,LocalAccountCargoPackets.ReadGold(Convert.FromHexString("781B2300")));
        Check.Bytes(Convert.FromHexString("01781B2300"),LocalAccountCargoPackets.GoldTransferred(2300792));
        Check.Bytes(Convert.FromHexString("0C0100781B23000000"),LocalAssetsPackets.Cargo(12,1,[],2300792));
        // 110CN N13 list=12: legacy 256-slot accounts clamp wire capacity to 240 (etc/accountcargo.etc max stage)
        // when no item occupies slot >= 240, preventing DNF.exe 0x55fef8d->0x15b9800 NULL deref on deposit click.
        Check.Bytes(Convert.FromHexString("0CF000781B23000000"),Client110AssetsPackets.Cargo(12,256,[],2300792));
        var slot239=new LocalBagItemView(239,3037,1,0,new byte[119]);
        Check.Equal((ushort)240,BinaryPrimitives.ReadUInt16LittleEndian(Client110AssetsPackets.Cargo(12,256,[slot239],2300792).AsSpan(1,2)));
        var slot245=new LocalBagItemView(245,3037,1,0,new byte[119]);
        Check.Equal((ushort)256,BinaryPrimitives.ReadUInt16LittleEndian(Client110AssetsPackets.Cargo(12,256,[slot245],2300792).AsSpan(1,2)));
        foreach(int size in new[]{0,1,3,5,8})Check.Throws<ProtocolException>(()=>LocalAccountCargoPackets.ReadGold(new byte[size]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.Cargo(2,8,[],1));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.Cargo(12,8,[],uint.MaxValue));
        var character=new LocalCharacter(1,0,"Bank",0,22,1,0,new(ImmutableDictionary<string,long>.Empty),39,0,2000,240,5,0,new('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var definition=new CashAccountCargoTests.Catalog().AccountCargo;
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Gold=10_000_001,AccountCargoCapacity=1,BagExpansion=0};
        LocalAssetsSnapshot Plan(bool deposit,uint amount)=>LocalAccountCargoGoldRules.Plan(account,before,new(1,deposit,amount),definition);
        Check.Throws<InvalidDataException>(()=>Plan(true,0));Check.Throws<InvalidDataException>(()=>Plan(true,uint.MaxValue));
        Check.Throws<InvalidDataException>(()=>Plan(true,10_000_001));Check.Throws<InvalidDataException>(()=>Plan(false,1));
        var next=Plan(true,10_000_000);Check.Equal(1L,next.Gold);Check.Equal(10_000_000L,next.AccountCargoGold);
        Check.Equal(before.Gold+before.AccountCargoGold,next.Gold+next.AccountCargoGold);
        account=account with {AccountCargoGold=200};
        before=before with {Gold=100,AccountCargoGold=200,CarryLimits=new(new Policy(),1000)};
        Check.Throws<InvalidDataException>(()=>LocalAccountCargoGoldRules.Plan(account,before,new(2,false,1),definition));
        // An existing above-limit wallet can pay into the bank without being reset.
        before=before with {Gold=200};next=LocalAccountCargoGoldRules.Plan(account,before,new(3,true,1),definition);
        Check.Equal(199L,next.Gold);Check.Equal(201L,next.AccountCargoGold);
        before=before with {AccountCargoCapacity=0};Check.Throws<InvalidDataException>(()=>LocalAccountCargoGoldRules.Plan(account,before,new(4,true,1),definition));
        return Task.CompletedTask;
    }
    private static async Task<QuestCinematicTests.Fixture> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=1;UPDATE local_entry_characters SET gold=3000000");
            f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task Storage()
    {
        await using var f=await Create();var catalog=new CashAccountCargoTests.Catalog();
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new CashAccountCargoTests.NoPhysicalItems(),new FoundationExecutor());
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Apply(ushort seq,bool deposit,uint amount)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalAccountCargoGoldCommand(seq,deposit,amount),context,default);
            using var prepared=effect.Prepared;var result=prepared?.Success??effect;if(prepared?.Commit() is {} failure)result=failure;
            var outcome=(LocalCommerceOutcome)result.Outcome!;if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}return outcome;
        }
        long cr=f.Assets.Revision,ar=f.Assets.AccountRevision;
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred,(await Apply(10,true,2300792)).Result);
        Check.Equal(699208L,f.Assets.Gold);Check.Equal(2300792L,f.Assets.AccountCargoGold);Check.Equal(2300792L,f.Account.AccountCargoGold);
        Check.Equal(cr+1,f.Assets.Revision);Check.Equal(ar+1,f.Assets.AccountRevision);
        Check.Equal(LocalCommerceStatus.Replayed,(await Apply(10,true,2300792)).Result);Check.Equal(cr+1,f.Assets.Revision);
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_bank BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NEW.cargo_gold<>OLD.cargo_gold THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic bank rollback';
                END IF;
            END
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Apply(11,false,300000)).Result);
        var restored=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(f.Assets,restored));
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_bank");
        var cmd=new LocalAccountCargoGoldCommand(12,false,300000);var planned=LocalAccountCargoGoldRules.Plan(f.Account,f.Assets,cmd,catalog.AccountCargo);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default);});
        foreach(var forged in new[]{planned with {Gold=planned.Gold+1},planned with {AccountCargoGold=planned.AccountCargoGold+1},planned with {Cera=planned.Cera+1},planned with {AccountCargoCapacity=8}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareAccountCargoGoldAsync(f.Account,f.Assets,forged,cmd,catalog,default);});
        var staleAccount=f.Account;var staleAssets=f.Assets;
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred,(await Apply(12,false,300000)).Result);
        Check.Equal(999208L,f.Assets.Gold);Check.Equal(2000792L,f.Assets.AccountCargoGold);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await f.AssetsStore.PrepareAccountCargoGoldAsync(staleAccount,staleAssets,planned,cmd,catalog,default);});
        ushort first=f.Account.Selected!.Id;await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();f.Account=list.Proposed;}
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"BankAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();f.Account=create.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id!=first)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await (await f.ColdMySqlStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(2000792L,f.Assets.AccountCargoGold);
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred,(await Apply(13,false,2000792)).Result);
        Check.Equal(2000792L,f.Assets.Gold);Check.Equal(0L,f.Assets.AccountCargoGold);
        Check.Equal(LocalCommerceStatus.Rejected,(await Apply(14,false,1)).Result);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await f.AssetsStore.PrepareAccountCargoGoldAsync(staleAccount,staleAssets,planned,cmd,catalog,default);});
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==first)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await (await f.ColdMySqlStoreAsync()).ReadAssetsAsync(f.Account,default);Check.Equal(999208L,f.Assets.Gold);
        Check.Equal(0L,f.Account.AccountCargoGold);Check.Equal(0L,f.Assets.AccountCargoGold);
    }
    private sealed record BootOutcome(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticBankBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"BankBoot"}?ValueTask.FromResult(new CommandEffect("BankBoot",new BootOutcome(f))):inner.ExecuteAsync(command,context,token);}
    private sealed class FaultStore(ILocalAssetsStore inner,bool after):ILocalAssetsStore
    {
        public readonly IOException Cause=new("synthetic unknown bank COMMIT");public int Calls;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot a,CancellationToken t)=>inner.ReadAssetsAsync(a,t);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new NotSupportedException();
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,LocalAccountCargoGoldCommand c,ILocalCommerceCatalog catalog,CancellationToken t)
            =>new FaultWrite(await inner.PrepareAccountCargoGoldAsync(a,b,n,c,catalog,t),this,after);
        private sealed class FaultWrite(IPreparedLocalAssetsWrite write,FaultStore store,bool after):IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit(){store.Calls++;if(after)write.Commit();throw store.Cause;}public void Dispose()=>write.Dispose();}
    }
    private static async Task Unknown()
    {
        foreach(bool after in new[]{false,true})
        {
            await using var f=await Create();var fault=new FaultStore(f.AssetsStore,after);
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalCommerceExecutor(fault,new CashAccountCargoTests.Catalog(),new CashAccountCargoTests.NoPhysicalItems(),new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("BankBoot"));
            Exception? error=null;try{await owner.SubmitAsync(new LocalAccountCargoGoldCommand(1,true,100));}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(error,fault.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active&&ReferenceEquals(owner.UncertainCommit!.Cause,fault.Cause));Check.Equal(1,fault.Calls);
            Check.Equal(0L,owner.Snapshot.Get<LocalAccountSnapshot>()!.AccountCargoGold);
            await f.Reconnect(Guid.NewGuid());Check.Equal(after?100L:0L,f.Account.AccountCargoGold);Check.Equal(after?2999900L:3000000L,f.Assets.Gold);
        }
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task AccountCargoGoldTcp()
    {
        string folder=Path.Combine(Program.Work,"account-gold-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cargo_capacity=1;UPDATE local_entry_characters SET gold=3000000");
        await using(var f=await Fixture.Create(folder,path,commerce:new CashAccountCargoTests.Catalog(),items:new CashAccountCargoTests.NoPhysicalItems()))
        {
            using var socket=await f.Open();
            await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
            await Send(socket,143,Convert.FromHexString("002400000001"),11);await Until(socket,0,13);await Expected(socket,0,14,11);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);await Expected(socket,0,13,11);
            Check.Bytes(Convert.FromHexString("0C0100000000000000"),(await Expected(socket,0,13,11)).Body);
            // Selection also clears the native jade and compass containers.
            // Consume both before asserting the next command's ACK ordering.
            Check.Bytes([47,0,0],(await Expected(socket,0,13,11)).Body);
            Check.Bytes([48,0,0],(await Expected(socket,0,13,11)).Body);
            await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
            async Task Transferred(ushort opcode,ushort seq,byte[] amount,long gold,long bank,bool replay=false)
            {
                await Send(socket,opcode,amount,seq);
                var ack=await Expected(socket,1,opcode,seq);Check.Equal(5,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);Check.Bytes(replay?new byte[4]:amount,ack.Body.AsSpan(1).ToArray());
                var bag=await Expected(socket,0,13,seq);Check.Equal((byte)0,bag.Body[0]);
                var cargo=await Expected(socket,0,13,seq);Check.Equal((byte)12,cargo.Body[0]);Check.Equal(9,cargo.Body.Length);
                Check.Equal((uint)bank,BinaryPrimitives.ReadUInt32LittleEndian(cargo.Body.AsSpan(3)));
                var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(gold,saved.Gold);Check.Equal(bank,saved.AccountCargoGold);
                Check.Bytes(LocalAssetsModule.BagPacket(saved),bag.Body);
            }
            await Transferred(307,20,Convert.FromHexString("781B2300"),699208,2300792);
            await Transferred(307,20,Convert.FromHexString("781B2300"),699208,2300792,replay:true);
            await Transferred(308,21,Convert.FromHexString("E0930400"),999208,2000792);
            await Transferred(308,21,Convert.FromHexString("E0930400"),999208,2000792,replay:true);
            await Send(socket,308,Convert.FromHexString("FFFFFFFF"),22);Check.Bytes([0,10,0],(await Expected(socket,1,308,22)).Body);
            await Send(socket,307,[0,0],23);Check.Bytes([0,10,0],(await Expected(socket,1,307,23)).Body);
            Sql(path,"CREATE TRIGGER reject_gold_transfer BEFORE UPDATE ON local_entry_accounts FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rollback'");
            await Send(socket,307,[1,0,0,0],24);Check.Bytes([0,10,0],(await Expected(socket,1,307,24)).Body);
            Sql(path,"DROP TRIGGER reject_gold_transfer");var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(999208L,saved.Gold);Check.Equal(2000792L,saved.AccountCargoGold);
        }
        await using(var f=await Fixture.Create(folder,path,commerce:new CashAccountCargoTests.Catalog(),items:new CashAccountCargoTests.NoPhysicalItems()))
        {
            using var socket=await f.Open();await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
            await Send(socket,143,Convert.FromHexString("002400000001"),11);await Until(socket,0,13);await Expected(socket,0,14,11);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);await Expected(socket,0,13,11);
            var cargo=await Expected(socket,0,13,11);Check.Equal((byte)12,cargo.Body[0]);Check.Equal(2000792u,BinaryPrimitives.ReadUInt32LittleEndian(cargo.Body.AsSpan(3)));
            Check.Bytes([47,0,0],(await Expected(socket,0,13,11)).Body);
            Check.Bytes([48,0,0],(await Expected(socket,0,13,11)).Body);
        }
    }
}
