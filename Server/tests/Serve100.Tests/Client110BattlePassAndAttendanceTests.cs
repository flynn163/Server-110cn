using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110BattlePassAndAttendanceTests
{
    private const string ValidHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN BattlePass permanent N108, Repeat arg=3, N1851 claimableCount/weeklyCap, ClaimAll, C1772 community and C507(243)", BattlePass110FullRulesAndWire);
        yield return ("110CN Daily Attendance 2370 (N1198/C1288), HoneyTime 313 (N1294/C680 45B/7B), Weekly 2208 (N1084/C1107/C681 45B/47B) and EventCenter (C2153/N2451)", AttendanceAndEventCenterRulesAndWire);
        yield return ("110CN online time publishes only on commit, preserves rejected intervals and splits the 06:00 reset", OnlineTimeCommit);
        yield return ("110CN Daily Attendance 2370 auto-send on town entry, Sunday double attend, N108 MMDD double days and N1198 highlight fields", DailyAttendance2370AutoSendAndSundayDouble);
        yield return ("110CN C507(149) AccountCargoUpgrade voucher and C507(308) FatigueMileage + N2171 4B rules and wire", ActivityRewardsAction149And308RulesAndWire);
        yield return ("110CN real Script.pvf probe for BattlePass 50-level weekly caps and 2370/313/2208 .evt catalogs", RealPvfProbe);
        yield return ("110CN real Script.pvf probe for all 8 activity reward fixes (A1/A2/B1/B2/B3/C/D/E)", RealPvfActivityRewardsAllEightFixesProbe);
    }

    private static Task BattlePass110FullRulesAndWire()
    {
        var def = BuildSample110BattlePassDefinition();
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));

        // 1. 常驻模式下 N108 必须下发非零截止时间且同时包含 2520 与 10014
        uint? endsAt = Client110FestivalItemsModule.ResolveActiveBattlePassEndsAt(() => def, now);
        Check.True(endsAt is > 0 and <= int.MaxValue, "Permanent BattlePass must produce valid synthetic deadline for N108");
        byte[] n108 = Client110FestivalItemsPackets.EventVisibility108([2370, 313, 2208, 10014], endsAt);
        Check.True(n108.Length > 3 + 5 * 15, "N108 should include event rows and parameter entries");
        // 参数段应包含 2413 + 2520 + 2370 = 3 项
        int eventCount = BinaryPrimitives.ReadUInt16LittleEndian(n108.AsSpan(0, 2));
        Check.Equal(5, eventCount);
        int paramCountOffset = 2 + eventCount * 15;
        Check.Equal((byte)3, n108[paramCountOffset]);

        // 2. 进城刷新周期 + 每日登录计数（在 TownReady 阶段也允许 CountLogin）
        var (account, assets, templates) = BuildSampleActor(now);
        var refreshPlan = LocalBattlePassMissionRules.PlanRefresh(account, assets, def, now, countLogin: true, new Random(1));
        var pass = refreshPlan.Assets.Premium.BattlePass;
        Check.Equal(3, pass.MissionState.Daily.Length);
        Check.Equal(13, pass.MissionState.Weekly.Length);
        Check.Equal(10, pass.MissionState.Season.Length);
        Check.Equal(1, pass.MissionState.Daily.Single(r => r.Id == 51).Progress);
        LocalBattlePassMissionRules.ValidatePlan(account, assets, refreshPlan);

        // 3. Repeat 任务可多次累加完成（通关 9 次目标 4 次 => claimable=2）
        pass = LocalBattlePassMissionRules.Apply(pass, def, new(0, 9), now);
        Check.Equal(9, pass.MissionState.Weekly.Single(r => r.Id == 1).Progress);

        // N1851 419B Repeat 行：+4=displayProgress(4), +8=I32 claimableCount(2), [0x19C]=weeklyGainedExp, [0x1A0]=weekIndex
        var wireDaily = pass.MissionState.Daily.Select(r => new LocalBattlePassMissionWire((ushort)r.Id, r.Progress, r.Progress >= def.Missions[r.Id].Target, r.Claimed)).ToArray();
        var wireRepeat = pass.MissionState.Weekly.Select(r =>
        {
            int target = def.Missions[r.Id].Target;
            int claimable = r.Progress / target;
            return new LocalBattlePassMissionWire((ushort)r.Id, claimable > 0 ? target : r.Progress, claimable > 0, false, claimable);
        }).ToArray();
        var wireSeason = pass.MissionState.Season.Select(r => new LocalBattlePassMissionWire((ushort)r.Id, r.Progress, r.Progress >= def.Missions[r.Id].Target, r.Claimed)).ToArray();
        byte[] n1851 = Client110MallGiftPackets.BattlePassMissions419(wireDaily, wireRepeat, wireSeason, weeklyBlocked: false, stageValue: 350, seasonParam: 2);
        Check.Equal(419, n1851.Length);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x100, 2)));
        Check.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(n1851.AsSpan(0x104, 4)));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n1851.AsSpan(0x108, 4))); // I32 claimableCount == 2
        Check.Equal(350, BinaryPrimitives.ReadInt32LittleEndian(n1851.AsSpan(0x19C, 4)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n1851.AsSpan(0x1A0, 2)));

        // 4. C1767 argument=3 (Repeat 轨) 解析与单条领奖
        byte[] c1767Repeat = new byte[29];
        c1767Repeat[13] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(c1767Repeat.AsSpan(14, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(c1767Repeat.AsSpan(16, 4), 3); // Repeat track
        BinaryPrimitives.WriteInt32LittleEndian(c1767Repeat.AsSpan(20, 4), 0);
        var parsedRepeat = Client110MallGiftPackets.ReadBattlePassMission110(c1767Repeat);
        Check.Equal((byte)1, parsedRepeat.Action);
        Check.Equal(3, parsedRepeat.Argument);

        pass = LocalBattlePassMissionRules.Claim(pass, def, LocalBattlePassMissionGroup.Weekly, 1, now);
        Check.Equal(5, pass.MissionState.Weekly.Single(r => r.Id == 1).Progress);
        Check.True(!pass.MissionState.Weekly.Single(r => r.Id == 1).Claimed);
        Check.Equal(100, pass.Experience);
        Check.Equal(100, pass.MissionState.WeeklyGainedExp);

        // 5. C1767 action=2 一键领取全部已完成任务（Daily ID=51 +30 exp, Repeat ID=1 剩余 1 份 +100 exp）
        var bpPremium = assets.Premium with { BattlePass = pass };
        var bpAccount = account with { Premium = bpPremium };
        var bpAssets = assets with { Premium = bpPremium };
        var claimAllPlan = LocalBattlePassMissionRules.PlanClaimAll(bpAccount, bpAssets, def, now);
        LocalBattlePassMissionRules.ValidatePlan(bpAccount, bpAssets, claimAllPlan);
        var afterAll = claimAllPlan.Assets.Premium.BattlePass;
        Check.True(afterAll.MissionState.Daily.Single(r => r.Id == 51).Claimed);
        Check.Equal(1, afterAll.MissionState.Weekly.Single(r => r.Id == 1).Progress);
        Check.Equal(230, afterAll.Experience);
        Check.Equal(230, afterAll.MissionState.WeeklyGainedExp);

        // 6. C1772 好友助力（mode=0 每日赠送 +10 exp 且自身 ReceivedCount+1，满 5 次领 mode=1 aux=0 +20 exp）
        var attState = Client110AttendanceEventsState.Empty;
        var currentAssets = claimAllPlan.Assets;
        var currentAccount = account with { Premium = currentAssets.Premium };
        var commPlan0 = Client110AttendanceEventsRules.Plan(
            currentAccount, currentAssets, attState,
            new Client110AttendanceEventsCommand(1, Client110AttendanceOperation.BattlePassCommunity, 0, 0),
            Client110AttendanceEventCatalogData.Empty, def, templates, now);
        Check.True(commPlan0.BattlePassChanged);
        Check.Equal(240, commPlan0.Assets.Premium.BattlePass.Experience);
        Check.Equal(1u, commPlan0.Next.BattlePassCommunity.ReceivedCount);
        byte[] n1863 = Client110AttendanceEventsModule.ToBattlePassCommunityNotice(commPlan0.Next, now);
        Check.Equal(8, n1863.Length);
        Check.Equal((byte)1, n1863[0]); // gaveToday
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1863.AsSpan(1, 4)));

        // 同日重复赠送应拒绝
        var commAccount0 = currentAccount with { Premium = commPlan0.Assets.Premium };
        Check.Throws<InvalidDataException>(() => Client110AttendanceEventsRules.Plan(
            commAccount0, commPlan0.Assets, commPlan0.Next,
            new Client110AttendanceEventsCommand(2, Client110AttendanceOperation.BattlePassCommunity, 0, 0),
            Client110AttendanceEventCatalogData.Empty, def, templates, now));

        // 累计 5 次后可领档位 0 (+20 exp)
        var readyTakeState = commPlan0.Next with
        {
            BattlePassCommunity = commPlan0.Next.BattlePassCommunity with { ReceivedCount = 5 }
        };
        var commPlan1 = Client110AttendanceEventsRules.Plan(
            commAccount0, commPlan0.Assets, readyTakeState,
            new Client110AttendanceEventsCommand(3, Client110AttendanceOperation.BattlePassCommunity, 1, 0),
            Client110AttendanceEventCatalogData.Empty, def, templates, now);
        Check.Equal(260, commPlan1.Assets.Premium.BattlePass.Experience);
        Check.Equal((byte)1, commPlan1.Next.BattlePassCommunity.MilestoneClaimedMask);

        // 7. C507 Action=243 背包使用 490714125 激活高级战令
        var certTpl = MakeStackableTemplate(490714125u);
        var commAccount1 = commAccount0 with { Premium = commPlan1.Assets.Premium };
        var assetsWithCert = Materialize(LocalAssetMutations.PlanGrant(commAccount1, commPlan1.Assets, [LocalGiftBoxRules.Grant(certTpl, 1, now)]));
        ushort certSlot = LocalItemRules.All(assetsWithCert).Single(i => i.Location == 0 && i.Template.TemplateId == 490714125u).Slot;
        var ticketPlan = Client110AttendanceEventsRules.Plan(
            commAccount1, assetsWithCert, commPlan1.Next,
            new Client110AttendanceEventsCommand(4, Client110AttendanceOperation.BattlePassTicketActivate, certSlot, 243),
            Client110AttendanceEventCatalogData.Empty, def, templates, now);
        Check.True(ticketPlan.BattlePassChanged && ticketPlan.AssetsChanged);
        Check.True(ticketPlan.Assets.Premium.BattlePass.Advanced);
        Check.True(LocalItemRules.All(ticketPlan.Assets).All(i => i.Template.TemplateId != 490714125u));

        return Task.CompletedTask;
    }

    private static Task AttendanceAndEventCenterRulesAndWire()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var (account, assets, templates) = BuildSampleActor(now);
        var rewardMap = new Dictionary<uint, LocalItemTemplate>();
        LocalItemTemplate Reg(uint id)
        {
            var t = MakeStackableTemplate(id);
            rewardMap[id] = t;
            return t;
        }
        foreach (uint id in new uint[]
        {
            490033665, 490033666, 490033672, 490033732, 490033733,
            490033728, 490033722, 490033723, 490033727, 490033724,
            490031252, 490031253, 490031248, 490031449
        })
        {
            Reg(id);
        }

        var catalog = new Client110AttendanceEventCatalogData(
            Daily2370: new Client110DailyAttendanceConfig(
                true,
                [new(490033665, 1), new(490033666, 1), new(490033665, 1), new(490033666, 1), new(490033665, 1)],
                [new(5, new(490033672, 1)), new(10, new(490033732, 1)), new(15, new(490033733, 1))]),
            HoneyTime313: new Client110HoneyTimeConfig(
                [new(900, new(490033728, 1)), new(900, new(490033722, 1)), new(900, new(490033723, 1)), new(900, new(490033727, 3))],
                [new(5, new(490033724, 1))]),
            Weekly2208: new Client110WeeklyAttendanceConfig(
                7, 4, 20, 3,
                [new(490031252, 2), new(490031253, 1), new(490031252, 1), new(490031253, 1), new(490031252, 1), new(490031253, 1), new(490031252, 1)],
                [new(2, new(490031248, 1))],
                new(490031449, 1)),
            RewardTemplates: rewardMap.ToImmutableDictionary());

        var state = Client110AttendanceEventsState.Empty;
        var curAssets = assets;

        // 1. 每日签到 2370：领当日 + 同日防重领 + N1198(37B) 校验 + 累计 5 天领奖
        var pDaily1 = Client110AttendanceEventsRules.Plan(
            account, curAssets, state,
            new Client110AttendanceEventsCommand(1, Client110AttendanceOperation.Daily2370Claim, 0, 0),
            catalog, null, templates, now);
        Check.Equal(1, pDaily1.Next.Daily2370.AccumulatedDays);
        Check.True(LocalItemRules.All(pDaily1.Assets).Any(i => i.Template.TemplateId == 490033665u));
        byte[] n1198 = Client110AttendanceEventPackets.DailyAttendanceNotice1198(
            Client110AttendanceEventsModule.ToDaily2370Notice(pDaily1.Next, catalog.Daily2370, now));
        Check.Equal(37, n1198.Length);
        Check.Equal(2370, BinaryPrimitives.ReadInt32LittleEndian(n1198.AsSpan(0, 4)));
        Check.Equal((byte)0, n1198[4]);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1198.AsSpan(5, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1198.AsSpan(0x1D, 4))); // todayAttended=1

        var daily1Assets = Materialize(pDaily1.Assets);
        Check.Throws<InvalidDataException>(() => Client110AttendanceEventsRules.Plan(
            account, daily1Assets, pDaily1.Next,
            new Client110AttendanceEventsCommand(2, Client110AttendanceOperation.Daily2370Claim, 0, 0),
            catalog, null, templates, now));

        var day5State = pDaily1.Next with { Daily2370 = pDaily1.Next.Daily2370 with { AccumulatedDays = 5 } };
        var pDailyAcc = Client110AttendanceEventsRules.Plan(
            account, daily1Assets, day5State,
            new Client110AttendanceEventsCommand(3, Client110AttendanceOperation.Daily2370Claim, 1, 0),
            catalog, null, templates, now);
        Check.Equal(1u, pDailyAcc.Next.Daily2370.AccumulateClaimedMask);
        Check.True(LocalItemRules.All(pDailyAcc.Assets).Any(i => i.Template.TemplateId == 490033672u));

        // 2. 累积在线 313 (HoneyTime)：累计 3600 秒自动累计 PeriodDays +1，领每日第 1 档(subType=1) 和第 4 档(subType=5)
        var dailyAccAssets = Materialize(pDailyAcc.Assets);
        var pHoneySync = Client110AttendanceEventsRules.Plan(
            account, dailyAccAssets, pDailyAcc.Next,
            new Client110AttendanceEventsCommand(4, Client110AttendanceOperation.HoneyTime313Sync, AddOnlineSeconds: 3600),
            catalog, null, templates, now);
        Check.Equal(3600, pHoneySync.Next.HoneyTime313.DailyOnlineSeconds);
        Check.Equal(1, pHoneySync.Next.HoneyTime313.PeriodDays);

        var pHoneyClaim0 = Client110AttendanceEventsRules.Plan(
            account, Materialize(pHoneySync.Assets), pHoneySync.Next,
            new Client110AttendanceEventsCommand(5, Client110AttendanceOperation.HoneyTime313Claim, Arg0: 1, Arg1: 0),
            catalog, null, templates, now);
        Check.Equal(1u, pHoneyClaim0.Next.HoneyTime313.DailyClaimedMask);
        Check.True(LocalItemRules.All(pHoneyClaim0.Assets).Any(i => i.Template.TemplateId == 490033728u));

        byte[] n1294 = Client110AttendanceEventPackets.HoneyTimeNotice1294(
            Client110AttendanceEventsModule.ToHoneyTimeNotice(pHoneyClaim0.Next));
        Check.Equal(52, n1294.Length);
        Check.Equal(3600, BinaryPrimitives.ReadInt32LittleEndian(n1294.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1294.AsSpan(5, 4)));
        Check.Equal(45, Client110FestivalItemsPackets.EventRewardAccepted45(313).Length);
        Check.Equal(7, Client110FestivalItemsPackets.EventRewardRejected7(313).Length);

        // 3. 每周奔跑 2208：通关 8 次 -> 常规签到第 1 周 + 补签第 2 周（自动伴随发 2 周累计奖 490031248）+ C681 特别奖 490031449
        var wState = pHoneyClaim0.Next;
        var wAssets = Materialize(pHoneyClaim0.Assets);
        for (int i = 0; i < 8; i++)
        {
            var clearPlan = Client110AttendanceEventsRules.Plan(
                account, wAssets, wState,
                new Client110AttendanceEventsCommand((ushort)(10 + i), Client110AttendanceOperation.Weekly2208DungeonClear),
                catalog, null, templates, now);
            wState = clearPlan.Next;
            wAssets = Materialize(clearPlan.Assets);
        }
        Check.Equal(8, wState.Weekly2208.DungeonClearCount);

        var pWeek1 = Client110AttendanceEventsRules.Plan(
            account, wAssets, wState,
            new Client110AttendanceEventsCommand(20, Client110AttendanceOperation.Weekly2208Attend),
            catalog, null, templates, now);
        Check.Equal(1, pWeek1.Next.Weekly2208.TotalAttendedWeeks);
        Check.True(pWeek1.Next.Weekly2208.AttendedThisWeek);
        Check.True(LocalItemRules.All(pWeek1.Assets).Any(i => i.Template.TemplateId == 490031252u));

        var pWeekBonus = Client110AttendanceEventsRules.Plan(
            account, Materialize(pWeek1.Assets), pWeek1.Next,
            new Client110AttendanceEventsCommand(21, Client110AttendanceOperation.Weekly2208Attend),
            catalog, null, templates, now);
        Check.Equal(2, pWeekBonus.Next.Weekly2208.TotalAttendedWeeks);
        Check.Equal(1, pWeekBonus.Next.Weekly2208.BonusUsedCount);
        Check.True((pWeekBonus.Next.Weekly2208.TotalClaimedMask & (1u << 2)) != 0, "2-week total reward bitmap must use bit 2");
        Check.True(LocalItemRules.All(pWeekBonus.Assets).Any(i => i.Template.TemplateId == 490031248u));

        var weeklyState = pWeekBonus.Next;
        var weeklyAssets = Materialize(pWeekBonus.Assets);
        for (int week = 2; week <= 6; week++)
        {
            var date = now.AddDays((week - 1) * 7);
            for (int clear = 0; clear < 4; clear++)
                weeklyState = Client110AttendanceEventsRules.Plan(account, weeklyAssets, weeklyState,
                    new(30, Client110AttendanceOperation.Weekly2208DungeonClear), catalog, null, templates, date).Next;
            var normal = Client110AttendanceEventsRules.Plan(account, weeklyAssets, weeklyState,
                new(31, Client110AttendanceOperation.Weekly2208Attend), catalog, null, templates, date);
            weeklyState = normal.Next;
            weeklyAssets = Materialize(normal.Assets);
            Check.Equal(week + 1, weeklyState.Weekly2208.TotalAttendedWeeks);
            Check.Equal(week + 1, weeklyState.Weekly2208.AttendedWeekIndices.Distinct().Count());
        }
        Check.Equal(254u, weeklyState.Weekly2208.WeeklyClaimedMask);
        var oldMarks = weeklyState with
        {
            Weekly2208 = weeklyState.Weekly2208 with { WeeklyClaimedMask = 126, AttendedWeekIndices = [1, 2, 3, 4, 5, 6] }
        };
        var repaired = Client110AttendanceEventsRules.NormalizeForTime(oldMarks, catalog, null, now.AddDays(35));
        Check.Equal(254u, repaired.Weekly2208.WeeklyClaimedMask);
        Check.Equal(7, repaired.Weekly2208.TotalAttendedWeeks);
        Check.Equal(weeklyState.Weekly2208.TotalClaimedMask, repaired.Weekly2208.TotalClaimedMask);

        var pSpecial = Client110AttendanceEventsRules.Plan(
            account, Materialize(pWeekBonus.Assets), pWeekBonus.Next,
            new Client110AttendanceEventsCommand(22, Client110AttendanceOperation.Weekly2208ClaimSpecial),
            catalog, null, templates, now);
        Check.True(pSpecial.Next.Weekly2208.SpecialRewardClaimed);
        Check.True(LocalItemRules.All(pSpecial.Assets).Any(i => i.Template.TemplateId == 490031449u));

        // 校验 N1084 463B 布局 & ACK681 非对称失败 47B 红线
        byte[] n1084 = Client110AttendanceEventPackets.WeeklyAttendanceNotice1084(
            Client110AttendanceEventsModule.ToWeekly2208Notice(pSpecial.Next, catalog.Weekly2208, now));
        Check.Equal(463, n1084.Length);
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n1084.AsSpan(0x04, 4)));
        Check.Equal(1 << 2, BinaryPrimitives.ReadInt32LittleEndian(n1084.AsSpan(0x08, 4)));
        Check.Equal(8, BinaryPrimitives.ReadInt32LittleEndian(n1084.AsSpan(0x1B4, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1084.AsSpan(0x1BC, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1084.AsSpan(0x1C0, 4)));
        Check.Equal(45, Client110AttendanceEventPackets.EventSpecialReward681Accepted45(2208).Length);
        Check.Equal(47, Client110AttendanceEventPackets.EventSpecialReward681Rejected47(2208).Length);

        // 4. 活动中心 C2153 / N2451 消红点
        var ecPlan = Client110AttendanceEventsRules.Plan(
            account, Materialize(pSpecial.Assets), pSpecial.Next,
            new Client110AttendanceEventsCommand(23, Client110AttendanceOperation.EventCenterAction, 2, 2370),
            catalog, null, templates, now);
        byte[] n2451 = Client110AttendanceEventsModule.ToEventCenterNotice(
            ecPlan.Next, catalog, null, account,
            new HashSet<ushort> { 2370, 313, 2208 }, now);
        Check.True(n2451.Length >= 8);
        Check.True(ecPlan.Next.EventCenter.DismissedRedDots.Contains(2370u));

        return Task.CompletedTask;
    }

    private sealed class AttendanceStore : IClient110AttendanceEventsStore
    {
        public Client110AttendanceEventsState? Current;
        public Task<Client110AttendanceEventsState?> ReadClient110AttendanceEventsAsync(LocalAccountSnapshot account, CancellationToken token)
            => Task.FromResult(Current);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110AttendanceEventsAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before, Client110AttendanceEventsPlan plan, CancellationToken token)
            => ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this, account, before, plan.Next));

        private sealed class Write(AttendanceStore store, LocalAccountSnapshot account,
            LocalAssetsSnapshot assets, Client110AttendanceEventsState next) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => store.Current = next;
            public void Dispose() { }
        }
    }

    private static async Task OnlineTimeCommit()
    {
        var start = new DateTimeOffset(2026, 12, 7, 5, 40, 0, TimeSpan.FromHours(8));
        var now = start;
        var (account, before, templates) = BuildSampleActor(now);
        var catalog = Client110AttendanceEventCatalogData.Empty with
        {
            HoneyTime313 = new([new(900, new(490033728, 1))], [])
        };
        var store = new AttendanceStore();
        var assets = new Client110BakalRaidTests.InMemoryBakalMailStore();
        assets.Seed(account, before);
        var executor = new Client110AttendanceEventsExecutor(assets, store, catalog, null, templates, new FoundationExecutor(), () => now);
        var states = ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), account)
            .Add(typeof(LocalAssetsSnapshot), before);
        async Task<Client110AttendanceEventsOutcome> Execute(int second, bool claim = false, bool abandon = false)
        {
            now = start.AddSeconds(second);
            var request = new Client110AttendanceEventsCommand(1, claim
                ? Client110AttendanceOperation.HoneyTime313Claim : Client110AttendanceOperation.HoneyTime313Sync, 1, 0);
            var effect = await executor.ExecuteAsync(request, new(account.OwnerGuid, new(true, 0, null, states)), default);
            using var write = effect.Prepared;
            var outcome = (Client110AttendanceEventsOutcome)(write?.Success ?? effect).Outcome!;
            if (!abandon)
            {
                Check.True(write?.Commit() is null);
                foreach (var state in outcome.StateChanges)
                    states = states.SetItem(state.GetType(), state);
            }
            return outcome;
        }

        Check.True((await Execute(0)).Accepted);
        Check.True(!(await Execute(899, claim: true)).Accepted);
        Check.Equal(900, (await Execute(900, abandon: true)).State.HoneyTime313.DailyOnlineSeconds);
        Check.Equal(0, store.Current!.HoneyTime313.DailyOnlineSeconds);
        Check.Equal(900, (await Execute(900)).State.HoneyTime313.DailyOnlineSeconds);
        Check.Equal(900, (await Execute(900)).State.HoneyTime313.DailyOnlineSeconds);
        Check.True(!(await Execute(1260, claim: true)).Accepted);
        var after = (await Execute(1260)).State.HoneyTime313;
        Check.Equal(60, after.DailyOnlineSeconds);
        Check.Equal(1, after.PeriodDays);
        Check.Equal(0u, after.DailyClaimedMask);
        var elapsed = states[typeof(Client110AttendanceClock)] as Client110AttendanceClock;
        Check.Equal(0, elapsed!.Elapsed(account with { Epoch = account.Epoch + 1 }, now.AddMinutes(20)));
        var yesterday = Client110AttendanceEventsRules.NormalizeForTime(null, catalog, null, start);
        var weekly = Client110AttendanceEventsRules.Plan(account, before, yesterday,
            new(2, Client110AttendanceOperation.Weekly2208DungeonClear),
            catalog with { Weekly2208 = new(7, 4, 1, 3, [], [], null) }, null, null, now);
        Check.Equal(1, weekly.Next.Weekly2208.DungeonClearCount);
        Check.Equal(yesterday.HoneyTime313, weekly.Next.HoneyTime313);
        var split = Client110AttendanceEventsRules.NormalizeForTime(weekly.Next, catalog, null, now, 1260);
        Check.Equal(60, split.HoneyTime313.DailyOnlineSeconds);
        Check.Equal(1, split.HoneyTime313.PeriodDays);
    }

    private static Task DailyAttendance2370AutoSendAndSundayDouble()
    {
        // 2026-12-08 为周二 (UTC+8)
        var tuesday = new DateTimeOffset(2026, 12, 8, 17, 0, 0, TimeSpan.FromHours(8));
        var (account, assets, templates) = BuildSampleActor(tuesday);

        var dailyRewards = Enumerable.Range(0, 21)
            .Select(i => new Client110EventRewardGrant(490033665u + (uint)(i % 7), 1))
            .ToImmutableArray();
        var rewardMap = dailyRewards.Select(r => r.TemplateId)
            .Concat([490033672u, 490033732u, 490033733u])
            .Distinct()
            .ToImmutableDictionary(id => id, MakeStackableTemplate);

        var catalog = new Client110AttendanceEventCatalogData(
            Daily2370: new Client110DailyAttendanceConfig(
                AutoSendDailyReward: true,
                DailyRewards: dailyRewards,
                AccumulateRewards:
                [
                    new(5, new(490033672u, 1)),
                    new(10, new(490033732u, 1)),
                    new(15, new(490033733u, 1))
                ]),
            HoneyTime313: null,
            Weekly2208: null,
            RewardTemplates: rewardMap);

        // 1. 工作日首次进城 Sync(Arg0=1)：自动签到第 1 天，邮件直发，普通背包不变
        var p1 = Client110AttendanceEventsRules.Plan(
            account, assets, null,
            new Client110AttendanceEventsCommand(1, Client110AttendanceOperation.Sync, Arg0: 1),
            catalog, null, templates, tuesday);
        Check.True(p1.MailDelivered, "Auto-send daily 2370 must deliver reward via system mail");
        Check.Equal(1, p1.Next.Daily2370.AccumulatedDays);
        Check.Equal(1, p1.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(490033665u, p1.Character.Gameplay.Mailbox.Mails[0].Attachments[0].Asset.Template.TemplateId);
        Check.True(!LocalItemRules.All(p1.Assets).Any(i => i.Template.TemplateId == 490033665u));

        // 校验 N1198 37B：+0x05=1, +0x19=1(todayProgress), +0x1D=1(todayAttended), +0x21=0(highlightDayIndex)
        byte[] n1198Day1 = Client110AttendanceEventPackets.DailyAttendanceNotice1198(
            Client110AttendanceEventsModule.ToDaily2370Notice(p1.Next, catalog.Daily2370, tuesday));
        Check.Equal(37, n1198Day1.Length);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1198Day1.AsSpan(0x05, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1198Day1.AsSpan(0x19, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1198Day1.AsSpan(0x1D, 4)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n1198Day1.AsSpan(0x21, 4)));

        // 同日再次进城 Sync(Arg0=1) 幂等无变更
        var accAfter1 = account with { Selected = p1.Character, Characters = [p1.Character] };
        var assetsAfter1 = Materialize(p1.Assets);
        var p1Repeat = Client110AttendanceEventsRules.Plan(
            accAfter1, assetsAfter1, p1.Next,
            new Client110AttendanceEventsCommand(2, Client110AttendanceOperation.Sync, Arg0: 1),
            catalog, null, templates, tuesday.AddMinutes(30));
        Check.True(!p1Repeat.MailDelivered && !p1Repeat.AssetsChanged);
        Check.Equal(1, p1Repeat.Next.Daily2370.AccumulatedDays);

        // 2. 星期日 (2026-12-13) 进城 Sync(Arg0=1)：周日双倍签到 +2 天、发 2 封独立邮件
        var sunday = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.FromHours(8));
        var pSun = Client110AttendanceEventsRules.Plan(
            accAfter1, assetsAfter1, p1.Next,
            new Client110AttendanceEventsCommand(3, Client110AttendanceOperation.Sync, Arg0: 1),
            catalog, null, templates, sunday);
        Check.True(pSun.MailDelivered);
        Check.Equal(3, pSun.Next.Daily2370.AccumulatedDays);
        Check.Equal(3, pSun.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(490033666u, pSun.Character.Gameplay.Mailbox.Mails[1].Attachments[0].Asset.Template.TemplateId);
        Check.Equal(490033667u, pSun.Character.Gameplay.Mailbox.Mails[2].Attachments[0].Asset.Template.TemplateId);

        byte[] n1198Sun = Client110AttendanceEventPackets.DailyAttendanceNotice1198(
            Client110AttendanceEventsModule.ToDaily2370Notice(pSun.Next, catalog.Daily2370, sunday));
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(n1198Sun.AsSpan(0x05, 4)));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n1198Sun.AsSpan(0x21, 4))); // 高亮第 3 格(0-based=2)

        // 3. 第 20 天逢周日：只签到第 21 天不跨轮清空已领掩码，次日才自动开新一轮
        var day20State = pSun.Next with { Daily2370 = new Client110DailyAttendance2370State(Client110AttendanceEventsRules.DayPeriod(tuesday), 20, 0b111u) };
        var accSun = account with { Selected = pSun.Character, Characters = [pSun.Character] };
        var assetsSun = Materialize(pSun.Assets);
        var pDay21 = Client110AttendanceEventsRules.Plan(
            accSun, assetsSun, day20State,
            new Client110AttendanceEventsCommand(4, Client110AttendanceOperation.Sync, Arg0: 1),
            catalog, null, templates, sunday);
        Check.Equal(21, pDay21.Next.Daily2370.AccumulatedDays);
        Check.Equal(0b111u, pDay21.Next.Daily2370.AccumulateClaimedMask);
        Check.Equal(4, pDay21.Character.Gameplay.Mailbox.Mails.Length);

        var monday = sunday.AddDays(1);
        var accDay21 = account with { Selected = pDay21.Character, Characters = [pDay21.Character] };
        var pNextCycle = Client110AttendanceEventsRules.Plan(
            accDay21, Materialize(pDay21.Assets), pDay21.Next,
            new Client110AttendanceEventsCommand(5, Client110AttendanceOperation.Sync, Arg0: 1),
            catalog, null, templates, monday);
        Check.Equal(1, pNextCycle.Next.Daily2370.AccumulatedDays);
        Check.Equal(0u, pNextCycle.Next.Daily2370.AccumulateClaimedMask);

        // 4. 校验 N108 下发 2370 参数段：int_data[0]=1(目标次数), int_data[1..10]=周日 MMDD (含 1213)
        int[] sundays = Client110FestivalItemsPackets.UpcomingSundayMmdd(tuesday);
        Check.Equal(10, sundays.Length);
        Check.Equal(1213, sundays[0]);
        Check.Equal(1220, sundays[1]);
        byte[] n108 = Client110FestivalItemsPackets.EventVisibility108([2370], dailyAttendanceDoubleDaysMmdd: sundays);
        int paramBase = 2 + 15 + 1 + Client110FestivalItemsPackets.EventParamEntryBytes; // 跳过 2413 参数段
        Check.Equal((ushort)2370, BinaryPrimitives.ReadUInt16LittleEndian(n108.AsSpan(paramBase, 2)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n108.AsSpan(paramBase + 2, 4)));
        Check.Equal(1213, BinaryPrimitives.ReadInt32LittleEndian(n108.AsSpan(paramBase + 6, 4)));
        Check.Equal(1220, BinaryPrimitives.ReadInt32LittleEndian(n108.AsSpan(paramBase + 10, 4)));

        return Task.CompletedTask;
    }

    private static Task RealPvfProbe()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        if (!File.Exists(pvfPath))
            return Task.CompletedTask;

        string[] profileCandidates =
        [
            Path.Combine(AppContext.BaseDirectory, "Data", "Client110Profile.json"),
            @"E:\PC\DNF100\DNF100\CloudLauncher100\worktrees\bridge-110cn-20261123\Server\Data\Client110Profile.json"
        ];
        string? profilePath = profileCandidates.FirstOrDefault(File.Exists);
        if (profilePath is null)
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var templates = new LocalPvfItemTemplates(provider);

        // 1. 真实 110CN BattlePass 解析探针
        string bpText = provider.ReadText("etc/chn_battlepass.etc", 524_288);
        var bpDef = LocalBattlePassCatalog.Parse(bpText, ValidHash, isClient110: true) with
        {
            Schedule = LocalBattlePassSchedule.Permanent
        };
        Check.Equal(50, bpDef.MaxLevel);
        Check.True(bpDef.UsesRepeatMissions);
        Check.Equal(11, bpDef.WeeklyGainableExp.Length);
        Check.Equal(6000, bpDef.WeeklyExpCap(0));
        Check.Equal(6500, bpDef.WeeklyExpCap(1));
        Check.Equal(10000, bpDef.WeeklyExpCap(5));
        Check.Equal(10, bpDef.CommunityGiveRewardExp);
        Check.Equal(3, bpDef.CommunityTakeRewards.Length);
        Check.Equal(10, bpDef.CeraConsumptionExpPercentage);

        // 2. 真实 110CN 2370 / 313 / 2208 活动 .evt 解析与奖励模板预热探针
        var attCatalog = Client110AttendanceEventCatalog.Load(provider, templates);
        Check.True(attCatalog.Daily2370 is { DailyRewards.Length: 21, AccumulateRewards.Length: 3 });
        Check.Equal(490033665u, attCatalog.Daily2370!.DailyRewards[0].TemplateId);
        Check.Equal(490033672u, attCatalog.Daily2370!.AccumulateRewards[0].Reward.TemplateId);

        Check.True(attCatalog.HoneyTime313 is { DailyTiers.Length: 4, PeriodTiers.Length: 4 });
        Check.Equal(900, attCatalog.HoneyTime313!.DailyTiers[0].DurationSeconds);
        Check.Equal(490033728u, attCatalog.HoneyTime313!.DailyTiers[0].Reward.TemplateId);
        Check.Equal(490033724u, attCatalog.HoneyTime313!.PeriodTiers[0].Reward.TemplateId);

        Check.True(attCatalog.Weekly2208 is { DurationWeeks: 7, RequiredDungeonClears: 4, MinLevel: 20, MaxBonusCount: 3 });
        Check.Equal(7, attCatalog.Weekly2208!.WeeklyRewards.Length);
        Check.Equal(3, attCatalog.Weekly2208!.TotalWeekRewards.Length);
        Check.Equal(490031449u, attCatalog.Weekly2208!.SpecialReward!.TemplateId);

        Check.True(attCatalog.GetRewardTemplate(490033665u) is not null);
        Check.True(attCatalog.GetRewardTemplate(490033728u) is not null);
        Check.True(attCatalog.GetRewardTemplate(490031449u) is not null);

        return Task.CompletedTask;
    }

    private static Task ActivityRewardsAction149And308RulesAndWire()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var (account, assets, templates) = BuildSampleActor(now);
        var catalog = Client110AttendanceEventCatalogData.Empty;
        var cargoDef = new LocalAccountCargoDefinition(60,
        [
            new(0, 8, 50_000_000, 0, 0, 0, -1),
            new(8, 16, 100_000_000, 0, 0, 1000, -1),
            new(16, 24, 200_000_000, 0, 0, 0, 1001)
        ]);

        // B3: 490714210 账号金库升级工具 (C507 Action=149)
        var voucherTpl = MakeStackableTemplate(490714210u);
        assets = Materialize(LocalAssetMutations.PlanGrant(account, assets, [LocalGiftBoxRules.Grant(voucherTpl, 2, now)]));
        ushort voucherSlot = assets.Items.Single(i => i.Template.TemplateId == 490714210u).Slot;

        // 未开通账号金库时拒绝
        Check.Throws<InvalidDataException>(() => Client110AttendanceEventsRules.Plan(
            account, assets with { AccountCargoCapacity = 0 }, null,
            new Client110AttendanceEventsCommand(1, Client110AttendanceOperation.AccountCargoVoucherUpgrade, voucherSlot, 1),
            catalog, null, templates, now, cargoDef));

        // 8 -> 16 (免费耗券升级)
        var openedAssets = assets with { AccountCargoCapacity = 8 };
        var up1 = Client110AttendanceEventsRules.Plan(
            account, openedAssets, null,
            new Client110AttendanceEventsCommand(2, Client110AttendanceOperation.AccountCargoVoucherUpgrade, voucherSlot, 1),
            catalog, null, templates, now, cargoDef);
        Check.True(up1.AccountCargoUpgraded);
        Check.Equal((ushort)16, up1.Assets.AccountCargoCapacity);
        Check.Equal(1u, up1.Assets.Items.Single(i => i.Template.TemplateId == 490714210u).Count);

        // 16 -> 24 (即使 Commodity != -1 也可通过券免费升级)
        var up2 = Client110AttendanceEventsRules.Plan(
            account, Materialize(up1.Assets), up1.Next,
            new Client110AttendanceEventsCommand(3, Client110AttendanceOperation.AccountCargoVoucherUpgrade, voucherSlot, 1),
            catalog, null, templates, now, cargoDef);
        Check.Equal((ushort)24, up2.Assets.AccountCargoCapacity);
        Check.True(!up2.Assets.Items.Any(i => i.Template.TemplateId == 490714210u));

        // 已满级时拒绝
        var maxAssets = Materialize(LocalAssetMutations.PlanGrant(account, up2.Assets, [LocalGiftBoxRules.Grant(voucherTpl, 1, now)]));
        ushort voucherSlot2 = maxAssets.Items.Single(i => i.Template.TemplateId == 490714210u).Slot;
        Check.Throws<InvalidDataException>(() => Client110AttendanceEventsRules.Plan(
            account, maxAssets, up2.Next,
            new Client110AttendanceEventsCommand(4, Client110AttendanceOperation.AccountCargoVoucherUpgrade, voucherSlot2, 1),
            catalog, null, templates, now, cargoDef));

        // B2: 490031252 30刷图点数 (C507 Action=308 + N2171 4B)
        var fmTpl = MakeStackableTemplate(490031252u);
        var fmAssets = Materialize(LocalAssetMutations.PlanGrant(account, assets, [LocalGiftBoxRules.Grant(fmTpl, 2, now)]));
        ushort fmSlot = fmAssets.Items.Single(i => i.Template.TemplateId == 490031252u).Slot;

        var fm1 = Client110AttendanceEventsRules.Plan(
            account, fmAssets, null,
            new Client110AttendanceEventsCommand(5, Client110AttendanceOperation.AddFatigueMileage, fmSlot, 30),
            catalog, null, templates, now, cargoDef);
        Check.Equal(30u, fm1.Next.GetCharacterFatigueMileage(account.Selected!.Id));
        Check.Equal(1u, fm1.Assets.Items.Single(i => i.Template.TemplateId == 490031252u).Count);

        var fm2 = Client110AttendanceEventsRules.Plan(
            account, Materialize(fm1.Assets), fm1.Next,
            new Client110AttendanceEventsCommand(6, Client110AttendanceOperation.AddFatigueMileage, fmSlot, 30),
            catalog, null, templates, now, cargoDef);
        Check.Equal(60u, fm2.Next.GetCharacterFatigueMileage(account.Selected!.Id));

        byte[] n2171 = Client110AttendanceEventPackets.FatigueMileageNotice4(60u);
        Check.Equal(4, n2171.Length);
        Check.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(n2171));

        return Task.CompletedTask;
    }

    private static Task RealPvfActivityRewardsAllEightFixesProbe()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        if (!File.Exists(pvfPath))
            return Task.CompletedTask;

        string[] profileCandidates =
        [
            Path.Combine(AppContext.BaseDirectory, "Data", "Client110Profile.json"),
            @"E:\PC\DNF100\DNF100\CloudLauncher100\worktrees\bridge-110cn-20261123\Server\Data\Client110Profile.json"
        ];
        string? profilePath = profileCandidates.FirstOrDefault(File.Exists);
        if (profilePath is null)
            return Task.CompletedTask;

        bool prevDisableFixed = LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        try
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var templates = new LocalPvfItemTemplates(pvf);
            var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
            var (account, assets, _) = BuildSampleActor(now);

            // A1 & A2: 2022 耕耘上衣（490714168/490714171）与 12 期稀有装扮重复 ability case index（490714186）
            var giftBoxes = new LocalPvfGiftBoxCatalog(pvf);
            foreach (uint boxId in new[] { 490714168u, 490714171u, 490714186u })
            {
                giftBoxes.Prepare([boxId]);
                var box = giftBoxes.Get(boxId);
                Check.True(box is not null, $"Box {boxId} must load cleanly");
                Check.True(box!.Categories.Length > 0);
                for (int cIdx = 0; cIdx < box.Categories.Length; cIdx++)
                {
                    foreach (var rew in box.Categories[cIdx].Rewards)
                        Check.True(rew.UnavailableReason is null, $"Box {boxId} cat {cIdx} reward {rew.TemplateId} failed: {rew.UnavailableReason}");
                }
            }

            // B1: 战令稀有/神器克隆升级券（含 [/group] 闭合标签）
            var avatarConv = new LocalAvatarConversionCatalog(pvf);
            foreach (uint ticketId in new[] { 490714188u, 490714201u })
            {
                try { avatarConv.Prepare(ticketId, 0); }
                catch (InvalidDataException ex) when (ex.Message == "This ticket does not list the selected avatar") { }
                var convDef = avatarConv.GetConversion(ticketId);
                Check.True(convDef is not null && convDef.Replacements.Count > 0, $"Avatar conversion ticket {ticketId} must load");
                uint sampleIn = convDef!.Replacements.Keys.First();
                uint sampleOut = convDef.Replacements[sampleIn];
                avatarConv.Prepare(ticketId, sampleIn);
                Check.True(avatarConv.GetTarget(sampleIn) is not null && avatarConv.GetTarget(sampleOut) is not null);
            }

            // C: 490714205 坚固的金刚石金库扩展券礼盒 -> 直升个人金库 104 格
            var cargoGift = new LocalPvfCargoStageGiftCatalog(pvf);
            cargoGift.Prepare();
            var cargoSrc = cargoGift.GetSource(490714205u);
            Check.True(cargoSrc is not null, "Cargo stage gift 490714205 must load");
            var cargoAssets = Materialize(LocalAssetMutations.PlanGrant(account, assets with { PersonalCargoCapacity = 8 }, [LocalGiftBoxRules.Grant(cargoSrc!, 1, now)]));
            ushort cargoSlot = cargoAssets.Items.Single(i => i.Template.TemplateId == 490714205u).Slot;
            var cargoPlan = LocalCargoStageGiftRules.Plan(account, cargoAssets,
                new LocalCashPackageOpenCommand(1, cargoSlot) { RequestOpcode = 160, RandomRequest = true }, cargoGift, now.ToUnixTimeSeconds());
            Check.Equal((ushort)104, cargoPlan.Assets.PersonalCargoCapacity);

            // D: 490714212 玲珑徽章重铸器 -> 23 种堆叠徽章互转
            var petEvo = new LocalPetEvolutionCatalog(pvf);
            petEvo.PrepareAny(490714212u, 490706338u);
            var evoDef = petEvo.GetEvolution(490714212u);
            Check.True(evoDef is not null && evoDef.IsEquipmentConverter && evoDef.EquipmentOutputs.Length == 23);
            foreach (var (outId, _) in evoDef!.EquipmentOutputs)
                Check.True(petEvo.GetEquipmentTemplate(outId) is not null, $"Emblem output {outId} must load");
            var inTpl = petEvo.GetEquipmentTemplate(490706338u)!;
            var evoAssets = Materialize(LocalAssetMutations.PlanGrant(account, assets,
                [LocalGiftBoxRules.Grant(evoDef.Source, 1, now), LocalGiftBoxRules.Grant(inTpl, 1, now)]));
            ushort evoSrcSlot = evoAssets.Items.Single(i => i.Template.TemplateId == 490714212u).Slot;
            ushort evoInSlot = evoAssets.Items.Single(i => i.Template.TemplateId == 490706338u).Slot;
            var evoPlan = LocalPetEvolutionRules.Plan(account, evoAssets,
                new LocalPetEvolutionCommand(1, evoSrcSlot, 0, 0, 146, 0, evoInSlot), petEvo, now.ToUnixTimeSeconds());
            Check.True(evoPlan.Assets.Items.Any(i => i.Template.TemplateId != 490706338u && evoDef.EquipmentInputs.Contains(i.Template.TemplateId)));

            // E: 3 种活动药水（490714196 无尽斗神、490033678 活动雷米、1000 野草莓）
            var potionCatalog = new LocalPvfPotionCatalog();
            templates.Prepare([490714196u, 490033678u, 1000u]);
            var resources = new CommerceResourceTexts(pvf);
            var stkIdx = resources.OptionalIndex("stackable");
            foreach (uint pid in new[] { 490714196u, 490033678u, 1000u })
            {
                var tpl = templates.Get(pid)!;
                string rawText = pvf.ReadText(stkIdx[pid], 262_144);
                Check.True(potionCatalog.Prepare(tpl, rawText, isClient110: true), $"Potion {pid} must prepare cleanly");
                var pDef = potionCatalog.GetPotion(pid)!;
                var pAssets = Materialize(LocalAssetMutations.PlanGrant(account, assets, [LocalGiftBoxRules.Grant(tpl, 1, now)]));
                ushort pSlot = pAssets.Items.Single(i => i.Template.TemplateId == pid).Slot;
                var pPlan = LocalPotionRules.Plan(account, pAssets,
                    new LocalPotionUseCommand(1, pSlot, 0, 1u, pid), pDef, now.ToUnixTimeMilliseconds());
                if (pid == 490714196u)
                {
                    Check.True(pDef.PreserveStack, "490714196 must preserve stack");
                    Check.True(pDef.Client110QuickSlotRoar, "490714196 must use its verified automatic quick-slot effect");
                    Check.Equal(1u, pPlan.Assets.Items.Single(i => i.Template.TemplateId == pid).Count);
                }
                else
                {
                    Check.True(!pPlan.Assets.Items.Any(i => i.Template.TemplateId == pid));
                }
            }

            // B2 & B3: 从真实 PVF 自动识别 490714210 与 490031252
            var attCatalog = Client110AttendanceEventCatalog.Load(pvf, templates);
            Check.True(attCatalog.IsAccountCargoUpgradeVoucher(490714210u));
            Check.Equal(30u, attCatalog.GetFatigueMileageAmount(490031252u));
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisableFixed;
        }
        return Task.CompletedTask;
    }

    private static LocalBattlePassDefinition BuildSample110BattlePassDefinition()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("[certificate index]");
        sb.AppendLine("490714125 490711700");
        sb.AppendLine("[/certificate index]");
        sb.AppendLine("[package index]");
        sb.AppendLine("490711701");
        sb.AppendLine("[/package index]");
        sb.AppendLine("[buy restrict code]");
        sb.AppendLine("70289");
        sb.AppendLine("[/buy restrict code]");
        sb.AppendLine("[exp table]");
        for (int lv = 1; lv <= 50; lv++)
            sb.AppendLine($"{lv} {(lv == 50 ? 0 : lv == 49 ? 2000 : 1000)}");
        sb.AppendLine("[/exp table]");
        for (int lv = 1; lv <= 50; lv++)
            sb.AppendLine($"[level reward]\n{lv} 490033665 1 0 490033666 1 1\n[/level reward]");
        sb.AppendLine("[golden mission exp ratio]");
        sb.AppendLine("1");
        sb.AppendLine("[/golden mission exp ratio]");
        sb.AppendLine("[weekly gainable exp]");
        sb.AppendLine("0 6000 1 6500 2 6500 3 7000 4 7000 5 10000");
        sb.AppendLine("[/weekly gainable exp]");
        sb.AppendLine("[community give reward exp]");
        sb.AppendLine("10");
        sb.AppendLine("[/community give reward exp]");
        sb.AppendLine("[community take reward exp info]");
        sb.AppendLine("5 20 10 30 20 40");
        sb.AppendLine("[/community take reward exp info]");
        sb.AppendLine("[cera consumption exp percentage]");
        sb.AppendLine("10");
        sb.AppendLine("[/cera consumption exp percentage]");

        (int Id, int Target, int Exp, int EventType, string Title)[] missions =
        [
            (51, 1, 30, 30, "每日登录"),
            (6, 4, 10, 2, "消灭领主"),
            (5, 30, 10, 3, "消耗疲劳"),
            (1, 4, 100, 0, "通关推荐图"),
            (15, 4, 200, 70, "畅玩每日"),
            (14, 1, 200, 71, "畅玩限定"),
            (50, 1, 200, 92, "风暴逆鳞"),
            (90, 1, 200, 91, "贵族暮色"),
            (56, 1, 200, 79, "贵族机要"),
            (55, 1, 200, 78, "寂静城"),
            (57, 1, 200, 80, "机械战神"),
            (94, 1, 300, 94, "白云溪谷"),
            (95, 1, 300, 95, "索利达里斯"),
            (93, 1, 300, 93, "盖波加"),
            (91, 1, 400, 90, "军团"),
            (103, 1, 600, 88, "巴卡尔"),
            (20, 5, 700, 75, "装备成长"),
            (128, 1, 700, 76, "属性传送"),
            (62, 100, 700, 17, "分解装备"),
            (7, 20, 700, 18, "修理装备"),
            (22, 20, 700, 6, "S评分通关"),
            (9, 10, 700, 16, "强化装备"),
            (13, 10, 700, 38, "增幅装备"),
            (96, 1, 700, 96, "幽暗岛"),
            (3, 10, 700, 60, "冒险限定"),
            (64, 20, 700, 86, "佣兵召唤")
        ];
        foreach (var m in missions)
            sb.AppendLine($"[mission]\n{m.Id} {m.Target} {m.Exp} {m.EventType} `{m.Title}` -1\n[/mission]");

        sb.AppendLine("[daily mission]");
        sb.AppendLine("51 6 5");
        sb.AppendLine("[/daily mission]");
        sb.AppendLine("[repeat mission]");
        sb.AppendLine("1 15 14 50 90 56 55 57 94 95 93 91 103");
        sb.AppendLine("[/repeat mission]");
        sb.AppendLine("[season mission]");
        sb.AppendLine("20 128 62 7 22 9 13 96 3 64");
        sb.AppendLine("[/season mission]");

        return LocalBattlePassCatalog.Parse(sb.ToString(), ValidHash, isClient110: true) with
        {
            Schedule = LocalBattlePassSchedule.Permanent
        };
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, ILocalItemTemplates Templates) BuildSampleActor(DateTimeOffset now)
    {
        var (account, assets, _) = LocalDamageFontTests.Seed();
        var stats = account.Selected!.Stats.Values
            .SetItem("hp_max", 10000)
            .SetItem("mp_max", 10000);
        var upgraded = account.Selected! with { Level = 110, Stats = new LocalCharacterStats(stats) };
        var readyAccount = account with
        {
            Phase = LocalEntryPhase.TownReady,
            Characters = [upgraded],
            Selected = upgraded
        };
        return (readyAccount, assets, new StubItemTemplates());
    }

    private static LocalItemTemplate MakeStackableTemplate(uint templateId) => new(
        TemplateId: templateId,
        Kind: LocalItemKind.Stackable,
        FirstBagSlot: 65,
        LastBagSlot: 120,
        WornSlot: ushort.MaxValue,
        NativeStackLimit: 1000,
        MaximumDurability: 0,
        MinimumLevel: 1,
        UsableJobs: ushort.MaxValue,
        ResourceHash: ValidHash);

    private static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot assets) => assets with
    {
        Items = assets.Items.Select(i => i.InstanceId == Guid.Empty ? i with { InstanceId = Guid.NewGuid() } : i).ToImmutableArray()
    };

    private sealed class StubItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => MakeStackableTemplate(id);
    }
}
