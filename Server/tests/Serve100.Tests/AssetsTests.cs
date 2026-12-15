using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MySqlConnector;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Independent synthetic rows, isolated MySQL and real TCP. A targeted 110 resource test uses explicit paths.</summary>
internal static partial class AssetsTests
{
    private const uint Template=0x11223344,Quality=0x01234567;
    private static readonly Guid Instance=Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN wear-bound equipment uses independent trade counter and attach type on C19 and C1421",WearTrade);
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is {Length:>0} pvf
            &&Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is {Length:>0} profile)
            yield return("110CN wear-bound equipment matches only the limited Light Weapon bracelet in the actual PVF",()=>WearTradeResource(pvf,profile));
        yield return("Actor refresh skips ordinary bag moves and keeps the authoritative inventory reply",BagMoveProjection);
        yield return("Initial skill battle pass and special asset reads pass only same-owner history candidates",EntryAssetReadCandidates);
        yield return("Assets new moves reuse current owner snapshots while replay and stale reads preserve receipt candidate identity",MoveOwnerSnapshotReads);
        yield return("Assets selected special lobby equipment move uses its frozen town scene",SelectedSpecialLobbyMove);
        yield return("Golden amplification books merge old stacks without changing expiry, binding, locks or opaque data",GoldenBookStacks);
        yield return("Inventory sort slot compaction preserves locks shortcuts full identities and unrelated categories",InventorySortRules);
        yield return("Inventory sort orders grade level part type expiry emblem color preserve complete instances",InventorySortOrders);
        yield return("Inventory sort metadata prepared resource hash namespaces grammar and bounds",InventorySortMetadata);
        yield return("Client110 bag sort lock supports special bags and Weiyang containers while skipping locked slots on sort",Client110SpecialAndWeiyangSortLock);
        yield return("Assets independent move28 success11 failure9 and inventory153 unknown-byte projections",Wire);
        yield return("Assets weapon swap conserves instances and rejects stale templates ineligible wear and full bag",Rules);
        yield return("Assets prepared owner revision and opaque-byte proof rejects before COMMIT",PreparedProof);
        yield return("Assets dungeon loading and ready sync never reset the town bag",DungeonProjection);
        yield return("Assets unknown commit retires the owner without publishing a proposed weapon",UncertainCommit);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN wear-bound equipment binds old worn gear on removal and persists through MySQL rollback and reload",WearTradeMySql);
        yield return("Assets reused owner snapshots still reject SQL revision instance changes and retired owners",MoveOwnerSnapshotFences);
        yield return("Assets MySQL prepared move disposal and SQL failure preserve revision weapon and opaque bytes",Storage);
        yield return("Assets real TCP weapon appearance refresh unequip equip immediate replay failure and restart project one durable instance",Tcp);
        yield return("Assets real TCP first120 or143 projects a bag once and repeated sync replies only",TownProjectionOnce);
        yield return("Assets canceled prepared MySQL move rolls back the revision and every instance",CanceledPrepare);
        yield return("Assets committed reply failure restores the bag on a replacement owner",CommittedSendFailure);
        yield return("Assets MySQL fast runtime path reuses verified snapshots, isolates rollbacks and invalidates on SQL version change",FastRuntimePathStorage);
    }
    private static LocalEquippedWeapon Weapon(Guid? instance=null,uint quality=Quality,ushort jobs=1,byte minimum=3)
        =>new(instance ?? Instance,Template,quality,45,45,minimum,jobs,new string('A',64)){Qualification=LocalWeaponQualification.None};
    private static ImmutableArray<byte> Raw(byte opaque=0xa5)
    {var row=new byte[119];row[50]=opaque;row[118]=0x5a;return ImmutableArray.CreateRange(row);}
    private static LocalAssetMove Move(ushort sequence=30,byte source=0,ushort from=9,uint sourceTemplate=0,
        byte destination=3,ushort to=12,uint destinationTemplate=Template)
        =>new(sequence,source,from,sourceTemplate,1,destination,to,destinationTemplate,0,uint.MaxValue,0,0);
    private static byte[] Body(LocalAssetMove move)
        =>new PacketWriter(28).U8(move.SourceList).U16(move.SourceSlot).U32(move.SourceTemplate).U32(move.Count)
            .U8(move.DestinationList).U16(move.DestinationSlot).U32(move.DestinationTemplate).U32(move.DestinationStack)
            .U32(move.ActorIndex).U8(move.State0).U8(move.State1).Bytes();
    private static Task Wire()
    {
        // Hand-authored synthetic bytes, not a captured player identity or writer-derived expected value.
        byte[] move=Convert.FromHexString("0009000000000001000000030C004433221100000000FFFFFFFF0000");
        Check.Equal(28,move.Length);var parsed=LocalAssetsPackets.ReadMove(move);
        Check.Equal((ushort)9,parsed.SourceSlot);Check.Equal(Template,parsed.DestinationInstance);Check.Equal(uint.MaxValue,parsed.ActorIndex);
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ReadMove(move[..27]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ReadMove([..move,0]));
        Check.Bytes(Convert.FromHexString("0100090001000000030C00"),LocalAssetsPackets.MoveAccepted(0,9,1,3,12));
        byte[] rejected=LocalAssetsPackets.MoveRejected(0,3);Check.Bytes(Convert.FromHexString("000400000300000000"),rejected);
        var error=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,30,rejected),
            TransportKind.Game,PacketDirection.ServerToClient);
        var native=LauncherCompatibility.ReceiveView(error);Check.Bytes(rejected,native.Body);
        var reader=new PacketReader(native.Body);Check.Equal((byte)0,reader.U8());Check.Equal((ushort)4,reader.U16());
        Check.Equal((byte)0,reader.U8());Check.Equal((byte)3,reader.U8());Check.Equal(0U,reader.U32());reader.End();
        byte[] raw=Raw().ToArray();var weapon=new LocalBagWeaponView(9,Template,Quality,45,raw);
        byte[] bag=LocalAssetsPackets.Bag([weapon]);Check.Equal(158,bag.Length);
        Check.Equal((byte)0,bag[0]);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(5)));
        Check.Equal(Template,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(7)));
        Check.Equal(Quality,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(11)));
        Check.Equal((ushort)45,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(16)));
        for(int index=0;index<119;index++)if(index is not (>=0 and <=9) and not (11 or 12))Check.Equal(raw[index],bag[5+index]);
        Check.Bytes(raw,weapon.Raw119); // Projection never changes the caller's opaque source.
        byte[] empty=LocalAssetsPackets.Worn(null);Check.Equal(156,empty.Length);
        Check.Equal((byte)3,empty[0]);Check.Equal((ushort)12,BinaryPrimitives.ReadUInt16LittleEndian(empty.AsSpan(3)));
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(empty.AsSpan(5)));
        return Task.CompletedTask;
    }
    private static LocalAccountSnapshot Account(LocalEquippedWeapon? weapon)
    {
        var character=new LocalCharacter(1,0,"ASSETS",0,3,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,5,0,new string('A',64),Weapon:weapon);
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    private sealed class BagMoveExecutor(LocalAssetsStatus status,bool swap=false) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var account=Account(null) with {OwnerGuid=context.SessionId};
            var character=account.Selected! with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats};
            account=account with {Selected=character,Characters=[character]};
            var expiring=new LocalItemTemplate(42,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new string('A',64));
            ImmutableArray<LocalWeaponAsset> weapons=swap
                ?[new(Weapon(Guid.NewGuid()),0,9,Raw()),new(Weapon(),0,10,Raw())]
                :[new(Weapon(),0,10,Raw())];
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,weapons)
            {Items=[new(Guid.NewGuid(),expiring,1,0,65,new(0,0,ExpiresAt:DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()),Raw(),[])]};
            return ValueTask.FromResult(new CommandEffect(status.ToString(),new LocalAssetsOutcome(status,account,assets,new(0,9,1,0,10),true,true)));
        }
    }
    private static async Task BagMoveProjection()
    {
        var handler=LocalAssetsModule.Routes([]).Single(route=>route.Key.Opcode==19).Value;
        async Task<(GameSession Session,List<WirePacket> Frames)> Run(LocalAssetsStatus status,bool swap)
        {
            var session=new GameSession(8,new BagMoveExecutor(status,swap));
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,30,
                Body(Move(sourceTemplate:Template,destination:0,to:10,destinationTemplate:swap?Template:0u))),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            return (session,frames);
        }
        // First-time bag-only move and two-item swap emit only ACK19 so N14 never triggers a false "item acquired" notice.
        foreach(bool swap in new[]{false,true})
        {
            var (session,frames)=await Run(LocalAssetsStatus.Moved,swap);
            await using(session)
                Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,19)}),
                    "First-time bag-only movement emitted unexpected notices: "+string.Join(",",frames.Select(f=>f.Opcode)));
        }
        // Immediate replay still reasserts the two committed slots via N14 (clear then write for two-item swap).
        {
            var (session,frames)=await Run(LocalAssetsStatus.Replayed,false);
            await using(session)
            {
                Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,19),(0,14)}),
                    "Replayed bag move produced unexpected frames: "+string.Join(",",frames.Select(f=>f.Opcode)));
                var moved=LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Single(row=>row.Slot==10);
                Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(moved)],[9]),frames[1].Body);
            }
        }
        {
            var (session,frames)=await Run(LocalAssetsStatus.Replayed,true);
            await using(session)
            {
                Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,19),(0,14),(0,14)}),
                    "Replayed two-item bag swap produced unexpected frames: "+string.Join(",",frames.Select(f=>f.Opcode)));
                var swapped=LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Where(row=>row.Slot is 9 or 10).Select(LocalAssetsModule.ItemView).ToArray();
                Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[9,10]),frames[1].Body);
                Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,swapped,[]),frames[2].Body);
            }
        }
    }
    private static Task Rules()
    {
        var account=Account(Weapon());var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[new(Weapon(),3,12,Raw())]);
        var planned=LocalAssetsRules.Plan(account,assets,Move());
        Check.Equal(Instance,planned.Next.Weapons.Single().Weapon.InstanceId);Check.Equal((byte)0,planned.Next.Weapons.Single().Location);
        Check.Equal((ushort)9,planned.Next.Weapons.Single().Slot);Check.True(planned.Next.Equipped is null);
        Check.Bytes(assets.Weapons.Single().Raw119.ToArray(),planned.Next.Weapons.Single().Raw119.ToArray());
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,Move(sourceTemplate:Template)));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,Move() with {ActorIndex=0}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,Move() with {State1=1}));
        var bag=new LocalWeaponAsset(Weapon(Guid.NewGuid(),Quality+1,jobs:2),0,9,Raw(0x19));
        var wrongJob=assets with {Weapons=[assets.Weapons[0],bag]};LocalAssetsRules.Validate(wrongJob,account);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,wrongJob,Move(sourceTemplate:Template)));
        var eligible=bag with {Weapon=bag.Weapon with {UsableJobs=1}};
        var pair=assets with {Weapons=[assets.Weapons[0],eligible]};
        var exchanged=LocalAssetsRules.Plan(account,pair,Move(sourceTemplate:Template)).Next;
        Check.Equal(eligible.Weapon.InstanceId,exchanged.Equipped!.InstanceId);
        Check.Equal(Instance,exchanged.Weapons.Single(w=>w.Location==0).Weapon.InstanceId);
        var full=assets with {Weapons=[assets.Weapons[0],..Enumerable.Range(9,56).Select(slot=>new LocalWeaponAsset(Weapon(Guid.NewGuid()),0,(ushort)slot,Raw()))]};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,full,Move(source:3,from:12,sourceTemplate:Template,destination:0,to:ushort.MaxValue,destinationTemplate:0)));
        Check.True(LocalAssetsRules.CanMove(account,null));
        var active=new LocalDungeonState(account.OwnerGuid,1,1,LocalDungeonPhase.Ready,2,[]);
        Check.True(!LocalAssetsRules.CanMove(account,active));
        Check.True(!LocalAssetsRules.CanMove(account with {Phase=LocalEntryPhase.TownLoading},null));
        var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected!.Id,Guid.NewGuid());
        Check.True(!LocalAssetsRules.CanMove(account,LocalDungeonState.Empty,recovery));
        var selectorRecovery=recovery with {SelectorOnly=true};
        Check.True(LocalAssetsRules.CanMove(account,LocalDungeonState.Empty,selectorRecovery));
        Check.True(!LocalAssetsRules.CanMove(account,active,selectorRecovery));
        Check.True(!LocalAssetsRules.CanMove(account,active with {Phase=LocalDungeonPhase.Loading},selectorRecovery));
        Check.True(!LocalAssetsRules.CanMove(account with {Phase=LocalEntryPhase.TownLoading},LocalDungeonState.Empty,selectorRecovery));
        return Task.CompletedTask;
    }
    private static async Task Sql(MySqlConnectionFactory database,string text)
    {
        await using var db=await database.OpenAsync(default);
        using var command=new MySqlCommand(text,db);
        await command.ExecuteNonQueryAsync();
    }
    private static async Task AssertMoveAudit(MySqlConnectionFactory factory,long revision,int total)
    {
        await using var db=await factory.OpenAsync(default);
        using var query=new MySqlCommand("""
            SELECT COUNT(*),COALESCE(SUM(revision=@revision AND location=0 AND slot=9 AND before_count=0 AND after_count=1
                AND after_template=@template AND after_uid=UNHEX(@uid)),0),
                COALESCE(SUM(revision=@revision AND location=3 AND slot=12 AND before_count=1 AND after_count=0
                AND before_template=@template AND before_uid=UNHEX(@uid)),0)
            FROM local_inventory_audit WHERE action='Move'
            """,db);
        query.Parameters.AddWithValue("@revision",revision);
        query.Parameters.AddWithValue("@template",Template);
        query.Parameters.AddWithValue("@uid",Instance.ToString("N"));
        await using var rows=await query.ExecuteReaderAsync();
        Check.True(await rows.ReadAsync());
        Check.Equal(total,rows.GetInt32(0));Check.Equal(1,rows.GetInt32(1));Check.Equal(1,rows.GetInt32(2));
    }
    private static async Task Seed(MySqlConnectionFactory database,MySqlWriteLease lease)
    {
        var store=new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot state;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();state=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();state=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(state,"ASSETS",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();state=create.Proposed;}
        using(var exit=await store.PrepareSaveAsync(state,state with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        await using var db=await database.OpenAsync(default);await using var transaction=await db.BeginTransactionAsync();
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="""
            UPDATE local_entry_characters SET level=3,town=38,area=0,revision=revision+1;
            INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
            INSERT INTO local_weapon_assets(account,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119,weapon_qualification_json)
            VALUES('local',@id,@instance,@template,@quality,45,45,3,1,@hash,3,12,@raw,@qualification);
            """;
        command.Parameters.AddWithValue("@id",state.Characters.Single().Id);
        command.Parameters.Add("@uid",MySqlDbType.Binary).Value=Convert.FromHexString(Instance.ToString("N"));
        command.Parameters.Add("@instance",MySqlDbType.VarBinary).Value=Encoding.ASCII.GetBytes(Instance.ToString("N"));
        command.Parameters.AddWithValue("@template",(long)Template);command.Parameters.AddWithValue("@quality",(long)Quality);
        command.Parameters.Add("@hash",MySqlDbType.VarBinary).Value=Encoding.ASCII.GetBytes(new string('A',64));
        command.Parameters.Add("@raw",MySqlDbType.VarBinary).Value=Raw().ToArray();
        command.Parameters.Add("@qualification",MySqlDbType.LongBlob).Value=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(LocalWeaponQualification.None);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        command.Transaction=null;
        command.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=@uid";
        Check.Equal(1L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        command.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry";
        Check.Equal(1L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        command.CommandText="SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'";
        Check.Equal(1L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        var cold=new MySqlStateStore(lease);var selected=await Select(cold,Guid.NewGuid());
        var assets=await cold.ReadAssetsAsync(selected,default);var weapon=assets.Weapons.Single();
        Check.Equal(Instance,weapon.Weapon.InstanceId);Check.Equal(Template,weapon.Weapon.TemplateId);Check.Equal(Quality,weapon.Weapon.QualitySeed);
        Check.Equal((byte)3,weapon.Location);Check.Equal((ushort)12,weapon.Slot);
        Check.Bytes(Raw().ToArray(),weapon.Raw119.ToArray());
        await cold.ReleaseOwnerAsync(selected.OwnerGuid,default);
    }
    private static async Task<LocalAccountSnapshot> Select(MySqlStateStore store,Guid owner)
    {
        LocalAccountSnapshot state;
        using(var login=await store.PrepareLoginAsync(owner,default)){login.Commit();state=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.Selected,Selected=state.Characters.Single()},false,default))
        {select.Commit();state=select.Proposed;}
        using(var town=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.TownReady},false,default))
        {town.Commit();return town.Proposed;}
    }
    private static async Task Storage()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await Seed(database.Factory,lease);
        var account=await Select(new MySqlStateStore(lease),Guid.NewGuid());
        var before=await store.ReadAssetsAsync(account,default);var next=LocalAssetsRules.Plan(account,before,Move()).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,next,default))Check.True(abandoned.ProposedAccount.Selected!.Weapon is null);
        Check.True(LocalAssetsRules.SameWeapons(before,await store.ReadAssetsAsync(account,default)));
        await Sql(database.Factory,"CREATE TRIGGER reject_asset_insert BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='injected assets failure'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareAssetsAsync(account,before,next,default);});
        Check.True(LocalAssetsRules.SameWeapons(before,await store.ReadAssetsAsync(account,default)));
        Check.Equal(account.Selected!.Revision,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Revision);
        await Sql(database.Factory,"DROP TRIGGER reject_asset_insert");
        await Sql(database.Factory,"CREATE TRIGGER alter_asset_raw BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SET NEW.raw119=REPEAT(CHAR(0),119)");
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var altered=await store.PrepareAssetsAsync(account,before,next,default);});
        Check.True(LocalAssetsRules.SameWeapons(before,await store.ReadAssetsAsync(account,default)));
        Check.Equal(account.Selected!.Revision,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Revision);
        await Sql(database.Factory,"DROP TRIGGER alter_asset_raw");
        LocalAccountSnapshot committed;
        using(var write=await store.PrepareAssetsAsync(account,before,next,default)){write.Commit();committed=write.ProposedAccount;}
        Check.True((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Weapon is null);
        Check.Equal(Instance,(await store.ReadAssetsAsync(committed,default)).Weapons.Single().Weapon.InstanceId);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(account,default));
        await Select(store,Guid.NewGuid());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(committed,default));
    }
    private static async Task FastRuntimePathStorage()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease,fastRuntimePath:true);
        await Seed(database.Factory,lease);
        var account=await Select(new MySqlStateStore(lease),Guid.NewGuid());
        var firstRead=await store.ReadAssetsAsync(account,default);
        Check.True(store.HasCommittedSnapshot(account.Account,account.Selected!.Id),"Fast read must populate committed snapshot cache");
        var secondRead=await store.ReadAssetsAsync(account,default);
        Check.True(ReferenceEquals(firstRead,secondRead),"Verified fast read must reuse cached immutable snapshot");

        // 回滚的写事务绝不能污染快路径缓存
        var next=LocalAssetsRules.Plan(account,firstRead,Move()).Next;
        using(var rolledBack=await store.PrepareAssetsAsync(account,firstRead,next,default))
            Check.True(rolledBack.ProposedAccount.Selected!.Weapon is null);
        Check.True(ReferenceEquals(firstRead,await store.ReadAssetsAsync(account,default)),"Disposed write must keep prior snapshot intact");

        // 真正提交后，立即刷新快路径并被后续读/写复用
        LocalAccountSnapshot afterMoveAccount;
        LocalAssetsSnapshot afterMoveAssets;
        using(var write=await store.PrepareAssetsAsync(account,firstRead,next,default))
        {
            write.Commit();
            afterMoveAccount=write.ProposedAccount;
            afterMoveAssets=write.ProposedAssets;
        }
        var postCommitRead=await store.ReadAssetsAsync(afterMoveAccount,default);
        // The transaction result owns the C19 replay marker. The committed cache
        // intentionally omits this transient field, as does a cold database read.
        Check.True(afterMoveAssets.LastMove is not null&&postCommitRead.LastMove is null);
        Check.True(LocalItemRules.SameAssets(afterMoveAssets,postCommitRead));
        Check.True(ReferenceEquals(postCommitRead,await store.ReadAssetsAsync(afterMoveAccount,default)),
            "The normalized committed snapshot must be reused on the next read");
        var coldStore=new MySqlStateStore(lease,fastRuntimePath:false);
        Check.True(LocalItemRules.SameAssets(afterMoveAssets,await coldStore.ReadAssetsAsync(afterMoveAccount,default)),
            "Fast write persisted bytes must match strict cold read");

        // 外部 SQL 改动角色 gold 时，快路径版本校验必须自动失效并回退完整读
        await Sql(database.Factory,"UPDATE local_entry_characters SET gold=gold+777 WHERE id=1");
        var refreshed=await store.ReadAssetsAsync(afterMoveAccount,default);
        Check.True(!ReferenceEquals(afterMoveAssets,refreshed),"External SQL gold change must invalidate fast snapshot");
        Check.Equal(afterMoveAssets.Gold+777,refreshed.Gold);
    }
    private static async Task Ready(GameSession owner)
    {
        await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());
        await owner.SubmitAsync(new LocalSelectCommand(0));await owner.SubmitAsync(new LocalTownSyncCommand(true));
        await owner.SubmitAsync(new LocalTownSyncCommand());
    }
    private static async Task CanceledPrepare()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await Seed(database.Factory,lease);var blocking=new BlockingStore(store);
        await using var owner=new GameSession(8,new LocalAssetsExecutor(blocking,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())));
        await Ready(owner);var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        using var token=new CancellationTokenSource();var pending=owner.SubmitAsync(new LocalAssetsMoveCommand(Move()),token.Token);
        try{await blocking.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(5));token.Cancel();}
        finally{blocking.Release.TrySetResult();}
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await pending);
        await owner.SubmitAsync(new LocalAssetsReadCommand()); // Joins disposal of the canceled prepared transaction.
        Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(before.Selected!.Revision,(await store.ReadLocalEntryAsync(owner.Id,before.Epoch,default)).Selected!.Revision);
        Check.Equal(Instance,(await store.ReadAssetsAsync(before,default)).Equipped!.InstanceId);
    }
    private sealed class BlockingStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public TaskCompletionSource Prepared {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await inner.PrepareAssetsAsync(expected,before,next,token);
            try{Prepared.SetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));return write;}
            catch{write.Dispose();throw;}
        }
    }
    private static async Task CommittedSendFailure()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await Seed(database.Factory,lease);
        await using var owner=new GameSession(8,new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())));
        await Ready(owner);long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        var handler=LocalAssetsModule.Routes([]).Single(route=>route.Key.Opcode==19).Value;var fault=new IOException("injected asset ACK send failure");
        var context=new RouteContext(owner,(_,_)=>ValueTask.FromException(fault),(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,30,Body(Move())),
            TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        var committed=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(revision+1,committed.Selected!.Revision);
        Check.True(committed.Selected!.Weapon is null);owner.Cancel();
        var replacement=await Select(store,Guid.NewGuid());var restored=await store.ReadAssetsAsync(replacement,default);
        Check.True(replacement.Selected!.Weapon is null);Check.Equal(Instance,restored.Weapons.Single().Weapon.InstanceId);
        Check.Equal((byte)0,restored.Weapons.Single().Location);Check.Equal((ushort)9,restored.Weapons.Single().Slot);
        Check.Bytes(Raw().ToArray(),restored.Weapons.Single().Raw119.ToArray());
    }
    private static async Task PreparedProof()
    {
        foreach(int corruption in Enumerable.Range(0,4))
        {
            var store=new CorruptStore(corruption);await using var owner=new GameSession(8,new LocalAssetsExecutor(store,new InitialExecutor()));
            await owner.SubmitAsync(new LocalLoginCommand());var before=owner.Snapshot.Get<LocalAccountSnapshot>();
            var result=await owner.SubmitAsync(new LocalAssetsMoveCommand(Move()));Check.Equal("Rejected",result.Status);
            Check.Equal(0,store.Commits);Check.Equal(1,store.Disposals);Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>() is null);
        }
    }
    private sealed class CorruptStore(int corruption) : ILocalAssetsStore
    {
        public int Commits,Disposals;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>Task.FromResult(new LocalAssetsSnapshot(expected.OwnerGuid,expected.Epoch,expected.Selected!.Id,expected.Selected!.Revision,[new(Weapon(),3,12,Raw())]));
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)
        {
            var proposed=LocalAssetsRules.ProposedAccount(expected,before,next);
            switch(corruption)
            {
                case 0:proposed=proposed with {OwnerGuid=Guid.NewGuid()};next=next with {Owner=proposed.OwnerGuid};break;
                case 1:proposed=proposed with {Selected=proposed.Selected! with {Revision=next.Revision+1}};
                    next=next with {Revision=next.Revision+1};break;
                case 2:next=next with {Weapons=[next.Weapons[0] with {Raw119=Raw(0x19)}]};break;
                case 3:proposed=proposed with {Cera=expected.Cera+1};break;
            }
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new CorruptWrite(this,proposed,next));
        }
        private sealed class CorruptWrite(CorruptStore store,LocalAccountSnapshot account,LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;public void Commit()=>store.Commits++;public void Dispose()=>store.Disposals++;}
    }
    private static async Task DungeonProjection()
    {
        foreach(var phase in new[]{LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
        {
            await using var owner=new GameSession(8,new LocalAssetsExecutor(new UnknownStore(new IOException()),new DungeonInitializer(phase)));
            await owner.SubmitAsync(new LocalLoginCommand());int sends=0;
            var route=LocalAssetsModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new NoopHandler())]).First().Value;
            var context=new RouteContext(owner,(_,_)=>{sends++;return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,1,[]),
                TransportKind.Game,PacketDirection.ClientToServer);
            await route.HandleAsync(packet,context,default);Check.Equal(0,sends);Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>() is null);
        }
    }
    private sealed record SceneOutcome(LocalAccountSnapshot Account,LocalDungeonState Run) : IModuleOutcome
    {public string Status=>"SyntheticDungeon";public ImmutableArray<IModuleState> StateChanges=>[Account,Run];}
    private sealed class DungeonInitializer(LocalDungeonPhase phase) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var account=Account(Weapon()) with {OwnerGuid=context.SessionId,
                Phase=command is LocalLoginCommand?LocalEntryPhase.Selected:LocalEntryPhase.TownLoading};
            return ValueTask.FromResult(new CommandEffect("SyntheticDungeon",new SceneOutcome(account,new(account.OwnerGuid,account.Epoch,account.Selected!.Id,phase,2,[]))));
        }
    }
    private sealed class NoopHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // A synthetic successful transition deliberately retains an active
            // dungeon, so this test exercises the explicit dungeon gate as well.
            await context.Session.SubmitAsync(new LocalTownSyncCommand(),token);return new("LocalEntryTownLoading");
        }
    }
    private static async Task<WirePacket> Until(Socket socket,byte cls,ushort op)
    {for(int index=0;index<30;index++){var packet=await LocalEntryTests.Read(socket);if(packet.Class==cls && packet.Opcode==op)return packet;}throw new IOException("Expected asset projection is absent");}
    private static async Task<WirePacket> Enter(Socket socket,bool bootstrapFirst=true,bool repeatLoading=false)
    {
        await LocalEntryTests.List(socket);await LocalEntryTests.Send(socket,4,[0,0],10);await Until(socket,0,1378);
        ushort first=bootstrapFirst?(ushort)143:(ushort)120;
        await LocalEntryTests.Send(socket,first,bootstrapFirst?Convert.FromHexString("002400000001"):[],11);
        var initialBag=await Until(socket,0,13);
        await LocalEntryTests.ReadExpected(socket,0,14,11);await LocalEntryTests.ReadExpected(socket,0,53,11);
        CommerceIntegrationTests.AssertMileageSnapshot((await LocalEntryTests.ReadExpected(socket,0,413,11)).Body);
        var cargo=await LocalEntryTests.ReadExpected(socket,0,13,11);Check.Equal((byte)2,cargo.Body[0]);
        foreach(byte list in new byte[]{47,48})
            Check.Equal(list,(await LocalEntryTests.ReadExpected(socket,0,13,11)).Body[0]);
        if(repeatLoading)
            for(ushort sequence=14;sequence<=15;sequence++)
            {
                await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),sequence);
                Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,sequence)).Body);
            }
        await LocalEntryTests.Send(socket,120,[],12);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,12)).Body);
        LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(socket,0,2,12)).Body,1);return initialBag;
    }
    private static async Task TownProjectionOnce()
    {
        foreach(bool bootstrap in new[]{false,true})
        {
            string folder=Path.Combine(Program.Work,"assets-sync-"+(bootstrap?"143":"120"));Directory.CreateDirectory(folder);
            await using var database=await MySqlTestDatabase.CreateAsync();await using var fixture=await Fixture.Create(folder,database);
            using var socket=await fixture.Open();var initial=await Enter(socket,bootstrap,repeatLoading:true);
            Check.Equal((ushort)11,initial.Sequence);Check.Bytes(LocalAssetsPackets.OrdinaryBag(0,10,[]),initial.Body);
            var before=fixture.Account;
            await LocalEntryTests.Send(socket,120,[],20);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,20)).Body);
            await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),21);Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,21)).Body);
            await LocalEntryTests.Send(socket,120,[],22);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,22)).Body);
            // Existing quest refusal is an ordered send barrier. A stray bag13
            // from the last sync cannot hide after its ACK in the receive buffer.
            await LocalEntryTests.Send(socket,31,[31,0,0x49,0x0c],23);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,31,23)).Body);
            Check.True(ReferenceEquals(before,fixture.Account));
        }
    }
    private static async Task ReadMove(Socket socket,ushort sequence,bool worn)
    {
        var ack=await LocalEntryTests.ReadExpected(socket,1,19,sequence);Check.Bytes(Convert.FromHexString("0100090001000000030C00"),ack.Body);
        var bag=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((ushort)(worn?2:3),BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));
        Check.Equal(worn?311:464,bag.Body.Length);Check.Equal((byte)0,bag.Body[0]);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(1)));
        if(!worn)
        {
            Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(311)));
            Check.Equal(Template,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(313)));
            Check.Equal(Quality,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(317)));
            Check.Equal((ushort)45,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(322)));
            for(int index=0;index<119;index++)if(index is not (>=0 and <=9) and not (11 or 12))Check.Equal(Raw()[index],bag.Body[311+index]);
        }
        var slot=await LocalEntryTests.ReadExpected(socket,0,14,sequence);
        Check.Equal(3+15*153,slot.Body.Length);Check.Equal((byte)3,slot.Body[0]);Check.Equal((ushort)15,BinaryPrimitives.ReadUInt16LittleEndian(slot.Body.AsSpan(1)));
        Check.Equal((ushort)12,BinaryPrimitives.ReadUInt16LittleEndian(slot.Body.AsSpan(3)));
        Check.Equal(worn?Template:uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(slot.Body.AsSpan(5)));
        if(worn){Check.Equal(Quality,BinaryPrimitives.ReadUInt32LittleEndian(slot.Body.AsSpan(9)));Check.Equal((ushort)45,BinaryPrimitives.ReadUInt16LittleEndian(slot.Body.AsSpan(14)));}
        var actor=await LocalEntryTests.ReadExpected(socket,0,2,sequence);var parsed=LocalEntryTests.WalkActor(actor.Body,1);
        Check.Equal(worn?1:0,parsed.Wear.Count);if(worn)Check.Equal(Template,parsed.Wear[12]);
        var appearance=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body,0);
        Check.Equal(parsed.Id,appearance.Id);
        Check.Equal(worn?Template:uint.MaxValue,appearance.Wear[12]);
    }
    private static async Task RejectedUnequip(Socket socket,ushort sequence,bool worn)
    {
        Check.Bytes(LocalAssetsPackets.MoveRejected(0,3),(await LocalEntryTests.ReadExpected(socket,1,19,sequence)).Body);
        foreach(var (list,slot,occupied) in new (byte,ushort,bool)[]{(0,9,!worn),(3,12,worn)})
        {
            byte[] update=(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body;
            Check.Equal(156,update.Length);Check.Equal(list,update[0]);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
            Check.Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(3)));
            Check.Equal(occupied?Template:uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(5)));
            if(occupied)
            {
                Check.Equal(Quality,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(9)));
                Check.Equal((ushort)45,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(14)));
                Check.Equal((byte)0xa5,update[53]);
            }
        }
    }
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"assets-tcp");Directory.CreateDirectory(folder);
        await using var database=await MySqlTestDatabase.CreateAsync();Guid databaseId;long generation;
        await using(var fixture=await Fixture.Create(folder,database))
        {
            databaseId=fixture.DatabaseId;generation=fixture.Lease.Generation;
            using var socket=await fixture.Open();await Enter(socket);var account=fixture.Account;
            // Fence the two corrections with a subsequent request, so a missing update fails immediately.
            await LocalEntryTests.Send(socket,19,Body(Move(29,destinationTemplate:Template+1)),29);
            await LocalEntryTests.Send(socket,19,Body(Move()),30);
            await RejectedUnequip(socket,29,worn:true);await ReadMove(socket,30,false);
            long revision=fixture.Account.Selected!.Revision;Check.Equal(account.Selected!.Revision+1,revision);
            await LocalEntryTests.Send(socket,19,Body(Move()),30);await ReadMove(socket,30,false);Check.Equal(revision,fixture.Account.Selected!.Revision);
            await AssertMoveAudit(database.Factory,revision,2);
            await fixture.Sessions.Last().SubmitAsync(new LocalPositionCommand(451,235,1));revision++;
            await LocalEntryTests.Send(socket,19,Body(Move()),30);
            await RejectedUnequip(socket,30,worn:false);
            Check.Equal(revision,fixture.Account.Selected!.Revision); // Another module's revision expires the immediate receipt.
            await LocalEntryTests.Send(socket,19,Body(Move(sequence:31)),31);
            await RejectedUnequip(socket,31,worn:false);Check.Equal(revision,fixture.Account.Selected!.Revision);
            var equip=Move(32,sourceTemplate:Template,destinationTemplate:0);
            await Sql(database.Factory,"CREATE TRIGGER reject_move_audit BEFORE INSERT ON local_inventory_audit FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='injected move audit failure'");
            await LocalEntryTests.Send(socket,19,Body(equip),32);
            Check.Bytes(LocalAssetsPackets.MoveRejected(0,3),(await LocalEntryTests.ReadExpected(socket,1,19,32)).Body);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
            Check.Equal((ushort)9,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Weapons.Single().Slot);
            await Sql(database.Factory,"DROP TRIGGER reject_move_audit");
            await Sql(database.Factory,"CREATE TRIGGER reject_asset_insert BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='injected TCP assets failure'");
            await LocalEntryTests.Send(socket,19,Body(equip),32);
            Check.Bytes(LocalAssetsPackets.MoveRejected(0,3),(await LocalEntryTests.ReadExpected(socket,1,19,32)).Body);
            Check.Equal(revision,fixture.Account.Selected!.Revision);Check.True(fixture.Account.Selected!.Weapon is null);
            await Sql(database.Factory,"DROP TRIGGER reject_asset_insert");
            await LocalEntryTests.Send(socket,19,Body(equip),32);await ReadMove(socket,32,true);
            Check.Equal(Instance,fixture.Account.Selected!.Weapon!.InstanceId);
            await LocalEntryTests.Send(socket,19,Body(Move(33)),33);await ReadMove(socket,33,false);
            revision=fixture.Account.Selected!.Revision;
            var staleSwap=Move(34,sourceTemplate:Template+1,destination:0,to:10,destinationTemplate:0);
            await LocalEntryTests.Send(socket,19,Body(staleSwap),34);
            Check.Bytes(LocalAssetsPackets.MoveRejected(0,0),(await LocalEntryTests.ReadExpected(socket,1,19,34)).Body);
            var corrected=(await LocalEntryTests.ReadExpected(socket,0,14,34)).Body;
            Check.Bytes(new PacketWriter().U8(0).U16(2).U16(9).U32(Template).U32(Quality).Bytes(),corrected[..13]);
            Check.Bytes(new PacketWriter().U16(10).U32(uint.MaxValue).Bytes(),corrected[156..162]);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
            await LocalEntryTests.Send(socket,19,Body(Move(33)),33);await ReadMove(socket,33,false);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
            await AssertMoveAudit(database.Factory,revision,6);
            var retired=fixture.Account;
            using var replacement=await fixture.Open();await Enter(replacement);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await fixture.Store.ReadAssetsAsync(retired,default));
            Check.True(fixture.Account.Selected!.Weapon is null);
            Check.Equal(Instance,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Weapons.Single().Weapon.InstanceId);
        }
        await using(var restarted=await Fixture.Create(folder,database,databaseId))
        {
            Check.Equal(databaseId,restarted.DatabaseId);Check.Equal(generation+1,restarted.Lease.Generation);
            using var socket=await restarted.Open();await Enter(socket);
            Check.True(restarted.Account.Selected!.Weapon is null);
            await LocalEntryTests.Send(socket,19,Body(Move(40,sourceTemplate:Template,destinationTemplate:0)),40);await ReadMove(socket,40,true);
            Check.Equal(Instance,restarted.Account.Selected!.Weapon!.InstanceId);
        }
    }
    private static async Task UncertainCommit()
    {
        var fault=new IOException("injected unknown asset commit");var store=new UnknownStore(fault);
        await using var owner=new GameSession(8,new LocalAssetsExecutor(store,new InitialExecutor()));
        await owner.SubmitAsync(new LocalLoginCommand());var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var error=await Capture();Check.True(ReferenceEquals(fault,error));
        Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>() is null);
        Check.True(ReferenceEquals(fault,owner.UncertainCommit!.Cause));
        async Task<Exception> Capture()
        {try{await owner.SubmitAsync(new LocalAssetsMoveCommand(Move()));}catch(Exception ex){return ex;}throw new InvalidOperationException("Unknown commit did not fault");}
    }
    private sealed class InitialExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("AssetsSyntheticOwner",new LocalEntryOutcome(LocalEntryStatus.TownReady,Account(Weapon()) with {OwnerGuid=context.SessionId},true)));
    }
    private sealed class UnknownStore(Exception fault) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>Task.FromResult(new LocalAssetsSnapshot(expected.OwnerGuid,expected.Epoch,expected.Selected!.Id,expected.Selected!.Revision,[new(Weapon(),3,12,Raw())]));
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {
            var selected=expected.Selected! with {Revision=next.Revision,Weapon=next.Equipped,Worn=next.Worn};
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new UnknownWrite(expected with {Selected=selected,Characters=[selected]},next,fault));
        }
    }
    private sealed class UnknownWrite(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Exception fault) : IPreparedLocalAssetsWrite
    {public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;public void Commit()=>throw fault;public void Dispose(){}}
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}
        public required MySqlWriteLease Lease {get;init;}
        public required Guid DatabaseId {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Entry {get;init;}
        public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];
        public LocalAccountSnapshot Account=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null).Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<Fixture> Create(string folder,MySqlTestDatabase database,Guid? restartDatabaseId=null)
        {
            MySqlWriteLease? lease=null;JsonLinesDiagnosticSink? sink=null;LocalEntryModule? entry=null;TcpServer? server=null;
            try
            {
                lease=restartDatabaseId is Guid existing
                    ?await MySqlWriteLease.AcquireAsync(database.Factory,existing,default)
                    :await MySqlLocalEntryTests.Activate(database);
                if(restartDatabaseId is null)await Seed(database.Factory,lease);
                var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
                Guid databaseId;
                await using(var db=await database.Factory.OpenAsync(default))
                    databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!.DatabaseId;
                sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));Fixture? fixture=null;
                var templates=new LocalEntryTests.SyntheticTemplates();
                entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
                server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalAssetsModule.Routes(entry.Routes()),false),sink,NullLogger.Instance,
                    ()=>{var owner=new GameSession(8,new ChannelEntryExecutor(new LocalAssetsExecutor(store,new LocalEntryExecutor(store,templates))));
                        fixture!.Sessions.Add(owner);return owner;},entry);
                fixture=new(){Store=store,Lease=lease,DatabaseId=databaseId,Server=server,Entry=entry,Sink=sink};
                await server.StartAsync();return fixture;
            }
            catch
            {
                try{if(server is not null)await server.DisposeAsync();}
                finally
                {
                    try{entry?.Dispose();if(sink is not null)await sink.DisposeAsync();}
                    finally{if(lease is not null)await lease.DisposeAsync();}
                }
                throw;
            }
        }
        public async Task<Socket> Open()
        {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await LocalEntryTests.ReadLogin(socket,Server.GamePort);return socket;}
        public async ValueTask DisposeAsync()
        {
            try{await Server.DisposeAsync();}
            finally
            {
                try{Entry.Dispose();await Sink.DisposeAsync();}
                finally{await Lease.DisposeAsync();}
            }
            Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(session=>session.Completion.IsCompleted));
        }
    }
}
