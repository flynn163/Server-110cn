using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> FarmingCountCases()
    {
        yield return("Farming daily reward identities retain legacy JSON and bind Dark Temple aliases to one counter",FarmingCountIdentities);
        yield return("Farming shared daily receipts count both Dark Temple aliases and reject cross-dungeon or broken source facts",FarmingSharedReceipts);
        yield return("Farming pre-rental free-card receipts count once and preserve replay and tamper checks",FarmingPreRentalReceipts);
        yield return("110CN B22 settlement mailed daily card counts once across aliases and a later direct claim",FarmingMailedReceipt);
        yield return("110CN B22 settlement daily card rejects mismatched mail or simultaneous bag delivery",FarmingInvalidMailedReceipt);
        yield return("110CN B22 settlement MySQL automatic overflow retains the daily count on reload and next clear",FarmingMailedReload);
        yield return("Farming daily count projection sends five canonical rows without writing and rejects alias or duplicate rows",FarmingCountProjection);
        yield return("Farming native1734 five-row snapshot and native12 names preserve independent byte vectors",FarmingCountWire);
    }

    private static Task FarmingCountIdentities()
    {
        foreach(var (dungeon,policy) in new (uint,string)[]
        {
            (100000002,"LocalGhentResourceSpecial/v1"),(100000176,"LocalMineOfAbyssResourceSpecial/v1"),
            (100000177,"LocalMemoryLandResourceSpecial/v1"),(100000178,"LocalCryptOfPainResourceSpecial/v1"),
            (100000179,"LocalDarkTempleResourceSpecial/v1"),(100000180,"LocalDarkTempleResourceSpecial/v1"),
            (100000181,"LocalDarkTempleResourceSpecial/v1")
        })
        {
            Check.True(LocalDungeonSpecialRewardRules.Supported(dungeon));
            Check.Equal(policy,LocalDungeonSpecialRewardRules.PolicyFor(dungeon));
            var plan=FarmingRulePlan(dungeon,1);LocalDungeonSpecialRewardRules.Validate(plan);
            Check.Equal(dungeon,LocalDungeonSpecialRewardRules.Dungeon(plan));
        }
        foreach(uint unsupported in new uint[]{0,100000175,100000182,uint.MaxValue})
        {
            Check.True(!LocalDungeonSpecialRewardRules.Supported(unsupported));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.CounterDungeon(unsupported));
        }
        var ghent=new LocalDungeonSpecialRewardPlan("LocalGhentResourceSpecial/v1",new('E',64),20261016,6,0,0,[]);
        string legacy=JsonSerializer.Serialize(ghent);
        Check.True(!legacy.Contains("DungeonId",StringComparison.Ordinal));
        Check.Equal(100000002U,LocalDungeonSpecialRewardRules.Dungeon(JsonSerializer.Deserialize<LocalDungeonSpecialRewardPlan>(legacy)!));
        Check.Equal(legacy,JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalDungeonSpecialRewardPlan>(legacy)));
        var memory=FarmingRulePlan(100000177,1);
        Check.True(JsonSerializer.Serialize(memory).Contains("\"DungeonId\":100000177",StringComparison.Ordinal));
        Check.Equal("dungeon-special:100000002:20261016:1",LocalDungeonSpecialRewardRules.Key(20261016,1));
        Check.Equal("dungeon-special:100000177:20261016:1",LocalDungeonSpecialRewardRules.Key(20261016,1,100000177));
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
        {
            Check.Equal(100000179U,LocalDungeonSpecialRewardRules.CounterDungeon(dungeon));
            Check.Equal("dungeon-special:100000179:20261016:1",LocalDungeonSpecialRewardRules.Key(20261016,1,dungeon));
        }
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Validate(memory with {DungeonId=100000179}));
        return Task.CompletedTask;
    }

    private static LocalDungeonSpecialRewardPlan FarmingRulePlan(uint dungeon,byte ordinal)
    {
        uint counter=LocalDungeonSpecialRewardRules.CounterDungeon(dungeon);
        byte limit=counter==100000002?(byte)6:counter is 100000176 or 100000177?(byte)3:(byte)2;
        var grant=LocalGiftBoxRules.Grant(SpecialMaterial(10313057),1,DateTimeOffset.Parse("2026-10-16T13:00:00Z"));
        return new(LocalDungeonSpecialRewardRules.PolicyFor(dungeon),new('E',64),20261016,limit,ordinal,10313358,
            [new(grant.Template,grant.Count,grant.Attributes,grant.Raw119,[])])
            {DungeonId=dungeon==100000002?0:dungeon};
    }

    private static LocalAssetsSnapshot AddFarmingRuleReceipt(LocalAssetsSnapshot assets,uint dungeon,byte ordinal)
    {
        var run=LocalDungeonState.Empty with {Owner=assets.Owner,Epoch=assets.Epoch,CharacterId=assets.CharacterId,RunId=Guid.NewGuid()};
        var plan=FarmingRulePlan(dungeon,ordinal);
        var free=LocalDungeonSettlementRules.FreeCardReceipt(run,new("LocalGuideGold/v1",new('D',64),37),plan) with
        {
            Revision=ordinal,
            Grants=[new(Guid.NewGuid(),10313057,0,121,1)]
        };
        string counter=LocalDungeonSpecialRewardRules.Key(plan.Day,ordinal,dungeon);
        return assets with {Receipts=assets.Receipts.Add(free.Key,free).Add(counter,free with {Key=counter})};
    }

    private static Task FarmingSharedReceipts()
    {
        var empty=new LocalAssetsSnapshot(Guid.NewGuid(),1,7,10,[]);
        var first=AddFarmingRuleReceipt(empty,100000180,1);
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(first,20261016,dungeon));
        var both=AddFarmingRuleReceipt(first,100000181,2);
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
        {
            Check.Equal((byte)2,LocalDungeonSpecialRewardRules.Used(both,20261016,dungeon));
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(both,20261017,dungeon));
        }
        foreach(uint dungeon in new uint[]{100000002,100000176,100000177,100000178})
            Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(both,20261016,dungeon));
        string key=LocalDungeonSpecialRewardRules.Key(20261016,1,100000179);
        var receipt=both.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptInput>(receipt.Input)!;
        string freeKey=LocalDungeonSettlementRules.FreeCardKey(LocalDungeonState.Empty with
            {Owner=input.Owner,Epoch=input.Epoch,CharacterId=input.CharacterId,RunId=input.RunId});
        var crossed=receipt with {Input=JsonSerializer.Serialize(input with {SpecialReward=FarmingRulePlan(100000176,1)})};
        var forged=both with {Receipts=both.Receipts.SetItem(key,crossed).SetItem(freeKey,crossed with {Key=freeKey})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(forged,20261016,100000180));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(both with {Receipts=both.Receipts.Remove(freeKey)},20261016,100000181));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(both with {Receipts=both.Receipts.Remove(key)},20261016,100000179));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(both with
            {Receipts=both.Receipts.SetItem(key,receipt with {Grants=[]})},20261016,100000179));
        return Task.CompletedTask;
    }

    private static Task FarmingPreRentalReceipts()
    {
        var assets=AddFarmingRuleReceipt(new LocalAssetsSnapshot(Guid.NewGuid(),1,7,10,[]),100000179,1);
        var key=LocalDungeonSpecialRewardRules.Key(20261016,1,100000179);
        var current=assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptInput>(current.Input)!;
        var run=LocalDungeonState.Empty with {Owner=input.Owner,Epoch=input.Epoch,CharacterId=input.CharacterId,RunId=input.RunId};
        var freeKey=LocalDungeonSettlementRules.FreeCardKey(run);
        var result=new LocalDungeonSettlementReceiptResult(0,0,[],FreeCardReward:input.Reward){SpecialReward=input.SpecialReward};
        LocalAssetsSnapshot Pair(string json)=>assets with {Receipts=assets.Receipts
            .SetItem(key,current with {Input=json}).SetItem(freeKey,current with {Key=freeKey,Input=json})};

        string legacy=current.Input.Replace(",\"RentalWeapon\":false","",StringComparison.Ordinal);
        Check.True(legacy!=current.Input);
        var old=Pair(legacy);
        Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(old,20261016,100000179));
        Check.True(LocalDungeonSettlementRules.HasFreeCardClaim(old,run,result));
        string missing=legacy.Replace(",\"CashPackage\":false","",StringComparison.Ordinal);
        Check.True(missing!=legacy);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(Pair(missing),20261016,100000179));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.HasFreeCardClaim(Pair(missing),run,result));
        var split=old with {Receipts=old.Receipts.SetItem(freeKey,assets.Receipts[freeKey])};
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(split,20261016,100000179));
        return Task.CompletedTask;
    }

    private static LocalAssetsSnapshot FarmingMailPair(bool wrongDestination=false,bool directGrant=false)
    {
        var assets=AddFarmingRuleReceipt(new LocalAssetsSnapshot(Guid.NewGuid(),1,7,10,[]),100000180,1);
        string counter=LocalDungeonSpecialRewardRules.Key(20261016,1,100000179);
        var free=assets.Receipts.Values.Single(row=>row.Key!=counter);
        long mailId=LocalMailboxRules.StableId($"mail:{assets.CharacterId}:{free.Key}:overflow");
        var mailed=free with
        {
            Result=JsonSerializer.Serialize(new LocalDungeonFreeCardReceiptResult(37){OverflowMailId=wrongDestination?mailId^1:mailId}),
            Grants=directGrant?free.Grants:[]
        };
        return assets with {Receipts=assets.Receipts.SetItem(free.Key,mailed).SetItem(counter,mailed with {Key=counter})};
    }

    private static Task FarmingMailedReceipt()
    {
        var first=FarmingMailPair();
        Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(first,20261016,100000181));
        var both=AddFarmingRuleReceipt(first,100000181,2);
        Check.Equal((byte)2,LocalDungeonSpecialRewardRules.Used(both,20261016,100000179));
        Check.Equal((byte)0,LocalDungeonSpecialRewardRules.Used(both,20261017,100000179));
        return Task.CompletedTask;
    }

    private static Task FarmingInvalidMailedReceipt()
    {
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(FarmingMailPair(wrongDestination:true),20261016,100000180));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.Used(FarmingMailPair(directGrant:true),20261016,100000180));
        return Task.CompletedTask;
    }

    private static async Task FarmingMailedReload()
    {
        await using var f=await Seed("ghent-mailed-daily");
        var clock=new SpecialClock();var special=new SpecialCards();var gold=new CardRewards(37);
        await StartSpecialRound(f,0,gold,special,clock);
        int capacity=LocalItemRules.BagLastSlot(SpecialMaterial(70000),f.Assets)-121+1;
        var fill=Enumerable.Range(0,capacity).Select(i=>LocalGiftBoxRules.Grant(SpecialMaterial((uint)(70000+i)),1,clock.Now)).ToImmutableArray();
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],fill,new()));
        long opened=f.Settlement!.FreeCardOpenedAt!.Value;
        var auto=new LocalDungeonCardTimeoutCommand(f.Run.RunId,opened){Client110Bridge=true};
        var timer=new CardClock{Tick=opened+4000};
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,auto,rewards:gold,specialRewards:special,timeProvider:timer)).Result);
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Length);
        Check.Equal(37L,f.Assets.Gold);
        Check.Equal((byte)5,(await SpecialCount(f,special,clock)).Remaining);
        await StartSpecialRound(f,1,gold,special,clock);
        Check.Equal((byte)5,(await SpecialCount(f,special,clock)).Remaining);
    }

    private sealed class FarmingCountCatalog(ImmutableArray<LocalDungeonSpecialRewardLimit> limits) : ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>limits.FirstOrDefault(row=>row.Dungeon==100000002)?.Limit??0;
        public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits=>limits;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("Count projection must not plan a reward");
    }
    private static async Task FarmingCountProjection()
    {
        await using var f=await Seed("farming-five-counts");var clock=new SpecialClock();
        ImmutableArray<LocalDungeonSpecialRewardLimit> limits=[new(100000179,2),new(100000177,3),new(100000002,6),new(100000178,2),new(100000176,3)];
        var executor=new LocalDungeonSpecialRewardCountExecutor(f.Store,new FarmingCountCatalog(limits),new FoundationExecutor(),clock);
        string before=JsonSerializer.Serialize(f.Assets);
        await Sql(f,"CREATE TRIGGER farming_count_readonly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='count projection wrote'");
        var effect=await executor.ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),f.Context,default);
        Check.True(effect.Prepared is null);Check.True(effect.Outcome!.StateChanges.All(state=>state is LocalAssetsSnapshot));
        var count=(LocalDungeonSpecialRewardCountOutcome)effect.Outcome;
        Check.True(count.Rows.Select(row=>row.Dungeon).SequenceEqual(new uint[]{100000002,100000176,100000177,100000178,100000179}));
        Check.True(count.Rows.Select(row=>row.Remaining).SequenceEqual(new byte[]{6,3,3,2,2}));
        Check.Equal(before,JsonSerializer.Serialize(await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var invalid in new ImmutableArray<LocalDungeonSpecialRewardLimit>[]
        {
            [new(100000179,2),new(100000180,2)],[new(100000180,2)],[new(100000181,2)],
            [new(100000176,3),new(100000176,3)],[..limits,new(100000182,2)],
            [new(100000176,0)],[new(100000178,33)]
        })
            await Check.ThrowsAsync<InvalidDataException>(async()=>await new LocalDungeonSpecialRewardCountExecutor(f.Store,
                new FarmingCountCatalog(invalid),new FoundationExecutor(),clock)
                .ExecuteAsync(new LocalDungeonSpecialRewardCountCommand(),f.Context,default));
    }

    private static Task FarmingCountWire()
    {
        Check.Bytes(Convert.FromHexString("0502E1F50506B0E1F50503B1E1F50503B2E1F50502B3E1F50502"),
            LocalDungeonSpecialRewardPackets.Remaining([(100000002,6),(100000176,3),(100000177,3),(100000178,2),(100000179,2)]));
        Check.Bytes(Convert.FromHexString("0202E1F50506B1E1F50503"),LocalDungeonSpecialRewardPackets.Remaining([(100000002,6),(100000177,3)]));
        Check.Bytes(Convert.FromHexString("000000001B000000CEDEB5D7BFD3B5C0B5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(100000176,2));
        Check.Bytes(Convert.FromHexString("000000001D000000CDB4BFE0B5D8CFC2CAD2B5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
            LocalDungeonSpecialRewardPackets.RemainingMessage(100000178,2));
        foreach(uint dungeon in new uint[]{100000179,100000180,100000181})
            Check.Bytes(Convert.FromHexString("000000001B000000B0B5BADAC9F1B5EEB5D8CFC2B3C7BDB1C0F8BBB9CAA332B4CEA1A300000000"),
                LocalDungeonSpecialRewardPackets.RemainingMessage(dungeon,2));
        foreach(var (dungeon,name) in new (uint,string)[]{(100000002,"根特皇宫"),(100000176,"无底坑道"),
            (100000177,"记忆之地"),(100000178,"痛苦地下室"),(100000179,"暗黑神殿"),(100000180,"暗黑神殿"),(100000181,"暗黑神殿")})
            foreach(byte remaining in new byte[]{1,0})
            {
                var reader=new PacketReader(LocalDungeonSpecialRewardPackets.RemainingMessage(dungeon,remaining));
                Check.Equal((byte)0,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());
                Check.Equal($"{name}地下城奖励还剩{remaining}次。",System.Text.Encoding.GetEncoding(936).GetString(reader.Block(200)));
                Check.Equal(0U,reader.U32());reader.End();
            }
        foreach(var invalid in new (uint Dungeon,byte Remaining)[][]
        {
            [],[(100000180,2)],[(100000181,2)],[(100000179,2),(100000179,1)],[(100000176,33)],
            [(100000002,6),(100000176,3),(100000177,3),(100000178,2),(100000179,2),(100000180,2)]
        })Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.Remaining(invalid));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.RemainingMessage(100000182,2));
        Check.Throws<ProtocolException>(()=>LocalDungeonSpecialRewardPackets.RemainingMessage(100000178,33));
        return Task.CompletedTask;
    }
}
