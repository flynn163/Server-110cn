using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private static async Task FinishFeedbackTcp()
    {
        foreach(var (exitOption,difficulty,presentation) in new (byte,byte,byte)[]{(0,0,0),(0,1,3),(0,0,6),(1,0,0),(2,0,0)})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var store=new SqliteStateStore(Path.Combine(Program.Work,"wisdom-finish-"+Guid.NewGuid().ToString("N")+".db"));
            await store.InitializeLocalEntryAsync(deadline.Token);
            var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},new(109010702,5,0){HellPhase=8}]);
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
                {Rooms=[room],EntryTicketCount=18,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),DisableClearReward=true,
                    Difficulty=difficulty,SelectableDifficulties=[0,1],WisdomPasses=[new(490014522,1)],WisdomReward=presentation switch
                    {
                        3=>PolicyReward(CurrentEquipmentPolicy,10000,2,true),
                        6=>PolicyReward(CurrentEquipmentPolicy,0,3,true),
                        _=>new(LocalWisdomRules.Policy,new('D',64),999999,0,null)
                    }};
            await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"FINISHCHECK"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(2,Pass:true),
                new LocalDungeonSelectCommand(0),new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0){Difficulty=difficulty},new LocalDungeonLoadedCommand()})
                await owner.SubmitAsync(command,deadline.Token);
            ushort character=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            ushort first=LocalDungeonNavigation.ActorBase(owner.Snapshot.Get<LocalDungeonState>()!);
            // Fixture commits ordinary phase and boss facts; terminal C39 and
            // result/exit projection below travel through the real TCP routes.
            for(int i=0;i<2;i++)
            {
                var body=DeathBody((ushort)(first+i),character);
                var death=await owner.SubmitAsync(new LocalDungeonDeathCommand((uint)(first+i),character,body.ToImmutableArray()),deadline.Token);
                Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)death.Outcome!).Result);
            }
            using var entry=new LocalEntryModule(store,[1],()=>0);
            var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),new LocalGameplayRulesTests.QuestCatalog([]))));
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await server.StartAsync(deadline.Token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await LocalEntryTests.Send(socket,39,DeathBody((ushort)(first+2),ushort.MaxValue),10);
            await LocalEntryTests.ReadExpected(socket,0,38,10);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,10)).Body);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.True(run.DungeonCleared);
            if(presentation!=0)
            {
                var drop=run.GroundDrops.Values.Single();
                Check.Equal(definition.WisdomReward!.Reward!.Template!.TemplateId,drop.Reward.Template!.TemplateId);
                var pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,drop.ObjectKey);
                var collected=await owner.SubmitAsync(new LocalDungeonPickupCommand(drop.ObjectKey,pickup.ToImmutableArray()),deadline.Token);
                Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)collected.Outcome!).Result);
            }
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var before=await store.ReadAssetsAsync(account,deadline.Token);
            Check.True(!LocalItemRules.All(before).Any(item=>item.Template.TemplateId==LocalWisdomRules.Ticket));
            Check.Equal(1u,LocalItemRules.All(before).Single(item=>item.Template.TemplateId==490014522).Count);
            var noTickets=LocalItemRules.WithItems(before,[]);
            Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable,
                LocalDungeonSettlementRules.Rechallenge(account.Selected!,noTickets,definition,DateTimeOffset.UtcNow)!.Value);
            var exhausted=account.Selected! with {Gameplay=account.Selected.Gameplay with
                {Progression=account.Selected.Gameplay.Progression with {Fatigue=0}}};
            Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable,
                LocalDungeonSettlementRules.Rechallenge(exhausted,before,definition,DateTimeOffset.UtcNow)!.Value);
            var play=new byte[42];play[10]=42;
            await LocalEntryTests.Send(socket,46,play,11);
            var result=await LocalEntryTests.ReadExpected(socket,0,34,11);
            Check.Equal(16,result.Body.Length);Check.Equal((byte)42,result.Body[6]);
            Check.Equal(character,BinaryPrimitives.ReadUInt16LittleEndian(result.Body.AsSpan(9)));
            Check.Equal(run.ClearElapsedMilliseconds,BinaryPrimitives.ReadUInt32LittleEndian(result.Body.AsSpan(1)));
            var growth=await LocalEntryTests.ReadExpected(socket,0,37,11);
            Check.Equal(account.Selected!.Gameplay.Progression.Experience,BinaryPrimitives.ReadUInt64LittleEndian(growth.Body.AsSpan(1)));
            var noCards=new byte[261];noCards[139]=1;noCards[195]=1;
            Check.Bytes(noCards,(await LocalEntryTests.ReadExpected(socket,0,35,11)).Body);
            await LocalEntryTests.ReadExpected(socket,0,36,11);
            Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,11)).Body);
            await LocalEntryTests.Send(socket,46,play,12);
            await LocalEntryTests.Send(socket,120,[],13);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,13)).Body);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
            Check.Equal(account.Selected.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(await store.ReadAssetsAsync(account,deadline.Token)));
            Check.True(!before.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
            await LocalEntryTests.Send(socket,69,[],14);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,69,14)).Body);
            await LocalEntryTests.Send(socket,70,[],15);Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,15)).Body.Length);
            Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,15)).Body);
            foreach(ushort sequence in new ushort[]{18,19})
            {
                await LocalEntryTests.Send(socket,1426,[],sequence);
                Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,sequence)).Body);
            }
            Check.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(await store.ReadAssetsAsync(account,deadline.Token)));
            await LocalEntryTests.Send(socket,72,new byte[]{2,exitOption,1},16);
            Check.Bytes(new byte[]{1,2,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,16)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{1,exitOption,1},17);
            if(exitOption==0)await LocalEntryTests.ReadExpected(socket,0,36,17);
            Check.Bytes(new byte[]{1,1,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,17)).Body);
            await LocalEntryTests.ReadExpected(socket,0,23,17);await LocalEntryTests.ReadExpected(socket,0,24,17);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            var returnedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var returnedAssets=await store.ReadAssetsAsync(returnedAccount,deadline.Token);
            // A no-card exit retains its committed exit choice, not ResultSent.
            // Queued window callbacks must retire without ACK69/70 or another
            // reward before the next native C15/C16 (or the town's real C35).
            Check.True(!owner.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
            await LocalEntryTests.Send(socket,70,[],20);await LocalEntryTests.Send(socket,69,[],21);
            await LocalEntryTests.Send(socket,120,[],22);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,22)).Body);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            Check.True(ReferenceEquals(returnedAccount,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal(JsonSerializer.Serialize(returnedAssets),JsonSerializer.Serialize(await store.ReadAssetsAsync(returnedAccount,deadline.Token)));
            if(exitOption==0)
            {
                await LocalEntryTests.Send(socket,15,Convert.FromHexString("97E1F505"),23);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,23)).Body);
                foreach(ushort op in new ushort[]{36,5,2086,27})await LocalEntryTests.ReadExpected(socket,0,op,23);
                // Adventure/3 is a captured Wisdom retry. The other vectors use
                // the same sender with the normal and mythic presentation values.
                byte[] retry=Convert.FromHexString(presentation switch
                {
                    3=>"97E1F5050100000003FFFF00000000000000000000",
                    6=>"97E1F5050000000006FFFF00000000000000000000",
                    _=>"97E1F5050000000100FFFF00000000000000000000"
                });
                await LocalEntryTests.Send(socket,16,retry,24);
                Check.Bytes([1,3,(byte)character,(byte)(character>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,24)).Body);
                foreach(ushort op in new ushort[]{13,5,2,2,28,1774,29,36,2,120})await LocalEntryTests.ReadExpected(socket,0,op,24);
                await LocalEntryTests.Send(socket,16,retry,25);
                Check.Bytes([1,3,(byte)character,(byte)(character>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,25)).Body);
                await LocalEntryTests.Send(socket,37,new byte[8],26);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,26)).Body);
                var nextRun=owner.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(LocalDungeonPhase.Ready,nextRun.Phase);Check.True(run.RunId!=nextRun.RunId);
                Check.Equal((ushort)(returnedAccount.Selected!.Gameplay.Progression.Fatigue-8),
                    owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
                var after=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
                Check.Equal(2,after.Receipts.Keys.Count(key=>key.StartsWith("wisdom-entry:")));
                Check.True(!LocalItemRules.All(after).Any(item=>item.Template.TemplateId is LocalWisdomRules.Ticket or 490014522));
            }
        }
        static byte[] DeathBody(ushort actor,ushort owner)
        {var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);return body;}
    }

    private static Task AdmissionFeedbackTcp()=>AdmissionFeedbackTcp(false);
    private static async Task OrdinaryDeathStatistics()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var store=new SqliteStateStore(Path.Combine(Program.Work,"wisdom-statistics-"+Guid.NewGuid().ToString("N")+".db"));
        await store.InitializeLocalEntryAsync(deadline.Token);
        var room=new LocalDungeonRoom(0,0,100000222,[new(109010636,135,0),new(109010633,135,3){HellPhase=3}]);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
        {
            Rooms=[room],SelectableDifficulties=[0,1],EntryTicketCount=18,EntryFatigueCost=8,
            ResourceHash=new('A',64),DisableClearReward=true,
            WisdomReward=new(LocalWisdomRules.BoostedPolicy,new('D',64),999999,0,null){PillarRewards=true}
        };
        await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"STATCHECK"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(18),
            new LocalDungeonSelectCommand(0),new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0),new LocalDungeonLoadedCommand()})
        {
            var result=await owner.SubmitAsync(command,deadline.Token);
            if(result.Outcome is LocalDungeonOutcome dungeon)
                Check.True(dungeon.Result!=LocalDungeonStatus.Rejected,dungeon.Reason??"Wisdom fixture admission rejected");
        }
        var run=owner.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run),character=run.CharacterId;
        byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character);body[30]=1;
        async Task<LocalDungeonCombatOutcome> Report(uint target,ushort reportedOwner,byte[] bytes)
            =>(LocalDungeonCombatOutcome)(await owner.SubmitAsync(new LocalDungeonDeathCommand(target,reportedOwner,bytes.ToImmutableArray()),deadline.Token)).Outcome!;
        var first=await Report(actor,character,body);Check.Equal(LocalDungeonCombatStatus.Accepted,first.Result);
        var snapshot=owner.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>()!;var saved=await store.ReadAssetsAsync(account,deadline.Token);
        string receipts=JsonSerializer.Serialize(saved.Receipts);var firstRun=snapshot.Get<LocalDungeonState>()!;
        foreach(byte value in new byte[]{1,2})
        {
            body[14]=value;body[18]=value;body[53]=value;body[84]=value;
            var replay=await Report(actor,character,body);
            Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.True(!replay.Apply&&replay.StateChanges.IsEmpty&&replay.Drops.IsEmpty);
            Check.Equal(0U,replay.ExperienceAward);Check.Equal(firstRun,owner.Snapshot.Get<LocalDungeonState>());
            Check.Equal(account,owner.Snapshot.Get<LocalAccountSnapshot>());
        }
        byte[] wrong=body.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(wrong.AsSpan(4),(ushort)(character+1));
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(actor,(ushort)(character+1),wrong)).Result);
        BinaryPrimitives.WriteUInt32LittleEndian(wrong,399);BinaryPrimitives.WriteUInt16LittleEndian(wrong.AsSpan(4),character);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(399,character,wrong)).Result);
        var cold=await store.ReadAssetsAsync(account,deadline.Token);Check.Equal(saved.Revision,cold.Revision);
        Check.Equal(receipts,JsonSerializer.Serialize(cold.Receipts));Check.Equal(saved.Gold,cold.Gold);
        // A pillar boss still requires an exact body replay even after death.
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)(actor+1));
        Check.Equal(LocalDungeonCombatStatus.Accepted,(await Report((uint)(actor+1),character,body)).Result);
        var bossSnapshot=owner.Snapshot;body[18]++;
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report((uint)(actor+1),character,body)).Result);
        Check.Equal(bossSnapshot.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>());
        Check.Equal(bossSnapshot.Get<LocalDungeonState>(),owner.Snapshot.Get<LocalDungeonState>());
    }

    private sealed record ActivateWisdomBuff : SessionCommand;
    private static Task WisdomBuffEntry()=>WisdomBuffEntry(LocalWisdomRules.Gate);
    private static async Task WisdomBuffEntry(int gate)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var store=new SqliteStateStore(Path.Combine(Program.Work,"wisdom-buff-"+Guid.NewGuid().ToString("N")+".db"));
        await store.InitializeLocalEntryAsync(deadline.Token);
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1}]);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
        {
            Rooms=[room],SelectableDifficulties=[0,1],EntryTicketCount=18,EntryFatigueCost=8,
            ResourceHash=new('A',64),DisableClearReward=true,
            WisdomReward=new(LocalWisdomRules.PotionPolicy,new('D',64),999999,0,null){PillarRewards=true}
        };
        await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false,gate));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"BUFFCHECK"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new ActivateWisdomBuff(),
            new LocalDungeonSelectCommand(0)})
            await owner.SubmitAsync(command,deadline.Token);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(account.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var enter=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(enter,deadline.Token)).Outcome!).Result);
        Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        await owner.SubmitAsync(new FundEntry(18),deadline.Token);
        var prepared=await owner.SubmitAsync(enter,deadline.Token);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)prepared.Outcome!).Result);
        account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var run=owner.Snapshot.Get<LocalDungeonState>()!;
        var assets=await store.ReadAssetsAsync(account,deadline.Token);
        Check.Equal((byte)4,LocalWisdomBuffPotionRules.Remaining(account.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        Check.True(!LocalItemRules.All(assets).Any(row=>row.Template.TemplateId==LocalWisdomRules.Ticket));
        var input=JsonSerializer.Deserialize<LocalWisdomEntryInput>(assets.Receipts[LocalWisdomRules.EntryKey(run.RunId)].Input)!;
        Check.Equal((byte)5,input.Potion!.Before);Check.Equal((byte)4,input.Potion.After);
        LocalWisdomRules.RequireEntry(assets,run);
        var revision=account.Selected.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,((LocalDungeonOutcome)(await owner.SubmitAsync(enter,deadline.Token)).Outcome!).Result);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        var cold=await store.ReadLocalEntryAsync(owner.Id,account.Epoch,deadline.Token);
        Check.Equal((byte)4,LocalWisdomBuffPotionRules.Remaining(cold.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }
    private static async Task AdmissionFeedbackTcp(bool limited,int gate=LocalWisdomRules.Gate)
    {
        foreach(byte difficulty in new byte[]{0,1})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var store=new SqliteStateStore(Path.Combine(Program.Work,"wisdom-admission-"+Guid.NewGuid().ToString("N")+".db"));
            await store.InitializeLocalEntryAsync(deadline.Token);
            var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1}]);
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
                {Rooms=[room],Difficulty=difficulty,SelectableDifficulties=[0,1],EntryTicketCount=18,EntryFatigueCost=8,
                    RoomFatigueCost=0,ResourceHash=new('A',64),DisableClearReward=true,
                    WisdomMaterials=limited?[new(10312874,new('C',64)),new(490018956,new('C',64)),new(490705624,new('C',64))]:default,
                    WisdomReward=new(CurrentEquipmentPolicy,new('D',64),999999,0,null){PillarRewards=true}};
            await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false,gate));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"ENTRYCHECK"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})
                await owner.SubmitAsync(command,deadline.Token);
            using var entry=new LocalEntryModule(store,[1],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(entry.Routes(),false),
                new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await server.StartAsync(deadline.Token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            if(gate==LocalWisdomRules.Client110Gate)
            {
                // Exercise a direct open and repeated selection for both normal and weekly
                // Storm's Wrath without stones. The next reply must follow without N488.
                var beforeStorm=await Facts();
                var storm=new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(storm,difficulty==0?100003295u:100003221u);
                await LocalEntryTests.Send(socket,15,storm,8);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,8)).Body);
                foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,8);
                await LocalEntryTests.Send(socket,15,storm,9);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,9)).Body);
                Check.Equal(beforeStorm,await Facts());
            }
            await LocalEntryTests.Send(socket,15,new byte[4],10);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
            foreach(ushort op in new ushort[]{36,5})await LocalEntryTests.ReadExpected(socket,0,op,10);
            if(gate==LocalWatcherRules.Gate)
                Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,2086,10)).Body);
            await LocalEntryTests.ReadExpected(socket,0,27,10);
            byte[] body=Convert.FromHexString(difficulty==0?"97E1F5050000000100FFFF00000000000000000000":"97E1F5050100000100FFFF00000000000000000000");
            // Independent text/length expectation; do not reuse the notice builder.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var message=System.Text.Encoding.GetEncoding(936).GetBytes("时间引导石不足，进入智慧的引导需要18个，请补足材料或使用有效通行证。");
            var expected=new byte[5+message.Length];BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),(uint)message.Length);message.CopyTo(expected,5);
            // Target zero opens the shared airship list without a Wisdom warning.
            if(gate==LocalWisdomRules.Gate)
                Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,10)).Body);
            var beforeTarget=await Facts();var target=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(target,LocalWisdomRules.Dungeon);
            await LocalEntryTests.Send(socket,15,target,20);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,20)).Body);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,20)).Body);
            Check.Equal(beforeTarget,await Facts());
            var malformed=body.ToArray();malformed[7]=2;
            await LocalEntryTests.Send(socket,16,malformed,22);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,22)).Body);
            await LocalEntryTests.Send(socket,120,[],23);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,23)).Body);
            Check.Equal(beforeTarget,await Facts());
            foreach(ushort sequence in new ushort[]{11,12,13})
            {
                if(sequence==12)await owner.SubmitAsync(new FundEntry(17,limited),deadline.Token);
                var before=await Facts();
                await LocalEntryTests.Send(socket,16,body,sequence);
                Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
                Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,488,sequence)).Body);
                Check.Equal(before,await Facts());Check.Equal(LocalDungeonPhase.Selecting,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
            await owner.SubmitAsync(new FundEntry(18,limited),deadline.Token);var funded=await Facts();
            await LocalEntryTests.Send(socket,15,new byte[4],18);
            await LocalEntryTests.ReadExpected(socket,1,15,18);
            foreach(ushort op in new ushort[]{36,5})await LocalEntryTests.ReadExpected(socket,0,op,18);
            if(gate==LocalWatcherRules.Gate)
                Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,2086,18)).Body);
            await LocalEntryTests.ReadExpected(socket,0,27,18);
            await LocalEntryTests.Send(socket,15,target,21);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,21)).Body);
            await LocalEntryTests.Send(socket,120,[],19);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,19)).Body);Check.Equal(funded,await Facts());
            ushort actor=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            await LocalEntryTests.Send(socket,16,body,14);
            Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,14)).Body);
            foreach(ushort op in new ushort[]{13,5,2,2,28,1774,29,36,2,120})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,op,14);
                if(op==28){Check.Equal(difficulty,packet.Body[4]);Check.Equal((byte)0,packet.Body[12]);}
                if(op==1774)Check.Bytes([0,0],packet.Body);
            }
            var admitted=await Facts();Check.Equal(funded.Stones-18,admitted.Stones);
            Check.Equal((ushort)(funded.Fatigue-8),admitted.Fatigue);Check.Equal(funded.Receipts+1,admitted.Receipts);
            await LocalEntryTests.Send(socket,16,body,15);
            Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,15)).Body);
            Check.Equal(admitted,await Facts());
            await LocalEntryTests.Send(socket,37,new byte[8],16);
            foreach(var (cls,op) in new (byte,ushort)[]{(1,37),(0,37),(0,30),(0,120),(0,36),(0,3)})
                await LocalEntryTests.ReadExpected(socket,cls,op,16);
            await LocalEntryTests.Send(socket,120,[],17);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,17)).Body);
            Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            async Task<(long Revision,ushort Fatigue,uint Stones,int Receipts)> Facts()
            {
                var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var cold=await store.ReadLocalEntryAsync(owner.Id,current.Epoch,deadline.Token);
                var assets=await store.ReadAssetsAsync(cold,deadline.Token);
                return(cold.Selected!.Revision,cold.Selected.Gameplay.Progression.Fatigue,
                    checked((uint)LocalItemRules.All(assets).Where(item=>item.Template.TemplateId is LocalWisdomRules.Ticket or 490018956 or 490705624).Sum(item=>(long)item.Count)),
                    assets.Receipts.Keys.Count(key=>key.StartsWith("wisdom-entry:",StringComparison.Ordinal)));
            }
        }
    }

    private sealed record FundEntry(uint Count=36,bool Limited=false,bool Pass=false) : SessionCommand;
    private sealed record EntryFunded(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status=>"EntryFunded";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class EntryFunding(IPreparedLocalAssetsWrite write) : IPreparedCommandEffect
    {
        public CommandEffect Success=>new("Fixture",new EntryFunded(write.ProposedAccount,write.ProposedAssets));
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
    private sealed class EntryTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>new LocalEntryTests.SyntheticTemplates().Get(job) is {} template
            ?template with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)}:null;
    }
    private sealed class EntryExecutor(ILocalEntryStore entryStore,ILocalAssetsStore store,LocalDungeonDefinition definition,bool gm,bool unavailable,int gate=LocalWisdomRules.Gate) : ICommandExecutor
    {
        public EntryExecutor(SqliteStateStore store,LocalDungeonDefinition definition,bool gm,bool unavailable,int gate=LocalWisdomRules.Gate)
            :this(store,store,definition,gm,unavailable,gate){}
        private readonly ICommandExecutor inner=new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),_=>null,new LocalGmPolicy(["local"]),new LocalDungeonSettlementExecutor(entryStore,store,new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new WisdomExperience(),new LocalRevivalExecutor(store,new LocalDungeonExecutor(entryStore,new WisdomTowns(gate),unavailable?new UnavailableWisdomDungeon():new WisdomDungeon(definition,gate),
            new LocalAssetsExecutor(store,new LocalEntryExecutor(entryStore,new EntryTemplates(),new WisdomTowns(gate))),store,clientDelegatedCombat:true)),true,new EntryPillarDrops())));
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            // Independent authorized-GM fixture: production authorization remains
            // in its existing GM owner; the native C39 bytes are not a GM grant.
            if(gm&&command is LocalDungeonDeathCommand report&&report.ReportedOwnerKey!=ushort.MaxValue&&context.Snapshot.Get<LocalDungeonState>() is {Room:{} room} run
                &&!run.DeadActors.Contains(checked((ushort)report.ActorKey))
                &&room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.HellPhase is 3 or 8&&report.ActorKey==checked((uint)(LocalDungeonNavigation.ActorBase(run)+row.i))))
                command=new LocalGmKillActorCommand(run.RunId,checked((ushort)report.ActorKey));
            if(command is LocalDungeonPickupCommand or LocalDungeonPickupBatchCommand)return await new LocalDungeonPickupExecutor(store,inner).ExecuteAsync(command,context,token);
            if(command is ActivateWisdomBuff)
            {
                var current=context.Snapshot.Get<LocalAccountSnapshot>()!;var currentAssets=await store.ReadAssetsAsync(current,token);
                var character=LocalWisdomBuffPotionRules.Activate(current.Selected!,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                return new("Fixture",Prepared:new EntryFunding(await store.PrepareGameplayChangeAsync(current,currentAssets,character,currentAssets,token)));
            }
            if(command is not FundEntry fund)return await inner.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=await store.ReadAssetsAsync(account,token);
            var stone=new LocalItemTemplate(fund.Pass?490014522:fund.Limited?490705624:LocalWisdomRules.Ticket,LocalItemKind.Stackable,
                fund.Pass?(ushort)65:(ushort)121,fund.Pass?(ushort)120:(ushort)176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
            var plan=LocalAssetMutations.PlanChange(account,assets,[],[new(stone,fund.Count,new(0,0))],new());
            return new("Fixture",Prepared:new EntryFunding(await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,plan,token)));
        }
    }
    private sealed class UnavailableWisdomDungeon:ILocalDungeonCatalog
    {
        // Retain an independently synthesized stale selector permission. The
        // production resource catalog additionally hides the unavailable map.
        public ImmutableArray<uint> Available(int gate,byte level)=>[LocalWisdomRules.Dungeon];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>throw new InvalidDataException(LocalWisdomRules.RewardsUnavailable);
    }
    private sealed class EntryPillarDrops:ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>monster.HellPhase==0?[new(1)]:LocalWisdomRules.PhaseRewards(run.Definition!.WisdomReward!,run.Definition.Difficulty,monster.HellPhase);
    }
    private static Task NativeEntryOptionsTcp()=>NativeEntryOptionsTcp(false);
    private static async Task NativeEntryOptionsTcp(bool unavailable,bool representative=false,bool mysql=false)
    {
        foreach(bool gm in unavailable||mysql?new[]{false}:new[]{false,true})
        foreach(byte difficulty in representative?new byte[]{1}:new byte[]{0,1})
        foreach(byte exitOption in unavailable||representative?new byte[]{2}:new byte[]{0,1,2})
        {
            string folder=Path.Combine(Program.Work,"wisdom-native-entry-"+difficulty+"-"+gm+"-"+unavailable+"-"+exitOption);Directory.CreateDirectory(folder);
            await using var database=mysql?await MySqlTestDatabase.CreateAsync():null;
            await using var lease=database is null?null:await MySqlLocalEntryTests.Activate(database);
            ILocalEntryStore store=lease is null?new SqliteStateStore(Path.Combine(folder,"isolated.db")):new MySqlStateStore(lease);
            await store.InitializeLocalEntryAsync(default);
            var room=new LocalDungeonRoom(gm?(byte)1:(byte)0,0,100,[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},
                new(109010702,5,0){HellPhase=8},new(4,5,0),new(5,5,0){HellPhase=2},
                ..Enumerable.Repeat(new LocalDungeonMonster(4,5,0),mysql?9:0)]);
            var stoneTemplate=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
            var fragmentTemplate=stoneTemplate with {TemplateId=10313459,ResourceHash=new('F',64)};
            var gear=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45);
            var mythologyTemplate=new LocalItemTemplate(121,LocalItemKind.Equipment,9,64,14,1,45,100,ushort.MaxValue,new('C',64))
                {WornSlotIsNative=true,MythologyHash=new('A',64),MythologyOptions=3};
            var mythic=new LocalDungeonDropReward(0,mythologyTemplate,123,45){Mythology=new(new('A',64),3,1,2,3)};
            var startRoom=gm?new LocalDungeonRoom(0,0,99,[]):room;
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,room.X,0,startRoom)
                {Rooms=gm?[startRoom,room]:[room],Difficulty=difficulty,SelectableDifficulties=[0,1],EntryTicketCount=18,EntryFatigueCost=8,RoomFatigueCost=0,
                    ResourceHash=new('A',64),DisableClearReward=true,WisdomReward=new(HalfMythicPolicy,new('D',64),difficulty==0?500000U:0U,difficulty==0?(byte)2:(byte)3,difficulty==0?gear:mythic)
                        {PillarRewards=true,ExtraEpic=difficulty==0?null:gear,NormalMaterials=[new(0,fragmentTemplate){StackCount=7,PvfDungeonReward=true},new(0,stoneTemplate){StackCount=1,PvfDungeonReward=true}],
                            AdventureMaterials=[new(0,fragmentTemplate){StackCount=10,PvfDungeonReward=true},new(0,stoneTemplate){StackCount=3,PvfDungeonReward=true}]}};
            await using var owner=new GameSession(8,new EntryExecutor(store,(ILocalAssetsStore)store,definition,gm,unavailable));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"WISDOMWIRE"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry()})
            {
                var result=await owner.SubmitAsync(command);
                Check.True(result.Outcome is LocalEntryOutcome or EntryFunded,"Wisdom TCP fixture initialization failed");
            }
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(LocalEntryPhase.TownReady,account.Phase);
            ushort id=account.Selected!.Id;
            await using var diagnostics=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
            using var entry=new LocalEntryModule(store,[1],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalDungeonDropsModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),new LocalGameplayRulesTests.QuestCatalog([])))),false),
                diagnostics,NullLogger.Instance,()=>owner,nativePartyNotices:true,nativeChannelInformation:true);
            await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
            await LocalEntryTests.Send(socket,15,new byte[4],10);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
            foreach(ushort op in new ushort[]{36,5})await LocalEntryTests.ReadExpected(socket,0,op,10);
            Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,2086,10)).Body);
            await LocalEntryTests.ReadExpected(socket,0,27,10);
            // Independently copied from the observed 21-byte C16, not produced
            // by the request parser or the supported-options implementation.
            byte[] body=Convert.FromHexString(difficulty==0?"97E1F5050000000100FFFF00000000000000000000":"97E1F5050100000100FFFF00000000000000000000");
            var before=await Facts();var invalid=body.ToArray();invalid[7]=2;
            await LocalEntryTests.Send(socket,16,invalid,11);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,11)).Body);Check.Equal(before,await Facts());
            if(unavailable)
            {
                foreach(ushort rejectedSequence in new ushort[]{12,13})
                {
                    await LocalEntryTests.Send(socket,16,body,rejectedSequence);
                    Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,rejectedSequence)).Body);
                    Check.Equal(before,await Facts());
                }
                Check.Equal(LocalDungeonPhase.Selecting,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                continue;
            }
            await LocalEntryTests.Send(socket,16,body,12);
            Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,12)).Body);
            foreach(ushort op in new ushort[]{13,5,2,2,28,1774,29,36,2,120})
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,op,12);
                if(op==28){Check.Equal(difficulty,packet.Body[4]);Check.Equal((byte)0,packet.Body[7]);}
                if(op==1774)Check.Bytes(difficulty==0?[3,3]:[6,6],packet.Body);
                if(op==29)Check.Equal((byte)(gm?0:room.Monsters.Length),packet.Body[18]);
            }
            var admitted=await Facts();Check.Equal(before.Stones-18,admitted.Stones);Check.Equal((ushort)(before.Fatigue-8),admitted.Fatigue);
            Check.Equal(before.Receipts+1,admitted.Receipts);Check.Equal(LocalDungeonPhase.Loading,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            await LocalEntryTests.Send(socket,16,body,13);
            Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,13)).Body);Check.Equal(admitted,await Facts());
            await LocalEntryTests.Send(socket,37,new byte[8],14);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,14)).Body);
            foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,14);
            Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            if(gm)
            {
                // Match the production topology: an empty entrance followed
                // by a newly created pillar room. Verify1774 precedes N29
                // here too, and a repeated C45 does not reset presentation.
                var move=new byte[100];move[0]=1;
                await LocalEntryTests.Send(socket,45,move,100);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,100)).Body);
                Check.Bytes(difficulty==0?[3,3]:[6,6],(await LocalEntryTests.ReadExpected(socket,0,1774,100)).Body);
                Check.Equal((byte)5,(await LocalEntryTests.ReadExpected(socket,0,29,100)).Body[18]);
                await LocalEntryTests.ReadExpected(socket,0,36,100);
                await LocalEntryTests.Send(socket,45,move,101);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,101)).Body);
                await LocalEntryTests.Send(socket,37,new byte[8],102);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,102)).Body);
                foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,102);
                var moved=await Facts();Check.Equal(admitted.Stones,moved.Stones);Check.Equal(admitted.Fatigue,moved.Fatigue);
                Check.Equal(admitted.Receipts,moved.Receipts);
            }
            else Check.Equal(admitted,await Facts());
            var loaded=owner.Snapshot.Get<LocalDungeonState>()!;ushort first=LocalDungeonNavigation.ActorBase(loaded);
            // A living ordinary blocker must prevent every pillar stage,
            // including an unattributed cleanup marker. Rejection changes no
            // durable facts, pending reports, rewards or progression.
            foreach(int target in new[]{0,4,1,2})await RejectEarly(target,id);
            await RejectEarly(2,ushort.MaxValue);
            if(mysql)
            {
                using var window=new DungeonDropIntegrationTests.BurstWindowDiagnostics("wisdom-9-ordinary-blockers");
                long allocated=GC.GetTotalAllocatedBytes(true);
                for(int i=5;i<14;i++)
                {
                    ushort sequence=(ushort)(100+i);byte[] body39=new byte[74];
                    BinaryPrimitives.WriteUInt32LittleEndian(body39,(uint)(first+i));
                    BinaryPrimitives.WriteUInt16LittleEndian(body39.AsSpan(4),id);
                    await LocalEntryTests.Send(socket,39,body39,sequence);
                    await LocalEntryTests.ReadExpected(socket,0,38,sequence);
                    await LocalEntryTests.ReadExpected(socket,0,37,sequence);
                }
                window.Stop();
                Console.WriteLine($"WISDOM_ALLOCATED bytes={GC.GetTotalAllocatedBytes(true)-allocated}");
                window.Report();
                foreach(var drop in owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.Values)
                    Check.Equal(LocalDungeonPickupStatus.Accepted,
                        ((LocalDungeonPickupOutcome)(await owner.SubmitAsync(PickupFrame(drop.ObjectKey))).Outcome!).Result);
            }
            byte[] ordinary=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(ordinary,(uint)(first+3));
            BinaryPrimitives.WriteUInt16LittleEndian(ordinary.AsSpan(4),id);await LocalEntryTests.Send(socket,39,ordinary,16);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian((await LocalEntryTests.ReadExpected(socket,0,38,16)).Body.AsSpan(2)));
            await LocalEntryTests.ReadExpected(socket,0,37,16);
            var ordinaryDrop=owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.Values.Single();
            Check.Equal(1U,ordinaryDrop.Reward.Gold);var ordinaryPickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(ordinaryPickup,ordinaryDrop.ObjectKey);
            Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(
                new LocalDungeonPickupCommand(ordinaryDrop.ObjectKey,ordinaryPickup.ToImmutableArray()))).Outcome!).Result);
            await RejectEarly(4,id);await RejectEarly(1,id);await RejectEarly(2,id);
            int[] phaseActors=[0,4,1];
            for(int phase=0;phase<phaseActors.Length;phase++)
            {
                if(phase==1)await RejectEarly(1,id);
                byte[] death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,checked((ushort)(first+phaseActors[phase])));
                BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),id);ushort sequence=(ushort)(20+phase);
                await LocalEntryTests.Send(socket,39,death,sequence);
                var notice=await LocalEntryTests.ReadExpected(socket,0,38,sequence);
                Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body.AsSpan(2)));
                Check.Equal(8,notice.Body.Length);Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
                await LocalEntryTests.ReadExpected(socket,0,37,sequence);
            }
            var bossFacts=await Facts();byte[] replay=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(replay,(uint)(first+1));
            BinaryPrimitives.WriteUInt16LittleEndian(replay.AsSpan(4),id);await LocalEntryTests.Send(socket,39,replay,22);
            Check.Equal(8,(await LocalEntryTests.ReadExpected(socket,0,38,22)).Body.Length);Check.Equal(bossFacts,await Facts());
            byte[] terminal=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(terminal,(uint)(first+2));
            BinaryPrimitives.WriteUInt16LittleEndian(terminal.AsSpan(4),gm?id:ushort.MaxValue);
            if(!gm&&difficulty==0&&exitOption==0)
            {
                void Sql(string sql)
                {
                    using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                        {DataSource=Path.Combine(folder,"isolated.db"),Pooling=false}.ToString());db.Open();
                    using var sqlCommand=db.CreateCommand();sqlCommand.CommandText=sql;sqlCommand.ExecuteNonQuery();
                }
                Sql("CREATE TRIGGER abort_pillar BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'pillar rollback'); END");
                var beforePillar=await Facts();await LocalEntryTests.Send(socket,39,terminal,29);
                Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,39,29)).Body[0]);
                Check.Equal(beforePillar,await Facts());Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
                Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
                Sql("DROP TRIGGER abort_pillar");
            }
            await LocalEntryTests.Send(socket,39,terminal,23);
            var pillarNotice=await LocalEntryTests.ReadExpected(socket,0,38,23);
            Check.Equal((ushort)(first+2),BinaryPrimitives.ReadUInt16LittleEndian(pillarNotice.Body));
            int count=difficulty==0?9:15;
            Check.Equal((ushort)count,BinaryPrimitives.ReadUInt16LittleEndian(pillarNotice.Body.AsSpan(2)));
            Check.Equal(8+127*count,pillarNotice.Body.Length);
            Check.Equal(difficulty==0?120U:121U,BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(10)));
            if(difficulty!=0)Check.Equal(120U,BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(137)));
            int fragments=0,stones=0;
            for(int i=difficulty==0?1:2;i<count;i++)
            {
                uint item=BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(10+127*i));
                Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(pillarNotice.Body.AsSpan(14+127*i)));
                if(item==10313459)fragments++;else if(item==10312874)stones++;else Check.True(false,"Unexpected pillar material");
            }
            Check.Equal(difficulty==0?7:10,fragments);Check.Equal(difficulty==0?1:3,stones);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,23)).Body);
            await LocalEntryTests.Send(socket,37,new byte[8],24);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,24)).Body);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            var pillarRun=owner.Snapshot.Get<LocalDungeonState>()!;
            if(gm)
            {
                var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts[LocalDungeonCombatRules.DeathKey(pillarRun,room,(ushort)(first+2))];
                Check.Equal(LocalDungeonCombatRules.GmSource,JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(committed.Input)!.Source);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(terminal.AsSpan(4),ushort.MaxValue);
            var clearFacts=await Facts();await LocalEntryTests.Send(socket,39,terminal,30);
            Check.Equal(8,(await LocalEntryTests.ReadExpected(socket,0,38,30)).Body.Length);Check.Equal(clearFacts,await Facts());
            var pickups=pillarRun.GroundDrops.Values.OrderBy(row=>row.SceneSlot).Select(row=>PickupFrame(row.ObjectKey)).ToImmutableArray();
            Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(pickups[0])).Outcome!).Result);
            Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(pickups[0])).Outcome!).Result);
            var absent=PickupFrame(((uint)(first+1)<<16)|ushort.MaxValue);
            var malformed=pickups[2] with {CompleteBody=pickups[2].CompleteBody.SetItem(4,1)};
            if(mysql)
            {
                using var window=new DungeonDropIntegrationTests.BurstWindowDiagnostics("wisdom-pillar-pickup");
                long allocated=GC.GetTotalAllocatedBytes(true);
                for(int index=1;index<pickups.Length;index++)
                    await LocalEntryTests.Send(socket,43,pickups[index].CompleteBody.ToArray(),checked((ushort)(130+index)));
                for(int index=1;index<pickups.Length;index++)
                {
                    ushort sequence=checked((ushort)(130+index));
                    Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,sequence)).Body);
                    await LocalEntryTests.ReadExpected(socket,0,39,sequence);
                    await LocalEntryTests.ReadExpected(socket,0,14,sequence);
                }
                window.Stop();
                Console.WriteLine($"WISDOM_ALLOCATED bytes={GC.GetTotalAllocatedBytes(true)-allocated}");
                window.Report();
            }
            var collected=(LocalDungeonPickupBatchOutcome)(await owner.SubmitAsync(
                new LocalDungeonPickupBatchCommand([pickups[1],absent,malformed,..pickups.Skip(2),pickups[1]]))).Outcome!;
            Check.True(collected.Items.Select(row=>row.Result).SequenceEqual(
                new[]{mysql?LocalDungeonPickupStatus.Replay:LocalDungeonPickupStatus.Accepted,LocalDungeonPickupStatus.Rejected,LocalDungeonPickupStatus.Rejected}
                    .Concat(Enumerable.Repeat(mysql?LocalDungeonPickupStatus.Replay:LocalDungeonPickupStatus.Accepted,pickups.Length-2)).Append(LocalDungeonPickupStatus.Replay)),
                string.Join(" | ",collected.Items.Select(row=>$"{row.Result}: {row.Reason}")));
            var pickedRevision=collected.Assets!.Revision;
            var replayed=(LocalDungeonPickupBatchOutcome)(await owner.SubmitAsync(new LocalDungeonPickupBatchCommand(pickups))).Outcome!;
            Check.True(replayed.Items.All(row=>row.Result==LocalDungeonPickupStatus.Replay));
            Check.Equal(pickedRevision,replayed.Assets!.Revision);

            static LocalDungeonPickupCommand PickupFrame(uint key)
            {
                var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,key);
                return new(key,body.ToImmutableArray());
            }
            var savedAssets=await ((ILocalAssetsStore)store).ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
            var savedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            ushort pillarActor=checked((ushort)(first+2)),ordinaryActor=checked((ushort)(first+3));
            string ordinaryKey=LocalDungeonCombatRules.DeathKey(pillarRun,room,ordinaryActor);
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(savedAccount,savedAssets,pillarRun,room,pillarActor).DungeonCleared);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(savedAccount,
                savedAssets with {Receipts=savedAssets.Receipts.Remove(ordinaryKey)},pillarRun,room,pillarActor));
            long pillarRevision=savedAssets.Receipts[LocalDungeonCombatRules.DeathKey(pillarRun,room,pillarActor)].Revision;
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(savedAccount,
                savedAssets with {Receipts=savedAssets.Receipts.SetItem(ordinaryKey,savedAssets.Receipts[ordinaryKey] with {Revision=pillarRevision})},
                pillarRun,room,pillarActor));
            Check.Equal((uint)(difficulty==0?7:10),LocalItemRules.All(savedAssets).Single(item=>item.Template.TemplateId==10313459).Count);
            Check.Equal((uint)(difficulty==0?19:21),LocalItemRules.All(savedAssets).Single(item=>item.Template.TemplateId==10312874).Count);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
            var cleared=await Facts();
            foreach(ushort resultSequence in new ushort[]{25,27})
            {
                // Independent native minimum result body. Wisdom consumes C46
                // with no card grants; the legal C70 callback is the barrier.
                await LocalEntryTests.Send(socket,46,new byte[42],resultSequence);
                if(resultSequence==25)
                {
                    await LocalEntryTests.ReadExpected(socket,0,34,resultSequence);
                    await LocalEntryTests.ReadExpected(socket,0,37,resultSequence);
                    Check.Equal(261,(await LocalEntryTests.ReadExpected(socket,0,35,resultSequence)).Body.Length);
                    await LocalEntryTests.ReadExpected(socket,0,36,resultSequence);
                    Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,resultSequence)).Body);
                }
                await LocalEntryTests.Send(socket,70,[],(ushort)(resultSequence+1));
                Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,(ushort)(resultSequence+1))).Body.Length);
                Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,(ushort)(resultSequence+1))).Body);
                Check.Equal(cleared,await Facts());
            }
            await LocalEntryTests.Send(socket,69,[],31);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,69,31)).Body);
            await LocalEntryTests.Send(socket,70,[],32);Check.Equal(17,(await LocalEntryTests.ReadExpected(socket,1,70,32)).Body.Length);
            Check.Bytes([9],(await LocalEntryTests.ReadExpected(socket,0,261,32)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{2,exitOption,1},33);
            Check.Bytes(new byte[]{1,2,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,33)).Body);
            await LocalEntryTests.Send(socket,72,new byte[]{1,exitOption,1},34);
            if(exitOption==0)await LocalEntryTests.ReadExpected(socket,0,36,34);
            Check.Bytes(new byte[]{1,1,exitOption},(await LocalEntryTests.ReadExpected(socket,1,72,34)).Body);
            await LocalEntryTests.ReadExpected(socket,0,23,34);await LocalEntryTests.ReadExpected(socket,0,24,34);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            async Task RejectEarly(int target,ushort source)
            {
                string State()=>JsonSerializer.Serialize(new {Account=owner.Snapshot.Get<LocalAccountSnapshot>(),
                    Assets=owner.Snapshot.Get<LocalAssetsSnapshot>(),Run=owner.Snapshot.Get<LocalDungeonState>()});
                string prior=State();var durable=await ((ILocalAssetsStore)store).ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
                byte[] premature=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(premature,(uint)(first+target));
                BinaryPrimitives.WriteUInt16LittleEndian(premature.AsSpan(4),source);
                await LocalEntryTests.Send(socket,39,premature,110);
                Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,39,110)).Body[0]);
                Check.Equal(prior,State());Check.Equal(JsonSerializer.Serialize(durable),
                    JsonSerializer.Serialize(await ((ILocalAssetsStore)store).ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
            }
            async Task<(long Revision,ushort Fatigue,uint Stones,int Receipts)> Facts()
            {
                var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
                var assets=await ((ILocalAssetsStore)store).ReadAssetsAsync(saved,default);
                return(saved.Selected!.Revision,saved.Selected.Gameplay.Progression.Fatigue,
                    LocalItemRules.All(assets).Single(item=>item.Template.TemplateId==LocalWisdomRules.Ticket).Count,
                    assets.Receipts.Count(pair=>pair.Key.StartsWith("wisdom-entry:")));
            }
        }
    }
}
