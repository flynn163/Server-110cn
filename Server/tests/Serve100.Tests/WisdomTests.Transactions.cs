using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private sealed class WisdomTowns(int gate=LocalWisdomRules.Gate):ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>gate;
    }
    private sealed class WisdomDungeon(LocalDungeonDefinition definition,int entryGate=LocalWisdomRules.Gate):ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate!=entryGate?[]:
            gate==LocalWisdomRules.Client110Gate?[LocalWisdomRules.Dungeon,100003295u,100003221u]:[LocalWisdomRules.Dungeon];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==entryGate&&id==LocalWisdomRules.Dungeon?definition:null;
        public LocalDungeonDefinition? GetWisdomForCharacter(int gate,LocalCharacter character,byte difficulty,uint seed,bool potionBoost)
            =>potionBoost&&definition.WisdomReward?.Policy==LocalWisdomRules.PotionPolicy?Get(gate,LocalWisdomRules.Dungeon,character.Level):null;
    }
    private sealed class WisdomExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint m,uint p,uint t,decimal f)=>1;}
    private sealed class WisdomDrops(LocalWisdomReward? plan=null):ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>plan is not null?LocalWisdomRules.PhaseRewards(plan,run.Definition!.Difficulty,monster.HellPhase):monster.HellPhase==3?[new(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45),
                new(0,new(490020105,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('F',64))
                    {PvfGiftItem=true,WeeklyDeletionDay=4}){StackCount=1,PvfDungeonReward=true}]:[];
    }
    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("MySQL Wisdom performance TCP",()=>NativeEntryOptionsTcp(false,true,true));
        yield return ("MySQL Wisdom entry and pillar deaths preserve SQL rollback, replay and reconnect", Transactions);
        yield return ("MySQL Wisdom double equipment pillar preserves rollback, pickup replay and reconnect", () => Transactions(true));
        yield return ("MySQL Wisdom limited stones preserve entry death rollback replay and cold recovery", () => Transactions(false,true));
        yield return ("MySQL Wisdom boss world materials preserve death rollback pillar pickup replay and cold recovery", () => Transactions(true,world:true));
        yield return ("MySQL Wisdom buff solo entry preserves five-entry debit rollback and replay", () => Transactions(false,potion:true));
        yield return ("MySQL crafted Wisdom tracker records the timed source with entry rollback and replay",
            () => Transactions(false,potion:true,potionSource:LocalWisdomBuffPotionRules.TrackingItem));
    }

    private static Task Transactions()=>Transactions(false);
    private sealed class WisdomBossWorldMaterials:ILocalAwakeningMaterialDropCatalog
    {
        public string Hash=>new('4',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>monster.HellPhase==3?[new(0,new(3052,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('5',64)))]:[];
    }
    private static async Task Transactions(bool boosted,bool limited=false,bool world=false,bool potion=false,uint potionSource=LocalWisdomBuffPotionRules.Item)
    {
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"WISDOM",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        if(potion)
        {
            var changed=LocalWisdomBuffPotionRules.Activate(account.Selected!,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),potionSource);
            using var write=await store.PrepareGameplayChangeAsync(account,assets,changed,assets,default);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
            var activated=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(activated.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        var materials=limited?ImmutableArray.Create(new LocalWisdomMaterial(LocalWisdomRules.Ticket,new('C',64)),
            new LocalWisdomMaterial(490018956,new('C',64)),new LocalWisdomMaterial(490705624,new('C',64))):default;
        var stone=new LocalItemTemplate(limited?490705624:LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
        if(limited)stone=stone with {PvfGiftItem=true,ResourceExpiration=DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds()};
        var stoneRaw=new byte[119];
        if(limited)BinaryPrimitives.WriteInt32LittleEndian(stoneRaw.AsSpan(56,4),checked((int)stone.ResourceExpiration!.Value));
        var funded=LocalAssetMutations.PlanChange(account,assets,[],[new(stone,36,new(0,0,ExpiresAt:stone.ResourceExpiration),stoneRaw.ToImmutableArray())],new());
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,funded,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        if(potion)
        {
            var potionReloaded=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(potionReloaded.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        Guid stoneUid=LocalItemRules.All(assets).Single().InstanceId;
        var pass=new LocalItemAsset(Guid.NewGuid(),new(490014522,LocalItemKind.Stackable,65,120,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('F',64)),
            1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var withPass=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Append(pass));
        Check.Equal(pass.InstanceId,LocalWisdomRules.EntryDebits(withPass,18,[new(490014522,1)],materials).Single().InstanceId);
        var lockedPass=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Append(pass with {Attributes=pass.Attributes with {Locked=true}}));
        Check.Equal(stoneUid,LocalWisdomRules.EntryDebits(lockedPass,18,[new(490014522,1)],materials).Single().InstanceId);
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},new(109010702,5,0){HellPhase=8}]);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
            {Rooms=[room],EntryTicketCount=18,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),DisableClearReward=true,
                SelectableDifficulties=[0,1],WisdomReward=new(LocalWisdomRules.Policy,new('D',64),999999,0,null),WisdomMaterials=materials};
        if(potion)definition=definition with {WisdomReward=new(LocalWisdomRules.PotionPolicy,new('D',64),999999,0,null)};
        if(boosted)
        {
            var epic=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45);
            var mythicTemplate=new LocalItemTemplate(121,LocalItemKind.Equipment,9,64,14,1,45,100,ushort.MaxValue,new('C',64))
                {WornSlotIsNative=true,MythologyHash=new('A',64),MythologyOptions=3};
            var mythic=new LocalDungeonDropReward(0,mythicTemplate,123,45){Mythology=new(new('A',64),3,1,2,3)};
            var weeklyReward=new LocalDungeonDropReward(0,new(490020105,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('F',64))
                {PvfGiftItem=true,WeeklyDeletionDay=4}){StackCount=1,PvfDungeonReward=true};
            definition=definition with {WisdomReward=new(HalfMythicPolicy,new('D',64),0,3,mythic)
                {PillarRewards=true,ExtraEpic=epic,NormalMaterials=[weeklyReward],AdventureMaterials=[weeklyReward]}};
        }
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Selecting,182,[LocalWisdomRules.Dungeon]);
        LocalDungeonSettlementState settlementState=LocalDungeonSettlementState.Empty;
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)
            .Add(typeof(LocalDungeonSettlementState),settlementState)));
        void Apply(IModuleOutcome outcome)
        {
            foreach(var state in outcome.StateChanges)
                switch(state){case LocalAccountSnapshot next:account=next;break;case LocalAssetsSnapshot next:assets=next;break;case LocalDungeonState next:run=next;break;
                    case LocalDungeonSettlementState next:settlementState=next;break;}
        }
        async Task<IModuleOutcome> Commit(ICommandExecutor executor,SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,Context(),default);
            if(effect.Prepared is null){Apply(effect.Outcome!);return effect.Outcome!;}
            using var prepared=effect.Prepared;var failure=prepared.Commit();var outcome=(failure??prepared.Success).Outcome!;
            if(failure is null)Apply(outcome);return outcome;
        }
        async Task Sql(string sql)
        {
            await using var db = await database.Factory.OpenAsync(default);
            using var command = db.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
        async Task<string> Durable()
        {
            await using var db = await database.Factory.OpenAsync(default);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true);
            using var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                SELECT * FROM local_entry_accounts ORDER BY account;
                SELECT * FROM local_entry_characters ORDER BY id;
                SELECT * FROM local_character_receipts ORDER BY character_id;
                SELECT * FROM local_item_assets ORDER BY instance_id;
                SELECT * FROM local_weapon_assets ORDER BY instance_id;
                SELECT * FROM local_asset_uid_registry ORDER BY uid;
                SELECT * FROM local_asset_position_registry ORDER BY account,location,slot;
                """;
            var facts = new List<string>();
            await using (var rows = await command.ExecuteReaderAsync())
            {
                do
                {
                    facts.Add("table");
                    while (await rows.ReadAsync())
                    {
                        var fields = new object[rows.FieldCount];
                        rows.GetValues(fields);
                        facts.Add(JsonSerializer.Serialize(fields.Select(field => field is DBNull ? null : field)));
                    }
                } while (await rows.NextResultAsync());
            }
            await tx.CommitAsync();
            return string.Join('\n', facts);
        }
        var entry=new LocalDungeonExecutor(store,new WisdomTowns(),new WisdomDungeon(definition),new FoundationExecutor(),store,clientDelegatedCombat:true);
        var enter=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0);
        var nonpersistent=new LocalDungeonExecutor(store,new WisdomTowns(),new WisdomDungeon(definition),new FoundationExecutor(),clientDelegatedCombat:true);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)await Commit(nonpersistent,enter)).Result);
        string before = await Durable();
        await Sql("""
            CREATE TRIGGER abort_wisdom BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='wisdom rollback'
            """);
        try{Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)await Commit(entry,enter)).Result);}
        catch(LocalEntryPersistenceException){}
        var cold=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(account.Selected!.Revision,cold.Selected!.Revision);Check.Equal((uint)36,LocalItemRules.All(await store.ReadAssetsAsync(cold,default)).Single().Count);
        Check.Equal(before, await Durable());
        Check.Equal(LocalDungeonPhase.Selecting,run.Phase);await Sql("DROP TRIGGER abort_wisdom");
        if(potion)
        {
            Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(account.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            Check.Equal((byte)5,LocalWisdomBuffPotionRules.Remaining(cold.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)await Commit(entry,enter)).Result);
        Check.Equal((ushort)148,account.Selected!.Gameplay.Progression.Fatigue);Check.Equal((uint)18,LocalItemRules.All(assets).Single().Count);
        Check.Equal(stoneUid,LocalItemRules.All(assets).Single().InstanceId);Check.Equal(1,assets.Receipts.Count(pair=>pair.Key.StartsWith("wisdom-entry:")));
        if(potion)
        {
            Check.Equal((byte)4,LocalWisdomBuffPotionRules.Remaining(account.Selected!.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            var input=JsonSerializer.Deserialize<LocalWisdomEntryInput>(assets.Receipts[LocalWisdomRules.EntryKey(run.RunId)].Input)!;
            Check.Equal((byte)5,input.Potion!.Before);Check.Equal((byte)4,input.Potion.After);
            Check.Equal(potionSource==LocalWisdomBuffPotionRules.Item?0u:potionSource,input.Potion.SourceTemplate);
            Check.Equal(account.Selected!.Gameplay.WisdomBuffPotion!.ResetAt,input.Potion.ResetAt);
        }
        if(limited)
        {
            var admission=JsonSerializer.Deserialize<LocalWisdomEntryInput>(assets.Receipts[$"wisdom-entry:{run.RunId:N}"].Input)!;
            Check.True(admission.Materials.SequenceEqual(materials));Check.Equal(stone.TemplateId,admission.Debits.Single().Expected!.Template.TemplateId);
            Check.Equal(stone.ResourceExpiration,admission.Debits.Single().Expected!.Attributes.ExpiresAt);
        }
        long revision=account.Selected.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,((LocalDungeonOutcome)await Commit(entry,enter)).Result);Check.Equal(revision,account.Selected.Revision);
        if(potion)Check.Equal((byte)4,LocalWisdomBuffPotionRules.Remaining(account.Selected.Gameplay,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)await Commit(entry,new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonPhase.Ready,run.Phase);
        var settlement=new LocalDungeonSettlementExecutor(store,store,new LocalRevivalExecutor(store,new FoundationExecutor()));
        var exit=new LocalDungeonSettlementExitCommand(1,2,ImmutableArray.Create((byte)1,(byte)2));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,exit)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,
            new LocalDungeonPlayResultCommand(0,new byte[42].ToImmutableArray()))).Result);
        var combat=new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),new LocalGameplayRulesTests.ProgressionCatalog(),
            new WisdomExperience(),new FoundationExecutor(),true,new WisdomDrops(boosted?definition.WisdomReward:null),materialDrops:world?new WisdomBossWorldMaterials():LocalAwakeningMaterialDropCatalog.Parse(
                AwakeningMaterialResourceTests.Source(),new uint[]{3051,3052}.Select(id=>new LocalItemTemplate(id,LocalItemKind.Stackable,121,176,
                    ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64))),[definition with {WisdomReward=null}]));
        ushort first=LocalDungeonNavigation.ActorBase(run);
        var objectBody=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(objectBody,account.Selected!.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(objectBody.AsSpan(2),first);
        revision=account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,((LocalDungeonSettlementOutcome)await Commit(settlement,
            new LocalDungeonBossConfirmationCommand(first,account.Selected.Id,objectBody.ToImmutableArray()))).Result);
        Check.Equal(revision,account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.ConfirmationSkipped,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonTryConfirmPendingCommand())).Result);
        LocalDungeonDeathCommand Death(ushort actor,ushort owner)
        {var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);return new(actor,owner,body.ToImmutableArray());}
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+1),account.Selected.Id))).Result);
        var firstDeath=(LocalDungeonCombatOutcome)await Commit(combat,Death(first,account.Selected.Id));
        Check.True(firstDeath.Result==LocalDungeonCombatStatus.Accepted,firstDeath.Reason??"First Wisdom phase was rejected");
        var boss=Death((ushort)(first+1),account.Selected.Id);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+2),ushort.MaxValue))).Result);
        before = await Durable();
        await Sql("""
            CREATE TRIGGER abort_wisdom_death BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='wisdom death rollback'
            """);
        try{Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)await Commit(combat,boss)).Result);}
        catch(LocalEntryPersistenceException){}
        Check.Equal(before, await Durable());
        Check.True(!run.DeadActors.Contains((ushort)(first+1)));Check.True(run.GroundDrops.IsEmpty);await Sql("DROP TRIGGER abort_wisdom_death");
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)await Commit(combat,boss)).Result);
        if(boosted)Check.True(run.GroundDrops.Values.All(drop=>drop.Reward.Template!.TemplateId==490020105||world&&drop.Reward.Template!.TemplateId==3052));
        if(world)Check.Equal(1,run.GroundDrops.Values.Count(drop=>drop.Reward.Template!.TemplateId==3052));
        var weekly=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==490020105);
        Check.True(weekly.Reward.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());revision=account.Selected.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)await Commit(combat,boss)).Result);Check.Equal(revision,account.Selected.Revision);
        if(boosted)
        {
            var enabled=run;run=run with {Definition=run.Definition! with {DisableDrops=true}};before=await Durable();
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+2),ushort.MaxValue))).Result);
            Check.Equal(before,await Durable());Check.True(!run.DeadActors.Contains((ushort)(first+2)));run=enabled;
            before=await Durable();
            await Sql("CREATE TRIGGER abort_wisdom_pillar BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='wisdom pillar rollback'");
            try{Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)await Commit(combat,new LocalDungeonDrainCleanupCommand(run.RunId,(ushort)(first+2)))).Result);}
            catch(LocalEntryPersistenceException){}
            finally{await Sql("DROP TRIGGER abort_wisdom_pillar");}
            Check.Equal(before,await Durable());Check.True(!run.DeadActors.Contains((ushort)(first+2)));
            Check.True(run.GroundDrops.Values.All(drop=>drop.Reward.Template!.TemplateId==490020105||world&&drop.Reward.Template!.TemplateId==3052));
        }
        var clear=(LocalDungeonCombatOutcome)await Commit(combat,new LocalDungeonDrainCleanupCommand(run.RunId,(ushort)(first+2)));
        Check.Equal(LocalDungeonCombatStatus.Accepted,clear.Result);Check.True(clear.DungeonClearCommitted);
        var ground=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==120);
        Check.Equal(boosted?(ushort)(first+2):(ushort)(first+1),ground.MonsterActor);
        if(boosted)Check.True(clear.Drops.All(drop=>drop.MonsterActor==first+2));
        Check.True(run.DungeonCleared);
        var clearReplay=(LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+2),ushort.MaxValue));
        Check.Equal(LocalDungeonCombatStatus.Replay,clearReplay.Result);Check.True(!clearReplay.DungeonClearCommitted);
        revision=account.Selected.Revision;
        Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)await Commit(new LocalRevivalExecutor(store,new FoundationExecutor()),
            new LocalPlayerDeathCommand(10,20,account.Selected.Id))).Result);
        Check.True(run.Death is null);Check.Equal(revision,account.Selected.Revision);
        var resultBody=new byte[42].ToImmutableArray();
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonPlayResultCommand(1,resultBody))).Result);
        var finish=(LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonPlayResultCommand(0,resultBody));
        Check.Equal(LocalDungeonSettlementStatus.NoResult,finish.Result);Check.True(finish.Apply&&settlementState.ResultSent);
        var finishReplay=(LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonPlayResultCommand(0,resultBody));
        Check.Equal(LocalDungeonSettlementStatus.NoResult,finishReplay.Result);Check.True(!finishReplay.Apply);
        Check.Equal(revision,account.Selected.Revision);
        Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
        var pickupBody=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,ground.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(ground.ObjectKey,pickupBody.ToImmutableArray());
        var pickups=new LocalDungeonPickupExecutor(store,new FoundationExecutor());
        Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,pickup)).Result);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,pickup)).Result);
        if(boosted)
        {
            var mythic=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==121);
            BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,mythic.ObjectKey);
            var second=new LocalDungeonPickupCommand(mythic.ObjectKey,pickupBody.ToImmutableArray());
            Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,second)).Result);
            Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,second)).Result);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,weekly.ObjectKey);
        var weeklyPickup=new LocalDungeonPickupCommand(weekly.ObjectKey,pickupBody.ToImmutableArray());
        Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,weeklyPickup)).Result);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,weeklyPickup)).Result);
        if(world)
        {
            var material=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==3052);
            BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,material.ObjectKey);
            var materialPickup=new LocalDungeonPickupCommand(material.ObjectKey,pickupBody.ToImmutableArray());
            Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,materialPickup)).Result);
            Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,materialPickup)).Result);
        }
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonFreeCardCommand())).Result);
        var clearedRun=run;
        Check.Equal(LocalDungeonSettlementStatus.ChoicePreview,((LocalDungeonSettlementOutcome)await Commit(settlement,
            new LocalDungeonSettlementExitCommand(2,2,ImmutableArray.Create((byte)2,(byte)2,(byte)1)))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,((LocalDungeonSettlementOutcome)await Commit(settlement,exit)).Result);
        Check.Equal(LocalDungeonPhase.Idle,run.Phase);Check.True(!settlementState.ResultSent);
        revision=account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,((LocalDungeonSettlementOutcome)await Commit(settlement,exit)).Result);
        Check.Equal(revision,account.Selected.Revision);
        var reopened = new MySqlStateStore(lease);
        cold=await reopened.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var saved=await reopened.ReadAssetsAsync(cold,default);Check.Equal((uint)18,LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==stone.TemplateId).Count);
        Check.Equal(1,LocalItemRules.All(saved).Count(item=>item.Template.TemplateId==120&&item.InstanceId!=Guid.Empty));
        if(boosted)
        {
            var mythic=LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==121);
            Check.Equal(definition.WisdomReward!.Reward!.Mythology,mythic.Attributes.Mythology);
            Check.True(mythic.InstanceId!=Guid.Empty);
            Check.True(mythic.InstanceId!=LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==120).InstanceId);
        }
        var savedWeekly=LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==490020105);
        if(world)Check.Equal(1U,LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==3052).Count);
        Check.Equal(weekly.Reward.ExpiresAt,savedWeekly.Attributes.ExpiresAt);
        Check.Equal(checked((int)weekly.Reward.ExpiresAt!.Value),BinaryPrimitives.ReadInt32LittleEndian(savedWeekly.Raw119.AsSpan(56,4)));
        Check.Equal(1,saved.Receipts.Count(pair=>pair.Key.StartsWith("wisdom-entry:")));
        LocalWisdomRules.RequireEntry(saved,clearedRun);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(saved,clearedRun with {Seed=clearedRun.Seed+1}));

        await reopened.ReleaseOwnerAsync(cold.OwnerGuid, default);
        var replacement = MySqlLocalEntryTests.Commit(await reopened.PrepareLoginAsync(Guid.NewGuid(), default));
        replacement = MySqlLocalEntryTests.Commit(await reopened.PrepareSaveAsync(replacement,
            replacement with { Phase = LocalEntryPhase.TownReady, Selected = replacement.Characters.Single() }, false, default));
        var restored = await reopened.ReadAssetsAsync(replacement, default);
        Check.Equal(saved.Revision, restored.Revision);
        Check.Equal(saved.AccountRevision, restored.AccountRevision);
        var expectedItems = LocalItemRules.All(saved).OrderBy(item => item.InstanceId).ToArray();
        var restoredItems = LocalItemRules.All(restored).OrderBy(item => item.InstanceId).ToArray();
        Check.Equal(expectedItems.Length, restoredItems.Length);
        Check.True(expectedItems.Zip(restoredItems).All(pair => LocalItemRules.Same(pair.First, pair.Second)));
        Check.Equal(saved.Receipts.Count, restored.Receipts.Count);
        Check.True(saved.Receipts.All(pair => restored.Receipts.TryGetValue(pair.Key, out var receipt) && LocalItemRules.SameReceipt(pair.Value, receipt)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () => await reopened.ReadAssetsAsync(cold, default));
    }
}
