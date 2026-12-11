using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class SpecialClock:TimeProvider
    {
        public DateTimeOffset Now=DateTimeOffset.Parse("2026-10-16T13:00:00Z");
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    private static LocalItemTemplate SpecialMaterial(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,
        9999999,0,1,ushort.MaxValue,new('D',64));
    private static Task SpecialCardInventoryFlagHistory()
    {
        var ordinary=SpecialMaterial(10313056);
        var legacy=JsonSerializer.Serialize(ordinary);
        Check.True(!legacy.Contains("\"AccountMaterialInventory\"",StringComparison.Ordinal));
        const string anchor="\"AccountCommonInventory\":false,";
        Check.True(legacy.Contains(anchor,StringComparison.Ordinal));
        var explicitFalse=legacy.Replace(anchor,anchor+"\"AccountMaterialInventory\":false,",StringComparison.Ordinal);
        var restored=JsonSerializer.Deserialize<LocalItemTemplate>(explicitFalse)!;
        Check.Equal(explicitFalse,JsonSerializer.Serialize(restored));
        Check.Equal(ordinary,restored);Check.Equal(ordinary.GetHashCode(),restored.GetHashCode());
        Check.Equal(legacy,JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalItemTemplate>(legacy)));
        var accountMaterial=ordinary with {AccountMaterialInventory=true};
        var explicitTrue=JsonSerializer.Serialize(accountMaterial);
        Check.True(explicitTrue.Contains("\"AccountMaterialInventory\":true",StringComparison.Ordinal));
        Check.Equal(accountMaterial,JsonSerializer.Deserialize<LocalItemTemplate>(explicitTrue));
        Check.True(ordinary!=accountMaterial);
        Check.Throws<JsonException>(()=>JsonSerializer.Deserialize<LocalItemTemplate>(explicitFalse.Replace("\"AccountMaterialInventory\":false","\"AccountMaterialInventory\":null",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private sealed class SpecialCards:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit {get;init;}=6;
        public uint Dungeon {get;init;}=LocalDungeonSpecialRewardRules.Ghent;
        public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits=>GhentDailyLimit==0?[]:
            Dungeon==LocalDungeonSpecialRewardRules.MemoryLand?[new(LocalDungeonSpecialRewardRules.Ghent,GhentDailyLimit),new(Dungeon,3)]:[new(Dungeon,GhentDailyLimit)];
        public int Calls;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
        {
            uint dungeon=run.Definition!.Id;bool memory=dungeon==LocalDungeonSpecialRewardRules.MemoryLand;
            LocalDungeonSpecialRewardPlan Bind(LocalDungeonSpecialRewardPlan plan)=>plan with {DungeonId=memory?dungeon:0};
            Calls++;long day=LocalProgressionRules.DayKey(now);byte used=LocalDungeonSpecialRewardRules.Used(assets,day,dungeon);
            byte limit=LocalDungeonSpecialRewardCredits.Limit(assets,day,memory?(byte)3:GhentDailyLimit,dungeon);
            if(used>=limit)return Bind(new(LocalDungeonSpecialRewardRules.PolicyFor(dungeon),new('E',64),day,limit,0,0,[]));
            var first=LocalGiftBoxRules.Grant(SpecialMaterial(memory?10313057U:10313056U),memory?10U:22U,now);
            var second=LocalGiftBoxRules.Grant(SpecialMaterial(memory?490023244U:490023243U),memory?11U:23U,now);
            return Bind(new(LocalDungeonSpecialRewardRules.PolicyFor(dungeon),new('E',64),day,limit,(byte)(used+1),memory?10313358U:10313357U,
                [new(first.Template,first.Count,first.Attributes,first.Raw119,[]),new(second.Template,second.Count,second.Attributes,second.Raw119,[])]));
        }
    }
    private static async Task StartSpecialRound(Fixture f,int round,CardRewards gold,SpecialCards special,SpecialClock clock)
    {
        var definition=f.Run.Definition! with {Id=special.Dungeon};
        if(special.Dungeon==LocalDungeonSpecialRewardRules.MemoryLand)definition=definition with {Difficulty=1,SelectableDifficulties=[1,2]};
        f.Settlement=null;f.Pending=LocalDungeonPendingConfirmationState.Empty;
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,special.Dungeon==LocalDungeonSpecialRewardRules.MemoryLand?184:183,
            [special.Dungeon],definition,(uint)round)
            {RunId=Guid.NewGuid(),ActorFirst=checked((ushort)(402+round*4)),Room=definition.Start,RewardLevel=1,
                StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        await Kill(f,f.Run.ActorFirst);await Kill(f,checked((ushort)(f.Run.ActorFirst+1)));
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation((ushort)(f.Run.ActorFirst+1),f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:gold,specialRewards:special,timeProvider:clock)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:gold,specialRewards:special,timeProvider:clock);
    }
    private static async Task GhentSpecialDaily()
    {
        await using var f=await Seed("ghent-special-daily");var clock=new SpecialClock();var special=new SpecialCards();var gold=new CardRewards(37);
        long day=LocalProgressionRules.DayKey(clock.Now);
        for(int round=0;round<7;round++)
        {
            await StartSpecialRound(f,round,gold,special,clock);
            var frozen=LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run));
            Check.Equal(round<6?(byte)(round+1):(byte)0,frozen.SpecialReward!.Ordinal);
            Check.Equal(round<6?2:0,frozen.SpecialReward.Items.Length);
            var before=f.Assets;Check.Equal((byte)Math.Min(round,6),LocalDungeonSpecialRewardRules.Used(before,day));
            var projected=await SpecialCount(f,special,clock);
            Check.Equal((byte)Math.Max(0,6-round),projected.Remaining);Check.Equal(day,projected.Day);
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock)).Result);
            Check.Equal(37L*(round+1),f.Assets.Gold);
            Check.Equal((byte)Math.Min(round+1,6),LocalDungeonSpecialRewardRules.Used(f.Assets,day));
            Check.Equal(22U*(uint)Math.Min(round+1,6),LocalItemRules.All(f.Assets).Where(item=>item.Template.TemplateId==10313056).Aggregate(0U,(count,item)=>count+item.Count));
            var free=f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)];
            if(round<6)
            {
                var counter=f.Assets.Receipts[LocalDungeonSpecialRewardRules.Key(day,(byte)(round+1))];
                Check.True(LocalItemRules.SameReceipt(free with {Key=counter.Key},counter));
                Check.Equal(2,free.Grants.Length);Check.True(free.Grants.All(grant=>grant.InstanceId!=Guid.Empty));
            }
            else Check.True(free.Grants.IsEmpty);
            string committed=JsonSerializer.Serialize(f.Assets.Receipts);long revision=f.Assets.Revision;
            await Execute(f,Free(true),rewards:gold,specialRewards:special,timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);Check.Equal(committed,JsonSerializer.Serialize(f.Assets.Receipts));
            await Execute(f,Play(),rewards:gold,specialRewards:special,timeProvider:clock);
            Check.Equal(round+1,special.Calls);
        }
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)6,LocalDungeonSpecialRewardRules.Used(f.Assets,day));Check.Equal(259L,f.Assets.Gold);
        Check.Equal(132U,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==10313056).Count);
        clock.Now=DateTimeOffset.Parse("2026-10-16T22:00:00Z");long tomorrow=LocalProgressionRules.DayKey(clock.Now);
        Check.Equal(day+1,tomorrow);Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(f.Assets,tomorrow));
        Check.Equal((byte)6,(await SpecialCount(f,special,clock)).Remaining);
        await StartSpecialRound(f,7,gold,special,clock);
        await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,tomorrow));
        Check.Equal((byte)6,LocalDungeonSpecialRewardRules.Used(f.Assets,day));
        Check.Equal(154U,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==10313056).Count);
        var broken=f.Assets with {Receipts=f.Assets.Receipts.Remove(LocalDungeonSpecialRewardRules.Key(day,2))};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(broken,day));
        broken=f.Assets with {Receipts=f.Assets.Receipts.Remove(LocalDungeonSettlementRules.FreeCardKey(f.Run))};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(broken,tomorrow));
    }
    private static async Task GhentSpecialFailures()
    {
        foreach(bool full in new[]{false,true})
        {
            await using var f=await Seed("ghent-special-failure-"+full);var clock=new SpecialClock();var special=new SpecialCards();var gold=new CardRewards(37);
            await StartSpecialRound(f,0,gold,special,clock);
            if(full)
            {
                int capacity=LocalItemRules.BagLastSlot(SpecialMaterial(70000),f.Assets)-121+1;
                var grants=Enumerable.Range(0,capacity).Select(index=>LocalGiftBoxRules.Grant(SpecialMaterial((uint)(70000+index)),1,clock.Now)).ToImmutableArray();
                await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new()));
            }
            else await Sql(f,"CREATE TRIGGER ghent_claim_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ghent claim rollback'");
            long revision=f.Assets.Revision;var previous=f.Assets;
            var failed=await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
            Check.Equal(full?LocalDungeonSettlementStatus.Rejected:LocalDungeonSettlementStatus.PersistenceFailure,failed.Result);
            Check.Equal(revision,f.Assets.Revision);Check.Equal(previous.Gold,f.Assets.Gold);
            Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
            long day=LocalProgressionRules.DayKey(clock.Now);Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(f.Assets,day));
            var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);
            Check.Equal(previous.Gold,assets.Gold);Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(assets,day));
            Check.True(LocalItemRules.All(assets).All(item=>item.Template.TemplateId is not (10313056 or 490023243)));
            if(!full)
            {
                await Sql(f,"DROP TRIGGER ghent_claim_rollback");
                Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock)).Result);
                Check.Equal(37L,f.Assets.Gold);Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(f.Assets,day));
                Check.Equal(1,special.Calls);
            }
        }
    }
    private static Task GhentSpecialWire()
    {
        Check.Bytes([1,2,225,245,5,6],LocalDungeonSpecialRewardPackets.GhentRemaining(6));
        Check.Bytes([1,2,225,245,5,0],LocalDungeonSpecialRewardPackets.GhentRemaining(0));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.GhentRemaining(33));
        Check.Bytes(Convert.FromHexString("000000001B000000B8F9CCD8BBCAB9ACB5D8CFC2B3C7BDB1C0F8BBB9CAA335B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(100000002,5));
        Check.Bytes(Convert.FromHexString("000000001B000000B8F9CCD8BBCAB9ACB5D8CFC2B3C7BDB1C0F8BBB9CAA330B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(100000002,0));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.RemainingMessage(100000002,33));
        byte[] actual=LocalDungeonSettlementPackets.ClearReward(0,0,0,100,37,50000,
            [new(10313056,22),new(490023243,23)]);
        Check.Equal(285,actual.Length);Check.Equal((byte)3,actual[159]);
        foreach(var row in new[]{(160,0U),(164,37U),(168,10313056U),(172,22U),(176,490023243U),(180,23U),(191,50000U)})
            Check.Equal(row.Item2,BinaryPrimitives.ReadUInt32LittleEndian(actual.AsSpan(row.Item1)));
        Check.Bytes(new byte[7],actual.AsSpan(184,7).ToArray());
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ClearReward(0,0,0,0,37,0,[new(0,1)]));
        return Task.CompletedTask;
    }

    private static Task GhentSpecialRecoveryTcp()=>SpecialRecoveryTcp(LocalDungeonSpecialRewardRules.Ghent);
    private static Task MemorySpecialRecoveryTcp()=>SpecialRecoveryTcp(MemoryDaily);
    private static async Task SpecialRecoveryTcp(uint dungeon)
    {
        var clock=new SpecialClock();var gold=new CardRewards(37);var special=new SpecialCards {Dungeon=dungeon};
        bool memory=dungeon==MemoryDaily;uint material=memory?10313057U:10313056U,golden=memory?490023244U:490023243U;
        uint quantity=memory?10U:22U,goldenQuantity=memory?11U:23U;
        await using var unknown=await Seed("ghent-special-unknown");await StartSpecialRound(unknown,0,gold,special,clock);
        var cause=new IOException("Synthetic special-card result lost after actual COMMIT");
        var executor=new LocalDungeonSettlementExecutor(unknown.Store,new UnknownStore(unknown.Store,cause),
            new FoundationExecutor(),gold,null,special,clock);
        var effect=await executor.ExecuteAsync(Free(),unknown.Context,default);Check.True(effect.Prepared is not null);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown special claim COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.Equal(0L,unknown.Assets.Gold);Check.True(!unknown.Settlement!.EmptyCardRevealed);
        var cold=await unknown.ColdStoreAsync();
        unknown.Account=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        unknown.Assets=await cold.ReadAssetsAsync(unknown.Account,default);
        long revision=unknown.Assets.Revision;
        Check.Equal(37L,unknown.Assets.Gold);Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(unknown.Assets,LocalProgressionRules.DayKey(clock.Now),dungeon));
        await Execute(unknown,Free(),rewards:gold,specialRewards:special,timeProvider:clock);
        Check.Equal(revision,unknown.Assets.Revision);Check.Equal(2,LocalItemRules.All(unknown.Assets).Length);

        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("ghent-special-tcp",owner:owner.Id,token:deadline.Token);
        await StartSpecialRound(f,0,gold,special,clock);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(
            LocalDungeonSpecialRewardsModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes())),false),
            new MemorySink(),NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSpecialRewardCountExecutor(f.Store,special,
                new LocalDungeonSettlementExecutor(f.Store,f.Store,
                    new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),gold,null,special,clock),clock);
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
            ushort seq=1;
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,34,seq);await LocalEntryTests.ReadExpected(client,0,37,seq);
            var result=(await LocalEntryTests.ReadExpected(client,0,35,seq)).Body;
            Check.Equal(285,result.Length);Check.Equal((byte)3,result[159]);
            foreach(var row in new[]{(164,37U),(168,material),(172,quantity),(176,golden),(180,goldenQuantity)})
                Check.Equal(row.Item2,BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(row.Item1)));
            await LocalEntryTests.ReadExpected(client,0,36,seq);seq++;
            // A rolled-back claim must emit only its complete failure. The next
            // result replay is an ordered barrier proving no count text was queued.
            await Sql(f,"CREATE TRIGGER special_notice_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='notice failure'");
            await LocalEntryTests.Send(client,71,[0,0],seq);
            byte[] failure=new byte[35];
            for(int i=0;i<8;i++){failure[3+i*4]=255;failure[4+i*4]=255;}
            Check.Bytes(failure,(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);seq++;
            Check.Equal(0L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            Check.True(!owner.Snapshot.Get<LocalDungeonSettlementState>()!.EmptyCardRevealed);
            await Sql(f,"DROP TRIGGER special_notice_failure");
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,34,seq);await LocalEntryTests.ReadExpected(client,0,37,seq);
            Check.Bytes(result,(await LocalEntryTests.ReadExpected(client,0,35,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,36,seq);seq++;
            for(int attempt=0;attempt<2;attempt++)
            {
                await LocalEntryTests.Send(client,71,attempt==0?[0,0]:[0],seq);
                Check.Bytes(EmptyCardVector(true,false),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                var update=new byte[462];update[1]=3;BinaryPrimitives.WriteUInt32LittleEndian(update.AsSpan(9),37);
                SpecialRow(121,material,quantity).CopyTo(update,156);SpecialRow(122,golden,goldenQuantity).CopyTo(update,309);
                Check.Bytes(update,(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);
                var bag=new byte[617];bag[3]=4;BinaryPrimitives.WriteUInt32LittleEndian(bag.AsSpan(11),37);
                bag[158]=1;BinaryPrimitives.WriteUInt32LittleEndian(bag.AsSpan(160),1);
                SpecialRow(121,material,quantity).CopyTo(bag,311);SpecialRow(122,golden,goldenQuantity).CopyTo(bag,464);
                Check.Bytes(bag,(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body);
                Check.Bytes(memory?Convert.FromHexString("0202E1F50506B1E1F50502"):[1,2,225,245,5,5],(await LocalEntryTests.ReadExpected(client,0,1734,seq)).Body);
                if(attempt==0)
                    Check.Bytes(Convert.FromHexString(memory
                        ?"000000001B000000BCC7D2E4D6AEB5D8B5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"
                        :"000000001B000000B8F9CCD8BBCAB9ACB5D8CFC2B3C7BDB1C0F8BBB9CAA335B4CEA1A300000000"),
                        (await LocalEntryTests.ReadExpected(client,0,12,seq)).Body);
                seq++;
                var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.Equal(37L,assets.Gold);Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(assets,LocalProgressionRules.DayKey(clock.Now),dungeon));
                if(attempt==0)
                {
                    revision=assets.Revision;
                    await Sql(f,"CREATE TRIGGER ghent_tcp_readonly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='special replay wrote'");
                }
                else Check.Equal(revision,assets.Revision);
            }
            await LocalEntryTests.Send(client,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);
            var saved=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
            var durable=await f.Store.ReadAssetsAsync(saved,deadline.Token);
            Check.Equal(revision,durable.Revision);Check.Equal(37L,durable.Gold);
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(durable,LocalProgressionRules.DayKey(clock.Now),dungeon));
        }
        finally
        {
            int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();
            Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
            foreach(int port in new[]{channel,game}.Where(port=>port>0))
            {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            await f.CheckStoppedServerStorageAsync();
        }
        static byte[] SpecialRow(ushort slot,uint template,uint quantity)
        {
            var row=new byte[119];BinaryPrimitives.WriteUInt16LittleEndian(row,slot);
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),template);BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),quantity);return row;
        }
    }

    private static async Task<LocalDungeonSpecialRewardCountOutcome> SpecialCount(Fixture f,SpecialCards catalog,SpecialClock clock)
    {
        var effect=await new LocalDungeonSpecialRewardCountExecutor(f.Store,catalog,new FoundationExecutor(),clock)
            .ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),f.Context,default);
        Check.True(effect.Prepared is null);Check.True(effect.Outcome!.StateChanges.All(state=>state is LocalAssetsSnapshot));
        return (LocalDungeonSpecialRewardCountOutcome)effect.Outcome;
    }

    private static async Task GhentSpecialCountReadOnly()
    {
        await using var f=await Seed("ghent-special-count-readonly");var clock=new SpecialClock();var catalog=new SpecialCards();
        long revision=f.Assets.Revision;string before=JsonSerializer.Serialize(f.Assets);
        await Sql(f,"CREATE TRIGGER ghent_count_readonly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='count projection wrote'");
        for(int attempt=0;attempt<2;attempt++)
        {
            var count=await SpecialCount(f,catalog,clock);
            Check.Equal((byte)0,count.Used);Check.Equal((byte)6,count.Remaining);
        }
        var cold=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(revision,cold.Revision);Check.Equal(before,JsonSerializer.Serialize(cold));
        var unavailable=await SpecialCount(f,new SpecialCards {GhentDailyLimit=0},clock);
        Check.Equal((byte)0,unavailable.Limit);Check.Equal((byte)0,unavailable.Remaining);
        var context=f.Context with {SessionId=Guid.NewGuid()};bool rejected=false;
        try { await new LocalDungeonSpecialRewardCountExecutor(f.Store,catalog,new FoundationExecutor(),clock)
            .ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),context,default); }
        catch(LocalEntryLeaseException){rejected=true;}
        Check.True(rejected);
        using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){takeover.Commit();}
        rejected=false;
        try{await SpecialCount(f,catalog,clock);}catch(LocalEntryLeaseException){rejected=true;}
        Check.True(rejected);
    }
}
