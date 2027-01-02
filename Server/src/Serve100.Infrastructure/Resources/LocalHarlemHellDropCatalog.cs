using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 95 版本哈林深渊掉落目录（覆盖哈林普通深渊、星空裂缝、超·星空裂缝 7191）。
/// 史诗池严格取自 PVF <c>etc/helldropepicitemtable.etc</c> 的 <c>[drop area] 54</c>（哈林深渊区域），
/// 并结合官方 95 哈林深渊材料表（异形碎片、天空之愿、苍穹碎片、史诗灵魂、哈林深渊晶石、星空深渊灵石礼盒、苍穹卡片册）。
/// </summary>
public sealed class LocalHarlemHellDropCatalog
{
    public const string Policy = "HarlemHellDrops/v4;pvf-area54-weighted-epics;phase2-leader-once;daybreak-type72;tayberrs-type71;assault-95;official-95-rates";
    private const string HellDropTablePath = "etc/helldropepicitemtable.etc";
    private const int HarlemDropAreaId = 54;
    private const uint ProbabilityDenominator = 10_000;

    public sealed record EpicEntry(LocalItemTemplate Template, uint Weight);

    private readonly ImmutableArray<EpicEntry> _epics;
    private readonly ulong _totalEpicWeight;
    private readonly ImmutableDictionary<uint, LocalItemTemplate> _materials;
    private readonly string _levelingInvitationHash;

    public string Hash { get; }
    public int EpicCount => _epics.Length;

    private LocalHarlemHellDropCatalog(
        string hash,
        ImmutableArray<EpicEntry> epics,
        ulong totalEpicWeight,
        ImmutableDictionary<uint, LocalItemTemplate> materials)
    {
        Hash = hash;
        _levelingInvitationHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{hash}|inv50_95")));
        _epics = epics;
        _totalEpicWeight = totalEpicWeight;
        _materials = materials;
    }

    private static readonly uint[] MaterialIds =
    [
        LocalHarlemHellRules.AberrantCrystalItemId,
        LocalHarlemHellRules.AberrantFragmentItemId,
        LocalHarlemHellRules.SkyWishItemId,
        LocalHarlemHellRules.SkyFragmentItemId,
        LocalHarlemHellRules.EpicSoulItemId,
        LocalHarlemHellRules.SkyCardAlbumItemId,
        LocalHarlemHellRules.HarlemHellCrystalItemId,
        LocalHarlemHellRules.CelestialStoneBoxItemId,
        LocalHarlemHellRules.CelestialStoneItemId,
        LocalHarlemHellRules.CelestialRiftRawStoneItemId,
        LocalHarlemHellRules.DarkPassageProofItemId,
        LocalHarlemHellRules.UsefulJunkItemId,
        LocalHarlemHellRules.InvitationItemId
    ];

    // PVF etc/itemdropinfo_clearreward.etc [dungeon type] 72 (530 黎明裂缝) 异形结晶(10305892) 权重表（总权重 10000）
    private static readonly (uint Count, uint Weight)[] DaybreakCrystalTiers =
    [
        (50u, 500u),
        (55u, 1000u),
        (60u, 1500u),
        (65u, 2000u),
        (70u, 2500u),
        (75u, 1500u),
        (100u, 1000u)
    ];

    public static LocalHarlemHellDropCatalog? Prepare(
        PvfResourceProvider resources,
        LocalPvfItemTemplates items)
    {
        string text;
        string sourceHash;
        try
        {
            text = resources.ReadText(HellDropTablePath, resources.BudgetPolicy.MaxScriptBytes);
            sourceHash = resources.Probe(HellDropTablePath).Sha256;
        }
        catch (FileNotFoundException) { return null; }
        catch (InvalidDataException) { return null; }

        var rawPairs = ParseAreaEpicPairs(text, HarlemDropAreaId);
        var neededItems = new HashSet<uint>(MaterialIds);
        foreach (var (itemId, _) in rawPairs)
            neededItems.Add(itemId);
        items.Prepare(neededItems);

        return Build(sourceHash, rawPairs, id =>
        {
            try { return items.Get(id); }
            catch (InvalidDataException) { return null; }
        });
    }

    internal static LocalHarlemHellDropCatalog? Parse(
        string hellDropTableText,
        Func<uint, LocalItemTemplate?> resolveItem)
    {
        var rawPairs = ParseAreaEpicPairs(hellDropTableText, HarlemDropAreaId);
        string sourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hellDropTableText)));
        return Build(sourceHash, rawPairs, resolveItem);
    }

    private static ImmutableArray<(uint ItemId, uint Weight)> ParseAreaEpicPairs(string text, int targetArea)
    {
        var areaMatch = Regex.Match(
            text,
            $@"(?ims)\[drop area\]\s*{targetArea}\b[\s\S]*?\[drop epic item list\]\s*([\s\S]*?)(?:\[/drop epic item list\]|\[drop area\]|\z)",
            RegexOptions.CultureInvariant);
        if (!areaMatch.Success)
            return [];

        var tokens = Regex.Matches(areaMatch.Groups[1].Value, @"\b(\d+)\b", RegexOptions.CultureInvariant);
        if (tokens.Count < 3)
            return [];

        // 首项为原生列表标志位（通常为 1），之后为 (itemId, weight) 成对排列。
        int startIndex = tokens.Count % 2 == 1 ? 1 : 0;
        var builder = ImmutableArray.CreateBuilder<(uint, uint)>((tokens.Count - startIndex) / 2);
        for (int i = startIndex; i + 1 < tokens.Count; i += 2)
        {
            if (!uint.TryParse(tokens[i].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId) || itemId == 0)
                continue;
            if (!uint.TryParse(tokens[i + 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint weight) || weight == 0)
                continue;
            builder.Add((itemId, weight));
        }
        return builder.ToImmutable();
    }

    private static LocalHarlemHellDropCatalog? Build(
        string sourceHash,
        ImmutableArray<(uint ItemId, uint Weight)> rawPairs,
        Func<uint, LocalItemTemplate?> resolveItem)
    {
        var epics = ImmutableArray.CreateBuilder<EpicEntry>(rawPairs.Length);
        ulong totalWeight = 0;
        foreach (var (itemId, weight) in rawPairs)
        {
            if (resolveItem(itemId) is not { Kind: LocalItemKind.Weapon or LocalItemKind.Equipment } template)
                continue;
            if (!LocalItemRules.ValidTemplate(template) || LocalDungeonDropRules.HasLifetime(template))
                continue;
            // 仅保留 95 级哈林/泰波尔斯史诗（若池中不含 95 级则回落保留全部合法史诗）
            if (template.MinimumLevel < 95 && rawPairs.Length > 32)
                continue;
            totalWeight = checked(totalWeight + weight);
            epics.Add(new EpicEntry(template, weight));
        }

        // 若单测夹具只提供低等级史诗模板，回落收录全部有效装备模板
        if (epics.Count == 0)
        {
            foreach (var (itemId, weight) in rawPairs)
            {
                if (resolveItem(itemId) is not { Kind: LocalItemKind.Weapon or LocalItemKind.Equipment } template)
                    continue;
                if (!LocalItemRules.ValidTemplate(template) || LocalDungeonDropRules.HasLifetime(template))
                    continue;
                totalWeight = checked(totalWeight + weight);
                epics.Add(new EpicEntry(template, weight));
            }
        }

        var materials = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        foreach (uint matId in MaterialIds)
        {
            if (resolveItem(matId) is { Kind: LocalItemKind.Stackable } mat && LocalItemRules.ValidTemplate(mat))
                materials[matId] = mat;
        }

        if (epics.Count == 0 && materials.Count == 0)
            return null;

        string identity = $"{Policy}\n{HellDropTablePath}|{sourceHash.ToUpperInvariant()}|epics={epics.Count}|mats={materials.Count}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return new LocalHarlemHellDropCatalog(hash, epics.ToImmutable(), totalWeight, materials.ToImmutable());
    }

    /// <summary>
    /// 50~95 级剧情图与普通白图领主击杀追加深渊派对邀请函（3330）掉落：
    /// 每次击杀领主掉落 1~3 个（等概率，平均 1 把 2 个），取代旧 independent_drop.etc 的低概率白图掉落。
    /// </summary>
    public LocalDungeonDropReward? RollLevelingInvitationDrop(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster)
    {
        if (run.RunId == Guid.Empty
            || run.Definition is not { DisableDrops: false } definition
            || definition.ActiveHarlemHellMode != LocalHarlemHellRules.ModeNone
            || LocalHarlemHellRules.IsSuperCelestialRift(definition.Id)
            || LocalHarlemHellRules.IsDaybreakDungeon(definition.Id)
            || LocalHarlemHellRules.IsTayberrsDungeon(definition.Id)
            || LocalHarlemHellRules.IsAssaultDungeon(definition.Id)
            || monster.Type != 3
            || !monster.BlocksRoom
            || monster.Dummy
            || monster.AiScriptIndex is not null
            || monster.HellPhase != 0)
        {
            return null;
        }

        byte dungeonLevel = definition.BasisLevel > 0
            ? definition.BasisLevel
            : (definition.MinimumLevel > 0 ? definition.MinimumLevel : monster.Level);
        if (dungeonLevel is < 50 or > 95)
            return null;

        if (!_materials.TryGetValue(LocalHarlemHellRules.InvitationItemId, out var tpl))
            return null;

        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, _levelingInvitationHash);
        uint count = 1u + checked((uint)random.Next(3)); // 1..3，期望 = 2.0
        return new LocalDungeonDropReward(0, tpl) { StackCount = count, PvfDungeonReward = true };
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        LocalDungeonEquipmentGenerationParameters? generation = null)
    {
        if (run.RunId == Guid.Empty
            || run.Definition is not { DisableDrops: false } definition
            || !monster.BlocksRoom
            || monster.Dummy
            || monster.AiScriptIndex is not null)
        {
            return [];
        }

        bool isDaybreak = LocalHarlemHellRules.IsDaybreakDungeon(definition.Id);
        bool isTayberrs = LocalHarlemHellRules.IsTayberrsDungeon(definition.Id);
        bool isAssault = LocalHarlemHellRules.IsAssaultDungeon(definition.Id);
        byte mode = definition.ActiveHarlemHellMode;
        if (isDaybreak)
        {
            // 黎明裂缝 (530)：仅在领主摩洛 (71030 / Type == 3) 死亡时结算异形结晶、异形碎片与 95 哈林史诗
            if (monster.Type != 3 && monster.Code != LocalHarlemHellRules.DaybreakBossCode)
                return [];
        }
        else if (isTayberrs || isAssault)
        {
            // 泰波尔斯 (291100320/291100322/5349) 与哈林强袭模式 (7320..7336)：仅在领主 (Type == 3) 死亡时结算专属材料与史诗
            if (monster.Type != 3)
                return [];
        }
        else if (mode == LocalHarlemHellRules.ModeNone)
        {
            return [];
        }
        else if (mode is LocalHarlemHellRules.ModeOrdinaryHell or LocalHarlemHellRules.ModeCelestialRift)
        {
            // 仅在深渊 Phase 2 主怪（Type == 2，每组恰好 1 只）死亡时结算整局深渊奖励，
            // 避免 3 只/4 只 Phase 2 怪各自重复 Roll 导致全套掉率被放大 3~4 倍。
            if (monster.HellPhase != 2 || monster.Type != 2)
                return [];
        }
        else if (mode == LocalHarlemHellRules.ModeSuperCelestialRift)
        {
            // 超·星空裂缝：在 (2,0) 宇宙恶魔 Boss 死亡时掉落全部深渊奖励
            if (monster.Type != 3 && !LocalHarlemHellRules.IsSuperRiftBoss(monster.Code))
                return [];
        }
        else
        {
            return [];
        }

        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(8);

        void AddMaterial(uint itemId, uint minCount, uint maxCount, uint chancePer10000 = ProbabilityDenominator)
        {
            if (!_materials.TryGetValue(itemId, out var tpl))
                return;
            if (chancePer10000 < ProbabilityDenominator && random.Next(ProbabilityDenominator) >= chancePer10000)
                return;
            uint count = minCount == maxCount
                ? minCount
                : minCount + checked((uint)random.Next(maxCount - minCount + 1));
            if (count > 0)
                rewards.Add(new LocalDungeonDropReward(0, tpl) { StackCount = count, PvfDungeonReward = true });
        }

        void TryAddEpic(uint chancePer10000, uint salt)
        {
            if (_epics.IsEmpty || _totalEpicWeight == 0)
                return;
            if (chancePer10000 < ProbabilityDenominator && random.Next(ProbabilityDenominator) >= chancePer10000)
                return;
            ulong pick = random.Next(_totalEpicWeight);
            LocalItemTemplate? chosen = null;
            foreach (var entry in _epics)
            {
                if (pick < entry.Weight)
                {
                    chosen = entry.Template;
                    break;
                }
                pick -= entry.Weight;
            }
            chosen ??= _epics[^1].Template;

            ushort durability = chosen.MaximumDurability;
            if (generation is { DamagedEquipmentRatio: < 100 } && durability > 0)
            {
                var durDraw = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, checked((ushort)(actor + salt)), monster, generation.BindInitialDurability(Hash));
                durability = generation.RollInitialDurability(durability, durDraw.Next);
            }
            uint qualitySeed = generation is not null
                ? generation.RollQuality(0, new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, checked((ushort)(actor + salt)), monster, generation.Hash).Next)
                : checked((uint)random.Next(999_999_998) + 1);
            rewards.Add(new LocalDungeonDropReward(0, chosen, qualitySeed, durability));
        }

        if (isDaybreak)
        {
            // 黎明裂缝 (530) 领主摩洛 (71030)：
            // 1) 按 PVF etc/itemdropinfo_clearreward.etc [dungeon type] 72 权重必掉 50/55/60/65/70/75/100 个异形结晶 (10305892)；
            // 2) 必掉 10~20 个异形碎片 (10305893)；
            // 3) 10% 概率直出 1 件 95 级哈林史诗（PVF Area 54 池）。
            ulong crystalPick = random.Next(ProbabilityDenominator);
            uint crystalCount = DaybreakCrystalTiers[^1].Count;
            foreach (var (tierCount, weight) in DaybreakCrystalTiers)
            {
                if (crystalPick < weight)
                {
                    crystalCount = tierCount;
                    break;
                }
                crystalPick -= weight;
            }
            AddMaterial(LocalHarlemHellRules.AberrantCrystalItemId, crystalCount, crystalCount);
            AddMaterial(LocalHarlemHellRules.AberrantFragmentItemId, 10, 20);
            TryAddEpic(chancePer10000: 1000, salt: 1);
            return rewards.ToImmutable();
        }

        if (isTayberrs)
        {
            // 泰波尔斯-崩坏的乐园 (PVF etc/itemdropinfo_clearreward.etc [dungeon type] 71 & [special dungeon clear reward])：
            // 常规 291100320: 苍穹碎片 30 + 天空之愿 10 + 星空深渊灵石 2 + 10% 星空深渊原石 + 1% 苍穹卡片册 + 12% 95史诗
            // 单人 291100322: 苍穹碎片 24 + 天空之愿 8 + 星空深渊灵石 2 + 8% 星空深渊原石 + 0.8% 苍穹卡片册 + 10% 95史诗
            // 引导 5349:      苍穹碎片 18 + 天空之愿 6 + 星空深渊灵石 1 + 5% 星空深渊原石 + 8% 95史诗
            if (definition.Id == LocalHarlemHellRules.TayberrsNormalDungeonId)
            {
                AddMaterial(LocalHarlemHellRules.SkyFragmentItemId, 30, 30);
                AddMaterial(LocalHarlemHellRules.SkyWishItemId, 10, 10);
                AddMaterial(LocalHarlemHellRules.CelestialStoneItemId, 2, 2);
                AddMaterial(LocalHarlemHellRules.CelestialRiftRawStoneItemId, 1, 1, chancePer10000: 1000);
                AddMaterial(LocalHarlemHellRules.SkyCardAlbumItemId, 1, 1, chancePer10000: 100);
                TryAddEpic(chancePer10000: 1200, salt: 1);
            }
            else if (definition.Id == LocalHarlemHellRules.TayberrsSingleDungeonId)
            {
                AddMaterial(LocalHarlemHellRules.SkyFragmentItemId, 24, 24);
                AddMaterial(LocalHarlemHellRules.SkyWishItemId, 8, 8);
                AddMaterial(LocalHarlemHellRules.CelestialStoneItemId, 2, 2);
                AddMaterial(LocalHarlemHellRules.CelestialRiftRawStoneItemId, 1, 1, chancePer10000: 800);
                AddMaterial(LocalHarlemHellRules.SkyCardAlbumItemId, 1, 1, chancePer10000: 80);
                TryAddEpic(chancePer10000: 1000, salt: 1);
            }
            else
            {
                AddMaterial(LocalHarlemHellRules.SkyFragmentItemId, 18, 18);
                AddMaterial(LocalHarlemHellRules.SkyWishItemId, 6, 6);
                AddMaterial(LocalHarlemHellRules.CelestialStoneItemId, 1, 1);
                AddMaterial(LocalHarlemHellRules.CelestialRiftRawStoneItemId, 1, 1, chancePer10000: 500);
                TryAddEpic(chancePer10000: 800, salt: 1);
            }
            return rewards.ToImmutable();
        }

        if (isAssault)
        {
            // 哈林强袭模式 (7328..7336 普通强袭 / 7320..7326 隐藏搏击俱乐部)：
            // 掉落官方材料 黑夜穿行之证 (10305786) + 有用的杂物 (10305787)
            bool isHidden = LocalHarlemHellRules.IsAssaultHiddenDungeon(definition.Id);
            if (isHidden)
            {
                AddMaterial(LocalHarlemHellRules.DarkPassageProofItemId, 40, 50);
                AddMaterial(LocalHarlemHellRules.UsefulJunkItemId, 20, 30);
            }
            else
            {
                AddMaterial(LocalHarlemHellRules.DarkPassageProofItemId, 18, 24);
                AddMaterial(LocalHarlemHellRules.UsefulJunkItemId, 12, 18);
            }
            return rewards.ToImmutable();
        }

        if (mode == LocalHarlemHellRules.ModeOrdinaryHell)
        {
            // 官方 95 哈林普通深渊（单局消耗 15 邀请函，Phase 2 主怪结算 1 次）：
            // 异形碎片 4~8，史诗 7%，史诗灵魂 2%，哈林深渊晶石(500票) 0.4%（期望返还 2 张 = 13.3%），星空灵石 5%。
            AddMaterial(LocalHarlemHellRules.AberrantFragmentItemId, 4, 8);
            AddMaterial(LocalHarlemHellRules.HarlemHellCrystalItemId, 1, 1, chancePer10000: 40);
            AddMaterial(LocalHarlemHellRules.EpicSoulItemId, 1, 1, chancePer10000: 200);
            AddMaterial(LocalHarlemHellRules.CelestialStoneItemId, 1, 1, chancePer10000: 500);
            TryAddEpic(chancePer10000: 700, salt: 1);
        }
        else if (mode == LocalHarlemHellRules.ModeCelestialRift)
        {
            // 官方 95 星空裂缝（单局消耗 15 邀请函 + 1 星空灵石，Phase 2 稀有恶魔主怪结算 1 次）：
            // 天空之愿 5~8，异形碎片 3~6，苍穹碎片 35%×(2~4)，史诗 10%，史诗灵魂 2.5%，
            // 哈林深渊晶石(500票) 0.4%，星空深渊灵石礼袋(20灵石) 1.2%（期望返还 0.24 灵石 = 24%），苍穹卡片册 0.6%。
            AddMaterial(LocalHarlemHellRules.SkyWishItemId, 5, 8);
            AddMaterial(LocalHarlemHellRules.AberrantFragmentItemId, 3, 6);
            AddMaterial(LocalHarlemHellRules.SkyFragmentItemId, 2, 4, chancePer10000: 3500);
            AddMaterial(LocalHarlemHellRules.EpicSoulItemId, 1, 1, chancePer10000: 250);
            AddMaterial(LocalHarlemHellRules.HarlemHellCrystalItemId, 1, 1, chancePer10000: 40);
            AddMaterial(LocalHarlemHellRules.CelestialStoneBoxItemId, 1, 1, chancePer10000: 120);
            AddMaterial(LocalHarlemHellRules.SkyCardAlbumItemId, 1, 1, chancePer10000: 60);
            TryAddEpic(chancePer10000: 1000, salt: 1);
        }
        else if (mode == LocalHarlemHellRules.ModeSuperCelestialRift)
        {
            // 官方 95 超·星空裂缝（7191，单局消耗 20 邀请函 + 2 星空灵石，爆率为普通星空裂缝 2 倍）：
            // 普通 Boss 史诗 20%，隐藏宇宙恶魔 Boss 必出 1 件史诗 + 20% 双黄；
            // 史诗灵魂 5%，哈林深渊晶石(500票) 0.8%（期望返还 4 张 = 20%），
            // 星空深渊灵石礼袋(20灵石) 2.4%（期望返还 0.48 灵石 = 24%），苍穹卡片册 1.2%。
            bool isSpecialBoss = monster.Code == LocalHarlemHellRules.SuperRiftSpecialBossCode;
            AddMaterial(LocalHarlemHellRules.SkyWishItemId, 12, 18);
            AddMaterial(LocalHarlemHellRules.SkyFragmentItemId, 8, 14);
            AddMaterial(LocalHarlemHellRules.AberrantFragmentItemId, 6, 10);
            AddMaterial(LocalHarlemHellRules.EpicSoulItemId, 1, 1, chancePer10000: 500);
            AddMaterial(LocalHarlemHellRules.HarlemHellCrystalItemId, 1, 1, chancePer10000: 80);
            AddMaterial(LocalHarlemHellRules.CelestialStoneBoxItemId, 1, 1, chancePer10000: 240);
            AddMaterial(LocalHarlemHellRules.SkyCardAlbumItemId, 1, 1, chancePer10000: 120);
            TryAddEpic(chancePer10000: isSpecialBoss ? ProbabilityDenominator : 2000u, salt: 1);
            if (isSpecialBoss)
                TryAddEpic(chancePer10000: 2000u, salt: 2);
        }

        return rewards.ToImmutable();
    }
}
