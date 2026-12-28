using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobHostTests
{
    private sealed record ShopBoot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"ShopBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town){Ready=true}];
    }
    private sealed class ShopOwner:ICommandExecutor
    {
        internal LocalSocialParticipant Participant=null!;
        internal ICommandExecutor? Inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("ShopBoot",new ShopBoot(Participant.Account,Participant.Assets!)))
                :Inner!.ExecuteAsync(command,context,token);
    }
    private sealed class ShopTown : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>x<=32767&&y<=32767;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class ShopClock:TimeProvider
    {public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now);}
    private sealed class LostShopCommit(ILocalSocialTransferStore inner,Exception failure):ILocalSocialTransferStore
    {
        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name,CancellationToken token)=>inner.FindSocialCharacterAsync(name,token);
        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadSocialParticipantAsync(expected,token);
        public async ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan,CancellationToken token)
            =>new Lost(await inner.PrepareSocialTransferAsync(plan,token),failure);
        private sealed class Lost(IPreparedLocalSocialTransferWrite inner,Exception failure):IPreparedLocalSocialTransferWrite
        {
            public LocalSocialParticipant ProposedSender=>inner.ProposedSender;
            public LocalSocialParticipant ProposedRecipient=>inner.ProposedRecipient;
            public LocalCharacter ProposedSenderCharacter=>inner.ProposedSenderCharacter;
            public LocalCharacter ProposedRecipientCharacter=>inner.ProposedRecipientCharacter;
            public void Commit(){inner.Commit();throw failure;}
            public void Dispose()=>inner.Dispose();
        }
    }
    private static Task ShopFlow()=>RunShopFlow(false);
    private static Task ShopProjectionOrder()=>RunShopFlow(true);
    private static async Task RunShopFlow(bool projectionOrder)
    {
        foreach(byte job in projectionOrder?new byte[]{3}:new byte[]{3,1})await One(job);
        async Task One(byte job)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
            await using var database=await MySqlTestDatabase.CreateAsync(token);
            await using var lease=await MySqlLocalEntryTests.Activate(database);
            var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(new PlayerMailTests.Policy());
            var customerOwner=new ShopOwner();var keeperOwner=new ShopOwner();
            var towns=new ShopTown();
            keeperOwner.Inner=new LocalWeaponRentalExecutor(store,new WeaponRentalTests.Catalog(),
                new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),towns));
            using var entry=new LocalEntryModule(store,[],()=>0);
            await using var buyerSession=new GameSession(16,customerOwner);await using var sellerSession=new GameSession(16,keeperOwner);
            var catalog=new ServiceCatalog(job);catalog.Base.Definition=catalog.Base.Definition with {MaximumShopFee=10000};
            var templates=new ServiceTemplates();var commerce=new ServiceCommerce();
            if(job==1)
            {
                catalog.Base.Recipe=catalog.Base.Recipe with {IsEnchant=true};
                catalog.Base.Card=new(EquipmentCraftTests.Card,2,1,EquipmentCraftTests.Bead,ExpertJobOperationTests.Book,[0,1,2]);
                catalog.Base.Definition=catalog.Base.Definition with {CompoundRates=[],EnchantDurabilityReduction=1,EnchantDurabilityMinimumLevel=1,
                    Repairs=[new(1,10000,300),new(2,20000,400)],MonsterCardExperience=[new(1,[100,100,100,100,100],100,20,20),new(2,[100,100,100,100,100],100,20,20)]};
            }
            customerOwner.Participant=await Create(buyerSession,"cloud:1","ShopBuyer",false);
            keeperOwner.Participant=await Create(sellerSession,"cloud:2","ShopKeeper",true);
            await buyerSession.SubmitAsync(new ObserveFrameCommand("Boot"),token);await sellerSession.SubmitAsync(new ObserveFrameCommand("Boot"),token);
            var buyerFrames=new List<WirePacket>();var sellerFrames=new List<WirePacket>();RouteContext[] peers=[];
            var buyer=new RouteContext(buyerSession,(raw,_)=>{buyerFrames.Add(Decode(raw));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>peers};
            var seller=new RouteContext(sellerSession,(raw,_)=>{sellerFrames.Add(Decode(raw));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>peers};peers=[buyer,seller];
            var module=new LocalExpertJobShopModule(store,catalog,templates,ExpertJobOperationTests.Equipment,commerce,new ShopClock()){Towns=towns};
            var routes=module.Routes(LocalExpertJobModule.Routes(entry.Routes().Where(route=>route.Key.Opcode==623),catalog)).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
            var keeperId=keeperOwner.Participant.Account.Selected!.Id;var equipmentRow=customerOwner.Participant.Assets!.Items.First(row=>row.Template.TemplateId==EquipmentCraftTests.Armor);
            var body=job==3?DisassemblyBody(keeperId,[equipmentRow.Slot]):EnchantBody();
            await LocalExpertJobModule.ProjectAsync(seller,1,keeperOwner.Participant.Account.Selected!,token,catalog);
            var initialInfo=sellerFrames.Single(frame=>frame.Opcode==205).Body;
            Check.Equal(job==3?1:2,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(initialInfo.AsSpan(initialInfo.Length-8)));
            // An arbitrary owner ID cannot debit either participant without entering its quoted stall.
            await Send(buyer,job==3?(ushort)235:(ushort)593,10,body);Check.Equal((byte)0,buyerFrames[^1].Body[0]);
            const int PlacementX=64,PlacementY=35;
            var origin=sellerSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            await Open(PlacementX,PlacementY);
            Check.Equal((byte)1,sellerFrames.First(frame=>frame.Opcode==590).Body[0]);
            Check.Equal((byte)LocalExpertJobShopPackets.DeployedState,sellerFrames.Single(frame=>frame.Opcode==525).Body[24]);
            Check.Equal(job==3?(byte)1:(byte)2,sellerFrames.Single(frame=>frame.Opcode==525).Body[7]);
            Guid deployedId=sellerSession.Snapshot.Get<LocalExpertJobShopState>()!.ShopId;
            await Move(1,1,12);
            await Move(PlacementX,PlacementY,13);
            if(job==1)
            {
                string prior=await Facts();
                var active=sellerSession.Snapshot.Get<LocalExpertJobShopState>();
                await Send(seller,591,14,new PacketWriter().U16(keeperId).Bytes());
                Check.Equal((ushort)525,sellerFrames[0].Opcode);
                Check.Equal((ushort)591,sellerFrames[1].Opcode);
                Check.Equal((byte)1,sellerFrames[1].Body[0]);
                Check.Equal(active,sellerSession.Snapshot.Get<LocalExpertJobShopState>());
                Check.True(sellerSession.Snapshot.Get<LocalExpertJobShopVisit>() is null);
                Check.Equal(prior,await Facts());
            }
            await Send(buyer,591,12,new PacketWriter().U16(keeperId).Bytes());Check.Equal((byte)1,buyerFrames.Last().Body[0]);
            Check.Equal(job==3?(byte)1:(byte)2,buyerFrames.Single(frame=>frame.Opcode==525).Body[7]);
            if(projectionOrder)
            {
                await CheckProjectionOrder();
                return;
            }
            if(job==1)
            {
                await MoveAway(PlacementX+1,PlacementY,15);
                Check.Equal((ushort)526,sellerFrames.Single().Opcode);
                Check.True(sellerSession.Snapshot.Get<LocalExpertJobShopState>() is {Active:false});
                await MoveAway(PlacementX+2,PlacementY,16);
                Check.Equal(0,sellerFrames.Count);
                await Open();
                Check.True(sellerSession.Snapshot.Get<LocalExpertJobShopState>()!.ShopId!=deployedId);
                var reopenedFacts=await Facts();
                await Send(buyer,593,13,body);
                Check.Equal((byte)0,buyerFrames.Single().Body[0]);
                Check.Equal(reopenedFacts,await Facts());
                await Send(buyer,591,14,new PacketWriter().U16(keeperId).Bytes());
                Check.Equal((byte)1,buyerFrames.Last().Body[0]);
            }
            string before=await Facts();
            await Sql("CREATE TRIGGER fail_expert_shop BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.account='cloud:2' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='expert shop rollback'; END IF; END");
            try
            {
                await Send(buyer,job==3?(ushort)235:(ushort)593,13,body);Check.Equal((byte)0,buyerFrames[^1].Body[0]);Check.Equal(before,await Facts());
                Check.Equal(100000L,buyerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.Equal(100000L,sellerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            }
            finally {await Sql("DROP TRIGGER fail_expert_shop");}
            await Send(buyer,job==3?(ushort)235:(ushort)593,14,body);
            Check.Equal((byte)1,buyerFrames[0].Body[0]);Check.Equal(job==3?(ushort)235:(ushort)593,buyerFrames[0].Opcode);
            Check.True(buyerFrames.FindIndex(frame=>frame.Opcode==(job==3?13:14))>0);
            if(job==1)
            {
                Check.True(buyerFrames.All(frame=>frame.Opcode!=13));
                Check.True(sellerFrames.All(frame=>frame.Opcode!=13));
            }
            var buyerAfter=buyerSession.Snapshot.Get<LocalAccountSnapshot>()!;var sellerAfter=sellerSession.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(buyerAfter.Selected!.Gameplay.ExpertJob is null);Check.Equal(job,sellerAfter.Selected!.Gameplay.ExpertJob!.Job);
            Check.Equal(99900L,buyerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.Equal(100100L,sellerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            Check.Equal(job==3?10u:40u,sellerAfter.Selected.Gameplay.ExpertJob.Experience);
            Check.Equal(job==3?(ushort)297:(ushort)299,sellerAfter.Selected.Gameplay.ExpertJob.Durability);
            Check.Equal(job==3?(byte)1:(byte)2,sellerFrames.Single(frame=>frame.Opcode==531).Body[7]);
            var info=sellerFrames.Single(frame=>frame.Opcode==205).Body;
            Check.Equal(job==3?1:2,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(info.Length-8)));
            Check.True(sellerFrames.Any(frame=>frame.Opcode==(job==3?203:519)));
            var cold=new MySqlStateStore(lease);var savedBuyer=await cold.ReadSocialParticipantAsync(buyerAfter,token);var savedKeeper=await cold.ReadSocialParticipantAsync(sellerAfter,token);
            Check.True(LocalItemRules.SameAssets(savedBuyer.Assets!,buyerSession.Snapshot.Get<LocalAssetsSnapshot>()!));
            Check.Equal(sellerAfter.Selected.Gameplay.ExpertJob.Experience,savedKeeper.Account.Selected!.Gameplay.ExpertJob!.Experience);
            string committed=await Facts();await Send(buyer,job==3?(ushort)235:(ushort)593,14,body);
            Check.Equal((byte)0,buyerFrames[0].Body[0]);Check.Equal(committed,await Facts());
            await Send(seller,592,15,[]);Check.True(sellerSession.Snapshot.Get<LocalExpertJobShopState>() is {Active:false});
            Check.True(sellerFrames.All(frame=>frame.Class==0));Check.Equal((ushort)526,sellerFrames.Single().Opcode);
            await Open();
            var reopened=sellerSession.Snapshot.Get<LocalExpertJobShopState>()!;
            await Send(seller with {NativeRequestIsNew=false},592,15,[]);
            Check.Equal(reopened,sellerSession.Snapshot.Get<LocalExpertJobShopState>()!);Check.Equal(0,sellerFrames.Count);
            var oldVisit=buyerSession.Snapshot.Get<LocalExpertJobShopVisit>();
            await Send(buyer with {NativeRequestIsNew=false},591,12,new PacketWriter().U16(keeperId).Bytes());
            Check.Equal((byte)0,buyerFrames.Single().Body[0]);Check.Equal(oldVisit,buyerSession.Snapshot.Get<LocalExpertJobShopVisit>());
            await Send(buyer,job==3?(ushort)235:(ushort)593,16,body);
            Check.Equal((byte)0,buyerFrames[0].Body[0]);Check.Equal(committed,await Facts());
            // A newly opened generation cannot reuse a stale visitor quote.
            await Send(buyer,591,17,new PacketWriter().U16(keeperId).Bytes());Check.Equal((byte)1,buyerFrames.Last().Body[0]);
            if(job==3)
            {
                var second=buyerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Items.First(row=>row.Template.TemplateId==EquipmentCraftTests.Armor);
                await Send(buyer,235,18,DisassemblyBody(keeperId,[second.Slot]));Check.Equal((byte)1,buyerFrames[0].Body[0]);
                var merged=await store.ReadSocialParticipantAsync(buyerSession.Snapshot.Get<LocalAccountSnapshot>()!,token);
                Check.Equal(14u,LocalItemRules.All(merged.Assets!).Single(row=>row.Template.TemplateId==3037).Count);
                Check.Equal(4u,LocalItemRules.All(merged.Assets!).Single(row=>row.Template.TemplateId==Soul).Count);
                Check.Equal(100200L,sellerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            }
            var failure=new IOException("Lost expert shop COMMIT acknowledgement");
            var uncertainModule=new LocalExpertJobShopModule(new LostShopCommit(store,failure),catalog,templates,ExpertJobOperationTests.Equipment,commerce,new ShopClock());
            routes=uncertainModule.Routes(LocalExpertJobModule.Routes([],catalog)).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
            var lastBody=job==3?DisassemblyBody(keeperId,[buyerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Items.First(row=>row.Template.TemplateId==EquipmentCraftTests.Armor).Slot]):body;
            await Check.ThrowsAsync<IOException>(async()=>await Send(buyer,job==3?(ushort)235:(ushort)593,19,lastBody));
            Check.True(!buyerSession.Snapshot.Active&&!sellerSession.Snapshot.Active);
            Check.True(ReferenceEquals(failure,buyerSession.UncertainCommit!.Cause)&&ReferenceEquals(failure,sellerSession.UncertainCommit!.Cause));
            var recoveredBuyer=await store.ReadLocalEntryAsync(buyerSession.Id,customerOwner.Participant.Account.Epoch,token);
            var recoveredSeller=await store.ReadLocalEntryAsync(sellerSession.Id,keeperOwner.Participant.Account.Epoch,token);
            Check.Equal(job==3?99700L:99800L,(await store.ReadAssetsAsync(recoveredBuyer,token)).Gold);
            Check.Equal(job==3?100300L:100200L,(await store.ReadAssetsAsync(recoveredSeller,token)).Gold);
            return;
            async Task Open(int dx=0,int dy=0)=>await Send(seller,590,11,new PacketWriter().U8(job==3?(byte)0:(byte)3).U32(1)
                .U8(job==3?sellerSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ExpertJob!.MachineLevel
                    :sellerSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ExpertJob!.Level).U32(100)
                                .U16(checked((ushort)(sellerSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.X+dx)))
                .U16(checked((ushort)(sellerSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Y+dy))).U16(0).Bytes());
            async Task Move(int dx,int dy,ushort seq)
            {
                var beforeMove=sellerSession.Snapshot;
                await MoveAway(dx,dy,seq);
                Check.True(sellerSession.Snapshot.Get<LocalExpertJobShopState>() is {Active:true} stall&&stall.ShopId==deployedId);
                Check.Equal(0,sellerFrames.Count);
                Check.True(!LocalExpertJobShopProjection.SceneOrStallChanged(seller,beforeMove));
            }
            async Task MoveAway(int dx,int dy,ushort seq)
            {
                ushort x=checked((ushort)(origin.X+dx)),y=checked((ushort)(origin.Y+dy));
                sellerFrames.Clear();
                var moved=await routes[623].HandleAsync(Request(623,seq,new PacketWriter()
                    .U16(x).U16(y).U8(5).U16(100).U8(0).U16(0).U8(0).U16(0).Bytes()),seller,token);
                Check.Equal("LocalEntryMotionSaved",moved.Outcome);
                var character=sellerSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
                Check.Equal(x,character.X);
                Check.Equal(y,character.Y);
            }
            byte[] EnchantBody()=>new PacketWriter().U16(keeperId).U32(ExpertJobOperationTests.Book).U8(2).U8(0).U16(equipmentRow.Slot).U8(0)
                .U16(customerOwner.Participant.Assets!.Items.Single(row=>row.Template.TemplateId==EquipmentCraftTests.Card).Slot).Bytes();
            async Task CheckProjectionOrder()
            {
                sellerFrames.Clear();buyerFrames.Clear();
                var ackHeld=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var chargeContext=seller with {SendAsync=async (raw,cancel)=>
                {
                    var frame=Decode(raw);
                    sellerFrames.Add(frame);
                    if(frame is {Class:1,Opcode:994})
                    {
                        ackHeld.TrySetResult();
                        await release.Task.WaitAsync(cancel);
                    }
                }};
                var chargeRoute=LocalWeaponRentalModule.Routes([]).Single(route=>route.Key.Opcode==994).Value;
                var charge=chargeRoute.HandleAsync(Request(994,13,Convert.FromHexString("FFEEDDCCBBAA998877665544330100000003000000")),chargeContext,token).AsTask();
                Task<RouteResult>? service=null;
                try
                {
                    await ackHeld.Task.WaitAsync(token);
                    Check.Equal(99700L,sellerSession.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
                    bool chargeHoldsProjection=LocalSessionProjectionGate.For(sellerSession).CurrentCount==0;
                    service=routes[235].HandleAsync(Request(235,14,body),buyer,token).AsTask();
                    // Let an unlocked settlement finish while the older inventory is pending.
                    // A correctly serialized settlement waits at the seller gate until release.
                    if(!chargeHoldsProjection)await service.WaitAsync(token);
                }
                finally {release.TrySetResult();}
                Check.Equal("LocalWeaponRentalAccepted",(await charge.WaitAsync(token)).Outcome);
                Check.Equal("LocalExpertJobShopServed",(await service!.WaitAsync(token)).Outcome);
                var gold=sellerFrames.Where(frame=>frame is {Class:0,Opcode:13}&&frame.Body[0]==0)
                    .Select(frame=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frame.Body.AsSpan(11))).ToArray();
                Check.True(gold.SequenceEqual(new uint[]{99700,99800}),$"Stale seller wallet projection order: {string.Join(", ",gold)}");
                var saved=await store.ReadSocialParticipantAsync(sellerSession.Snapshot.Get<LocalAccountSnapshot>()!,token);
                Check.Equal(99800L,saved.Assets!.Gold);
            }
            WirePacket Request(ushort opcode,ushort sequence,byte[] bytes)=>PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,bytes),TransportKind.Game,PacketDirection.ClientToServer);
            async Task Send(RouteContext context,ushort opcode,ushort sequence,byte[] bytes)
            {
                buyerFrames.Clear();sellerFrames.Clear();await routes[opcode].HandleAsync(Request(opcode,sequence,bytes),context,token);
            }
            async Task<LocalSocialParticipant> Create(GameSession session,string identity,string name,bool expert)
            {
                LocalAccountSnapshot account;
                using(var write=await store.PrepareLoginAsync(session.Id,identity,token)){write.Commit();account=write.Proposed;}
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){write.Commit();account=write.Proposed;}
                var profile=ExpertJobOperationTests.Fixture(job).Account.Selected!.Gameplay;
                profile=profile with {ExpertJob=expert?profile.ExpertJob:null};
                if(expert&&job==3)profile=profile with {ExpertJob=profile.ExpertJob! with {Recipes=[]}};
                // Older profiles can retain a distinct machine field for an enchanter; native shop level is profession level.
                if(expert&&job==1)profile=profile with {ExpertJob=profile.ExpertJob! with {Level=2,Experience=20,MachineLevel=1}};
                using(var write=await store.PrepareCreateAsync(account,name,new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=profile,Stats=new(new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats.Values.SetItem("inventory_limit",10000))},1,token)){write.Commit();account=write.Proposed;}
                using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){write.Commit();account=write.Proposed;}
                var assets=await store.ReadAssetsAsync(account,token);
                var grants=expert?Array.Empty<LocalAssetGrant>():new[]{Grant(EquipmentCraftTests.Armor),Grant(EquipmentCraftTests.Armor),Grant(EquipmentCraftTests.Armor),Grant(EquipmentCraftTests.Card,2),Grant(ExpertJobOperationTests.Material,10)};
                var changed=LocalAssetsRules.PlanChange(account,assets,[],grants.ToImmutableArray(),new(Gold:100000));
                using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},changed,token)){write.Commit();return new(write.ProposedAccount,write.ProposedAssets);}
            }
            LocalAssetGrant Grant(uint id,uint count=1)=>LocalGiftBoxRules.Grant(templates.Get(id)!,count,DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now),123456);
            async Task<string> Facts()=>JsonSerializer.Serialize(new {Buyer=await store.ReadSocialParticipantAsync(buyerSession.Snapshot.Get<LocalAccountSnapshot>()!,token),Keeper=await store.ReadSocialParticipantAsync(sellerSession.Snapshot.Get<LocalAccountSnapshot>()!,token)});
            async Task Sql(string statement){await using var connection=await database.Factory.OpenAsync(token);using var command=connection.CreateCommand();command.CommandText=statement;await command.ExecuteNonQueryAsync(token);}
        }
        static WirePacket Decode(byte[] bytes)=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
    }
}
