using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static Task CommonPickupReceiptDestinations()
    {
        var drop=new LocalDungeonGroundDrop(0x01920001,0,0,402,1,"test-source",TimedReward(WisdomWeeklyCommon)){SceneSlot=1};
        void Verify(LocalDungeonGroundDrop source,byte location,ushort slot)
        {
            var grant=new LocalAssetGrantResult(Guid.NewGuid(),source.Reward.Template!.TemplateId,location,slot,1);
            var receipt=new LocalRewardReceipt("test-key","test-input",JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(source,slot)),1)
                {Grants=[grant]};
            Check.Equal(grant,LocalDungeonDropRules.ReadPickupReceipt(receipt,receipt.Key,receipt.Input,source,1)!);
        }
        Verify(drop,45,0);
        Verify(drop,45,49);
        Check.Throws<InvalidDataException>(()=>Verify(drop,45,50));
        Check.Throws<InvalidDataException>(()=>Verify(drop,0,121));
        var ordinary=drop with {Reward=TimedReward(TimedTemplate)};
        Verify(ordinary,0,65);
        Check.Throws<InvalidDataException>(()=>Verify(ordinary,45,0));
        return Task.CompletedTask;
    }

    private static async Task CommonPickupNotices()
    {
        await using var owner=new GameSession(8,new FoundationExecutor());
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        var clock=new DropClock(new DateTimeOffset(2030,1,1,12,0,0,TimeSpan.FromHours(8)));
        var reward=TimedReward(WisdomWeeklyCommon);
        await using var f=await Fixture.Create([reward,reward],owner.Id,clock);
        var drops=f.Run.GroundDrops.Values.OrderBy(drop=>drop.SceneSlot).ToArray();
        Check.Equal(2,drops.Length);
        Guid firstUid=Guid.Empty;
        for(int i=0;i<drops.Length;i++)
        {
            var before=f.Assets;
            var pending=await f.Execute(Pickup(drops[i].ObjectKey));
            using var write=pending.Prepared??throw new InvalidDataException("Common pickup did not prepare");
            var outcome=(LocalDungeonPickupOutcome)write.Success.Outcome!;
            Check.True(write.Commit() is null);
            f.Apply(outcome);
            var row=LocalItemRules.All(f.Assets).Single();
            Check.Equal((byte)45,row.Location);
            Check.Equal((uint)(i+1),row.Count);
            if(i==0)firstUid=row.InstanceId;
            else Check.Equal(firstUid,row.InstanceId);
            var notices=Client110DungeonModule.BuildPickupNoticeFrames(context,outcome,before,includeAck43:i==0);
            Check.True(notices.Select(frame=>frame.Opcode).SequenceEqual(i==0?new ushort[]{43,39,13}:new ushort[]{39,13}));
            Check.Bytes(Client110AssetsSkillsModule.BuildCommonInventoryChangePacket110(before,f.Assets,force:true)!,notices[^1].Body);
        }
        var stack=LocalItemRules.All(f.Assets).Single();
        await f.Save(LocalAssetMutations.Consume(f.Account,f.Assets,new LocalAssetDebit(firstUid,stack.Count,stack)));
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        var executor=new LocalDungeonPickupExecutor(cold,new FoundationExecutor(),clock);
        var replay=await executor.ExecuteAsync(Pickup(drops[0].ObjectKey),f.Context(),default);
        Check.True(replay.Prepared is null);
        var restored=(LocalDungeonPickupOutcome)replay.Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Replay,restored.Result);
        var frames=Client110DungeonModule.BuildPickupNoticeFrames(context,restored,f.Assets,includeAck43:true);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{43,13}));
        Check.Bytes(Client110AssetsSkillsModule.BuildCommonInventoryChangePacket110(null,f.Assets,force:true)!,frames[^1].Body);
    }
}
