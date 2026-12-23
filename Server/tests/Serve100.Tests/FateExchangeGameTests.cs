using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class FateExchangeGameTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate exchange serial owner quota query exact replay and independent next-period purchase",SerialFlow);
        yield return("Fate exchange typed purchase proof rejects quota-only debit reward and receipt forgeries",Proofs);
        yield return("Fate exchange uncertain COMMIT retires owner and reloads actual quota material and grant",UncertainCommit);
        yield return("Fate exchange crossing a quota boundary before COMMIT rolls back every purchase fact",PeriodBoundary);
        yield return("Fate exchange account-info rejects mixed durable shared facts without publishing stale assets",SharedRefresh);
        yield return("Fate exchange count publishes oversized validated history and reuses it without saving or exposing receipts",ReceiptSnapshotQuery);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    private sealed class Catalog : ILocalFateExchangeCatalog
    {public LocalFateExchangeDefinition? Definition=>FateExchangeStorageTests.Definition();}
    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now=DateTimeOffset.Parse("2026-10-14T07:00:00+08:00");
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    internal sealed record Boot : SessionCommand;
    private sealed record BootOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {public string Status=>"ExchangeTestBoot";}
    private sealed class BootExecutor(MySqlStateStore store,ICommandExecutor? inner=null) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Boot)return await (inner??new FoundationExecutor()).ExecuteAsync(command,context,token);
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(context.SessionId,token)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){list.Commit();account=list.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,token)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,token);
            return new("ExchangeTestBoot",new BootOutcome([account,assets,new LocalChannelState(LocalChannelKind.Town,Ready:true),LocalDungeonState.Empty,LocalTownRecovery.Empty]));
        }
    }
    private sealed class NoItems:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>null;}
    internal static GameSession Session(MySqlStateStore store,Clock clock,ILocalAssetsStore? faults=null,ICommandExecutor? entry=null)
        =>new(8,new LocalFateExchangeExecutor(faults??store,new Catalog(),new BootExecutor(store,
            entry??new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),new NoItems(),new FoundationExecutor())),clock));
    private static LocalNpcBuyCommand Buy(ushort seq=10,uint product=490023506)=>new(seq,product,1,400001285,400000197);
    private static LocalAccountSnapshot Account(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()!;
    private static LocalAssetsSnapshot Assets(GameSession session)=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
    private static async Task<LocalCommerceOutcome> Expect(GameSession session,LocalNpcBuyCommand command,LocalCommerceStatus status)
    {var result=(LocalCommerceOutcome)(await session.SubmitAsync(command)).Outcome!;Check.True(result.Result==status,$"Expected {status}, got {result.Result}: {result.Reason}");return result;}
    private static async Task SerialFlow()
    {
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);var clock=new Clock();
        await using var session=Session(f.Store,clock);await session.SubmitAsync(new Boot());
        string before=JsonSerializer.Serialize(Account(session));
        var query=(LocalFateExchangeQueryOutcome)(await session.SubmitAsync(new LocalFateExchangeQueryCommand(400001285))).Outcome!;
        Check.Equal(LocalFateExchangeQueryStatus.Projected,query.Result);Check.Equal(7,query.Counts.Length);Check.True(query.Counts.All(row=>row.Purchased==0));
        Check.Equal(before,JsonSerializer.Serialize(Account(session)));
        Check.True(ReferenceEquals(Assets(session),query.StateChanges.OfType<LocalAssetsSnapshot>().Single()));
        long revision=Account(session).Selected!.Revision,shared=Account(session).AssetRevision;
        await Expect(session,Buy(),LocalCommerceStatus.Bought);Check.Equal(revision+1,Account(session).Selected!.Revision);Check.Equal(shared+1,Account(session).AssetRevision);
        Check.Equal(985U,Assets(session).Items.Single(row=>row.Location==45).Count);Check.Equal(1U,Assets(session).Items.Single(row=>row.Location==0).Count);
        var uid=Assets(session).Items.Single(row=>row.Location==0).InstanceId;before=JsonSerializer.Serialize(Account(session));
        await Expect(session,Buy(),LocalCommerceStatus.Replayed);Check.Equal(before,JsonSerializer.Serialize(Account(session)));
        await Expect(session,Buy(11),LocalCommerceStatus.Rejected);Check.Equal(before,JsonSerializer.Serialize(Account(session)));
        query=(LocalFateExchangeQueryOutcome)(await session.SubmitAsync(new LocalFateExchangeQueryCommand(uint.MaxValue))).Outcome!;
        Check.Equal(LocalFateExchangeQueryStatus.Rejected,query.Result);Check.Equal(before,JsonSerializer.Serialize(Account(session)));
        clock.Now=clock.Now.AddDays(1);await Expect(session,Buy(12),LocalCommerceStatus.Bought);
        Check.Equal(970U,Assets(session).Items.Single(row=>row.Location==45).Count);Check.Equal(2U,Assets(session).Items.Single(row=>row.Location==0).Count);
        Check.Equal(uid,Assets(session).Items.Single(row=>row.Location==0).InstanceId);Check.Equal(2L,Account(session).Exchange.Total);
        clock.Now=clock.Now.AddDays(-2);await Expect(session,Buy(13),LocalCommerceStatus.Rejected);
    }
    private static async Task Proofs()
    {
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);
        var planned=f.Plan(490023506,new Clock().Now);var purchase=planned.Exchange.Latest.Single();
        foreach(var forged in new[]{f.Assets with {Exchange=planned.Exchange,PendingExchange=planned.PendingExchange},
            planned with {PendingExchange=null},planned with {Gold=planned.Gold+1},
            planned with {Items=planned.Items.Where(row=>row.Location!=0).ToImmutableArray()},
            planned with {Exchange=planned.Exchange with {Latest=[purchase with {Receipt=purchase.Receipt with {Input="{}"}}]}}})
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,f.Account.Selected!,forged));
        Check.Equal(0L,f.Account.Exchange.Total);
        foreach(byte period in new byte[]{1,2})
        {
            var before=DateTimeOffset.Parse("2026-10-15T05:59:59+08:00");var after=before.AddSeconds(1);
            Check.True(LocalFateExchangeRules.Key(period,before)!=LocalFateExchangeRules.Key(period,after));
        }
    }
    private enum Fault { None,Before,After }
    private sealed class FaultStore(ILocalAssetsStore actual,Clock clock) : ILocalAssetsStore
    {
        public Fault Next;public bool CrossPeriod;public IOException Cause {get;}=new("Synthetic uncertain exchange COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
            if(CrossPeriod)clock.Now=clock.Now.AddDays(1);var fault=Next;Next=Fault.None;return new FaultWrite(write,fault,Cause);
        }
        private sealed class FaultWrite(IPreparedLocalAssetsWrite actual,Fault fault,IOException cause) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){if(fault==Fault.Before)throw cause;actual.Commit();if(fault==Fault.After)throw cause;}
            public void Dispose()=>actual.Dispose();
        }
    }
    private static async Task UncertainCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);var clock=new Clock();var store=new FaultStore(f.Store,clock){Next=fault};
            await using var session=Session(f.Store,clock,store);await session.SubmitAsync(new Boot());
            string before=JsonSerializer.Serialize(Account(session));Exception? observed=null;
            try{await session.SubmitAsync(Buy());}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(store.Cause,observed));await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!session.Snapshot.Active);Check.True(ReferenceEquals(observed,session.UncertainCommit!.Cause));Check.Equal(before,JsonSerializer.Serialize(Account(session)));
            await using var recovered=Session(f.Store,clock);await recovered.SubmitAsync(new Boot());bool committed=fault==Fault.After;
            Check.Equal(committed?1L:0L,Account(recovered).Exchange.Total);Check.Equal(committed?985U:1000U,Assets(recovered).Items.Single(row=>row.Location==45).Count);
            Check.Equal(committed?1:0,Assets(recovered).Items.Count(row=>row.Location==0));
            await Expect(recovered,Buy(),committed?LocalCommerceStatus.Rejected:LocalCommerceStatus.Bought);Check.Equal(1L,Account(recovered).Exchange.Total);
        }
    }
    private static async Task PeriodBoundary()
    {
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);var clock=new Clock();var store=new FaultStore(f.Store,clock){CrossPeriod=true};
        await using var session=Session(f.Store,clock,store);await session.SubmitAsync(new Boot());string before=JsonSerializer.Serialize(Account(session));
        await Expect(session,Buy(),LocalCommerceStatus.PersistenceFailure);Check.Equal(before,JsonSerializer.Serialize(Account(session)));
        var durable=await f.Store.ReadLocalEntryAsync(Account(session).OwnerGuid,Account(session).Epoch,default);Check.Equal(0L,durable.Exchange.Total);
        Check.Equal(1000U,(await f.Store.ReadAssetsAsync(durable,default)).Items.Single(row=>row.Location==45).Count);
        store.CrossPeriod=false;await Expect(session,Buy(),LocalCommerceStatus.Bought);Check.Equal(1L,Account(session).Exchange.Total);
    }
    private sealed class EmptyTemplates : ILocalCharacterTemplates
    {public LocalCharacterTemplate? Get(byte job)=>null;}
    private sealed class SharedReadStore(ILocalEntryStore actual) : ILocalEntryStore
    {
        public Func<LocalAccountSnapshot,LocalAccountSnapshot>? Alter;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>actual.InitializeLocalEntryAsync(token);
        public async Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {var current=await actual.ReadLocalEntryAsync(owner,epoch,token);return Alter is null?current:Alter(current);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>actual.PrepareLoginAsync(owner,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)
            =>actual.PrepareCreateAsync(expected,name,template,created,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool release,CancellationToken token)
            =>actual.PrepareSaveAsync(expected,next,release,token);
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>actual.ReleaseOwnerAsync(owner,token);
    }
    private static async Task SharedRefresh()
    {
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);var read=new SharedReadStore(f.Store);
        await using var session=Session(f.Store,new Clock(),entry:new LocalEntryExecutor(read,new EmptyTemplates()));
        await session.SubmitAsync(new Boot());await Expect(session,Buy(),LocalCommerceStatus.Bought);
        string account=JsonSerializer.Serialize(Account(session)),assets=JsonSerializer.Serialize(Assets(session));
        var okay=(LocalEntryOutcome)(await session.SubmitAsync(new LocalAccountInfoCommand())).Outcome!;
        Check.Equal(LocalEntryStatus.AccountInfo,okay.Status);Check.True(okay.StateChanges.IsEmpty);
        foreach(var alter in new Func<LocalAccountSnapshot,LocalAccountSnapshot>[]
            {current=>current with {Cera=current.Cera+1},current=>current with {AssetRevision=current.AssetRevision+1},
                current=>current with {Exchange=LocalFateExchangeState.Empty}})
        {
            read.Alter=alter;var rejected=(LocalEntryOutcome)(await session.SubmitAsync(new LocalAccountInfoCommand())).Outcome!;
            Check.Equal(LocalEntryStatus.LeaseLost,rejected.Status);Check.True(rejected.StateChanges.IsEmpty);
            Check.Equal(account,JsonSerializer.Serialize(Account(session)));Check.Equal(assets,JsonSerializer.Serialize(Assets(session)));
        }
    }
}
