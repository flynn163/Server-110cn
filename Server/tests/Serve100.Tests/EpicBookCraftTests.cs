using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class EpicBookCraftTests
{
    private sealed class Catalog(LocalEpicPieceEntry entry,LocalItemTemplate template):ILocalEpicPieceCatalog
    {
        public LocalEpicPieceEntry? ByEquipment(uint id)=>id==entry.EquipmentId?entry:null;
        public LocalEpicPieceEntry? ByPiece(uint id)=>id==entry.PieceId?entry:null;
        public LocalItemTemplate? EquipmentTemplate(uint id)=>id==entry.EquipmentId?template:null;
    }
    private static readonly DateTimeOffset At=DateTimeOffset.FromUnixTimeSeconds(1750000000);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN C780 epic book Host commit, ACK, projection, replay and rollback",Route);
        yield return("Epic book craft exact recipe debit and pending equipment proof",()=>{Synthetic();return Task.CompletedTask;});
        if(Environment.GetEnvironmentVariable("EPIC_CRAFT_PVF") is {} pvf && Environment.GetEnvironmentVariable("EPIC_CRAFT_PROFILE") is {} profile)
            {
            yield return("Epic book craft actual 110CN PVF equipped template and soul recipe",()=>{Native(pvf,profile);return Task.CompletedTask;});
            if(Environment.GetEnvironmentVariable("S9A1_MYSQL_TEST_CONFIG") is not null)
                yield return("Epic book craft real isolated MySQL atomic C780, cold read, rollback and replay",()=>NativeMySql(pvf,profile));
        }
    }
    static LocalAccountSnapshot Account()
    {
        var c=new LocalCharacter(1,0,"EPIC",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,5,0,new string('A',64));
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
    }
    static LocalItemAsset Material(LocalItemTemplate template,uint amount,ushort slot)=>new(Guid.NewGuid(),template,amount,
        template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:(byte)0,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
    static LocalAssetsSnapshot Before(LocalAccountSnapshot account,LocalEpicPieceEntry entry,IEnumerable<LocalItemAsset> items)
        =>new(account.OwnerGuid,account.Epoch,1,0,[]){Items=items.ToImmutableArray(),EpicPieces=ImmutableDictionary<uint,int>.Empty.Add(entry.PieceId,(int)entry.Recipe[entry.PieceId]+3)};
    static void Synthetic()
    {
        var account=Account();var output=new LocalItemTemplate(9001,LocalItemKind.Equipment,9,64,17,1,40,85,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var entry=new LocalEpicPieceEntry(9001,9002,85,1,ImmutableDictionary<uint,uint>.Empty.Add(9002,1000).Add(9003,10).Add(9004,5));
        var catalog=new Catalog(entry,output);
        var mat=new LocalItemTemplate(9003,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('B',64));
        var items=new[]{Material(mat,6,121),Material(mat,8,122),Material(mat with {TemplateId=9004},5,123)};
        var before=Before(account,entry,items);
        Guid id=Guid.NewGuid();
        LocalEpicBookCraftPlan Plan(LocalAssetsSnapshot snapshot)=>LocalEpicBookCraftRules.Plan(account,snapshot,9001,At,id,12345,catalog);
        var plan=Plan(before);var after=plan.Assets;
        Check.Equal(3,after.EpicPieces[9002]);Check.Equal(4u,after.Items.Single(x=>x.Template.TemplateId==9003).Count);
        Check.True(!after.Items.Any(x=>x.Template.TemplateId==9004));
        Check.Equal(Guid.Empty,after.Items.Single(x=>x.Template.TemplateId==9001).InstanceId);
        Check.Equal(12345u,after.Items.Single(x=>x.Template.TemplateId==9001).Attributes.QualitySeed);
        Check.Equal(3,plan.Debits.Length);
        LocalEpicBookCraftRules.Proof(plan,catalog).Verify(account,before);
        Check.Throws<InvalidDataException>(()=>LocalEpicBookCraftRules.Verify(account,before,plan with {Assets=after with {EpicPieces=before.EpicPieces}},catalog));
        Check.Throws<InvalidDataException>(()=>LocalEpicBookCraftRules.Verify(account,before,plan with {Assets=after with {Gold=10}},catalog));
        Check.Throws<InvalidDataException>(()=>Plan(before with {EpicPieces=before.EpicPieces.SetItem(9002,999)}));
        Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.RemoveAt(2)}));
        Check.Throws<InvalidDataException>(()=>Plan(before with {Receipts=after.Receipts}));
        Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.AddRange(Enumerable.Range(9,32).Select(i=>new LocalItemAsset(Guid.NewGuid(),output,1,0,(ushort)i,new(1,40),new byte[119].ToImmutableArray(),[]))),BagExpansion=0}));
        Check.Equal(1003,before.EpicPieces[9002]);Check.Equal(3,before.Items.Length);
    }
    static void Native(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalEpicPieceCatalog(provider);catalog.Prepare();
        var templates=new LocalPvfItemTemplates(provider);
        var account=Account();int tested=0;
        foreach(uint id in new uint[]{100170009,100070009,100310582})
        {
            if(catalog.ByEquipment(id) is not {} entry)continue;
            var costs=entry.Recipe.Where(x=>x.Key!=entry.PieceId).ToArray();
            templates.Prepare(costs.Select(x=>x.Key));
            var materials=costs.Select((x,i)=>{
                var t=templates.Get(x.Key)??throw new Exception("Native material template unavailable "+x.Key);
                ushort slot=LocalSharedMaterialRules.TrySlot(x.Key,out var shared)?shared:(ushort)(t.FirstBagSlot+i);
                return Material(t,x.Value,slot);
            }).ToArray();
            var before=Before(account,entry,materials);
            var plan=LocalEpicBookCraftRules.Plan(account,before,id,At,Guid.NewGuid(),333,catalog);
            LocalEpicBookCraftRules.Verify(account,before,plan,catalog);
            Check.Equal(3,plan.Assets.EpicPieces[entry.PieceId]);
            Check.Equal(id,LocalItemRules.All(plan.Assets).Single().Template.TemplateId);
            tested++;
        }
        Check.True(tested>=2);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record SeedResult(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,Ready:true)];
    }
    private sealed class SeedExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed x?ValueTask.FromResult(new CommandEffect("Seed",new SeedResult(x.Account,x.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte layer,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte layer)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte layer)=>null;
    }
    private sealed class Store(LocalAssetsSnapshot current):ILocalAssetsStore
    {
        public LocalAssetsSnapshot Current=current;
        public bool FailCommit;
        public int Commits;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>Task.FromResult(Current);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareEpicBookMutationAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEpicBookMutationProof proof,CancellationToken token,LocalChannelTownScene? scene=null)
        {
            proof.Verify(account,before);
            var actual=LocalItemRules.WithItems(proof.Assets,LocalItemRules.All(proof.Assets).Select(x=>x.InstanceId==Guid.Empty?x with {InstanceId=Guid.NewGuid()}:x))
                with {Revision=before.Revision+1,AccountRevision=before.AccountRevision+1};
            var grants=LocalAssetMutations.Granted(before,actual);
            actual=actual with {Receipts=actual.Receipts.ToImmutableDictionary(x=>x.Key,x=>x.Value.Revision==0?x.Value with {Revision=actual.Revision,Grants=grants}:x.Value)};
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,LocalAssetsRules.ProposedGameplayAccount(account,before,proof.Character,actual),actual));
        }
        private sealed class Write(Store store,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;
            public LocalAssetsSnapshot ProposedAssets=>assets;
            public void Commit()
            {
                if(store.FailCommit)throw new LocalEntryPersistenceException("commit",new IOException("proved rolled back"));
                store.Current=assets;store.Commits++;
            }
            public void Dispose(){}
        }
    }
    private static async Task Route()
    {
        var account=Account();
        var output=new LocalItemTemplate(9001,LocalItemKind.Equipment,9,64,17,1,40,85,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var entry=new LocalEpicPieceEntry(9001,9002,85,1,ImmutableDictionary<uint,uint>.Empty.Add(9002,1000).Add(9003,10));
        var catalog=new Catalog(entry,output);
        var mat=new LocalItemTemplate(9003,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('B',64));
        var before=Before(account,entry,[Material(mat,50,121)]) with {EpicPieces=ImmutableDictionary<uint,int>.Empty.Add(9002,2000)};
        var store=new Store(before);
        var executor=new SeedExecutor(new LocalEpicBookCraftExecutor(store,catalog,new Towns(),new FoundationExecutor(),()=>At));
        await using var session=new GameSession(16,executor);
        account=account with {OwnerGuid=session.Id};before=before with {Owner=session.Id};store.Current=before;
        await session.SubmitAsync(new Seed(account,before));
        var handler=Client110EpicBookCraftModule.Routes().Single().Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] raw=Convert.FromHexString("29230000"); // equipment 9001
        byte[] padded=new byte[Client110PacketCrypto.BlockSize(780)];raw.CopyTo(padded,0);
        Check.Bytes(raw,Client110PacketCodec.TrimKnownC2SPadding(1,780,padded));
        Check.Throws<ProtocolException>(()=>Client110EpicBookCraftPackets.Read([0,0,0,0]));
        Check.Throws<ProtocolException>(()=>Client110EpicBookCraftPackets.Read([1,0,0,0,1]));
        async Task<string> Send(ushort sequence,byte[] data)
        {
            frames.Clear();
            return (await handler.HandleAsync(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,780,sequence,false,data,data),context,default)).Outcome;
        }
        Check.Equal("Client110EpicBookCraftCrafted",await Send(77,raw));
        Check.Equal(1,store.Commits);Check.Equal(1000,store.Current.EpicPieces[9002]);
        Check.Equal(4,frames.Count);Check.Equal((ushort)13,frames[0].Opcode);Check.Equal((ushort)13,frames[1].Opcode);
        Check.Equal((ushort)1140,frames[2].Opcode);Check.Bytes(LocalEpicBookPackets.Snapshot(store.Current.EpicPieces),frames[2].Body);
        Check.Equal((ushort)780,frames[3].Opcode);Check.Equal((byte)1,frames[3].Class);Check.Bytes([1],frames[3].Body);
        var created=LocalItemRules.All(store.Current).Single(x=>x.Template.TemplateId==9001);
        Check.True(created.InstanceId!=Guid.Empty);
        Check.Equal("Client110EpicBookCraftReplay",await Send(77,raw));Check.Equal(1,store.Commits);
        Check.Equal("Client110EpicBookCraftRejected",await Send(77,[1,0,0,0]));Check.Equal(1,frames.Count);
        store.FailCommit=true;
        Check.Equal("Client110EpicBookCraftPersistenceFailure",await Send(78,raw));Check.Equal(1,frames.Count);
        Check.Bytes([0,4,0],frames[0].Body);Check.Equal(1000,store.Current.EpicPieces[9002]);Check.Equal(1,store.Commits);
        store.FailCommit=false;
        Check.Equal("Client110EpicBookCraftCrafted",await Send(78,raw));Check.Equal(2,store.Commits);
        Check.True(!store.Current.EpicPieces.ContainsKey(9002));Check.Bytes(LocalEpicBookPackets.Snapshot(store.Current.EpicPieces),frames[2].Body);
        Check.Equal(2,LocalItemRules.All(store.Current).Count(x=>x.Template.TemplateId==9001));
        Check.Equal("Client110EpicBookCraftRejected",await Send(77,raw));Check.Equal(1,frames.Count);
        Check.Equal("Client110EpicBookCraftRejected",await Send(79,raw));Check.Equal(2,store.Commits);
        // Same connection and account, switch to another role with its own bag.
        // A stale prior-role sequence must never spend the new role's wallet.
        var old=ownerAccount();
        var newCharacter=old.Selected! with {Id=2,StorageSlot=1,Name="EpicSecond",Revision=0};
        var switched=old with {Selected=newCharacter,Characters=old.Characters.Add(newCharacter)};
        var switchedAssets=before with {CharacterId=2,Revision=0,AccountRevision=old.AssetRevision,
            EpicPieces=ImmutableDictionary<uint,int>.Empty.Add(9002,1000),Items=[Material(mat,10,121)]};
        store.Current=switchedAssets;
        await session.SubmitAsync(new Seed(switched,switchedAssets));
        Check.Equal("Client110EpicBookCraftRejected",await Send(78,raw));Check.Equal(2,store.Commits);
        Check.Equal(1000,store.Current.EpicPieces[9002]);
        Check.Equal("Client110EpicBookCraftCrafted",await Send(80,raw));Check.Equal(3,store.Commits);
        LocalAccountSnapshot ownerAccount()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
    }
    private static async Task NativeMySql(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalEpicPieceCatalog(provider);catalog.Prepare();
        var entry=catalog.ByEquipment(100170009)??throw new Exception("native epic missing");
        var templates=new LocalPvfItemTemplates(provider);
        var costs=entry.Recipe.Where(x=>x.Key!=entry.PieceId).ToArray();templates.Prepare(costs.Select(x=>x.Key));
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        var materialGrants=costs.Select(x=>LocalGiftBoxRules.Grant(templates.Get(x.Key)!,checked(x.Value*2),At)).ToArray();
        var seed=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,materialGrants);
        using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,seed,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        // Isolated schema only: explicit native ledger seed, not a production source of fragments.
        var key="epic-book:v1:"+fixture.Account.Account;
        string ledger=System.Text.Json.JsonSerializer.Serialize(new Dictionary<uint,int>{{entry.PieceId,checked((int)entry.Recipe[entry.PieceId]*2)}});
        string keyHex=Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(key));
        string valueHex=Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(ledger));
        await fixture.ExecuteMySqlAsync($"INSERT INTO foundation_key_buckets VALUES(UNHEX(SHA2(X'{keyHex}',256))); INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES(UNHEX(SHA2(X'{keyHex}',256)),1,X'{keyHex}',X'{valueHex}')");
        var executor=new SeedExecutor(new LocalEpicBookCraftExecutor(fixture.AssetsStore,catalog,new Towns(),new FoundationExecutor(),()=>At));
        await using var owner=new GameSession(16,executor);await fixture.Reconnect(owner.Id);
        await owner.SubmitAsync(new Seed(fixture.Account,fixture.Assets));
        var before=fixture.Assets;
        var handler=Client110EpicBookCraftModule.Routes().Single().Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=new PacketWriter().U32(entry.EquipmentId).Bytes();
        async Task<string> Send(ushort seq)
        {
            frames.Clear();
            return (await handler.HandleAsync(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,780,seq,false,body,body),context,default)).Outcome;
        }
        Check.Equal("Client110EpicBookCraftCrafted",await Send(77));
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((int)entry.Recipe[entry.PieceId],committed.EpicPieces[entry.PieceId]);
        Check.Equal(before.AccountRevision+1,committed.AccountRevision);Check.Equal(before.Revision+1,committed.Revision);
        var granted=LocalItemRules.All(committed).Single(x=>x.Template.TemplateId==entry.EquipmentId);
        Check.True(granted.InstanceId!=Guid.Empty);
        Check.True(costs.All(x=>LocalItemRules.All(committed).Where(i=>i.Template.TemplateId==x.Key).Sum(i=>(long)i.Count)==x.Value));
        Check.Bytes(LocalEpicBookPackets.Snapshot(committed.EpicPieces),frames[2].Body);Check.Bytes([1],frames[3].Body);
        var committedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await fixture.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(committedAccount,default)));
        Check.Equal("Client110EpicBookCraftReplay",await Send(77));
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(committedAccount,default)));
        // A second account on the same isolated database sees no first-account ledger.
        var foreignOwner=Guid.NewGuid();
        LocalAccountSnapshot foreign;
        using(var login=await fixture.EntryStore.PrepareLoginAsync(foreignOwner,"cloud:723",default)){login.Commit();foreign=login.Proposed;}
        using(var list=await fixture.EntryStore.PrepareSaveAsync(foreign,foreign with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();foreign=list.Proposed;}
        var newTemplate=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        using(var create=await fixture.EntryStore.PrepareCreateAsync(foreign,"ForeignEpic",newTemplate,1,default)){create.Commit();foreign=create.Proposed;}
        using(var select=await fixture.EntryStore.PrepareSaveAsync(foreign,foreign with {Phase=LocalEntryPhase.TownReady,Selected=foreign.Characters.Single()},false,default)){select.Commit();foreign=select.Proposed;}
        var overseas=await cold.ReadAssetsAsync(foreign,default);Check.True(overseas.EpicPieces.IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalEpicBookCraftRules.Plan(foreign,overseas,entry.EquipmentId,At,Guid.NewGuid(),77,catalog));
        await fixture.EntryStore.ReleaseOwnerAsync(foreignOwner,default);
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(committedAccount,default)));
        // Prepare but dispose without committing: durable material, ledger and UID stay exactly unchanged.
        var rollback=LocalEpicBookCraftRules.Plan(committedAccount,committed,entry.EquipmentId,At,Guid.NewGuid(),77,catalog);
        using(var write=await fixture.AssetsStore.PrepareEpicBookMutationAsync(committedAccount,committed,LocalEpicBookCraftRules.Proof(rollback,catalog),default))
            Check.True(write.ProposedAssets.EpicPieces.IsEmpty);
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(committedAccount,default)));
        Check.Equal("Client110EpicBookCraftCrafted",await Send(78));
        var final=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(final.EpicPieces.IsEmpty);Check.Equal(2,LocalItemRules.All(final).Count(x=>x.Template.TemplateId==entry.EquipmentId));
        Check.Equal(2,LocalItemRules.All(final).Where(x=>x.Template.TemplateId==entry.EquipmentId).Select(x=>x.InstanceId).Distinct().Count());
        Check.Equal("Client110EpicBookCraftRejected",await Send(79));
        Check.True(LocalItemRules.SameAssets(final,await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
    }
}
