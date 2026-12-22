using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

/// <summary>
/// 2026-12-06 云服异常日志全链路巡检批量修复回归（F1–F6）：
/// F1: [trade only auction] + 有限交易道具的解析、产出、拍卖上架/成交、同/跨账号邮寄与存量兼容；
/// F2: 110CN 背包整理锁定 Raw119[0x60]=1 在 OrdinaryCore/Weiyang 及邮寄/拍卖托管清除的全链兼容；
/// F3: 弓箭手 [archer] 技能文本不再误污染全职业 ArcherPermitted，且 SameBoxSourceTemplate 双向兼容旧存量；
/// F4: 商城折扣券购车 LocalCashCartRules.Plan 透传 CouponTemplate 至 3 参 ResolveCash；
/// F5: 110CN [dont use assult] 背景/神话转换券解析与全仓 LocalFixedExpirationPolicy 固定过期收口；
/// F6: 公网默认写超时 SendWriteTimeoutMilliseconds 放宽至 30000ms。
/// </summary>
internal static class Client110CloudAuditBatch5Tests
{
    private static readonly string HashA = new('A', 64);
    private static readonly string HashB = new('B', 64);
    private static readonly string HashC = new('C', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("F1: [trade only auction] finite-trade items parse, list/transfer on auction, allow same-account mail and block cross-account mail",
            TradeOnlyAuctionChainAsync);
        yield return ("F2: 110CN bag sort lock Raw119[0x60]=1 is accepted on existing ordinary/weiyang items, rejected on new/corrupt cores and cleared on mail/auction escrow",
            BagSortLockChainAsync);
        yield return ("F3: Archer [archer] in [skill levelup] no longer pollutes full-job ArcherPermitted and SameBoxSourceTemplate matches legacy archer-flagged rows",
            ArcherPermittedCompatibilityAsync);
        yield return ("F4: LocalCashCartRules.Plan forwards CouponTemplate to 3-arg ResolveCash for discounted 110CN cash bundles",
            CashCartCouponForwardingAsync);
        yield return ("F5: 110CN [dont use assult] place policy and LocalFixedExpirationPolicy guard across skin/mail/auction",
            DontUseAssultAndFixedExpirationAsync);
        yield return ("F6: Default ServerOptions.SendWriteTimeoutMilliseconds is 30000ms and validates cleanly",
            DefaultSendWriteTimeoutAsync);
        yield return ("F7: Plan B DisableAllItemExpirations suppresses ordinary relative, weekly and special expiries while preserving RentalWeapon and 100-cap defaults",
            PlanBDisableAllExpirationsAsync);
        yield return ("F8: 110CN BattlePass CeraConsumptionExpPercentage=10 awards 10% Cera spent as level-up XP without consuming weekly mission cap, works before mission refresh, skips Deluxe jump, and keeps 100-cap untouched",
            BattlePassCeraConsumptionExpAsync);
        yield return ("F9: 110CN BattlePass real CN dungeon IDs (advanced/legion/bakal) and extra events (disassemble 17 / growth 75 / transmit 76) advance missions cleanly",
            BattlePassClient110DungeonsAndGrowthEventsAsync);
    }

    private static Task TradeOnlyAuctionChainAsync()
    {
        const string pvfText = "[name]\n`+11 强化券随机礼盒`\n[grade]\n1\n[rarity]\n4\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
            + "[stackable type]\n`[booster]` 0\n[trade limit]\n1 `[account]`\n[stack limit]\n1000\n[trade only auction]\n";
        const uint itemId = 490711283u;

        // 1) ParsePermission 识别 [trade only auction] 而不降级为 Unsupported
        var perm = LocalAuctionItemCatalog.ParsePermission(itemId, pvfText, HashA);
        Check.Equal(LocalMailAttachmentRule.Free, perm.Rule);
        Check.Equal(1, perm.TradeLimit);
        Check.True(perm.AccountAfterTrade);
        Check.True(perm.TradeOnlyAuction);

        // 2) LocalPvfGiftItemTemplates 自动填充 TradePolicy
        var parsedTemplate = LocalPvfGiftItemTemplates.Parse(itemId, false, pvfText, HashA);
        Check.True(parsedTemplate.TradePolicy is { Limit: 1, AccountAfterTrade: true });
        Check.Equal(HashA, parsedTemplate.TradePolicy!.ResourceHash);

        // 3) 构造新产出与历史存量（缺 TradePolicy/TradeState）两种实例
        var now = 1_800_000_000L;
        var freshState = LocalItemTradeRules.NewState(parsedTemplate);
        Check.True(freshState is { Completed: 0, Limit: 1, AccountAfterTrade: true });

        var freshItem = MakeStackableItem(parsedTemplate, slot: 65, count: 2, tradeState: freshState);
        var legacyTemplate = parsedTemplate with { TradePolicy = null };
        var legacyItem = MakeStackableItem(legacyTemplate, slot: 66, count: 2, tradeState: null);

        var (account, baseAssets) = BuildTwoCharAccount();
        var assets = LocalItemRules.WithItems(baseAssets, [freshItem, legacyItem]) with { Gold = 1_000_000 };

        var policy110 = new StubAuctionMailPolicy(perm, parsedTemplate, allow110: true);
        var policy100 = new StubAuctionMailPolicy(perm, parsedTemplate, allow110: false);

        // 3a) 100 级模式：缺失初始 TradeState 证明的存量实例仍严格拒绝
        Check.Throws<InvalidDataException>(() => LocalAuctionItemRules.RequireTradable(legacyItem, policy100, now));

        // 3b) 110CN 模式：新产出 & 存量 [trade only auction] 实例均可上架拍卖并成交推进至 Completed=1
        var listFresh = LocalAuctionRules.List(account, assets, new(0, 0, 65, itemId, 1, 500_000), policy110, now);
        var soldFresh = LocalAuctionItemRules.Transfer(listFresh.Character.Gameplay.Auction.Listings[^1].Item!, policy110, now);
        Check.Equal(1, soldFresh.Attributes.TradeState!.Completed);

        var listLegacy = LocalAuctionRules.List(account, assets, new(0, 0, 66, itemId, 1, 500_000), policy110, now);
        var legacyEscrow = listLegacy.Character.Gameplay.Auction.Listings[^1].Item!;
        Check.True(legacyEscrow.Template.TradePolicy == parsedTemplate.TradePolicy);
        Check.True(legacyEscrow.Attributes.TradeState is { Completed: 0, Limit: 1, AccountAfterTrade: true });
        var soldLegacy = LocalAuctionItemRules.Transfer(legacyEscrow, policy110, now);
        Check.Equal(1, soldLegacy.Attributes.TradeState!.Completed);

        // 4) 玩家邮寄：同账号允许转移（含存量缺失 TradePolicy 实例，且不消耗交易次数）；跨账号明确拒绝
        var sendSame = new LocalPlayerMailSendCommand(1, account.Characters[1].Name, 0, [new(0, 66, itemId, 1)], "same-account");
        var samePlan = LocalPlayerMailRules.Plan(account, assets, sendSame, policy110, now, Guid.NewGuid());
        LocalPlayerMailValidation.ValidatePlan(account, assets, samePlan);
        var mailedEscrow = samePlan.Recipient.Gameplay.Mailbox.Mails[^1].Attachments[0].Asset;
        Check.True(mailedEscrow.Attributes.TradeState is null);

        var foreignAccount = account with { Account = "other-account" };
        var sendCross = new LocalPlayerMailSendCommand(2, foreignAccount.Characters[1].Name, 0, [new(0, 65, itemId, 1)], "cross-account");
        try
        {
            LocalPlayerMailRules.PlanToRecipient(account, assets, foreignAccount, foreignAccount.Characters[1].Id, sendCross, policy110, now, Guid.NewGuid());
            throw new InvalidOperationException("Expected cross-account mail rejection for [trade only auction]");
        }
        catch (LocalPlayerMailRejectedException ex)
        {
            Check.Equal(LocalPlayerMailError.NotTradable, ex.Error);
        }

        return Task.CompletedTask;
    }

    private static Task BagSortLockChainAsync()
    {
        var template = new LocalItemTemplate(490714360, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashB)
        {
            PvfGiftItem = true
        };
        var item = MakeStackableItem(template, slot: 112, count: 1, sortLock: 1);

        // 已有实例打整理锁 (0x60 = 1) 应放行
        Check.True(LocalItemRules.OrdinaryCore(item));
        Check.True(LocalItemRules.OrdinaryNew(item));

        // 新建实例 (InstanceId == Guid.Empty) 或非 0/1 脏字节仍应严格拒绝
        Check.True(!LocalItemRules.OrdinaryCore(item with { InstanceId = Guid.Empty }));
        var corrupt = MakeStackableItem(template, slot: 112, count: 1, sortLock: 0xA5);
        Check.True(!LocalItemRules.OrdinaryCore(corrupt));

        // 未央司南/辟邪玉打整理锁同样放行已有实例、拒绝新建/脏字节
        var weiyangTpl = new LocalItemTemplate(490018500, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashC)
        {
            WeaponQualification = LocalWeaponQualification.None,
            Weiyang = new(0, 2, "", Floor: 1, DungeonId: 100001001, AccountAfterFirstTrade: true)
        };
        var rawWeiyang = new byte[119];
        rawWeiyang[LocalInventorySortRules.Client110BagSortLockOffset] = 1;
        var weiyangItem = new LocalItemAsset(
            Guid.NewGuid(),
            weiyangTpl,
            1,
            LocalWeiyangAssetRules.CompassInventory,
            0,
            new(0, 0) { WeiyangCompass = new(1, 2, 3, 4, 5, 6, 7, 8, NormalMonsterCount: 21, Native10: 0) },
            rawWeiyang.ToImmutableArray(),
            []);
        Check.True(LocalWeiyangAssetRules.SupportedNew(weiyangItem));
        Check.True(!LocalWeiyangAssetRules.SupportedNew(weiyangItem with { InstanceId = Guid.Empty }));
        rawWeiyang[LocalInventorySortRules.Client110BagSortLockOffset] = 2;
        Check.True(!LocalWeiyangAssetRules.SupportedNew(weiyangItem with { Raw119 = rawWeiyang.ToImmutableArray() }));

        // 邮寄 & 拍卖托管自动清除 Raw119[0x60]，且通过校验
        var (account, baseAssets) = BuildTwoCharAccount();
        var assets = LocalItemRules.WithItems(baseAssets, [item]) with { Gold = 500_000 };
        var perm = new LocalAuctionItemPermission(template.TemplateId, HashB, LocalMailAttachmentRule.Free);
        var policy = new StubAuctionMailPolicy(perm, template, allow110: true);
        var now = 1_800_000_000L;

        var mailPlan = LocalPlayerMailRules.Plan(account, assets,
            new LocalPlayerMailSendCommand(1, account.Characters[1].Name, 0, [new(0, 112, template.TemplateId, 1)], "sort-lock-clear"),
            policy, now, Guid.NewGuid());
        LocalPlayerMailValidation.ValidatePlan(account, assets, mailPlan);
        Check.Equal((byte)0, mailPlan.Recipient.Gameplay.Mailbox.Mails[^1].Attachments[0].Asset.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        var listPlan = LocalAuctionRules.List(account, assets, new(0, 0, 112, template.TemplateId, 1, 100_000), policy, now);
        Check.Equal((byte)0, listPlan.Character.Gameplay.Auction.Listings[^1].Item!.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        return Task.CompletedTask;
    }

    private static Task ArcherPermittedCompatibilityAsync()
    {
        var fullJobPrepared = new LocalItemTemplate(10341670, LocalItemKind.Stackable, 289, 360, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA)
        {
            PvfGiftItem = true,
            ArcherPermitted = false
        };
        var legacySavedWithArcher = fullJobPrepared with { ArcherPermitted = true };

        // 双向兼容全职业同源模板的 ArcherPermitted 差异
        Check.True(LocalItemRules.SameBoxSourceTemplate(legacySavedWithArcher, fullJobPrepared));
        Check.True(LocalItemRules.SameBoxSourceTemplate(fullJobPrepared, legacySavedWithArcher));

        // 非全职业模板绝不能误把 ArcherPermitted=true 视同 false
        var swordmanOnly = fullJobPrepared with { UsableJobs = 1, ArcherPermitted = false };
        Check.True(!LocalItemRules.SameBoxSourceTemplate(swordmanOnly with { ArcherPermitted = true }, swordmanOnly));

        return Task.CompletedTask;
    }

    private static Task CashCartCouponForwardingAsync()
    {
        const uint sku = 108807u;
        const uint originalSku = 106596u;
        const uint rewardTplId = 490714299u;
        const uint couponTplId = 490714293u;
        var rewardTpl = new LocalItemTemplate(rewardTplId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA)
        {
            PvfGiftItem = true
        };
        var couponTpl = new LocalItemTemplate(couponTplId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashB)
        {
            PvfGiftItem = true
        };
        var (baseAcc, baseAssets) = BuildTwoCharAccount();
        var account = baseAcc with { Cera = 50_000 };
        var couponAsset = MakeStackableItem(couponTpl, slot: 65, count: 1);
        var assets = LocalItemRules.WithItems(baseAssets, [couponAsset]) with { Cera = 50_000 };

        var catalog = new CouponAwareCommerceCatalog(sku, originalSku, rewardTplId, couponTpl);
        var templates = new SimpleItemTemplates(rewardTpl, couponTpl);
        var lines = ImmutableArray.Create(new LocalCashBuySelection(sku, 0, 255, 0) { CouponTemplate = couponTplId, CouponSlot = 65 });

        var plan = LocalCashCartRules.Plan(account, assets, lines, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000L), catalog, templates, null);
        Check.Equal(50_000L - 25_000L, plan.Assets.Cera);
        var items = LocalItemRules.All(plan.Assets);
        Check.True(items.All(x => x.Template.TemplateId != couponTplId));
        Check.True(items.Any(x => x.Template.TemplateId == rewardTplId && x.Count == 1));
        return Task.CompletedTask;
    }

    private static Task DontUseAssultAndFixedExpirationAsync()
    {
        // 1) 110CN [dont use assult] + [icon marks] 背景券解析与 100 级严格拒绝
        const string bgScript = "[name]\n`15周年庆典特殊背景画面更换券`\n[grade]\n1\n[rarity]\n4\n[usable job]\n`[all]`\n[/usable job]\n"
            + "[attach type]\n`[account]`\n[minimum level]\n1\n[icon]\n`Item/stackable/consumption_event.img` 260\n[icon marks]\n`Item/IconMark.img` 34\n[/icon marks]\n"
            + "[stackable type]\n`[waste]` 0\n[stack limit]\n100\n"
            + "[action type]\n`[change bg select character]` 1 77\n[/action type]\n[action expiration info]\n`[unlimit]`\n"
            + "[action usable place]\n`[village]` `[seria room]` `[dont use assult]`\n[/action usable place]\n";
        const string bgCatalogText = "[background image]\n[group]\n0\n[image]\n0\n[name]\n`default`\n[audio tag]\n`DEFAULT`\n[/image]\n[/group]\n[group]\n1\n[image]\n77\n[name]\n`bg15`\n[audio tag]\n`BG15`\n[/image]\n[/group]\n[/background image]\n";
        var parsed110 = LocalBackgroundResources.Parse(bgCatalogText, new Dictionary<uint, (string, string)> { [490029293u] = (bgScript, HashA) }, isClient110: true);
        Check.Equal((ushort)77, parsed110.GetSource(490029293u)!.Id);
        Check.Throws<InvalidDataException>(() => LocalBackgroundResources.Parse(bgCatalogText, new Dictionary<uint, (string, string)> { [490029293u] = (bgScript, HashA) }, isClient110: false));

        // 2) LocalFixedExpirationPolicy 在 AuraSkin / QualityBox / Mail / Auction 均生效，关闭时严格拦截
        bool savedFlag = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            long past = 1_700_000_000L;
            long now = 1_800_000_000L;
            var expiredTpl = new LocalItemTemplate(LocalAuraSkinRules.Ticket, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA)
            {
                PvfGiftItem = true,
                ResourceExpiration = past
            };
            var raw = new byte[119];
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56, 4), (int)past);
            var ticket = new LocalItemAsset(Guid.NewGuid(), expiredTpl, 1, 0, 121, new(0, 0, ExpiresAt: past), raw.ToImmutableArray(), []);
            var (account, baseAssets) = BuildTwoCharAccount();
            var assets = LocalItemRules.WithItems(baseAssets, [ticket]) with { Gold = 500_000 };
            var skinCatalog = new SimpleAuraSkinCatalog(expiredTpl);

            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            Check.Throws<InvalidDataException>(() => LocalAuraSkinRules.Plan(account, assets, new(1, 121, 11), skinCatalog, now));

            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            var skinPlan = LocalAuraSkinRules.Plan(account, assets, new(1, 121, 11), skinCatalog, now);
            Check.True(skinPlan.Character.Gameplay.AuraSkinUnlocked);

            // 同样验证带历史固定期限的物品在关闭固定过期后可以同账号邮寄
            var perm = new LocalAuctionItemPermission(expiredTpl.TemplateId, HashA, LocalMailAttachmentRule.Free);
            var mailPolicy = new StubAuctionMailPolicy(perm, expiredTpl, allow110: true);
            var mailPlan = LocalPlayerMailRules.Plan(account, assets,
                new LocalPlayerMailSendCommand(1, account.Characters[1].Name, 0, [new(0, 121, expiredTpl.TemplateId, 1)], "fixed-expiry-ok"),
                mailPolicy, now, Guid.NewGuid());
            LocalPlayerMailValidation.ValidatePlan(account, assets, mailPlan);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = savedFlag;
        }

        return Task.CompletedTask;
    }

    private static Task DefaultSendWriteTimeoutAsync()
    {
        var options = new ServerOptions();
        Check.Equal(30000, options.SendWriteTimeoutMilliseconds);
        options.Validate();
        return Task.CompletedTask;
    }

    private static Task PlanBDisableAllExpirationsAsync()
    {
        bool savedFixed = LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool savedAll = LocalFixedExpirationPolicy.DisableAllItemExpirations;
        bool savedWire = LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire;
        try
        {
            var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
            long nowSeconds = now.ToUnixTimeSeconds();
            long expiredPast = new DateTimeOffset(2025, 1, 1, 6, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();

            // 1) 相对期限普通物品（7天已过期存量）+ 每周删除物品 + 租借武器 + 限时时装
            var relativeTpl = new LocalItemTemplate(990001u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA)
            {
                PvfGiftItem = true,
                RelativeLifetimeSeconds = 7u * 86400u
            };
            var weeklyTpl = new LocalItemTemplate(990002u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA)
            {
                PvfGiftItem = true,
                WeeklyDeletionDay = 4
            };
            var rentalTpl = new LocalItemTemplate(990003u, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, HashA)
            {
                PvfGiftItem = true,
                RentalWeapon = true,
                RelativeLifetimeSeconds = 86400u
            };
            var specialAvatarTpl = new LocalSpecialTemplate(990004u, LocalSpecialItemKind.Avatar, 0, 0, 0, 0, HashA)
            {
                RelativeLifetimeSeconds = 14u * 86400u
            };

            var expiredRaw119 = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(expiredRaw119.AsSpan(56, 4), (uint)expiredPast);
            var expiredCore153 = new byte[153];
            BinaryPrimitives.WriteUInt32LittleEndian(expiredCore153.AsSpan(56, 4), (uint)expiredPast);

            var relativeItem = new LocalItemAsset(Guid.NewGuid(), relativeTpl, 5, 0, 121,
                new(0, 0) { ExpiresAt = expiredPast }, expiredRaw119.ToImmutableArray(), []);
            var weeklyItem = new LocalItemAsset(Guid.NewGuid(), weeklyTpl, 2, 0, 122,
                new(0, 0) { ExpiresAt = expiredPast }, expiredRaw119.ToImmutableArray(), []);
            var rentalWeapon = new LocalItemAsset(Guid.NewGuid(), rentalTpl, 1, 0, 9,
                new(0, 35) { ExpiresAt = expiredPast }, expiredRaw119.ToImmutableArray(), []);
            var timedAvatar = new LocalSpecialAsset(Guid.NewGuid(), specialAvatarTpl, 1, 0,
                new(0, 0) { ExpiresAt = expiredPast }, expiredCore153.ToImmutableArray(),
                Avatar: new LocalAvatarDetail(Guid.NewGuid(), [], [], 0));

            // 100 级默认（关闭）下全部严格过期
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            LocalFixedExpirationPolicy.DisableAllItemExpirations = false;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = false;
            Check.True(LocalFixedExpirationPolicy.IsExpired(relativeItem, nowSeconds));
            Check.True(LocalFixedExpirationPolicy.IsExpired(weeklyItem, nowSeconds));
            Check.True(LocalFixedExpirationPolicy.IsExpired(rentalWeapon, nowSeconds));
            Check.True(LocalFixedExpirationPolicy.IsExpired(timedAvatar, nowSeconds));
            Check.True(LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(relativeTpl));
            Check.True(LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(weeklyTpl));

            // 110CN 方案 B 开启：普通相对期限和非光迹周删道具仍免过期。
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations = true;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = true;

            Check.False(LocalFixedExpirationPolicy.IsExpired(relativeItem, nowSeconds));
            Check.False(LocalFixedExpirationPolicy.IsExpired(weeklyItem, nowSeconds));
            Check.False(LocalFixedExpirationPolicy.IsExpired(timedAvatar, nowSeconds));
            Check.True(LocalFixedExpirationPolicy.EffectiveExpiry(relativeItem) is null);
            Check.True(LocalFixedExpirationPolicy.EffectiveExpiry(weeklyItem) is null);
            Check.True(LocalFixedExpirationPolicy.EffectiveExpiry(timedAvatar) is null);
            Check.False(LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(relativeTpl));
            Check.False(LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(weeklyTpl));

            // 租借武器保持原过期机制
            Check.True(LocalFixedExpirationPolicy.IsExpired(rentalWeapon, nowSeconds));
            Check.Equal(expiredPast, LocalFixedExpirationPolicy.EffectiveExpiry(rentalWeapon));

            // 背包自动过期清理不再误删非租借存量，但仍检测到过期租借武器
            var (account, assets) = BuildTwoCharAccount();
            Check.False(LocalInventoryExpiryRules.HasRetirableExpired(assets with { Items = [relativeItem, weeklyItem] }, now));
            Check.True(LocalInventoryExpiryRules.HasRetirableExpired(assets with { Items = [relativeItem, weeklyItem, rentalWeapon] }, now));

            // 普通与特殊发包视图：曾带期限戳的存量一律延展至 2037-12-31
            var ordinaryView = LocalAssetsModule.ItemView(relativeItem);
            Check.Equal(LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds,
                BinaryPrimitives.ReadUInt32LittleEndian(ordinaryView.Raw119.AsSpan(56, 4)));
            var specialView = LocalSpecialAssetsModule.ItemView(timedAvatar);
            Check.Equal(LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds,
                BinaryPrimitives.ReadUInt32LittleEndian(specialView.Core153.AsSpan(56, 4)));

            // 拍卖/邮寄策略：方案 B 下曾带期限的物品不再因 LifetimeRestricted 被拒
            var lifetimePerm = new LocalAuctionItemPermission(relativeTpl.TemplateId, HashA, LocalMailAttachmentRule.Free, LifetimeRestricted: true);
            var mailPolicy = new StubAuctionMailPolicy(lifetimePerm, relativeTpl, allow110: true);
            var mailAssets = LocalItemRules.WithItems(assets, [relativeItem]) with { Gold = 100_000 };
            var mailPlan = LocalPlayerMailRules.Plan(account, mailAssets,
                new LocalPlayerMailSendCommand(1, account.Characters[1].Name, 0, [new(0, 121, relativeTpl.TemplateId, 1)], "planb-ok"),
                mailPolicy, nowSeconds, Guid.NewGuid());
            LocalPlayerMailValidation.ValidatePlan(account, mailAssets, mailPlan);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = savedFixed;
            LocalFixedExpirationPolicy.DisableAllItemExpirations = savedAll;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = savedWire;
        }
        return Task.CompletedTask;
    }

    private static Task BattlePassCeraConsumptionExpAsync()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var passDef = BuildSyntheticClient110BattlePass(now, ceraPct: 10);
        var (account, assets) = BuildTwoCharAccount();
        assets = assets with { Cera = 100_000 };
        account = account with { Cera = 100_000 };

        // 1) 未刷新战令每日/每周任务时，直接消费 28,800 点券 -> 自动绑季并获得 2,880 经验（1级 -> 3级余880），不占每周上限
        var plannedSpend = assets with { Cera = 100_000 - 28_800 };
        var proof = new LocalBattlePassGameplayProgress(passDef, now);
        var afterFirst = proof.Apply(account, assets, account.Selected!, plannedSpend);
        Check.Equal(passDef.ResourceHash, afterFirst.Premium.BattlePass.Season);
        Check.Equal(3, afterFirst.Premium.BattlePass.Level);
        Check.Equal(880, afterFirst.Premium.BattlePass.Experience);
        Check.Equal(0, afterFirst.Premium.BattlePass.MissionState.WeeklyGainedExp);

        // 2) 刷新战令周期后再消费 15,000 点券 -> 额外 +1,500 经验（3级880 -> 5级380），WeeklyGainedExp 仍为 0
        var refreshedState = LocalBattlePassMissionRules.Refresh(afterFirst.Premium.BattlePass, passDef, now, new Random(1));
        var beforeSecond = afterFirst with { Premium = afterFirst.Premium with { BattlePass = refreshedState } };
        var accountSecond = account with { Cera = beforeSecond.Cera, Premium = beforeSecond.Premium };
        var plannedSecond = beforeSecond with { Cera = beforeSecond.Cera - 15_000 };
        var afterSecond = proof.Apply(accountSecond, beforeSecond, accountSecond.Selected!, plannedSecond);
        Check.Equal(5, afterSecond.Premium.BattlePass.Level);
        Check.Equal(380, afterSecond.Premium.BattlePass.Experience);
        Check.Equal(0, afterSecond.Premium.BattlePass.MissionState.WeeklyGainedExp);

        // 3) 购买豪华战令直升 50 级（Deluxe: false -> true）不重复叠加点券消费经验
        var deluxePlanned = beforeSecond with
        {
            Cera = beforeSecond.Cera - 15_900,
            Premium = beforeSecond.Premium with
            {
                BattlePass = beforeSecond.Premium.BattlePass with { Deluxe = true, Level = 50, Experience = 0 }
            }
        };
        var afterDeluxe = proof.Apply(accountSecond, beforeSecond, accountSecond.Selected!, deluxePlanned);
        Check.Equal(50, afterDeluxe.Premium.BattlePass.Level);
        Check.Equal(0, afterDeluxe.Premium.BattlePass.Experience);

        // 4) 100 级战令（CeraConsumptionExpPercentage = 0）消费点券零经验变化
        var pass100 = passDef with { CeraConsumptionExpPercentage = 0 };
        var proof100 = new LocalBattlePassGameplayProgress(pass100, now);
        var after100 = proof100.Apply(accountSecond, beforeSecond, accountSecond.Selected!, plannedSecond);
        Check.Equal(beforeSecond.Premium.BattlePass, after100.Premium.BattlePass);
        return Task.CompletedTask;
    }

    private static Task BattlePassClient110DungeonsAndGrowthEventsAsync()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(8));
        var passDef = BuildSyntheticClient110BattlePass(now, ceraPct: 10);

        // 1) 验证国服 110CN 真实副本 ID 映射
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100002627u).SequenceEqual([78]));       // 毁坏的寂静城
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(400001974u).SequenceEqual([79]));       // 贵族机要
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(400001392u).SequenceEqual([80]));       // 机械七战神
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003315u).SequenceEqual([91]));       // 暮色
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003295u).SequenceEqual([77]));       // 风暴逆鳞普通
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003220u).SequenceEqual([92, 77]));   // 风暴逆鳞每周
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003321u).SequenceEqual([93]));       // 盖波加
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003312u).SequenceEqual([94]));       // 白云溪谷
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003318u).SequenceEqual([95]));       // 索利达里斯
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100002985u).SequenceEqual([90, 82]));   // 伊斯大陆
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003180u).SequenceEqual([90, 82]));   // 次元回廊
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003431u).SequenceEqual([96, 90, 82])); // 幽暗岛
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003219u).SequenceEqual([88, 82]));   // 开战
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003149u).SequenceEqual([87, 88, 82])); // 巴卡尔正殿
        Check.True(LocalBattlePassGameplayProgress.ResolveClient110DungeonMissionEventTypes(100003165u).SequenceEqual([87, 88, 82])); // 巴卡尔最后一击

        // 2) 验证 ExtraEvents 推进分解(17)、属性成长转移(75)、属性传送(76)任务并可正常领取赛季奖励
        var (account, assets) = BuildTwoCharAccount();
        var refreshed = LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty, passDef, now, new Random(1));
        assets = assets with { Premium = assets.Premium with { BattlePass = refreshed } };
        account = account with { Premium = assets.Premium };

        var proof = new LocalBattlePassGameplayProgress(passDef, now, ExtraEvents:
        [
            new LocalBattlePassMissionEvent(17, 100),
            new LocalBattlePassMissionEvent(75, 5),
            new LocalBattlePassMissionEvent(76, 1)
        ]);
        var after = proof.Apply(account, assets, account.Selected!, assets);
        var season = after.Premium.BattlePass.MissionState.Season.ToDictionary(r => r.Id, r => r.Progress);
        Check.Equal(100, season[62]); // 分解装备 100/100
        Check.Equal(5, season[20]);   // 属性成长及等级转移 5/5
        Check.Equal(1, season[128]);  // 属性传送 1/1

        var claimed = LocalBattlePassMissionRules.ClaimAll(after.Premium.BattlePass, passDef, now);
        Check.Equal(3, claimed.Level);      // 700 + 700 + 700 = 2100 -> 1级升至3级余100
        Check.Equal(100, claimed.Experience);
        return Task.CompletedTask;
    }

    private static LocalBattlePassDefinition BuildSyntheticClient110BattlePass(DateTimeOffset now, int ceraPct)
    {
        var missions = ImmutableDictionary.CreateBuilder<int, LocalBattlePassMissionDefinition>();
        // 3 Daily
        missions[5] = new(5, 30, 10, 3, "消耗30点疲劳值", -1);
        missions[6] = new(6, 4, 10, 2, "消灭4个领主怪物", -1);
        missions[51] = new(51, 1, 30, 30, "每日登录游戏", -1);
        // 13 Weekly
        int[] weeklyIds = [1, 14, 15, 50, 55, 56, 57, 90, 91, 93, 94, 95, 103];
        int[] weeklyEvents = [0, 71, 70, 92, 78, 79, 80, 91, 90, 93, 94, 95, 88];
        for (int i = 0; i < weeklyIds.Length; i++)
            missions[weeklyIds[i]] = new(weeklyIds[i], 1, 200, weeklyEvents[i], $"Weekly-{weeklyIds[i]}", -1);
        // 10 Season
        (int Id, int EventType, int Target)[] seasonSpecs =
        [
            (3, 60, 10), (7, 18, 20), (9, 16, 10), (13, 38, 10), (20, 75, 5),
            (22, 6, 20), (62, 17, 100), (64, 86, 20), (96, 96, 1), (128, 76, 1)
        ];
        foreach (var (id, ev, target) in seasonSpecs)
            missions[id] = new(id, target, 700, ev, $"Season-{id}", -1);

        var expTable = Enumerable.Repeat(1000, 50).ToImmutableArray();
        return new LocalBattlePassDefinition(
            HashA, 10001u, 10002u, 2520u,
            ImmutableDictionary<int, ImmutableArray<LocalBattlePassReward>>.Empty,
            expTable)
        {
            DailyMissionCount = 3,
            WeeklyMissionCount = 13,
            SeasonMissionCount = 10,
            Schedule = new LocalBattlePassSchedule(now.AddDays(-1).ToUnixTimeSeconds(), now.AddDays(30).ToUnixTimeSeconds()),
            Missions = missions.ToImmutable(),
            DailyMissionRows = [[5, 6, 51]],
            WeeklyMissionRows = [weeklyIds.ToImmutableArray()],
            SeasonMissionIds = seasonSpecs.Select(s => s.Id).ToImmutableArray(),
            WeeklyGainableExp = [6000, 6500, 6500, 7000, 7000, 10000],
            CeraConsumptionExpPercentage = ceraPct
        };
    }

    private static LocalItemAsset MakeStackableItem(LocalItemTemplate template, ushort slot, uint count, LocalItemTradeState? tradeState = null, byte sortLock = 0)
    {
        var raw = new byte[119];
        if (sortLock != 0)
            raw[LocalInventorySortRules.Client110BagSortLockOffset] = sortLock;
        return new(Guid.NewGuid(), template, count, 0, slot, new(0, 0) { TradeState = tradeState }, raw.ToImmutableArray(), []);
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) BuildTwoCharAccount()
    {
        var (baseAcc, baseAssets) = AvatarServiceTestSeed.Empty();
        var c1 = baseAcc.Selected! with
        {
            Id = 1,
            Name = "Sender110",
            Level = 110,
            Town = 38,
            Area = 1,
            Gameplay = baseAcc.Selected.Gameplay with { Initialized = true, Progression = baseAcc.Selected.Gameplay.Progression with { Hp = 10000 } }
        };
        var c2 = c1 with { Id = 2, Name = "Sibling110" };
        var account = baseAcc with { Phase = LocalEntryPhase.TownReady, Selected = c1, Characters = [c1, c2] };
        var assets = baseAssets with { Owner = account.OwnerGuid, Epoch = account.Epoch, CharacterId = c1.Id, Revision = c1.Revision, BagExpansion = 24 };
        return (account, assets);
    }

    private sealed class StubAuctionMailPolicy(LocalAuctionItemPermission permission, LocalItemTemplate tradeTemplate, bool allow110) : ILocalAuctionPolicy
    {
        public bool AllowClient110ExtendedMail => allow110;
        public long GoldCarryLimit(byte level) => 1_000_000_000L;
        public long ItemWeight(uint templateId) => 10;
        public long GoldAmount(uint templateId) => 0;
        public LocalAuctionItemPermission? AuctionAttachment(uint templateId) => templateId == permission.TemplateId ? permission : null;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)
            => templateId == permission.TemplateId
                ? new(permission.TemplateId, permission.ResourceHash, permission.TradeLimit > 0 ? LocalMailAttachmentRule.TradeLimit : permission.Rule, permission.LifetimeRestricted)
                {
                    TradeOnlyAuction = permission.TradeOnlyAuction
                }
                : null;
        public LocalItemTemplate? TradeTemplate(uint templateId) => templateId == tradeTemplate.TemplateId ? tradeTemplate : null;
    }

    private sealed class CouponAwareCommerceCatalog(uint sku, uint originalSku, uint rewardTemplateId, LocalItemTemplate couponTemplate) : ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity)
            => commodity == sku
                ? new(sku, rewardTemplateId, 1, 25_000)
                : throw new InvalidDataException("Unknown commodity");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity, uint couponTemplateId)
        {
            var offer = ResolveCash(character, commodity);
            return couponTemplateId == couponTemplate.TemplateId
                ? offer with { OriginalCommodity = originalSku, RequiredCouponTemplates = [couponTemplate] }
                : offer;
        }
        public LocalCashPackageOffer ResolvePackage(uint template) => throw new NotSupportedException();
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
    }

    private sealed class SimpleItemTemplates(params LocalItemTemplate[] templates) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = templates.ToDictionary(t => t.TemplateId);
        public LocalItemTemplate? Get(uint templateId) => _map.GetValueOrDefault(templateId);
    }

    private sealed class SimpleAuraSkinCatalog(LocalItemTemplate source) : ILocalAuraSkinCatalog
    {
        public LocalItemTemplate? Source => source;
    }
}
