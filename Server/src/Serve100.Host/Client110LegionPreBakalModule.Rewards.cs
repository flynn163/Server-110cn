using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110LegionPreBakalModule
{
    // -------------------------------------------------------------------------
    // Safe Reward Delivery (Optional Delegate or Transactional Town System Mail)
    // -------------------------------------------------------------------------

    private static async ValueTask FlushPendingRewardsIfReadyAsync(
        RouteContext context,
        ushort sequence,
        CharacterContentState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        List<Client110LegionRewardGrant>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingRewards.Count == 0)
                return;

            // 若走外部回调，直接取走；若走内置系统邮件，需确保当前处于 TownReady 且不在副本内以免触犯事务场景约束。
            bool canDeliverMail = runtime.RewardGranter is not null || IsTownReadyForMail(context);
            if (!canDeliverMail)
                return;

            batch = new List<Client110LegionRewardGrant>(state.PendingRewards.Count);
            while (state.PendingRewards.Count > 0)
                batch.Add(state.PendingRewards.Dequeue());
        }

        for (int i = 0; i < batch.Count; i++)
        {
            var grant = batch[i];
            bool delivered = false;

            if (runtime.RewardGranter is { } granter)
            {
                delivered = await granter(context, grant, token);
            }
            else if (runtime.ItemTemplates is { } templates)
            {
                delivered = await TryDeliverSystemMailAsync(
                    context,
                    sequence,
                    grant,
                    templates,
                    runtime.PrepareItems,
                    runtime.PrepareLock,
                    runtime.Clock(),
                    token,
                    runtime.Catalog.EquipmentRewards);
            }
            else
            {
                // 未提供发放器与模板库时，记录审计事件但不破坏状态或数据库事务。
                delivered = true;
            }

            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingRewards.Enqueue(grant);
            }

            await context.RecordResultAsync("Client110LegionRewardDelivery", JsonSerializer.Serialize(new
            {
                grant.DeliveryKey,
                grant.ContentCode,
                Delivered = delivered,
                ItemCount = grant.Items.Length
            }));
        }
    }

    private static bool IsTownReadyForMail(RouteContext context)
    {
        var snap = context.Session.Snapshot;
        var account = snap.Get<LocalAccountSnapshot>();
        if (account is not { Selected.Gameplay.Initialized: true }
            || !LocalEntryRules.Owns(account, context.Session.Id))
            return false;

        bool readyTown = account.Phase == LocalEntryPhase.TownReady;
        bool readySpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, snap.Get<LocalChannelState>())
            && snap.Get<LocalChannelState>() is { PendingPlacement: false };
        if (!readyTown && !readySpecialLobby)
            return false;

        if (snap.Get<LocalTownRecovery>()?.Current(account) == true)
            return false;

        var dungeon = snap.Get<LocalDungeonState>();
        return dungeon is null || dungeon.Phase == LocalDungeonPhase.Idle;
    }

    private static async ValueTask<bool> TryDeliverSystemMailAsync(
        RouteContext context,
        ushort sequence,
        Client110LegionRewardGrant grant,
        ILocalItemTemplates templates,
        Action<IEnumerable<uint>>? prepareItems,
        object prepareLock,
        DateTimeOffset now,
        CancellationToken token,
        Client110LegionEquipmentRewardPool? equipmentPool = null)
    {
        var requestedIds = new List<uint>(grant.Items.Length);
        for (int i = 0; i < grant.Items.Length; i++)
        {
            var (itemId, count) = grant.Items[i];
            if (itemId != 0 && count != 0)
                requestedIds.Add(itemId);
        }

        if (requestedIds.Count == 0)
            return true;

        if (prepareItems is not null)
        {
            try
            {
                lock (prepareLock)
                    prepareItems(requestedIds.Distinct().ToArray());
            }
            catch (Exception ex)
            {
                await context.RecordResultAsync("Client110LegionRewardPrepareFailed", JsonSerializer.Serialize(new
                {
                    grant.DeliveryKey,
                    grant.ContentCode,
                    ItemIds = requestedIds,
                    Reason = ex.Message
                }));
                return false;
            }
        }

        var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var missingIds = new List<uint>();
        for (int i = 0; i < grant.Items.Length; i++)
        {
            var (itemId, count) = grant.Items[i];
            if (itemId == 0 || count == 0)
                continue;
            if (templates.Get(itemId) is not { } template)
            {
                missingIds.Add(itemId);
                continue;
            }
            uint equipmentQualitySeed = DeterministicQualitySeed(grant.DeliveryKey, i);
            bool isCustomEpic = equipmentPool is not null && equipmentPool.CustomEpics.Contains(itemId);
            var optionRule = grant.FlipRules.IsDefault
                ? ResolveContentOptionLevelRule(grant.ContentCode, grant.MailTitle, isCustomEpic)
                : grant.FlipRules[i];
            int itemIndex = i, optionStep = 0;
            ulong DeterministicOptionRoll(ulong bound)
                => bound <= 1 ? 0 : DeterministicDraw($"{grant.DeliveryKey}:opt:{itemIndex}", optionStep++, (uint)Math.Min(bound, uint.MaxValue)) % bound;
            attachments.Add(BuildDirectRewardGrant(template, count, now, equipmentQualitySeed, optionRule, random: DeterministicOptionRoll));
        }

        if (attachments.Count == 0 || (!grant.FlipRules.IsDefault && missingIds.Count != 0))
        {
            await context.RecordResultAsync("Client110LegionRewardTemplateMissing", JsonSerializer.Serialize(new
            {
                grant.DeliveryKey,
                grant.ContentCode,
                MissingItemIds = missingIds
            }));
            return false;
        }

        try
        {
            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var draft = new LocalSystemMailDraft(
                grant.MailSender,
                grant.MailTitle,
                grant.MailBody,
                Gold: 0,
                attachments.ToImmutable());
            uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, uint.MaxValue));
            var result = await context.Session.SubmitAsync(
                new LocalSystemMailCommand(grant.DeliveryKey, draft, createdUnix, PreferDirectBag: true),
                token);
            if (result.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
            {
                await ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            await context.RecordResultAsync("Client110LegionRewardDeliveryError", $"{grant.DeliveryKey}: {ex.Message}");
            return false;
        }
    }

    internal static LocalClient110OptionLevelRule? ResolveContentOptionLevelRule(
        string? contentCode,
        string? mailTitle = null,
        bool isCustomEpic = false)
        => contentCode switch
        {
            // 严格对齐 110CN PVF 原版翻牌 booster [action type] 词条等级规则：
            // 伊斯翻牌：普通/融合 10332481/10344972/10344973 -> gid=10 c0 (55~80, 均58.2)；3阶定制 10334099 -> gid=10 c1 (63~80, 均66.5)
            "ispins" => isCustomEpic
                ? new LocalClient110OptionLevelRule(10, 4, 1)
                : new LocalClient110OptionLevelRule(10, 4, 0),
            // 次元回廊翻牌：普通 10338477..10338493 -> gid=17 c0 (63~80, 均65.0)；定制 10338488/10338500 -> gid=17 c1 (68~80, 均70.5)
            "dimension_cloister" => isCustomEpic
                ? new LocalClient110OptionLevelRule(17, 4, 1)
                : new LocalClient110OptionLevelRule(17, 4, 0),
            // 幽暗岛翻牌：1~3阶 10351588..10351603 -> gid=29 c0 (72~75, 均73.5)；因果毁灭 10351610/10351611 -> gid=31 c0 (75~78, 均76.5)
            "dusky_island" => mailTitle is not null && mailTitle.Contains("因果毁灭", StringComparison.Ordinal)
                ? new LocalClient110OptionLevelRule(31, 4, 0)
                : new LocalClient110OptionLevelRule(29, 4, 0),
            // 机械崛起：开战 -> gid=10 c0 (55~80, 均58.2)
            "pre_bakal" => new LocalClient110OptionLevelRule(10, 4, 0),
            // 巴卡尔攻坚战（普通/困难个人翻牌 10337792..10337796 / 10342638..10342645）-> gid=14 c9 (70~80, 均72.5)
            "bakal_raid_flip" or "bakal_raid_auction" => new LocalClient110OptionLevelRule(14, 4, 9),
            "gaebolg" => new LocalClient110OptionLevelRule(26, 4, 1),       // 盖波加：58~73级
            "noblesse_code" => new LocalClient110OptionLevelRule(28, 4, 1), // 贵族机要：31~56级
            _ => null
        };

    internal static LocalAssetGrant BuildDirectRewardGrant(
        LocalItemTemplate template,
        uint count,
        DateTimeOffset now,
        uint? qualitySeed = null,
        LocalClient110OptionLevelRule? optionLevelRule = null,
        ILocalClient110GrowthCatalog? growth110 = null,
        Func<ulong, ulong>? random = null)
    {
        uint safeCount = Math.Min(count, Math.Max(1u, template.StackLimit));
        LocalAssetGrant grant;
        if (template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment && qualitySeed is > 0 and < 999_999_999)
        {
            grant = new LocalAssetGrant(template, 1u, new LocalItemAttributes(qualitySeed.Value, template.MaximumDurability));
        }
        else
        {
            try
            {
                grant = LocalGiftBoxRules.Grant(template, safeCount, now);
            }
            catch (InvalidDataException)
            {
                uint quality = template.Kind == LocalItemKind.Stackable ? 0u : (qualitySeed is > 0 and < 999_999_999 ? qualitySeed.Value : 500_000_000u);
                grant = new LocalAssetGrant(template, safeCount, new LocalItemAttributes(quality, template.MaximumDurability));
            }
        }

        if (optionLevelRule is { } rule
            && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            && (growth110 ?? LocalAssetsModule.Client110GrowthCatalog) is { } growth)
        {
            bool isSeon110 = template.MinimumLevel >= 110;
            if (growth.RollOptionLevel(rule, isSeon110, random) is { } rolledLv
                && LocalClient110GrowthRules.BuildSeededOptions(template, growth, rolledLv) is { } seeded)
            {
                grant = grant with { Attributes = grant.Attributes with { Epic110Options = seeded } };
            }
        }

        return grant;
    }

    internal static uint DeterministicQualitySeed(string deliveryKey, int index)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{deliveryKey}:quality:{index}"), hash);
        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(hash);
        return (raw % 999_999_998u) + 1u;
    }

    internal static uint DeterministicDraw(string seedKey, int step, uint modulus)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{seedKey}:{step}"), hash);
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) % modulus;
    }

    private const uint ItemBeryl = 10327283u;                 // 金绿柱石
    private const uint ItemFlawlessCore = 10327281u;          // 炉岩核
    private const uint ItemWarpedCube = 10336286u;            // 扭曲的次元晶体
    private const uint ItemDimFloatingStone = 10343400u;      // 微光悬浮石
    private const uint ItemIspinsSplitBreath = 10334652u;     // 分裂的四方龙息
    private const uint ItemIspinsFusedBreath = 10334653u;     // 融合的四方龙息
    private const uint ItemCloisterHazyFragment = 10338507u;  // 朦胧的记忆碎片
    private const uint ItemCloisterRadiantFragment = 10338508u; // 耀眼的记忆碎片
    private const uint ItemCloisterValorTrace = 10338517u;    // 勇者光迹 - 大魔法师的次元回廊
    private const uint ItemDuskySettledAura = 10350666u;      // 沉淀的幽紫妖气
    private const uint ItemDuskyFloatingAura = 10350667u;     // 飘浮的幽紫妖气
    private const uint ItemDuskyVictorMedal = 10350728u;      // 制胜者奖章 - 幽暗岛
    private const uint ItemBurningBakalSeal = 10336285u;      // 燃烧的爆龙王印章

    /// <summary>
    /// 按真实 110CN PVF 军团本翻牌结构（稀有装备/定制/贴膜概率 ×3）抽取单阶段翻牌装备与专属融合贴膜：
    /// - 伊斯大陆（stolenlandispins.etc）：1/2阶 0 史诗 + 3.75%(1.25%×3)贴膜；3阶 60%(20%×3)定制史诗 + 3.75%贴膜；全通无保底贴膜；
    /// - 次元回廊（myresdimensioncloister.etc）：1/2阶 0 史诗 + 5%(1.67%×3)贴膜；3/超越阶 60%(20%×3)定制史诗 + 5%贴膜；全通无保底贴膜；
    /// - 幽暗岛（duskyisland.etc）：1阶 必1史诗/0贴膜；2阶 必1史诗 + 60%定制 + 3%(1%×3)贴膜；3阶 必1史诗 + 100%定制 + 15%(5%×3)贴膜；因果毁灭 必2史诗(含定制) + 必1贴膜。
    /// </summary>
    internal static (ImmutableArray<uint> BasicEquips, ImmutableArray<uint> AdditionalEquips) RollLegionStageEquipments(
        Client110LegionEquipmentRewardPool pool,
        ImmutableArray<uint> fusionPool,
        string seedKey,
        int guaranteedEpics,
        int bonusCustomChancePer10000,
        int fusionChancePer10000,
        int customSharePer10000 = 3_000,
        bool forceFirstCustomEpic = false,
        bool includeGuaranteedFusion = false)
    {
        var basic = ImmutableArray.CreateBuilder<uint>(4);
        var additional = ImmutableArray.CreateBuilder<uint>(2);
        int step = 0;

        uint PickEpic(bool forceCustom)
        {
            bool useCustom = !pool.CustomEpics.IsDefaultOrEmpty
                && (forceCustom || pool.FixedEpics.IsDefaultOrEmpty || DeterministicDraw(seedKey, step++, 10_000u) < (uint)customSharePer10000);
            var source = useCustom ? pool.CustomEpics : pool.FixedEpics;
            if (source.IsDefaultOrEmpty)
                return 0u;
            return source[(int)DeterministicDraw(seedKey, step++, (uint)source.Length)];
        }

        uint PickFusion()
        {
            if (fusionPool.IsDefaultOrEmpty)
                return 0u;
            return fusionPool[(int)DeterministicDraw(seedKey, step++, (uint)fusionPool.Length)];
        }

        for (int i = 0; i < guaranteedEpics; i++)
        {
            uint epic = PickEpic(i == 0 && forceFirstCustomEpic);
            if (epic != 0)
                basic.Add(epic);
        }

        if (bonusCustomChancePer10000 >= 10_000
            || (bonusCustomChancePer10000 > 0 && DeterministicDraw(seedKey, step++, 10_000u) < (uint)bonusCustomChancePer10000))
        {
            uint bonusCustom = PickEpic(forceCustom: true);
            if (bonusCustom != 0)
                basic.Add(bonusCustom);
        }

        if (!includeGuaranteedFusion
            && !fusionPool.IsDefaultOrEmpty
            && (fusionChancePer10000 >= 10_000
                || (fusionChancePer10000 > 0 && DeterministicDraw(seedKey, step++, 10_000u) < (uint)fusionChancePer10000)))
        {
            uint bonusFusion = PickFusion();
            if (bonusFusion != 0)
                basic.Add(bonusFusion);
        }

        if (includeGuaranteedFusion)
        {
            uint guaranteedFusion = PickFusion();
            if (guaranteedFusion != 0)
                additional.Add(guaranteedFusion);
        }

        return (basic.ToImmutable(), additional.ToImmutable());
    }

    /// <summary>
    /// 按原版概率 ×3 抽取机械崛起：开战通关翻牌装备：
    /// 必给 1 件 105 史诗 + 50% 追加第 2 件（自定义占比 35%）+ 10% 概率追加 1 件巴卡尔防具融合贴膜。
    /// </summary>
    internal static ImmutableArray<uint> RollPreBakalEquipments(Client110LegionEquipmentRewardPool pool, string seedKey)
    {
        var items = ImmutableArray.CreateBuilder<uint>(3);
        int step = 0;

        uint PickEpic()
        {
            bool useCustom = !pool.CustomEpics.IsDefaultOrEmpty
                && (pool.FixedEpics.IsDefaultOrEmpty || DeterministicDraw(seedKey, step++, 10_000u) < 3_500u);
            var source = useCustom ? pool.CustomEpics : pool.FixedEpics;
            return source.IsDefaultOrEmpty ? 0u : source[(int)DeterministicDraw(seedKey, step++, (uint)source.Length)];
        }

        uint first = PickEpic();
        if (first != 0)
            items.Add(first);

        if (DeterministicDraw(seedKey, step++, 10_000u) < 5_000u)
        {
            uint second = PickEpic();
            if (second != 0)
                items.Add(second);
        }

        if (!pool.BakalFusions.IsDefaultOrEmpty && DeterministicDraw(seedKey, step++, 10_000u) < 1_000u)
            items.Add(pool.BakalFusions[(int)DeterministicDraw(seedKey, step++, (uint)pool.BakalFusions.Length)]);

        return items.ToImmutable();
    }

    internal static async ValueTask ProjectDirectRewardDeliveryAsync(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? priorAssets,
        LocalCommerceOutcome outcome,
        CancellationToken token)
    {
        if (outcome.Assets is { } assets && (priorAssets is null || !LocalItemRules.SameAssets(priorAssets, assets)))
        {
            var oldBag = priorAssets is null
                ? new Dictionary<ushort, LocalItemAsset>()
                : LocalItemRules.All(priorAssets).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var newBag = LocalItemRules.All(assets).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var changes = newBag.Values
                .Where(row => !oldBag.TryGetValue(row.Slot, out var old) || !LocalItemRules.Same(old, row))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            var cleared = oldBag.Keys.Except(newBag.Keys).ToArray();
            bool goldChanged = priorAssets is null || priorAssets.Gold != assets.Gold;
            if (changes.Length > 0 || cleared.Length > 0 || goldChanged)
            {
                uint? goldU32 = goldChanged
                    ? (assets.Gold <= 0 ? 0u : assets.Gold >= uint.MaxValue ? uint.MaxValue : (uint)assets.Gold)
                    : null;
                await SendNoticeFrameAsync(context, 14, sequence,
                    Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(goldU32, changes, cleared), token);
            }

            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, sequence, priorAssets, assets, token);
        }

        if (outcome.MailId != 0 && outcome.Account.Selected is not null)
            await Client110AssetsSkillsModule.ProjectMailbox110Async(context, sequence, outcome.Account, token);
    }
}
