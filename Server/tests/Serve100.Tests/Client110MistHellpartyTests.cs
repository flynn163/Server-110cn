using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110MistHellpartyTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("N2427_WireFormat_Exact5Bytes", N2427_WireFormat_Exact5Bytes);
        yield return ("MistHellparty_DailyReset_PartyRates_AverageActivation_Limit5", MistHellparty_DailyReset_PartyRates_AverageActivation_Limit5);
        yield return ("MistHellparty_AccountPersistence_SharedAcrossCharacters", MistHellparty_AccountPersistence_SharedAcrossCharacters);
        yield return ("MistHellparty_DropDummyQualification_And_PvfCatalogIfPresent", MistHellparty_DropDummyQualification_And_PvfCatalogIfPresent);
    }

    private static Task N2427_WireFormat_Exact5Bytes()
    {
        byte[] body = Client110AdvancedDungeonPackets.N2427MistHellpartyValue(84u, 3);
        Check.Equal(Client110AdvancedDungeonPackets.N2427Bytes, body.Length);
        Check.Equal(5, body.Length);
        Check.Equal(84u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4)));
        Check.Equal((byte)3, body[4]);

        byte[] full = Client110AdvancedDungeonPackets.N2427MistHellpartyValue(100u, 5);
        Check.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(0, 4)));
        Check.Equal((byte)5, full[4]);
        return Task.CompletedTask;
    }

    private static Task MistHellparty_DailyReset_PartyRates_AverageActivation_Limit5()
    {
        var cfg = LocalMistHellpartyConfig.Default;
        Check.Equal((byte)5, cfg.DailyRewardLimit);
        Check.Equal(100, cfg.GuideLine);

        // 06:00 切日边界：05:59 与 06:00 分属不同 Day
        var beforeReset = new DateTimeOffset(2026, 12, 25, 5, 59, 0, TimeSpan.FromHours(8));
        var afterReset = new DateTimeOffset(2026, 12, 25, 6, 0, 0, TimeSpan.FromHours(8));
        long day1 = LocalMistHellpartyRules.CurrentDay(beforeReset);
        long day2 = LocalMistHellpartyRules.CurrentDay(afterReset);
        Check.True(day1 != day2);

        // 单人/组队人数越多累积越高
        int gain1 = LocalMistHellpartyRules.ComputeGain(day2, 1, cfg);
        int gain4 = LocalMistHellpartyRules.ComputeGain(day2, 4, cfg);
        Check.True(gain1 >= 6 && gain4 > gain1);

        // 跨日归零重置
        var prevState = new LocalMistHellpartyState(day1, 100, 4);
        var normalized = LocalMistHellpartyRules.Normalize(prevState, day2, cfg);
        Check.Equal(day2, normalized.Day);
        Check.Equal(0, normalized.Gauge);
        Check.Equal((byte)0, normalized.UsedRewards);

        // 组队平均注视度激活判定（与客户端 0x4b82d0 一致）
        var fullMember = new LocalMistHellpartyState(day2, 100, 0);
        var halfMember = new LocalMistHellpartyState(day2, 60, 0);
        Check.True(LocalMistHellpartyRules.IsActivated([fullMember], day2, cfg));
        Check.True(!LocalMistHellpartyRules.IsActivated([fullMember, halfMember], day2, cfg));
        Check.True(LocalMistHellpartyRules.IsActivated([fullMember, new LocalMistHellpartyState(day2, 100, 5)], day2, cfg));

        // 次数耗尽（达到 5 次上限）后单人不再激活，进入普通地下城
        var exhausted = new LocalMistHellpartyState(day2, 100, 5);
        Check.True(!LocalMistHellpartyRules.IsActivated([exhausted], day2, cfg));

        // 触发消耗：第 4->5 次注视度归零、已用次数 +1（达到上限 5）
        var consumed = LocalMistHellpartyRules.ConsumeOnAnomalyEnter(new LocalMistHellpartyState(day2, 100, 4), day2, cfg);
        Check.Equal(0, consumed.Gauge);
        Check.Equal((byte)5, consumed.UsedRewards);
        Check.True(!LocalMistHellpartyRules.HasRemainingRewards(consumed, day2, cfg));

        // 满 5 次后再次被组队带入消耗不超额递增
        var overConsumed = LocalMistHellpartyRules.ConsumeOnAnomalyEnter(consumed with { Gauge = 100 }, day2, cfg);
        Check.Equal((byte)5, overConsumed.UsedRewards);
        Check.Equal(0, overConsumed.Gauge);
        return Task.CompletedTask;
    }

    private static async Task MistHellparty_AccountPersistence_SharedAcrossCharacters()
    {
        var store = new InMemoryClient110AdvancedDungeonStore();
        var now = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromHours(8));

        var initial = await LocalMistHellpartyRules.ReadAccountStateAsync(store, "acc_mist_test", now);
        Check.Equal(0, initial.Gauge);
        Check.Equal((byte)0, initial.UsedRewards);

        var afterClear1 = await LocalMistHellpartyRules.AdvanceAccountOnClearAsync(store, "acc_mist_test", now, partySize: 1);
        Check.True(afterClear1.Gauge > 0);

        // 同账号切周归一化时必须保留迷雾注视度，不因周四切周误清
        var weeklyBefore = await store.ReadWeeklyAsync("acc_mist_test", CancellationToken.None);
        var nextWeek = Client110AdvancedDungeonWeeklyRules.NormalizeForWeek(weeklyBefore, weeklyBefore.Week + 7);
        Check.True(nextWeek.MistHellparty is not null);
        Check.Equal(afterClear1.Gauge, nextWeek.MistHellparty!.Gauge);

        // 连续刷满后触发消耗，次数递增且注视度清零
        var state = afterClear1;
        for (int i = 0; i < 20 && state.Gauge < 100; i++)
            state = await LocalMistHellpartyRules.AdvanceAccountOnClearAsync(store, "acc_mist_test", now, partySize: 4);
        Check.Equal(100, state.Gauge);

        var consumed = await LocalMistHellpartyRules.ConsumeAccountOnAnomalyEnterAsync(store, "acc_mist_test", now);
        Check.Equal(0, consumed.Gauge);
        Check.Equal((byte)1, consumed.UsedRewards);
    }

    private static Task MistHellparty_DropDummyQualification_And_PvfCatalogIfPresent()
    {
        var room = new LocalDungeonRoom(2, 1, 100009962u, [
            new LocalDungeonMonster(109015870u, 140, 0, BlocksRoom: true) { HellPhase = 1 },
            new LocalDungeonMonster(LocalMistHellpartyRules.DropDummyCodePrimary, 140, 3, BlocksRoom: true) { HellPhase = 2 },
            new LocalDungeonMonster(LocalMistHellpartyRules.DropDummyCodeSecondary, 140, 3, BlocksRoom: true) { HellPhase = 2 }
        ], 15);
        var normalDef = new LocalDungeonDefinition(
            LocalMistHellpartyRules.WhiteCloudLighthouseDungeonId, 110, 0, 6, 2, room)
        {
            Rooms = [room],
            MistAnomalyActive = false
        };
        var anomalyDef = normalDef with { MazeIndex = 1, MistAnomalyActive = true };

        Check.True(!LocalMistHellpartyRules.IsMistAnomalyDropDummy(normalDef, room.Monsters[1]));
        Check.True(LocalMistHellpartyRules.IsMistAnomalyDropDummy(anomalyDef, room.Monsters[1]));
        Check.True(LocalMistHellpartyRules.IsMistAnomalyDropDummy(anomalyDef, room.Monsters[2]));
        Check.True(!LocalMistHellpartyRules.IsMistAnomalyDropDummy(anomalyDef, room.Monsters[0]));

        // 白海 6 张普通本 ID 全部识别
        uint[] mistDungeons = [100003306u, 100003307u, 100003308u, 100003309u, 100003310u, 100003311u];
        foreach (uint id in mistDungeons)
            Check.True(LocalMistHellpartyRules.IsMistDungeon(id));
        Check.True(!LocalMistHellpartyRules.IsMistDungeon(100003305u));
        return Task.CompletedTask;
    }
}
