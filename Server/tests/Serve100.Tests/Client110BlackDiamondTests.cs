using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110BlackDiamondTests
{
    private static readonly string SampleHash = new('E', 64);
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 9, 12, 0, 0, TimeSpan.FromHours(8));

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("BlackDiamond wire packets (N66/N487/ACK4), contract registry & duration stacking",
            WireAndContractRegistryAsync);
        yield return ("BlackDiamond town N2 Mode 0 yellow-name/logo & live toggle refresh",
            TownBadgeProjectionAndLiveRefreshAsync);
        yield return ("BlackDiamond 188 fatigue sync, daily reset, expiry fallback & 188 fatigue potions",
            Fatigue188AndPotionsAsync);
        yield return ("BlackDiamond +10% clear EXP (N35 Sec1+8), Growth stacking & zero-cost paid card plan validation",
            ClearExpAndFreePaidCardAsync);
        yield return ("BlackDiamond real-time projection (N66/N1755/N487), duel suppression & online expiry",
            OnlineProjectionDuelAndExpiryAsync);
    }

    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("BlackDiamond candidate Script.pvf exposes SKU 105789 (2000 Cera, 30d) and stacks via LocalCashCartRules",
            CandidatePvfCatalogAndCashPurchaseAsync);
    }

    private static Task WireAndContractRegistryAsync()
    {
        const ulong thirtyDays = 30UL * 86400UL;
        // 1) N66(type=56) & N487(tier=3 / 0)
        byte[] n66Active = LocalPremiumPackets.Status(LocalPremiumRules.BlackDiamond, thirtyDays);
        Check.Equal(11, n66Active.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n66Active.AsSpan(0, 2)));
        Check.Equal((byte)56, n66Active[2]);
        Check.Equal(thirtyDays, BinaryPrimitives.ReadUInt64LittleEndian(n66Active.AsSpan(3, 8)));

        byte[] n66Clear = LocalPremiumPackets.Status(LocalPremiumRules.BlackDiamond, 0);
        Check.Equal((byte)56, n66Clear[2]);
        Check.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(n66Clear.AsSpan(3, 8)));

        Check.Bytes(new byte[] { 3 }, Client110MallGiftPackets.VipServiceNoticeN487(3));
        Check.Bytes(new byte[] { 0 }, Client110MallGiftPackets.VipServiceNoticeN487(0));
        Check.Throws<ProtocolException>(() => Client110MallGiftPackets.VipServiceNoticeN487(4));

        // 2) ACK 4 选角包携带 type=56 + 剩余秒数
        var view = new LocalCharacterView(1, "blackdia", 0, 110, 0, 123, new byte[92], true);
        byte[] ack4Base = Client110EntryPackets.Select(view);
        byte[] ack4Bd = Client110EntryPackets.Select(view, blackDiamondRemaining: thirtyDays);
        Check.Equal(ack4Base.Length + 9, ack4Bd.Length);
        byte[] expectedEntry = new PacketWriter(9).U8(56).U64(thirtyDays).Bytes();
        Check.True(ack4Bd.AsSpan().IndexOf(expectedEntry) >= 0, "ACK 4 must embed U8(56) + U64(remaining)");

        // 2b) N2 Mode 0 城镇角色名黄名 & 黑钻 logo (userInfo+0x400)
        byte[] mode0Base = Client110EntryPackets.Mode0(view);
        byte[] mode0Bd = Client110EntryPackets.Mode0(view with { BlackDiamond = true });
        Check.Equal(mode0Base.Length, mode0Bd.Length);
        var bdDiffs = Enumerable.Range(0, mode0Base.Length).Where(i => mode0Base[i] != mode0Bd[i]).ToArray();
        Check.Equal(1, bdDiffs.Length);
        Check.Equal((byte)0, mode0Base[bdDiffs[0]]);
        Check.Equal((byte)1, mode0Bd[bdDiffs[0]]);

        // 3) 契约名称解析：识别黑钻会员，拒绝体验券/礼盒
        Check.True(LocalContractRegistry.Parse("黑钻会员 (30天)", out var bd30));
        Check.Equal(LocalPremiumRules.BlackDiamond, bd30.PremiumType);
        Check.Equal(30, bd30.Days);
        Check.True(!LocalContractRegistry.Parse("黑钻15天体验券", out _));
        Check.True(!LocalContractRegistry.Parse("黑钻礼盒 (30天)", out _));

        // 4) 开通与续期叠加（30天 -> 60天）
        var p1 = LocalPremiumRules.Grant(LocalAccountPremium.Empty, LocalPremiumRules.BlackDiamond, 30 * 86400, FixedNow);
        Check.True(LocalPremiumRules.IsBlackDiamondActive(p1, FixedNow));
        Check.Equal(thirtyDays, LocalPremiumRules.Remaining(p1, LocalPremiumRules.BlackDiamond, FixedNow));
        Check.Equal(LocalPremiumRules.BlackDiamondFatigueLimit, LocalPremiumRules.EffectiveFatigueLimit(p1, FixedNow));

        var p2 = LocalPremiumRules.Grant(p1, LocalPremiumRules.BlackDiamond, 30 * 86400, FixedNow.AddDays(5));
        Check.Equal(55UL * 86400UL, LocalPremiumRules.Remaining(p2, LocalPremiumRules.BlackDiamond, FixedNow.AddDays(5)));
        Check.True(!LocalPremiumRules.IsBlackDiamondActive(p2, FixedNow.AddDays(60)));
        Check.Equal(LocalPremiumRules.BaseFatigueLimit, LocalPremiumRules.EffectiveFatigueLimit(p2, FixedNow.AddDays(60)));
        return Task.CompletedTask;
    }

    private static Task Fatigue188AndPotionsAsync()
    {
        long today = LocalProgressionRules.DayKey(FixedNow);
        var activeBd = LocalPremiumRules.Grant(LocalAccountPremium.Empty, LocalPremiumRules.BlackDiamond, 30 * 86400, FixedNow);
        var baseProg = new LocalProgressionState(0, 100, 0, 0, 100, 156, today, 1000, 1000);

        // 1) 开通即时 +32（100/156 -> 132/188），满疲劳 156/156 -> 188/188
        var afterGrant = LocalProgressionRules.SyncFatigue(baseProg, activeBd, FixedNow);
        Check.Equal((ushort)132, afterGrant.Fatigue);
        Check.Equal((ushort)188, afterGrant.FatigueLimit);

        var fullGrant = LocalProgressionRules.SyncFatigue(baseProg with { Fatigue = 156 }, activeBd, FixedNow);
        Check.Equal((ushort)188, fullGrant.Fatigue);
        Check.Equal((ushort)188, fullGrant.FatigueLimit);

        // 2) 同日续期不重复 +32
        var afterRenew = LocalProgressionRules.SyncFatigue(afterGrant, activeBd, FixedNow.AddHours(1));
        Check.Equal((ushort)132, afterRenew.Fatigue);
        Check.Equal((ushort)188, afterRenew.FatigueLimit);

        // 3) 跨 06:00 日切回满 188/188
        var nextDay = FixedNow.AddDays(1);
        var afterReset = LocalProgressionRules.SyncFatigue(afterGrant with { Fatigue = 20 }, activeBd, nextDay);
        Check.Equal((ushort)188, afterReset.Fatigue);
        Check.Equal((ushort)188, afterReset.FatigueLimit);
        Check.Equal(LocalProgressionRules.DayKey(nextDay), afterReset.FatigueDay);

        // 4) 到期回落 156/156（超出 156 截断至 156，未超出保留当前值）
        var expiredAt = FixedNow.AddDays(31);
        var expiredHigh = LocalProgressionRules.SyncFatigue(afterGrant with { Fatigue = 180, FatigueDay = LocalProgressionRules.DayKey(expiredAt) }, activeBd, expiredAt);
        Check.Equal((ushort)156, expiredHigh.Fatigue);
        Check.Equal((ushort)156, expiredHigh.FatigueLimit);

        var expiredLow = LocalProgressionRules.SyncFatigue(afterGrant with { Fatigue = 120, FatigueDay = LocalProgressionRules.DayKey(expiredAt) }, activeBd, expiredAt);
        Check.Equal((ushort)120, expiredLow.Fatigue);
        Check.Equal((ushort)156, expiredLow.FatigueLimit);

        // 5) 疲劳药：黑钻玩家普通 30 疲劳药从 150/188 -> 180/188 成功；非黑钻拒绝；满疲劳药 490000031 回满 188/188
        var potion30Template = new LocalItemTemplate(490000010u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var potion30Def = new LocalFatigueItemDefinition(potion30Template, 30, 110, 0, null, ["village", "seria room"]);
        var potionFullTemplate = new LocalItemTemplate(490000031u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var potionFullDef = new LocalFatigueItemDefinition(potionFullTemplate, LocalFatigueItemRules.NativeMaximum, 110, 0, null, ["village", "seria room"]);

        var (accountBd, assetsBd) = BuildReadyTownState(FixedNow, activeBd, fatigue: 150, limit: 188, null, potion30Template, potionFullTemplate);
        var towns = new StubTownRoutes();
        long nowMs = FixedNow.ToUnixTimeMilliseconds();

        var use30 = LocalFatigueItemRules.Plan(accountBd, assetsBd, new(1, 65, 0), potion30Def, towns, nowMs);
        Check.Equal((ushort)180, use30.Character.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)188, use30.Character.Gameplay.Progression.FatigueLimit);

        // 普通玩家 150/156 喝 30 疲劳药超过 156 仍拒绝
        var (accountPlain, assetsPlain) = BuildReadyTownState(FixedNow, LocalAccountPremium.Empty, fatigue: 150, limit: 156, null, potion30Template, potionFullTemplate);
        Check.Throws<InvalidDataException>(() => LocalFatigueItemRules.Plan(accountPlain, assetsPlain, new(2, 65, 0), potion30Def, towns, nowMs));

        // 110CN 满疲劳药 490000031：黑钻玩家直接回满至 188
        bool prevDisable = LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        try
        {
            var useFull = LocalFatigueItemRules.Plan(accountBd, assetsBd, new(3, 66, 0), potionFullDef, towns, nowMs);
            Check.Equal((ushort)188, useFull.Character.Gameplay.Progression.Fatigue);
            Check.Equal((ushort)188, useFull.Character.Gameplay.Progression.FatigueLimit);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisable;
        }
        return Task.CompletedTask;
    }

    private static Task ClearExpAndFreePaidCardAsync()
    {
        var totals = ImmutableArray.Create(100000u, 0u, 0u, 0u);
        var rate = new LocalDungeonClearExperienceRate(SampleHash, 1m);
        const ulong beforeExp = 500000UL;

        // 1) 成长契约 +20% (120000) 与 黑钻 +10% 基础经验 (10000) 独立可叠加
        uint clearWithGrowth = LocalDungeonClearExperienceRules.Award(totals, rate, beforeExp, LocalDungeonCombatRules.GrowthContractBonusPercent);
        Check.Equal(120000u, clearWithGrowth);
        uint bdBonus = LocalDungeonClearExperienceRules.BlackDiamondAward(totals, rate, beforeExp, clearWithGrowth, LocalPremiumRules.BlackDiamondClearExpBonusPercent);
        Check.Equal(10000u, bdBonus);

        var run = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 0, [],
            new LocalDungeonDefinition(1000, 1, 0, 0, 0, new LocalDungeonRoom(0, 0, 1, [])))
        { RunId = Guid.NewGuid() };
        var receipt = new LocalDungeonSettlementReceiptResult(10000, 80, totals, clearWithGrowth)
        {
            BlackDiamondClearExperienceAward = bdBonus,
            ClearExperience = new LocalDungeonClearExperienceProof(LocalDungeonClearExperienceRules.Policy, rate, beforeExp, beforeExp + clearWithGrowth + bdBonus)
            {
                GrowthBonusPercent = LocalDungeonCombatRules.GrowthContractBonusPercent,
                BlackDiamondBonusPercent = LocalPremiumRules.BlackDiamondClearExpBonusPercent
            }
        };
        LocalDungeonClearExperienceRules.Validate(receipt, run);

        // 篡改黑钻经验被严格拦截
        Check.Throws<InvalidDataException>(() => LocalDungeonClearExperienceRules.Validate(
            receipt with { BlackDiamondClearExperienceAward = bdBonus + 1 }, run));

        // 2) N35 Sec1 偏移 +8..+11 精准写入黑钻通关经验（expSlot=2），且 Sec6 首标志位仅黑钻时置 1
        byte[] n35Ordinary = Client110DungeonPackets.SettlementCardsN35(
            100000u, 0u, 0u, 0u,
            freeGold: 5000u,
            paidCost: 15000u,
            clearExperience: clearWithGrowth,
            rankExperience: 3000u);
        Check.Equal((byte)0, n35Ordinary[224]); // 195 + 29*1 = 224 (Sec6 first flag byte)

        byte[] n35 = Client110DungeonPackets.SettlementCardsN35(
            100000u, 0u, 0u, 0u,
            freeGold: 5000u,
            paidCost: 0u,
            clearExperience: clearWithGrowth,
            rankExperience: 3000u,
            blackDiamondExperience: bdBonus,
            blackDiamondCard: true);
        Check.Equal(clearWithGrowth, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(0, 4)));
        Check.Equal(3000u, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(4, 4)));
        Check.Equal(bdBonus, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(8, 4)));
        Check.Equal((byte)1, n35[224]);

        byte[] n35PartyBd = Client110DungeonPackets.SettlementCardsMultiSeatN35(
            100000u, 0u, 0u, 0u,
            [
                new(0, 5000u, []),
                new(1, 5000u, [])
            ],
            paidCost: 0u,
            blackDiamondCard: true);
        Check.Equal((byte)1, n35PartyBd[195 + 29 * 2]);
        byte[] n35PartyNormal = Client110DungeonPackets.SettlementCardsMultiSeatN35(
            100000u, 0u, 0u, 0u,
            [
                new(0, 5000u, []),
                new(1, 5000u, [])
            ],
            paidCost: 15000u,
            blackDiamondCard: false);
        Check.Equal((byte)0, n35PartyNormal[195 + 29 * 2]);

        // 3) 黑钻免费翻牌计划校验：Cost==0 && BlackDiamondFree==true 放行，非黑钻 Cost==0 仍严格拒绝
        var freeBlackDiamondPaidCard = new LocalDungeonPaidCardRewardPlan("LocalPaidGold/v1", SampleHash, Cost: 0, Gold: 12000, Items: [])
        {
            BlackDiamondFree = true
        };
        LocalDungeonSettlementRules.ValidatePaidPlan(freeBlackDiamondPaidCard);

        Check.Throws<InvalidDataException>(() => LocalDungeonSettlementRules.ValidatePaidPlan(
            freeBlackDiamondPaidCard with { BlackDiamondFree = false }));
        Check.Throws<InvalidDataException>(() => LocalDungeonSettlementRules.ValidatePaidPlan(
            freeBlackDiamondPaidCard with { Cost = 1000 }));
        Check.Throws<InvalidDataException>(() => LocalDungeonSettlementRules.ValidatePaidPlan(
            new LocalDungeonPaidCardRewardPlan("LocalPaidGold/v1", SampleHash, Cost: 0, Gold: 0, Items: [], UnavailableReason: "disabled")
            { BlackDiamondFree = true }));

        // 4) 黑钻免费翻牌抽中宠物装备卡（PetArtifact）：Cost==0 && BlackDiamondFree==true 放行，非黑钻 Cost==0 或黑钻 Cost!=0 严格拒绝
        var artifactTemplate = new LocalSpecialTemplate(100350002u, LocalSpecialItemKind.PetArtifact, 27, 45, 1, ushort.MaxValue, SampleHash);
        var freeBlackDiamondArtifactCard = new LocalDungeonPaidCardRewardPlan(
            LocalDungeonCardArtifactRules.PaidPolicy, SampleHash, Cost: 0, Gold: 0, Items: [])
        {
            Artifact = new LocalDungeonCardArtifactReward(artifactTemplate, 123456u),
            BlackDiamondFree = true
        };
        LocalDungeonSettlementRules.ValidatePaidPlan(freeBlackDiamondArtifactCard);
        LocalDungeonCardArtifactRules.Validate(freeBlackDiamondArtifactCard);
        LocalDungeonSettlementRules.ValidatePaidPlan(
            freeBlackDiamondArtifactCard with { Cost = 1000, BlackDiamondFree = false });
        Check.Throws<InvalidDataException>(() => LocalDungeonCardArtifactRules.Validate(
            freeBlackDiamondArtifactCard with { BlackDiamondFree = false }));
        Check.Throws<InvalidDataException>(() => LocalDungeonCardArtifactRules.Validate(
            freeBlackDiamondArtifactCard with { Cost = 1000 }));

        return Task.CompletedTask;
    }

    private static async Task OnlineProjectionDuelAndExpiryAsync()
    {
        var activeBd = LocalPremiumRules.Grant(LocalAccountPremium.Empty, LocalPremiumRules.BlackDiamond, 30 * 86400, FixedNow);
        var sent = new List<WirePacket>();
        await using var session = new GameSession(16, new NoopExecutor());
        var (account, _) = BuildReadyTownState(FixedNow, activeBd, fatigue: 188, limit: 188, ownerOverride: session.Id);
        // 手动挂载状态用于测试投影
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true);
        var duelChannel = new LocalChannelState(LocalChannelKind.FreeDuel, Ready: true);

        await session.SubmitAsync(new SeedSnapshotCommand(account, channel), default);
        var ctx = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        // 1) 普通频道投影：推送 N66(56, rem) + N1755(含56) + N487(3)
        await Client110MallGiftModule.ProjectPremiumContractsAsync(ctx, 10, activeBd, FixedNow, false, default, null, isEntry: true);
        var n66 = sent.Single(p => p.Class == 0 && p.Opcode == 66 && p.Body.Length == 11 && p.Body[2] == 56);
        Check.Equal(30UL * 86400UL, BinaryPrimitives.ReadUInt64LittleEndian(n66.Body.AsSpan(3, 8)));
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumBatchNoticeOpcode), "N1755 must be emitted");
        var n487 = sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.VipServiceNoticeOpcode);
        Check.Bytes(new byte[] { 3 }, n487.Body);

        // 2) PK 场投影：清除黑钻（N66(56, 0) + N487(0)）
        sent.Clear();
        await session.SubmitAsync(new SeedSnapshotCommand(account, duelChannel), default);
        await Client110MallGiftModule.ProjectPremiumContractsAsync(ctx, 11, activeBd, FixedNow, false, default, null, isEntry: false);
        var n66Duel = sent.Single(p => p.Class == 0 && p.Opcode == 66 && p.Body.Length == 11 && p.Body[2] == 56);
        Check.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(n66Duel.Body.AsSpan(3, 8)));
        var n487Duel = sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.VipServiceNoticeOpcode);
        Check.Bytes(new byte[] { 0 }, n487Duel.Body);

        // 3) 在线黑钻到期自动刷新：触发 Heartbeat 同步疲劳 188->156 并发送 N36 + N66(56, 0) + N487(0)
        sent.Clear();
        var expiredTime = FixedNow.AddDays(31);
        await session.SubmitAsync(new SeedSnapshotCommand(account, channel), default);
        bool refreshed = await LocalFatigueItemModule.TryAutoRefreshOnlineDailyFatigueAsync(ctx, expiredTime, default);
        Check.True(refreshed, "Online expiry refresh must succeed");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 36), "N36 fatigue refresh must be sent on expiry");
        var n66Exp = sent.Single(p => p.Class == 0 && p.Opcode == 66 && p.Body.Length == 11 && p.Body[2] == 56);
        Check.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(n66Exp.Body.AsSpan(3, 8)));
        var n487Exp = sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.VipServiceNoticeOpcode);
        Check.Bytes(new byte[] { 0 }, n487Exp.Body);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 10 && p.Body[0] == 0),
            "Online black diamond expiry must broadcast N2 Mode 0 appearance refresh");
    }

    private static async Task TownBadgeProjectionAndLiveRefreshAsync()
    {
        var activeBd = LocalPremiumRules.Grant(LocalAccountPremium.Empty, LocalPremiumRules.BlackDiamond, 30 * 86400, FixedNow);
        var sent = new List<WirePacket>();
        await using var session = new GameSession(16, new NoopExecutor());
        var (accountPlain, _) = BuildReadyTownState(FixedNow, LocalAccountPremium.Empty,
            fatigue: LocalPremiumRules.BaseFatigueLimit, limit: LocalPremiumRules.BaseFatigueLimit, ownerOverride: session.Id);
        var (accountBd, _) = BuildReadyTownState(FixedNow, activeBd,
            fatigue: LocalPremiumRules.BlackDiamondFatigueLimit, limit: LocalPremiumRules.BlackDiamondFatigueLimit, ownerOverride: session.Id);
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true);
        var duelChannel = new LocalChannelState(LocalChannelKind.FreeDuel, Ready: true);

        var ctx = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        // 1) LocalActorProjection.Mode0：黑钻标志精确映射到 userInfo+0x400，PK 场不亮
        await session.SubmitAsync(new SeedSnapshotCommand(accountPlain, channel), default);
        byte[] mPlain = LocalActorProjection.Mode0(ctx, LocalEntryModule.View(accountPlain.Selected!));

        await session.SubmitAsync(new SeedSnapshotCommand(accountBd, channel), default);
        byte[] mBd = LocalActorProjection.Mode0(ctx, LocalEntryModule.View(accountBd.Selected!));
        Check.Equal(1, Enumerable.Range(0, mPlain.Length).Count(i => mPlain[i] != mBd[i]));

        await session.SubmitAsync(new SeedSnapshotCommand(accountBd, duelChannel), default);
        byte[] mDuel = LocalActorProjection.Mode0(ctx, LocalEntryModule.View(accountBd.Selected!));
        Check.Bytes(mPlain, mDuel);

        // 2) 在线开通黑钻（非入场）触发 ProjectPremiumContractsAsync 实时推送 N2 Mode 0
        await session.SubmitAsync(new SeedSnapshotCommand(accountPlain, channel), default);
        await Client110MallGiftModule.ProjectPremiumContractsAsync(ctx, 20, LocalAccountPremium.Empty, FixedNow, false, default, null, isEntry: true);
        sent.Clear();
        await session.SubmitAsync(new SeedSnapshotCommand(accountBd, channel), default);
        await Client110MallGiftModule.ProjectPremiumContractsAsync(ctx, 21, activeBd, FixedNow, false, default, null, isEntry: false);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 10 && p.Body[0] == 0),
            "Activating black diamond online must broadcast N2 Mode 0 appearance refresh");
    }

    private static Task CandidatePvfCatalogAndCashPurchaseAsync()
    {
        // The candidate is an explicit input. Do not silently test an unrelated default game archive.
        string candidatePvf = Environment.GetEnvironmentVariable("DNF110_BLACK_DIAMOND_PVF_PATH")
            ?? Path.GetFullPath(Path.Combine(Program.Root, "..", "artifacts", "PvfPatch-20261209-BlackDiamond", "Script.pvf"));
        string profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? Path.Combine(Program.Root, "Data", "Client110Profile.json");
        if (!File.Exists(candidatePvf) || !File.Exists(profile))
            throw new InvalidOperationException($"Missing black diamond candidate PVF or profile: {candidatePvf}");

        using var provider = new PvfResourceProvider(candidatePvf, clientProfilePath: profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalCommerceCatalog(provider);
        catalog.Prepare();
        var (account, assets) = BuildReadyTownState(FixedNow, LocalAccountPremium.Empty, fatigue: 156, limit: 156);
        account = account with { Cera = 10000 };
        assets = assets with { Cera = 10000 };

        // 1) 验证 SKU 105789 已在商城 [premium] 正确上架为 2000 点券、不限购、且自动注册为 30 天黑钻会员
        var offer = catalog.ResolveCash(account.Selected!, 105789u);
        Check.Equal(105789u, offer.Commodity);
        Check.Equal(490014639u, offer.TemplateId);
        Check.Equal(1u, offer.Count);
        Check.Equal(2000u, offer.Cera);
        Check.Equal(0u, offer.Gold);
        Check.Equal(0u, offer.AccountLimit);
        Check.True(LocalContractRegistry.TryGet(490014639u, out var grant), "490014639 must auto-register in LocalContractRegistry");
        Check.Equal(LocalPremiumRules.BlackDiamond, grant.PremiumType);
        Check.Equal(30, grant.Days);

        // 2) 通过 LocalCashCartRules.Plan 连续购买 2 次，验证扣 4000 点券、物品不滞留背包、叠加 60 天黑钻有效期
        var templates = new CandidateTemplateMap(catalog.Client110CashTemplates);
        var line = ImmutableArray.Create(new LocalCashBuySelection(105789u, 0, 255, 255));
        var plan1 = LocalCashCartRules.Plan(account, assets, line, FixedNow, catalog, templates, null);
        Check.Equal(8000u, plan1.Assets.Cera);
        Check.True(plan1.ContractGrant is { Contracts: 1 });
        Check.True(!LocalItemRules.All(plan1.Assets).Any(i => i.Template.TemplateId == 490014639u), "Activated contract must not remain in bag");
        Check.Equal(30UL * 86400UL, LocalPremiumRules.Remaining(plan1.Assets.Premium, LocalPremiumRules.BlackDiamond, FixedNow));

        var assets2 = plan1.Assets with
        {
            Revision = 2,
            Receipts = plan1.Assets.Receipts.ToImmutableDictionary(
                p => p.Key,
                p => p.Value.Revision == 0 ? p.Value with { Revision = 2 } : p.Value)
        };
        var account2 = LocalAssetsRules.ProposedGameplayAccount(account, assets, plan1.Character, assets2);
        var plan2 = LocalCashCartRules.Plan(account2, assets2, line, FixedNow, catalog, templates, null);
        Check.Equal(6000u, plan2.Assets.Cera);
        Check.True(plan2.ContractGrant is { Contracts: 1 });
        Check.Equal(60UL * 86400UL, LocalPremiumRules.Remaining(plan2.Assets.Premium, LocalPremiumRules.BlackDiamond, FixedNow));
        return Task.CompletedTask;
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) BuildReadyTownState(
        DateTimeOffset now, LocalAccountPremium premium, ushort fatigue, ushort limit, Guid? ownerOverride = null, params LocalItemTemplate[] bagTemplates)
    {
        var owner = ownerOverride ?? Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 1000, ["strength"] = 50, ["vitality"] = 40,
            ["intelligence"] = 35, ["spirit"] = 30, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(0, 100, 0, 0, fatigue, limit, LocalProgressionRules.DayKey(now), 1000, 1000);
        var c = new LocalCharacter(1, 0, "黑钻测试号", 0, 110, 1700000000, 1, stats, 38, 0, 300, 200, 0, 0, SampleHash)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = prog }
        };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [c], c)
        {
            Premium = premium
        };
        var items = ImmutableArray.CreateBuilder<LocalItemAsset>();
        ushort slot = 65;
        foreach (var tpl in bagTemplates)
        {
            var raw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), tpl.TemplateId);
            items.Add(new LocalItemAsset(Guid.NewGuid(), tpl, 2, 0, slot++, new LocalItemAttributes(0, 0), raw.ToImmutableArray(), ImmutableArray<byte>.Empty));
        }
        var assets = new LocalAssetsSnapshot(owner, 1, 1, 1, [])
        {
            Items = items.ToImmutable(),
            Gold = 50000,
            Coin = 100,
            Cera = 0,
            AccountRevision = 0,
            Premium = premium
        };
        return (account, assets);
    }

    private sealed class StubTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 0;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class CandidateTemplateMap(ImmutableArray<LocalItemTemplate> templates) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _byId = templates.ToDictionary(t => t.TemplateId);
        public LocalItemTemplate? Get(uint templateId) => _byId.GetValueOrDefault(templateId);
    }

    private sealed record SeedSnapshotCommand(LocalAccountSnapshot Account, LocalChannelState Channel) : SessionCommand;

    private sealed class NoopExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedSnapshotCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Channel)));
            if (command is LocalHeartbeatCommand hb && context.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } ch } acc)
            {
                var synced = LocalProgressionRules.SyncFatigue(ch.Gameplay.Progression, acc.Premium, FixedNow.AddDays(31));
                var nextChar = ch with { Gameplay = ch.Gameplay with { Progression = synced } };
                var nextAcc = acc with { Characters = [nextChar], Selected = nextChar };
                var refreshedAssets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, nextChar.Id, 2, [])
                {
                    AccountRevision = 1,
                    Premium = acc.Premium
                };
                return ValueTask.FromResult(new CommandEffect("LocalDailyFatigue",
                    new LocalEntryOutcome(LocalEntryStatus.Heartbeat, nextAcc, true) { RefreshedFatigueAssets = refreshedAssets }));
            }
            throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
        }
    }

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalChannelState Channel) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Channel];
    }
}
