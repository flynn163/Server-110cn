using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static LocalDungeonState LostLandBoxRun(LocalAccountSnapshot account)
    {
        var crystal=new LocalItemTemplate(10092845,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64));
        var room=new LocalDungeonRoom(4,2,11228,[])
        {
            PassiveObjectCodes=[37224],LostLandObjectDrops=[new(37224,[0],7)]
        };
        var definition=new LocalDungeonDefinition(4000,25,0,1,9,room)
        {
            Rooms=[room with { X=3, MapId=11231 },room],ResourceHash=new('B',64),LostLandDropHash=new('C',64),
            LostLandItemTables=[new(0,[new(crystal.TemplateId,10000)])]
        };
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[4000U],definition)
        {
            RunId=Guid.NewGuid(),Room=room,ActorFirst=402,RewardLevel=25,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))
        };
        return LocalLostLandObjectDrops.SealRoom(run,room,run.CharacterId,id=>id==crystal.TemplateId?crystal:null);
    }

    private static Task LostLandBoxRoomKeys()
    {
        var crystal=new LocalItemTemplate(10092845,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64));
        var a=new LocalDungeonRoom(0,1,11231,[]) { LostLandObjectDrops=[new(37224,[0,0],2)] };
        var b=new LocalDungeonRoom(1,1,11232,[]) { LostLandObjectDrops=[new(37224,[0],3)] };
        var definition=new LocalDungeonDefinition(4000,25,0,1,9,a)
        {
            Rooms=[b,a],LostLandItemTables=[new(0,[new(crystal.TemplateId,10000)])]
        };
        var start=LocalDungeonState.Empty with { Definition=definition,RunId=Guid.NewGuid() };
        LocalDungeonState Seal(LocalDungeonState run,LocalDungeonRoom room)
            =>LocalLostLandObjectDrops.SealRoom(run with { Room=room },room,34,id=>id==crystal.TemplateId?crystal:null);
        var left=Seal(start,a);
        var right=Seal(start,b);
        var both=Seal(left,b);
        var reverse=Seal(right,a);
        Check.Equal(2,left.GroundDrops.Count);
        Check.Equal(1,right.GroundDrops.Count);
        Check.Equal(3,both.GroundDrops.Count);
        Check.Equal(3,reverse.GroundDrops.Count);
        Check.Equal(3,both.GroundDrops.Values.Select(d=>d.SceneSlot).Distinct().Count());
        foreach(var drop in left.GroundDrops.Values.Concat(right.GroundDrops.Values))
        {
            Check.Equal(37224u,drop.ObjectKey>>16);
            Check.Equal(drop.RoomX,both.GroundDrops[drop.ObjectKey].RoomX);
            Check.Equal(drop.RoomX,reverse.GroundDrops[drop.ObjectKey].RoomX);
        }
        var cleared=both with { GroundDrops=both.GroundDrops.RemoveRange(left.GroundDrops.Keys) };
        Check.Equal(1,Seal(cleared,a).GroundDrops.Count);
        Check.Equal(both.NextGroundSlot,Seal(cleared,b).NextGroundSlot);
        return Task.CompletedTask;
    }

    private static async Task LostLandBoxReplayRules()
    {
        var character=new LocalCharacter(34,0,"BOXDROP",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,1,new('A',64))
            {Revision=1,Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var run=LostLandBoxRun(account);
        var drop=run.GroundDrops.Values.Single();
        run=run with {GroundDrops=run.GroundDrops.Clear()};
        var command=Pickup(drop.ObjectKey);
        var key=LocalDungeonDropRules.PickupKey(run,run.Room!,drop.ObjectKey);
        LocalRewardReceipt Receipt(LocalDungeonGroundDrop source)
        {
            var origin=new LocalRewardReceipt(source.DeathKey,"lostland-box","planned",1);
            string input=LocalDungeonDropRules.PickupInput(account,run,run.Room!,source,run.Definition!.LostLandDropHash,origin,command);
            return new(key,input,JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(source,121)),1)
                {Grants=[new(Guid.NewGuid(),source.Reward.Template!.TemplateId,0,121,1)]};
        }
        async Task<CommandEffect> Replay(LocalRewardReceipt? receipt)
        {
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,1,[]);
            if(receipt is not null)assets=assets with {Receipts=assets.Receipts.Add(key,receipt)};
            var executor=new LocalDungeonPickupExecutor(new MemoryPickupStore(account,assets),new FoundationExecutor());
            var context=new CommandContext(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
            var effect=await executor.ExecuteAsync(command,context,default);
            Check.True(effect.Prepared is null);
            return effect;
        }
        var original=Receipt(drop);
        var effect=await Replay(original);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)effect.Outcome!).Result);
        Rejected(await Replay(null));
        Rejected(await Replay(Receipt(drop with {OwnerActorKey=35})));
        Rejected(await Replay(Receipt(drop with {RoomX=3})));
        Rejected(await Replay(Receipt(drop with {DeathKey="lostland-box:8"})));
        Rejected(await Replay(Receipt(drop with {Reward=drop.Reward with {Template=drop.Reward.Template! with {TemplateId=10092846}}})));
        Rejected(await Replay(original with {Grants=[]}));
    }

    private static async Task LostLandBoxPickup()
    {
        await using var f=await Fixture.Create([Gold]);
        f.Run=LostLandBoxRun(f.Account);
        var drop=f.Run.GroundDrops.Values.Single();
        var command=Pickup(drop.ObjectKey);
        var changed=command with {CompleteBody=command.CompleteBody.SetItem(10,0)};
        var executor=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());
        var pending=await executor.ExecuteAsync(new LocalDungeonPickupBatchCommand([command,command,changed]),f.Context(),default);
        using(var write=pending.Prepared??throw new InvalidDataException("Lost Land box pickup did not prepare its reward"))
        {
            Check.True(write.Commit() is null);
            var batch=(LocalDungeonPickupBatchOutcome)write.Success.Outcome!;
            Check.Equal(LocalDungeonPickupStatus.Accepted,batch.Items[0].Result);
            Check.Equal(LocalDungeonPickupStatus.Replay,batch.Items[1].Result);
            Check.Equal(LocalDungeonPickupStatus.Rejected,batch.Items[2].Result);
            f.Account=batch.Account;f.Assets=batch.Assets!;f.Run=batch.Run;
        }
        Check.True(f.Run.GroundDrops.IsEmpty);
        var item=LocalItemRules.All(f.Assets).Single();
        Check.Equal(1u,item.Count);Check.Equal(10092845u,item.Template.TemplateId);
        long revision=f.Assets.Revision;
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        var reopened=new LocalDungeonPickupExecutor(cold,new FoundationExecutor());
        var replay=await reopened.ExecuteAsync(command,f.Context(),default);
        Check.True(replay.Prepared is null);
        var outcome=(LocalDungeonPickupOutcome)replay.Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Replay,outcome.Result);
        Check.Equal(item.InstanceId,outcome.Granted!.InstanceId);
        Check.True(outcome.Run.GroundDrops.IsEmpty);
        Rejected(await reopened.ExecuteAsync(changed,f.Context(),default));
        var current=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(revision,current.Revision);Check.Equal(1u,LocalItemRules.All(current).Single().Count);
    }
}
