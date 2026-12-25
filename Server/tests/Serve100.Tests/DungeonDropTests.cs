using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic qualifications and independently owned MySQL schemas.
internal static partial class DungeonDropTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN Wisdom weekly account-common stone freezes its exact timed source and rejects other policies",WisdomWeeklyCommonPolicy);
        yield return("110CN B42 dungeon common pickup receipt rejects ordinary bag and out of range destinations",CommonPickupReceiptDestinations);
        yield return("110CN B37 dungeon adjacent Lost Land rooms keep separate box drops in both visit orders",LostLandBoxRoomKeys);
        yield return("110CN B37 dungeon Lost Land box replay requires the exact sealed room source and pickup grant",LostLandBoxReplayRules);
        yield return("Native special material replay requires exact deterministic room slot and grant",NativeMaterialReplay);
        yield return("Ordinary pickup projects every committed stack row once and retains full current replay recovery",OrdinaryProjection);
        yield return("Dungeon cinematic story layer pickup resolves layer room in active layer and base return while refusing unloaded layers",CinematicLayerPickup);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN Wisdom weekly account-common pickup preserves rollback expiry account revision replay and cold recovery",WisdomWeeklyCommonPickup);
        yield return("110CN B42 dungeon MySQL manual and automatic pickup notices track shared stones through merge and spent replay",CommonPickupNotices);
        yield return("110CN B37 dungeon MySQL Lost Land box repeated in one batch and after reload grants once",LostLandBoxPickup);
        yield return("Native special material MySQL batch and cold pickup commit exactly once",NativeMaterialPickup);
        yield return("Dungeon ground pickup commits equipment UID gold and complete permanent receipts once",PickupAndReceipt);
        yield return("Dungeon sealed equipment survives ground pickup rollback and durable replay",SealedAcquisition);
        yield return("Dungeon pickup refuses stale room owner capacity and source replacement and rolls SQL back",RefusalsAndRollback);
        yield return("Dungeon pickup requires hex rule provenance and intact committed ground qualification",QualificationReceipt);
        yield return("Dungeon actual committed pickup with lost COMMIT result retires owner and restores once",UnknownCommit);
        yield return("Dungeon timed selections freeze calendar and relative deadlines without reroll",TimedDeadlines);
        yield return("Dungeon timed pickup preserves expiry across rollback replay and durable reload",TimedPickup);
        yield return("Dungeon artifact pickup preserves complete special identity receipt rollback capacity and replay after move",ArtifactPickup);
        yield return("Dungeon artifact unknown commit retires owner and restores the one committed special grant",ArtifactUnknownCommit);
    }
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new string('A',64));
    private static readonly LocalDungeonDropReward Equipment=new(0,Weapon,345678901,45);
    private static readonly LocalDungeonDropReward Gold=new(17);
    private static async Task Sql(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var command=db.CreateCommand();command.CommandText=text;await command.ExecuteNonQueryAsync();
    }
    private static async Task<long> Scalar(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var command=db.CreateCommand();command.CommandText=text;return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
    private static LocalDungeonPickupCommand Pickup(uint objectKey)
    {
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,objectKey);
        for(int i=5;i<body.Length;i++)body[i]=checked((byte)i);
        return new(objectKey,body.ToImmutableArray());
    }
    private static void Rejected(CommandEffect effect)
    {
        Check.True(effect.Prepared is null);
        Check.Equal(LocalDungeonPickupStatus.Rejected,((LocalDungeonPickupOutcome)effect.Outcome!).Result);
    }
    private static Task PickupAndReceipt()=>PickupAndReceipt(false);
    private static async Task SealedAcquisition()
    {
        await PickupAndReceipt(true);
        await RefusalsAndRollback(true);
    }
    private static LocalDungeonDropReward EquipmentReward(bool sealedItem)=>sealedItem
        ?Equipment with {Template=Weapon with {PvfGiftItem=true,InitialSealed=true}}:Equipment;
    private static async Task PickupAndReceipt(bool sealedItem)
    {
        await using var fixture=await Fixture.Create([EquipmentReward(sealedItem),Gold]);
        var equipment=fixture.Run.GroundDrops.Values.Single(drop=>drop.Reward.Template is not null);
        var gold=fixture.Run.GroundDrops.Values.Single(drop=>drop.Reward.Template is null);
        var command=Pickup(equipment.ObjectKey);var before=fixture.Assets;
        var effect=await fixture.Execute(command);
        Check.True(effect.Prepared is not null);Check.True(fixture.Run.GroundDrops.ContainsKey(equipment.ObjectKey));
        Check.True(before.Weapons.IsEmpty);
        using(effect.Prepared!)
        {
            var proposed=(LocalDungeonPickupOutcome)effect.Prepared!.Success.Outcome!;
            Check.True(proposed.Granted is not null&&proposed.Granted.InstanceId!=Guid.Empty);
            Check.True(effect.Prepared.Commit() is null);fixture.Apply(proposed);
        }
        var weapon=fixture.Assets.Weapons.Single();var uid=weapon.Weapon.InstanceId;
        var acquired=LocalItemRules.All(fixture.Assets).Single();
        Check.Equal(sealedItem,acquired.Template.InitialSealed);
        Check.Equal(sealedItem?(byte)1:(byte)0,acquired.Attributes.Binding);
        Check.Equal(acquired.Attributes.Binding,acquired.Raw119[13]);
        Check.True(acquired.Attributes.MagicSeal is null&&acquired.Raw119.Skip(0x47).Take(16).All(value=>value==0));
        Check.Equal(acquired.Attributes.Binding,Serve100.Host.LocalDungeonDropsModule.Wire(equipment).Binding);
        Check.Equal(345678901U,weapon.Weapon.QualitySeed);Check.Equal((ushort)45,weapon.Weapon.Durability);
        Check.Equal((ushort)9,weapon.Slot);Check.Equal(1L,await Scalar(fixture.Database,"SELECT COUNT(*) FROM local_weapon_assets WHERE location=0 AND slot=9 AND quality_seed=345678901 AND durability=45"));
        Check.True(!fixture.Run.GroundDrops.ContainsKey(equipment.ObjectKey));Check.True(fixture.Run.GroundDrops.ContainsKey(gold.ObjectKey));
        var room=fixture.Run.Room!;string key=LocalDungeonDropRules.PickupKey(fixture.Run,room,equipment.ObjectKey);
        var receipt=fixture.Assets.Receipts[key];Check.Equal(uid,receipt.Grants.Single().InstanceId);
        var frozen=JsonSerializer.Deserialize<LocalDungeonPickupReceiptInput>(receipt.Input)!;
        Check.Bytes(command.CompleteBody.ToArray(),Convert.FromBase64String(frozen.Body));Check.Equal(equipment,frozen.Drop);
        var death=fixture.Assets.Receipts[equipment.DeathKey];
        Check.Equal("local100-ground-pickup/v2",frozen.Version);
        Check.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(death.Input))),frozen.DeathInput);
        Check.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(death.Result))),frozen.DeathResult);
        Check.True(receipt.Input.Length<death.Input.Length+death.Result.Length);
        string legacy=LocalDungeonDropRules.PickupInputLegacy(fixture.Account,fixture.Run,room,equipment,
            frozen.DropRuleHash,death,command);
        Check.Equal(legacy,LocalDungeonDropRules.PickupReplayInput(new LocalRewardReceipt(key,legacy,receipt.Result),
            fixture.Account,fixture.Run,room,equipment,frozen.DropRuleHash,death,command));
        Check.Equal(25U,fixture.Account.Selected!.Gameplay.Progression.Experience);
        await fixture.Commit(Pickup(gold.ObjectKey));
        Check.Equal(17L,fixture.Assets.Gold);Check.Equal(17L,await Scalar(fixture.Database,"SELECT gold FROM local_entry_characters"));
        Check.Equal(3,fixture.Assets.Receipts.Count);Check.True(fixture.Run.GroundDrops.IsEmpty);
        long revision=fixture.Account.Selected!.Revision;
        var replay=await fixture.Execute(command);Check.True(replay.Prepared is null);
        var outcome=(LocalDungeonPickupOutcome)replay.Outcome!;Check.Equal(LocalDungeonPickupStatus.Replay,outcome.Result);
        Check.Equal(uid,outcome.Granted!.InstanceId);Check.Equal(17L,outcome.Assets!.Gold);Check.True(outcome.StateChanges.IsEmpty);
        Check.Equal(revision,outcome.Account.Selected!.Revision);
        var changed=command.CompleteBody.ToArray();changed[^1]^=1;
        Rejected(await fixture.Execute(command with {CompleteBody=changed.ToImmutableArray()}));
        var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        var durableAssets=await fixture.Store.ReadAssetsAsync(durable,default);
        Check.True(LocalItemRules.Same(acquired,LocalItemRules.All(durableAssets).Single()));
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal(uid,durableAssets.Weapons.Single().Weapon.InstanceId);
        Check.Equal(17L,durableAssets.Gold);Check.Equal(receipt.Input,durableAssets.Receipts[key].Input);
        Check.Equal(receipt.Result,durableAssets.Receipts[key].Result);
    }
    private static Task RefusalsAndRollback()=>RefusalsAndRollback(false);
    private static async Task RefusalsAndRollback(bool sealedItem)
    {
        await using var fixture=await Fixture.Create([EquipmentReward(sealedItem),Gold]);
        var equipment=fixture.Run.GroundDrops.Values.Single(drop=>drop.Reward.Template is not null);
        var gold=fixture.Run.GroundDrops.Values.Single(drop=>drop.Reward.Template is null);
        var command=Pickup(equipment.ObjectKey);
        var source=fixture.Assets;var sourceRun=fixture.Run;
        var abandoned=await fixture.Execute(command);Check.True(abandoned.Prepared is not null);
        using(abandoned.Prepared!) { }
        Check.True(LocalItemRules.SameAssets(source,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Sql(fixture.Database,"CREATE TRIGGER reject_ground_weapon BEFORE INSERT ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic ground pickup failure'");
        Rejected(await fixture.Execute(command));
        Check.True(LocalItemRules.SameAssets(source,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Check.Equal(0L,await Scalar(fixture.Database,"SELECT COUNT(*) FROM local_weapon_assets"));Check.True(ReferenceEquals(sourceRun,fixture.Run));
        await Sql(fixture.Database,"DROP TRIGGER reject_ground_weapon");
        Rejected(await fixture.Execute(command,run:fixture.Run with {Phase=LocalDungeonPhase.Loading}));
        Rejected(await fixture.Execute(command,run:fixture.Run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}));
        Rejected(await fixture.Execute(command,run:fixture.Run with {Room=fixture.Run.Room! with {X=1}}));
        Rejected(await fixture.Execute(command,account:fixture.Account with {OwnerGuid=Guid.NewGuid()}));
        var character=fixture.Account.Selected!;
        var dead=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=0}}};
        Rejected(await fixture.Execute(command,account:fixture.Account with {Selected=dead,Characters=[dead]}));
        Rejected(await fixture.Execute(command with {CompleteBody=[]}));
        Rejected(await fixture.Execute(command with {ObjectKey=gold.ObjectKey}));
        var replacement=equipment with {Reward=equipment.Reward with {QualitySeed=1}};
        Rejected(await fixture.Execute(command,run:fixture.Run with {GroundDrops=fixture.Run.GroundDrops.SetItem(equipment.ObjectKey,replacement)}));
        var full=LocalAssetMutations.PlanGrant(fixture.Account,fixture.Assets,
            Enumerable.Range(0,32).Select(i=>new LocalAssetGrant(Weapon,1,new(checked((uint)(i+1)),45))).ToArray());
        await fixture.Save(full);Rejected(await fixture.Execute(command));
        Check.Equal((ushort)0,fixture.Assets.BagExpansion);Check.Equal(32,fixture.Assets.Weapons.Length);Check.True(fixture.Run.GroundDrops.ContainsKey(equipment.ObjectKey));
        await fixture.Save(LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],[],new(Gold:uint.MaxValue)));
        Rejected(await fixture.Execute(Pickup(gold.ObjectKey)));
        Check.Equal((long)uint.MaxValue,fixture.Assets.Gold);Check.Equal(1,fixture.Assets.Receipts.Count);
        Check.True(fixture.Run.GroundDrops.ContainsKey(gold.ObjectKey));
        using(var takeover=await fixture.Store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        Rejected(await fixture.Execute(Pickup(gold.ObjectKey)));
    }
    private static async Task QualificationReceipt()
    {
        await using var fixture=await Fixture.Create([Equipment]);var drop=fixture.Run.GroundDrops.Values.Single();
        var receipt=fixture.Assets.Receipts[drop.DeathKey];
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        foreach(var invalid in new[]
        {
            result with {DropRuleHash=new('Z',64)},
            result with {Drops=[drop with {OwnerActorKey=checked((ushort)(drop.OwnerActorKey+1))}]},
            result with {Drops=[drop with {ObjectKey=drop.ObjectKey+1}]},
            result with {Drops=[drop with {Reward=Equipment with {QualitySeed=0}}]},
            result with {Drops=Enumerable.Repeat(drop,17).ToImmutableArray()}
        })
        {
            var receipts=fixture.Assets.Receipts.SetItem(drop.DeathKey,receipt with {Result=JsonSerializer.Serialize(invalid)});
            await SaveReceipts(fixture,receipts);
            Rejected(await fixture.Execute(Pickup(drop.ObjectKey)));Check.True(fixture.Run.GroundDrops.ContainsKey(drop.ObjectKey));
            Check.Equal(0L,await Scalar(fixture.Database,"SELECT COUNT(*) FROM local_weapon_assets"));
        }
        await SaveReceipts(fixture,fixture.Assets.Receipts);
        var stack=new LocalItemTemplate(121,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new('A',64));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(new(1,stack)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ObjectKey(drop.MonsterActor,16));
        Check.True(LocalDungeonDropRules.ObjectKey(402,0)!=LocalDungeonDropRules.ObjectKey(403,0));
        await fixture.Commit(Pickup(drop.ObjectKey));Check.Equal(1,fixture.Assets.Weapons.Length);
    }
    private static async Task SaveReceipts(Fixture fixture,ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        await using var db=await fixture.Database.Factory.OpenAsync(default,dedicated:true);
        await ReceiptHistoryTestData.ReplaceAsync(db,fixture.Account.Selected!.Id,JsonSerializer.SerializeToUtf8Bytes(receipts));
    }
    private static async Task UnknownCommit()
    {
        var error=new IOException("Synthetic pickup COMMIT result lost after real MySQL commit");var bootstrap=new Bootstrap();
        await using var owner=new GameSession(4,bootstrap);
        await using var fixture=await Fixture.Create([Equipment],owner.Id);bootstrap.Attach(fixture,error);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticDungeonDropBootstrap"));
        var before=owner.Snapshot;var drop=fixture.Run.GroundDrops.Values.Single();
        Exception? observed=null;
        try{await owner.SubmitAsync(Pickup(drop.ObjectKey));}catch(Exception caught){observed=caught;}
        Check.True(ReferenceEquals(error,observed));Check.True(!owner.Snapshot.Active);
        Check.True(ReferenceEquals(error,owner.UncertainCommit!.Cause));
        Check.True(ReferenceEquals(before.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Weapons.IsEmpty);
        Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.ContainsKey(drop.ObjectKey));
        var reopened=await fixture.ColdStoreAsync();
        var durable=await reopened.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        var assets=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(1,assets.Weapons.Length);Check.Equal(2,assets.Receipts.Count);
        string key=LocalDungeonDropRules.PickupKey(fixture.Run,fixture.Run.Room!,drop.ObjectKey);
        Check.Equal(assets.Weapons.Single().Weapon.InstanceId,assets.Receipts[key].Grants.Single().InstanceId);
        Check.Equal(25U,durable.Selected!.Gameplay.Progression.Experience);
        using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();durable=login.Proposed;}
        using(var select=await reopened.PrepareSaveAsync(durable,durable with {Phase=LocalEntryPhase.TownReady,Selected=durable.Characters.Single()},false,default))
        {select.Commit();durable=select.Proposed;}
        fixture.Account=durable;fixture.Assets=await reopened.ReadAssetsAsync(durable,default);
        await fixture.IssueSource([Equipment],403);
        Check.True(fixture.Run.GroundDrops.Keys.All(objectKey=>objectKey!=drop.ObjectKey));
        Rejected(await fixture.Execute(Pickup(drop.ObjectKey)));
        Check.Equal(1,fixture.Assets.Weapons.Length);
        await fixture.Commit(Pickup(fixture.Run.GroundDrops.Keys.Single()));
        Check.Equal(2,fixture.Assets.Weapons.Length);Check.Equal(2L,await Scalar(fixture.Database,"SELECT COUNT(*) FROM local_weapon_assets"));
        Check.True(fixture.Assets.Weapons.Select(row=>row.Weapon.InstanceId).Distinct().Count()==2);
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}
        public required MySqlTestDatabase Database {get;init;}
        public required MySqlWriteLease Lease {get;init;}
        public required LocalAccountSnapshot Account {get;set;}
        public LocalAssetsSnapshot Assets {get;set;}=null!;
        public LocalDungeonState Run {get;set;}=null!;
        public TimeProvider Clock {get;init;}=TimeProvider.System;
        public static async Task<Fixture> Create(ImmutableArray<LocalDungeonDropReward> rewards,
            Guid owner=default,TimeProvider? clock=null)
        {
            var database=await MySqlTestDatabase.CreateAsync();MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                return await Seed(database,lease,rewards,owner,clock);
            }
            catch
            {
                try{if(lease is not null)await lease.DisposeAsync();}
                finally{await database.DisposeAsync();}
                throw;
            }
        }
        private static async Task<Fixture> Seed(MySqlTestDatabase database,MySqlWriteLease lease,
            ImmutableArray<LocalDungeonDropReward> rewards,Guid owner,TimeProvider? clock)
        {
            var store=new MySqlStateStore(lease);
            LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(owner==Guid.Empty?Guid.NewGuid():owner,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
            using(var write=await store.PrepareCreateAsync(account,"DropTest",template,1,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {write.Commit();account=write.Proposed;}
            var fixture=new Fixture{Database=database,Lease=lease,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,default),Clock=clock??TimeProvider.System};
            await fixture.IssueSource(rewards,402);return fixture;
        }
        public async Task<MySqlStateStore> ColdStoreAsync()
        {
            await Database.Factory.ClearPoolAsync();
            return new MySqlStateStore(Lease);
        }
        public async ValueTask DisposeAsync()
        {
            try{await Lease.DisposeAsync();}
            finally{await Database.DisposeAsync();}
        }
        public async Task IssueSource(ImmutableArray<LocalDungeonDropReward> rewards,ushort actor)
        {
            var room=new LocalDungeonRoom(0,0,100,[new(1,5,0),new(2,5,0)]);
            var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64)};
            Run=new(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3U],definition)
            {RunId=Guid.NewGuid(),ActorFirst=actor,RewardLevel=1,Room=room,DeadActors=ImmutableHashSet.Create(actor),
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),MonsterExperienceTotals=[25,0,0,0]};
            var selected=Account.Selected!;
            var drops=LocalDungeonDropRules.Freeze(Run,room,actor,selected.Id,rewards,Clock.GetUtcNow());
            Run=Run with {GroundDrops=drops.ToImmutableDictionary(drop=>drop.ObjectKey)};
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),selected.Id);
            var command=new LocalDungeonDeathCommand(actor,selected.Id,body.ToImmutableArray());
            string input=LocalDungeonCombatRules.Input(Account,Run,room,actor,room.Monsters[0],command,new('E',64),25);
            string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,25,false,false,
                LocalDungeonCombatRules.RoomMaps(room),0,Run.MonsterExperienceTotals){Drops=drops,DropRuleHash=new('D',64)});
            var next=LocalAssetMutations.PlanChange(Account,Assets,[],[],new(),new(LocalDungeonCombatRules.DeathKey(Run,room,actor),input,result));
            var character=selected with {Gameplay=selected.Gameplay with
                {Progression=selected.Gameplay.Progression with {Experience=checked(selected.Gameplay.Progression.Experience+25)}}};
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,character,next,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalDungeonState? run=null)=>new(Account.OwnerGuid,
            new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account??Account)
                .Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),run??Run)));
        public ValueTask<CommandEffect> Execute(LocalDungeonPickupCommand command,LocalAccountSnapshot? account=null,LocalDungeonState? run=null)
            =>new LocalDungeonPickupExecutor(Store,new FoundationExecutor(),Clock).ExecuteAsync(command,Context(account,run),default);
        public void Apply(LocalDungeonPickupOutcome outcome){Account=outcome.Account;Assets=outcome.Assets!;Run=outcome.Run;}
        public async Task Commit(LocalDungeonPickupCommand command)
        {
            var effect=await Execute(command);Check.True(effect.Prepared is not null);
            using(effect.Prepared!)
            {var outcome=(LocalDungeonPickupOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);Apply(outcome);}
        }
        public async Task Save(LocalAssetsSnapshot next)
        {
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,Account.Selected!,next,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
    }
    private sealed record SeedOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run];}
    private sealed class Bootstrap : ICommandExecutor
    {
        private Fixture _fixture=null!;
        private LocalDungeonPickupExecutor _pickup=null!;
        public void Attach(Fixture fixture,Exception fault)
        {
            _fixture=fixture;
            _pickup=new LocalDungeonPickupExecutor(new CommitLostStore(fixture.Store,fault),new FoundationExecutor());
        }
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand
                ?ValueTask.FromResult(new CommandEffect("SyntheticDungeonDropBootstrap",new SeedOutcome(_fixture)))
                :_pickup.ExecuteAsync(command,context,token);
    }
    private sealed class CommitLostStore(MySqlStateStore actual,Exception fault) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new CommitLostWrite(await actual.PrepareGameplayChangeAsync(expected,before,character,next,token),fault);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonPickupAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new CommitLostWrite(await actual.PrepareDungeonPickupAsync(expected,before,character,next,token),fault);
    }
    private sealed class CommitLostWrite(IPreparedLocalAssetsWrite actual,Exception fault) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
        public void Commit(){actual.Commit();throw fault;}
        public void Dispose()=>actual.Dispose();
    }
}
