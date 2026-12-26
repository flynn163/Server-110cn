using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    // Synthetic wins exercise material receipts and pickup paths; resource
    // tests verify the separate, user-authorized A21 probability implementation.
    private sealed class WinningSeals : ILocalAwakeningMaterialDropCatalog
    {
        public string Hash=>new('F',64);
        public int Calls {get;private set;}
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return [new(0,SealTemplate(monster.Level<=40?3051U:3052U))];}
    }
    internal static LocalItemTemplate SealTemplate(uint id)=>new(id,LocalItemKind.Stackable,121,176,
        ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64));
    private static LocalDungeonDefinition SealDungeon(params LocalDungeonMonster[] monsters)=>new(3,1,0,1,0,new(0,0,100,monsters.ToImmutableArray()))
        {Rooms=[new(1,0,101,[new(103,5,3)])],ResourceHash=Hash,UsesOrdinaryRewards=false};

    private static Task<ushort> SeedSealInventory(Fixture f,params LocalAssetGrant[] grants)
        =>SeedSealInventory(f,(_,_)=>grants);
    private static async Task<ushort> SeedSealInventory(Fixture f,Func<LocalAccountSnapshot,LocalAssetsSnapshot,LocalAssetGrant[]> grants)
    {
        using var created=await f.Open();await LocalEntryTests.List(created);
        ushort id=await LocalEntryTests.Create(created,"SEALTCP",2);
        created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        LocalAccountSnapshot seed;
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),f.Token)){login.Commit();seed=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(seed,seed with {Phase=LocalEntryPhase.TownReady,Selected=seed.Characters.Single()},false,f.Token))
        {select.Commit();seed=select.Proposed;}
        var initial=await f.Store.ReadAssetsAsync(seed,f.Token);
        var next=LocalAssetMutations.PlanGrant(seed,initial,grants(seed,initial));
        using(var write=await f.Store.PrepareGameplayChangeAsync(seed,initial,seed.Selected!,next,f.Token))
        {write.Commit();seed=write.ProposedAccount;}
        await f.Store.ReleaseOwnerAsync(seed.OwnerGuid,f.Token);return id;
    }

    private sealed class ThreeSeals : ILocalAwakeningMaterialDropCatalog
    {
        public string Hash=>new('F',64);
        public int Calls {get;private set;}
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return actor==402?[new(0,SealTemplate(3051)),new(0,SealTemplate(3052)),new(0,SealTemplate(3051))]:[];}
    }
    private static async Task A21MultipleSeals()
    {
        foreach(var (clearRewards,difficulty) in new[]{(false,(byte)0),(true,(byte)0),(false,(byte)1)})
        {
            bool ordinary=clearRewards||difficulty!=0;
            var seals=new ThreeSeals();var definition=SealDungeon(new(101,5,0),new(102,105,0)) with
                {UsesOrdinaryRewards=clearRewards,Difficulty=difficulty};
            await using var f=await Fixture.Create(materials:seals,definition:definition,ordinaryDrops:ordinary);
            ushort id=await SeedSealInventory(f,new LocalAssetGrant(SealTemplate(3051),5,new(0,0)));
            using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6,difficulty:difficulty);
            Guid uid=f.Assets.Items.Single().InstanceId;byte[] death=Death(402,id);
            await SealFailure(f,true);await LocalEntryTests.Send(socket,39,death,20);
            Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);await SealFailure(f,false);
            Check.True(f.Run.DeadActors.IsEmpty&&f.Run.GroundDrops.IsEmpty);Check.Equal(1,seals.Calls);
            byte[] notice=await Kill(socket,death,22,10);int start=ordinary?1:0;
            Check.Equal(8+127*(start+3),notice.Length);Check.Equal((ushort)(start+3),BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(2)));
            uint[] ids=[3051,3052,3051];
            for(int i=0;i<3;i++)
            {
                int row=start+i;Check.Equal(LocalDungeonDropRules.ObjectKey(402,row),BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(4+127*row)));
                Check.Bytes(Core((ushort)(row+1),ids[i],1,0),notice.AsSpan(8+127*row,119).ToArray());
            }
            string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,402);var receipt=f.Assets.Receipts[key];
            var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;var proof=frozen.MaterialPolicy!;
            Check.Equal(LocalAwakeningMaterialDropRules.Policy,proof.Policy);Check.Equal(start,proof.FirstDrop);Check.Equal(3,proof.Count);
            Check.Equal(ordinary?f.Drops.Hash:"",proof.OrdinaryHash);Check.Equal(seals.Hash,proof.MaterialHash);
            Check.Equal(start+3,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402).Drops.Length);
            if(!clearRewards&&ordinary)
            {
                Check.True(!f.Run.Definition!.UsesOrdinaryRewards&&f.Run.Definition.AllowsOrdinaryMonsterDrops);
                foreach(var denied in new[]{f.Run.Definition with {Difficulty=0},f.Run.Definition with {UsesOrdinaryMonsterDrops=false}})
                    Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,
                        f.Run with {Definition=denied},f.Run.Room!,402));
            }
            var historical=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with {Result=JsonSerializer.Serialize(frozen with
                {MaterialPolicy=proof with {Policy="AwakeningSeals/v3;user-authorized-A21-port;independent-plus-world",SelectionHash=null}})})};
            Check.Equal(start+3,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,historical,f.Run,f.Run.Room!,402).Drops.Length);
            foreach(var invalid in new[]{proof with {Policy="unknown"},proof with {FirstDrop=start+1},proof with {Count=2},
                proof with {FirstDrop=start+1,Count=2},proof with {SelectionHash=null},proof with {SelectionHash=new('0',64)},
                proof with {MaterialHash=new('C',64)},proof with {OrdinaryHash="bad"}})
            {
                var assets=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with {Result=JsonSerializer.Serialize(frozen with {MaterialPolicy=invalid})})};
                Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,assets,f.Run,f.Run.Room!,402));
            }
            if(!ordinary)
            {
                var legacy=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with {Result=JsonSerializer.Serialize(frozen with {MaterialPolicy=null})})};
                Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,legacy,f.Run,f.Run.Room!,402));
            }
            long revision=f.Character.Revision;await LocalEntryTests.Send(socket,39,death,24);
            Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
            await Barrier(socket,25);Check.Equal(2,seals.Calls);Check.Equal(revision,f.Character.Revision);
            for(int i=0;i<3;i++)
            {
                byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,LocalDungeonDropRules.ObjectKey(402,start+i));
                await PickupSeal(socket,pickup,(ushort)(26+i*2),id,ids[i]==3051?(ushort)121:(ushort)122,ids[i],i==0?6U:i==1?1U:7U);
            }
            Check.Equal(uid,f.Assets.Items.Single(item=>item.Template.TemplateId==3051).InstanceId);
            Check.Equal(7U,f.Assets.Items.Single(item=>item.Template.TemplateId==3051).Count);
            Check.Equal(1U,f.Assets.Items.Single(item=>item.Template.TemplateId==3052).Count);
            Check.Equal(start,f.Run.GroundDrops.Count);
            await Kill(socket,Death(403,id),32,20);
            string emptyKey=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,403);
            var empty=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(f.Assets.Receipts[emptyKey].Result)!;
            Check.Equal(0,empty.MaterialPolicy!.Count);Check.Equal(start,empty.MaterialPolicy.FirstDrop);
            Check.Equal(start,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,403).Drops.Length);
            Check.Equal(3,seals.Calls);
        }
        Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropRules.ValidateSelection([new(0,SealTemplate(3051)),new(0,SealTemplate(3051)),new(0,SealTemplate(3051))]));
        Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropRules.ValidateSelection([new(0,SealTemplate(3051)),new(0,SealTemplate(3051)),new(0,SealTemplate(3052)),new(0,SealTemplate(3052))]));
    }
    private static async Task AwakeningSealTransactions()
    {
        var seals=new WinningSeals();
        await using var f=await Fixture.Create(materials:seals,definition:SealDungeon(new(101,35,0),new(102,45,0)),ordinaryDrops:false);
        ushort id=await SeedSealInventory(f,new LocalAssetGrant(SealTemplate(3051),5,new(0,0)));
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        var stack=f.Assets.Items.Single();Guid uid=stack.InstanceId;Check.Equal(5U,stack.Count);
        byte[] death=Death(402,id);long revision=f.Character.Revision;
        await SealFailure(f,true);
        await LocalEntryTests.Send(socket,39,death,20);Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
        Check.Equal(1,seals.Calls);Check.Equal(revision,f.Character.Revision);Check.True(f.Run.DeadActors.IsEmpty&&f.Run.GroundDrops.IsEmpty);
        Check.Equal(0,(await f.Store.ReadAssetsAsync(f.Account,f.Token)).Receipts.Count);
        Check.Equal(5U,f.Assets.Items.Single().Count);await SealFailure(f,false);
        AssertSealGround(await Kill(socket,death,22,10),402,id,0x01920001,1,3051);
        var drop=f.Run.GroundDrops[0x01920001];Check.Equal(2,seals.Calls);Check.Equal(0,f.Drops.Calls);
        var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(f.Assets.Receipts[drop.DeathKey].Result)!;
        Check.Equal(LocalAwakeningMaterialDropRules.CombineHash("",seals.Hash),frozen.DropRuleHash);
        Check.Equal(drop,frozen.Drops.Single());Check.True(f.Assets.Receipts[drop.DeathKey].Grants.IsEmpty);
        var legacy=frozen with {MaterialPolicy=null};string legacyJson=JsonSerializer.Serialize(legacy);
        Check.True(!legacyJson.Contains("MaterialPolicy",StringComparison.Ordinal));
        Check.Equal(legacyJson,JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(legacyJson)));
        var legacyAssets=f.Assets with {Receipts=f.Assets.Receipts.SetItem(drop.DeathKey,f.Assets.Receipts[drop.DeathKey] with {Result=legacyJson})};
        Check.Equal(drop,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,legacyAssets,f.Run,f.Run.Room!,402).Drops.Single());
        var original=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(f.Assets.Receipts[drop.DeathKey].Input)!;
        Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropRules.ValidateCommitted(f.Run,f.Run.Room!.Monsters[0] with {Level=45},original,legacy));
        revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,death,24);Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
        await Barrier(socket,25);Check.Equal(2,seals.Calls);Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);

        await SealFailure(f,true);
        await LocalEntryTests.Send(socket,43,ItemPickup,26);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,26)).Body);await Barrier(socket,27);
        Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
        var durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);Check.Equal(5U,durable.Items.Single().Count);Check.Equal(uid,durable.Items.Single().InstanceId);Check.Equal(1,durable.Receipts.Count);
        await SealFailure(f,false);
        var picked=await PickupSeal(socket,ItemPickup,28,id,121,3051,6);
        Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(6U,f.Assets.Items.Single().Count);Check.True(f.Run.GroundDrops.IsEmpty);
        var receipt=f.Assets.Receipts[LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,drop.ObjectKey)];
        Check.Equal(uid,receipt.Grants.Single().InstanceId);Check.Equal(1U,receipt.Grants.Single().Granted);
        var input=JsonSerializer.Deserialize<LocalDungeonPickupReceiptInput>(receipt.Input)!;
        Check.Equal(frozen.DropRuleHash,input.DropRuleHash);
        Check.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(f.Assets.Receipts[drop.DeathKey].Result))),input.DeathResult);
        revision=f.Character.Revision;
        var replay=await PickupSeal(socket,ItemPickup,30,id,121,3051,6,replay:true);
        Check.Bytes(picked.Update,replay.Update);Check.Equal(0,picked.Bag.Length);Check.Equal(revision,f.Character.Revision);Check.Equal(2,seals.Calls);
        await LocalEntryTests.Send(socket,39,death,32);Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,32)).Body);
        await Barrier(socket,33);Check.Equal(2,seals.Calls);Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(revision,f.Character.Revision);

        AssertSealGround(await Kill(socket,Death(403,id),34,20),403,id,0x01930001,2,3052);
        await PickupSeal(socket,GoldPickup,36,id,122,3052,1);Check.Equal(3,seals.Calls);
        durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);
        Check.Equal(4,durable.Receipts.Count);Check.Equal(2,durable.Items.Length);
        Check.Equal(uid,durable.Items.Single(x=>x.Template.TemplateId==3051).InstanceId);
        Check.Equal(6U,durable.Items.Single(x=>x.Template.TemplateId==3051).Count);
        Check.Equal(1U,durable.Items.Single(x=>x.Template.TemplateId==3052).Count);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,50);
        Check.Equal(uid,f.Assets.Items.Single(x=>x.Template.TemplateId==3051).InstanceId);Check.Equal(4,f.Assets.Receipts.Count);
        Check.Equal(6U,f.Assets.Items.Single(x=>x.Template.TemplateId==3051).Count);
    }

    private static async Task AwakeningSealFullBag()
    {
        var seals=new WinningSeals();await using var f=await Fixture.Create(materials:seals,definition:SealDungeon(new LocalDungeonMonster(101,35,0)),ordinaryDrops:false);
        ushort id=await SeedSealInventory(f,Enumerable.Range(0,32).Select(i=>new LocalAssetGrant(SealTemplate((uint)(5000+i)),1,new(0,0))).ToArray());
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        AssertSealGround(await Kill(socket,Death(402,id),20,10),402,id,0x01920001,1,3051);
        var drop=f.Run.GroundDrops[0x01920001];long revision=f.Character.Revision;
        foreach(ushort seq in new ushort[]{22,24})
        {
            await LocalEntryTests.Send(socket,43,ItemPickup,seq);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);await Barrier(socket,checked((ushort)(seq+1)));
            Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);Check.Equal(revision,f.Character.Revision);
            var durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);Check.Equal(32,durable.Items.Length);Check.Equal(1,durable.Receipts.Count);
            Check.True(durable.Items.All(x=>x.Template.TemplateId!=3051));Check.Equal(1,seals.Calls);
        }
    }

    private static async Task AwakeningSealExclusions()
    {
        // A nonboss room keeps the death projection independent of settlement.
        foreach(bool disabled in new[]{false,true})
        {
            var seals=new WinningSeals();var monsters=disabled?new LocalDungeonMonster[]{new(101,35,0)}:
                [new(101,35,0){AiScriptIndex=0},new(102,35,0){Dummy=true}];
            await using var f=await Fixture.Create(materials:seals,definition:SealDungeon(monsters) with {DisableDrops=disabled},ordinaryDrops:false);
            using var socket=await f.Open();await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SEALNO",2);
            await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            for(int i=0;i<monsters.Length;i++)
            {
                ushort actor=checked((ushort)(402+i)),seq=checked((ushort)(20+i*2));await LocalEntryTests.Send(socket,39,Death(actor,id),seq);
                var expected=new byte[]{(byte)actor,(byte)(actor>>8),0,0,0,0,255,0};Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,38,seq)).Body);
                if(monsters[i].AiScriptIndex is null)await LocalEntryTests.ReadExpected(socket,0,37,seq);
                await Barrier(socket,checked((ushort)(seq+1)));Check.Equal(0,seals.Calls);Check.True(f.Run.GroundDrops.IsEmpty);
                Check.True(f.Run.DeadActors.Contains(actor));
            }
            var durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);Check.True(durable.Items.IsEmpty);Check.Equal(monsters.Length,durable.Receipts.Count);
            if(disabled)
            {
                // A reward-free opening must still commit its last blocking
                // death and allow the native C45 transition to the next room.
                Check.True(f.Run.ClearedRooms.Contains((0,0)));Check.True(!f.Run.DungeonCleared);
                long revision=f.Character.Revision;
                await LocalEntryTests.Send(socket,39,Death(402,id),24);
                Check.Bytes([146,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
                await Barrier(socket,25);Check.Equal(revision,f.Character.Revision);Check.Equal(0,seals.Calls);
                var move=new byte[100];move[0]=1;await LocalEntryTests.Send(socket,45,move,26);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,26)).Body);
                var start=(await LocalEntryTests.ReadExpected(socket,0,29,26)).Body;Check.Equal((byte)1,start[0]);Check.Equal((byte)0,start[1]);
                await LocalEntryTests.ReadExpected(socket,0,36,26);
                Check.Equal(LocalDungeonPhase.Loading,f.Run.Phase);Check.Equal((byte)1,f.Run.Room!.X);
                Check.Equal(1,(await f.Store.ReadAssetsAsync(f.Account,f.Token)).Receipts.Count);
            }
        }
    }

    private static Task SealFailure(Fixture f,bool enabled)=>Sql(f.Database,enabled?
        """
        CREATE TRIGGER seal_transaction_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
        BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='seal rollback';
        END IF; END
        """:"DROP TRIGGER seal_transaction_failure");
    private static void AssertSealGround(byte[] body,ushort actor,ushort owner,uint key,ushort slot,uint template,int expiry=0,uint quantity=1)
    {
        var expected=new byte[135];BinaryPrimitives.WriteUInt16LittleEndian(expected,actor);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(2),1);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4),key);Core(slot,template,quantity,0).CopyTo(expected,8);
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(64),expiry);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(127),ushort.MaxValue);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(129),owner);expected[133]=255;
        Check.Bytes(expected,body);
    }
    private static async Task<(byte[] Update,byte[] Bag)> PickupSeal(Socket socket,byte[] body,ushort seq,ushort id,ushort slot,uint template,uint quantity,bool replay=false,int expiry=0,ushort? clearedSlot=null,ushort? noticeSlot=null)
    {
        await LocalEntryTests.Send(socket,43,body,seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
        if(!replay)
        {
            var expected=new byte[19];body.AsSpan(0,4).CopyTo(expected);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(14),id);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(16),noticeSlot??slot);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,39,seq)).Body);
        }
        byte[] update=(await LocalEntryTests.ReadExpected(socket,0,14,seq)).Body;
        var core=Core(slot,template,quantity,0);BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),expiry);
        Check.Equal(clearedSlot is null?156:309,update.Length);Check.Equal((byte)0,update[0]);
        Check.Equal(clearedSlot is null?(ushort)1:(ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
        Check.Bytes(core,update.AsSpan(3,119).ToArray());Check.Bytes(new byte[34],update[122..156]);
        if(clearedSlot is {} removed)
        {
            var expectedRemoval=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(expectedRemoval,removed);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedRemoval.AsSpan(2),uint.MaxValue);Check.Bytes(expectedRemoval,update[156..]);
        }
        if(!replay)return(update,[]);
        byte[] bag=(await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body;int count=BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3));
        Check.Equal(5+count*153,bag.Length);
        var row=Enumerable.Range(0,count).Select(i=>bag.AsSpan(5+i*153,119).ToArray()).Single(x=>BinaryPrimitives.ReadUInt16LittleEndian(x)==slot);
        Check.Bytes(core,row);return(update,bag);
    }
}
