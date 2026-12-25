using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static LocalDungeonState NativeMaterialRun(LocalAccountSnapshot account)
    {
        var d=NativeSpecialMaterialTests.FixtureDefinition();
        var stone=new LocalItemTemplate(3341,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64));
        var room=d.Start;
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,15,[104U],d)
            {Room=room,RunId=Guid.NewGuid(),ActorFirst=402,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),RewardLevel=75};
        return LocalNativeSpecialObjectDrops.SealRoom(run,room,run.CharacterId,id=>id==3341?stone:null);
    }
    private static async Task NativeMaterialReplay()
    {
        var c=new LocalCharacter(34,0,"MATERIAL",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,1,new('A',64))
            {Revision=1,Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var run=NativeMaterialRun(account);var drop=run.GroundDrops.Values.First();
        run=run with {GroundDrops=run.GroundDrops.Remove(drop.ObjectKey)};
        var command=Pickup(drop.ObjectKey);var key=LocalDungeonDropRules.PickupKey(run,run.Room!,drop.ObjectKey);
        LocalRewardReceipt Receipt(LocalDungeonGroundDrop source)
        {
            var origin=new LocalRewardReceipt(source.DeathKey,"lostland-box","planned",1);
            string input=LocalDungeonDropRules.PickupInput(account,run,run.Room!,source,run.Definition!.LostLandDropHash,origin,command);
            return new(key,input,JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(source,121)),1)
                {Grants=[new(Guid.NewGuid(),source.Reward.Template!.TemplateId,0,121,1)]};
        }
        async Task<CommandEffect> Replay(LocalRewardReceipt? receipt)
        {
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,c.Id,1,[]);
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
        Rejected(await Replay(Receipt(drop with {DeathKey="native-special:255:0"})));
        Rejected(await Replay(Receipt(drop with {Reward=drop.Reward with {Template=drop.Reward.Template! with {TemplateId=9000}}})));
        Rejected(await Replay(original with {Grants=[]}));
    }
    private static async Task NativeMaterialPickup()
    {
        await using var f=await Fixture.Create([Gold]);
        f.Run=NativeMaterialRun(f.Account);
        var drop=f.Run.GroundDrops.Values.First();
        var command=Pickup(drop.ObjectKey);
        var changed=command with {CompleteBody=command.CompleteBody.SetItem(10,0)};
        var executor=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());
        var pending=await executor.ExecuteAsync(new LocalDungeonPickupBatchCommand([command,command,changed]),f.Context(),default);
        using(var write=pending.Prepared??throw new InvalidDataException("Native special material pickup did not prepare"))
        {
            Check.True(write.Commit() is null);
            var batch=(LocalDungeonPickupBatchOutcome)write.Success.Outcome!;
            Check.Equal(LocalDungeonPickupStatus.Accepted,batch.Items[0].Result);
            Check.Equal(LocalDungeonPickupStatus.Replay,batch.Items[1].Result);
            Check.Equal(LocalDungeonPickupStatus.Rejected,batch.Items[2].Result);
            f.Account=batch.Account;f.Assets=batch.Assets!;f.Run=batch.Run;
        }
        Check.Equal(19,f.Run.GroundDrops.Count);
        var item=LocalItemRules.All(f.Assets).Single();
        Check.Equal(1u,item.Count);Check.Equal(3341u,item.Template.TemplateId);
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
        Check.Equal(19,outcome.Run.GroundDrops.Count);
        Rejected(await reopened.ExecuteAsync(changed,f.Context(),default));
        var current=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(revision,current.Revision);Check.Equal(1u,LocalItemRules.All(current).Single().Count);
    }
}
