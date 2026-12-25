using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 装备之力魔法书（NPC 100001774）全部 6 张 PVF 扩展数据表懒加载与静态解析器：
/// 1. etc/newrandomoption/equipmentupgrade.etc (105→110 仙界装备升神 1,620 对)
/// 2. etc/110lvability/amalgamationupgrade.cos (105→110 伊斯大陆/次元回廊贴膜升神 30 对)
/// 3. etc/epicitemexchange.etc + etc/equipmentgrouping.etc (融合装备同系列变换组 6/7/8/9/18)
/// 4. etc/equipmentupgradesystem.etc + etc/newrandomoption/mistgearupgrade.etc (铭刻 + 融合/分离 Group 5/6/7/8/15/16/18/19)
/// 5. etc/customability/bakalsraid/bakalsraidweapon.cos + .lst + upgrade.lst (巴卡尔武器制作/词条变更/龙焰洗练)
/// </summary>
public sealed partial class Client110GrowthCatalog
{
    internal sealed record EquipmentBookTables(
        ImmutableDictionary<uint, Client110SeonUpgradeRule> SeonUpgrades,
        ImmutableDictionary<uint, Client110SeonUpgradeRule> SeonDowngrades,
        ImmutableDictionary<uint, Client110FusionUpgradeRule> FusionUpgrades,
        ImmutableDictionary<uint, Client110FusionExchangeRule> FusionExchanges,
        ImmutableHashSet<uint> MistGearMaterials,
        ImmutableDictionary<uint, uint> MistGearTicketTargets,
        ImmutableDictionary<uint, Client110FusionRecipe> FusionRecipes,
        ImmutableHashSet<uint> FusionSources,
        Client110CarvingRule? CarvingRule,
        Client110BakalWeaponRules? BakalWeaponRules);

    private Lazy<EquipmentBookTables> _equipmentBook = null!;
    private readonly ConcurrentDictionary<uint, (byte Option0, byte Option1)?> _bakalDefaultOptions = new();
    private readonly ConcurrentDictionary<uint, int?> _equipmentRarities = new();

    private void InitEquipmentBookTables()
    {
        _equipmentBook = new(LoadEquipmentBookTables);
    }

    public LocalItemTemplate? PrepareStackableTemplate(uint templateId)
    {
        if (templateId == 0 || _templates is null) return null;
        if (_templates.Get(templateId) is { } existing) return existing;
        try
        {
            _templates.Prepare([templateId]);
            return _templates.Get(templateId);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    public Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId)
        => _equipmentBook.Value.SeonUpgrades.GetValueOrDefault(sourceTemplateId);

    public Client110SeonUpgradeRule? FindSeonDowngrade(uint seonTemplateId)
        => _equipmentBook.Value.SeonDowngrades.GetValueOrDefault(seonTemplateId);

    public Client110FusionUpgradeRule? FindFusionUpgrade(uint sourceFusionId)
        => _equipmentBook.Value.FusionUpgrades.GetValueOrDefault(sourceFusionId);

    public Client110FusionExchangeRule? FindFusionExchange(uint exchangeType)
        => _equipmentBook.Value.FusionExchanges.GetValueOrDefault(exchangeType);

    public Client110FusionRecipe? FindFusionRecipe(uint donorTemplateId)
        => _equipmentBook.Value.FusionRecipes.GetValueOrDefault(donorTemplateId);

    public bool IsFusionSource(uint templateId)
        => _equipmentBook.Value.FusionSources.Contains(templateId);

    public Client110CarvingRule? GetCarvingRule()
        => _equipmentBook.Value.CarvingRule;

    public Client110BakalWeaponRules? GetBakalWeaponRules()
        => _equipmentBook.Value.BakalWeaponRules;

    public (byte Option0, byte Option1)? GetBakalWeaponDefaultOptions(uint templateId)
    {
        if (templateId == 0) return null;
        var bakal = _equipmentBook.Value.BakalWeaponRules;
        if (bakal is null || !bakal.OutputWeapons.Contains(templateId)) return null;
        return _bakalDefaultOptions.GetOrAdd(templateId, id =>
        {
            if (_resources is null || _resources.TryResolve("equipment", id) is not { } path)
                return ((byte)1, (byte)2);
            try
            {
                string text = _resources.Text(path);
                byte opt0 = 1, opt1 = 2;
                foreach (Match m in Regex.Matches(text, @"\[fix custom ability\]\s*(\d+)\s+(\d+)", RegexOptions.IgnoreCase))
                {
                    if (int.TryParse(m.Groups[1].Value, out int slot) && byte.TryParse(m.Groups[2].Value, out byte optId))
                    {
                        if (slot == 0 && optId > 0) opt0 = optId;
                        else if (slot == 1 && optId > 0) opt1 = optId;
                    }
                }
                return (opt0, opt1);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return ((byte)1, (byte)2);
            }
        });
    }

    public int? InspectEquipmentRarity(uint templateId)
    {
        if (templateId == 0 || _resources is null) return null;
        return _equipmentRarities.GetOrAdd(templateId, id =>
        {
            if (_resources.TryResolve("equipment", id) is not { } path) return null;
            try
            {
                string raw = CommerceResourceTexts.Section(_resources.Text(path), "rarity").Trim();
                return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : null;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return null;
            }
        });
    }

    private EquipmentBookTables LoadEquipmentBookTables()
    {
        if (_resources is null)
        {
            return new(
                ImmutableDictionary<uint, Client110SeonUpgradeRule>.Empty,
                ImmutableDictionary<uint, Client110SeonUpgradeRule>.Empty,
                ImmutableDictionary<uint, Client110FusionUpgradeRule>.Empty,
                ImmutableDictionary<uint, Client110FusionExchangeRule>.Empty,
                ImmutableHashSet<uint>.Empty,
                ImmutableDictionary<uint, uint>.Empty,
                ImmutableDictionary<uint, Client110FusionRecipe>.Empty,
                ImmutableHashSet<uint>.Empty,
                null,
                null);
        }

        var seonUpgrades = ImmutableDictionary<uint, Client110SeonUpgradeRule>.Empty;
        var seonDowngrades = ImmutableDictionary<uint, Client110SeonUpgradeRule>.Empty;
        if (_resources.OptionalText("etc/newrandomoption/equipmentupgrade.etc") is { } seonText)
        {
            seonUpgrades = ParseSeonUpgradeRules(seonText);
            var revBuilder = ImmutableDictionary.CreateBuilder<uint, Client110SeonUpgradeRule>();
            foreach (var rule in seonUpgrades.Values)
                revBuilder.TryAdd(rule.TargetTemplateId, rule);
            seonDowngrades = revBuilder.ToImmutable();
        }

        var fusionUpgrades = ImmutableDictionary<uint, Client110FusionUpgradeRule>.Empty;
        if (_resources.OptionalText("etc/110lvability/amalgamationupgrade.cos") is { } fuText)
            fusionUpgrades = ParseFusionUpgradeRules(fuText);

        var fusionRecipes = ImmutableDictionary<uint, Client110FusionRecipe>.Empty;
        var fusionSources = ImmutableHashSet<uint>.Empty;
        Client110CarvingRule? carvingRule = null;
        if (_resources.OptionalText("etc/equipmentupgradesystem.etc") is { } eqSysText)
        {
            string? mistText = _resources.OptionalText("etc/newrandomoption/mistgearupgrade.etc");
            (fusionRecipes, fusionSources, carvingRule) = ParseEquipmentUpgradeSystem(eqSysText, mistText);
        }

        var fusionExchanges = ImmutableDictionary<uint, Client110FusionExchangeRule>.Empty;
        var mistGearMaterials = ImmutableHashSet<uint>.Empty;
        var mistGearTicketTargets = ImmutableDictionary<uint, uint>.Empty;
        if (_resources.OptionalText("etc/epicitemexchange.etc") is { } exText)
        {
            mistGearMaterials = ParseMistGearBasicMaterials(exText);
            mistGearTicketTargets = ParseMistGearTicketTargets(exText);
            if (_resources.OptionalText("etc/equipmentgrouping.etc") is { } grpText)
            {
                var group6Armors = fusionRecipes.Values.Where(r => r.Group == 6).Select(r => r.DonorTemplateId);
                fusionExchanges = ParseFusionExchangeRules(exText, grpText, group6Armors);
            }
        }

        Client110BakalWeaponRules? bakalRules = null;
        if (_resources.OptionalText("etc/customability/bakalsraid/bakalsraidweapon.cos") is { } bakalText)
        {
            string? normalLst = _resources.OptionalText("etc/customability/bakalsraid/bakalsraidweapon.lst");
            string? upgradeLst = _resources.OptionalText("etc/customability/bakalsraid/bakalsraidweaponupgrade.lst");
            bakalRules = ParseBakalWeaponRules(bakalText, normalLst, upgradeLst);
        }

        return new(seonUpgrades, seonDowngrades, fusionUpgrades, fusionExchanges, mistGearMaterials,
            mistGearTicketTargets, fusionRecipes, fusionSources, carvingRule, bakalRules);
    }

    // ======================== 1. 105→110 仙界装备升神 ========================

    public static ImmutableDictionary<uint, Client110SeonUpgradeRule> ParseSeonUpgradeRules(string text)
    {
        var result = ImmutableDictionary.CreateBuilder<uint, Client110SeonUpgradeRule>();
        string normalized = text.Replace("\r", "");
        foreach (Match group in Regex.Matches(normalized, @"(?ims)\[equipment upgrade group\](.*?)\[/equipment upgrade group\]"))
        {
            string block = group.Groups[1].Value;
            ulong reqExp = 2_808_798UL;
            var expMatch = Regex.Match(block, @"(?im)\[required option exp\]\s*(\d+)");
            if (expMatch.Success && ulong.TryParse(expMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsedExp))
                reqExp = parsedExp;

            var (gold, mats) = ParseGoldAndMaterials(ExtractBlock(block, "required item"));
            uint[] pairs = ParseUInts(ExtractBlock(block, "upgrade list"));
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                uint src = pairs[i], dst = pairs[i + 1];
                if (src != 0 && dst != 0 && src != dst)
                    result[src] = new Client110SeonUpgradeRule(src, dst, reqExp, gold, mats);
            }
        }
        return result.ToImmutable();
    }

    // ======================== 2. 105→110 融合升级（贴膜升神） ========================

    public static ImmutableDictionary<uint, Client110FusionUpgradeRule> ParseFusionUpgradeRules(string text)
    {
        var result = ImmutableDictionary.CreateBuilder<uint, Client110FusionUpgradeRule>();
        string normalized = text.Replace("\r", "");
        foreach (Match grp in Regex.Matches(normalized, @"(?ims)\[amalgamation upgrade group\](.*?)\[/amalgamation upgrade group\]"))
        {
            string block = grp.Groups[1].Value;
            int groupId = 0;
            var gidMatch = Regex.Match(block, @"(?im)\[group\]\s*(\d+)");
            if (gidMatch.Success) int.TryParse(gidMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out groupId);

            var (gold, mats) = ParseGoldAndMaterials(ExtractBlock(block, "required item"));
            uint[] pairs = ParseUInts(ExtractBlock(block, "upgrade index"));
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                uint src = pairs[i], dst = pairs[i + 1];
                if (src != 0 && dst != 0 && src != dst)
                    result[src] = new Client110FusionUpgradeRule(groupId, src, dst, gold, mats);
            }
        }
        return result.ToImmutable();
    }

    // ======================== 3. 110 融合装备同系列变换 ========================

    public static ImmutableDictionary<uint, Client110FusionExchangeRule> ParseFusionExchangeRules(
        string epicExchangeText,
        string equipmentGroupingText,
        IEnumerable<uint>? extraGroup7ArmorIds = null)
    {
        var pools = new Dictionary<uint, HashSet<uint>>();
        string grpNorm = equipmentGroupingText.Replace("\r", "");
        foreach (Match m in Regex.Matches(grpNorm, @"(?ims)\[ability group\](.*?)\[/ability group\]"))
        {
            string blk = m.Groups[1].Value;
            var idxMatch = Regex.Match(blk, @"(?im)\[index\]\s*(\d+)");
            if (!idxMatch.Success || !uint.TryParse(idxMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint idx))
                continue;
            uint[] ids = ParseUInts(ExtractBlock(blk, "list"));
            if (ids.Length == 0) continue;
            if (!pools.TryGetValue(idx, out var set)) pools[idx] = set = [];
            foreach (uint id in ids)
                if (id != 0) set.Add(id);
        }

        // 巴卡尔防具贴膜变换(group 7)在 equipmentgrouping.etc 仅列 25 件基准材质，补齐全部 125 件 5 材质贴膜。
        if (extraGroup7ArmorIds is not null && pools.TryGetValue(7u, out var grp7Pool))
        {
            foreach (uint id in extraGroup7ArmorIds)
                if (id != 0) grp7Pool.Add(id);
        }

        var result = ImmutableDictionary.CreateBuilder<uint, Client110FusionExchangeRule>();
        string exNorm = epicExchangeText.Replace("\r", "");
        string regularBlock = ExtractBlock(exNorm, "regular exchange");
        if (string.IsNullOrWhiteSpace(regularBlock)) regularBlock = exNorm;

        foreach (Match m in Regex.Matches(regularBlock, @"(?ims)\[ability group\]\s*(\d+)(.*?)\[/ability group\]"))
        {
            if (!uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint groupId))
                continue;
            // 排除星辰百变变换组 (10/11/13/14)——它们由既有 PlanMistGearExchange 处理
            if (groupId is 10 or 11 or 13 or 14) continue;
            if (!pools.TryGetValue(groupId, out var pool) || pool.Count == 0) continue;

            string blk = m.Groups[2].Value;
            var (itemGold, mats) = ParseGoldAndMaterials(ExtractBlock(blk, "required item"));
            long defaultGold = 0;
            var goldMatch = Regex.Match(blk, @"(?im)\[require default gold\]\s*(\d+)");
            if (goldMatch.Success)
                long.TryParse(goldMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out defaultGold);
            string features = ExtractBlock(blk, "exchanged item feature");
            bool banTransport = features.Contains("ban transport stone", StringComparison.OrdinalIgnoreCase);

            result[groupId] = new Client110FusionExchangeRule(
                groupId,
                pool.ToImmutableHashSet(),
                Math.Max(itemGold, defaultGold),
                mats,
                banTransport);
        }

        return result.ToImmutable();
    }

    internal static ImmutableDictionary<uint, uint> ParseMistGearTicketTargets(string epicExchangeText)
    {
        // 成对读取券号和装备号。缺项、非数字或重复映射不可跳过，以免后续券号错位。
        var fields = ExtractBlock(epicExchangeText, "ticket exchange")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length % 2 != 0)
            return ImmutableDictionary<uint, uint>.Empty;
        var result = ImmutableDictionary.CreateBuilder<uint, uint>();
        for (int i = 0; i < fields.Length; i += 2)
        {
            if (!uint.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out uint ticket)
                || !uint.TryParse(fields[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out uint target)
                || ticket == 0 || target == 0 || !result.TryAdd(ticket, target))
                return ImmutableDictionary<uint, uint>.Empty;
        }
        return result.ToImmutable();
    }

    public static ImmutableHashSet<uint> ParseMistGearBasicMaterials(string epicExchangeText)
    {
        var builder = ImmutableHashSet.CreateBuilder<uint>();
        string exNorm = epicExchangeText.Replace("\r", "");
        string regularBlock = ExtractBlock(exNorm, "regular exchange");
        if (string.IsNullOrWhiteSpace(regularBlock)) regularBlock = exNorm;

        foreach (Match m in Regex.Matches(regularBlock, @"(?ims)\[ability group\]\s*(\d+)(.*?)\[/ability group\]"))
        {
            if (!uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint groupId))
                continue;
            if (groupId is not (10 or 11 or 13 or 14))
                continue;
            string blk = m.Groups[2].Value;
            foreach (Match basic in Regex.Matches(blk, @"(?im)\[available basic item\]\s*(\d+)"))
            {
                if (uint.TryParse(basic.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0)
                    builder.Add(id);
            }
        }
        return builder.ToImmutable();
    }

    // ======================== 4. 110 融合 / 分离 + 装备铭刻 ========================

    public static (
        ImmutableDictionary<uint, Client110FusionRecipe> Recipes,
        ImmutableHashSet<uint> Sources,
        Client110CarvingRule? Carving) ParseEquipmentUpgradeSystem(string text, string? mistGearUpgradeText = null)
    {
        string normalized = text.Replace("\r", "");

        // 4a) 解析 [equip carving]
        Client110CarvingRule? carving = null;
        string carvingBlock = ExtractBlock(normalized, "equip carving");
        if (!string.IsNullOrWhiteSpace(carvingBlock))
        {
            var (gold, mats) = ParseGoldAndMaterials(ExtractBlock(carvingBlock, "material"));
            uint[] lvlNums = ParseUInts(ExtractBlock(carvingBlock, "level range"));
            uint[] srcRar = ParseUInts(ExtractBlock(carvingBlock, "material rarity list"));
            uint[] dstRar = ParseUInts(ExtractBlock(carvingBlock, "result rarity list"));
            var pairs = ImmutableArray.CreateBuilder<(int, int, int, int)>();
            for (int i = 0; i + 3 < lvlNums.Length; i += 4)
                pairs.Add(((int)lvlNums[i], (int)lvlNums[i + 1], (int)lvlNums[i + 2], (int)lvlNums[i + 3]));
            uint matId = mats.Length > 0 ? mats[0].MaterialId : 0;
            uint matCount = mats.Length > 0 ? mats[0].Count : 0;
            if (pairs.Count > 0 && srcRar.Length > 0 && dstRar.Length > 0)
            {
                carving = new Client110CarvingRule(
                    gold, matId, matCount,
                    pairs.ToImmutable(),
                    srcRar.Select(x => (int)x).ToImmutableHashSet(),
                    dstRar.Select(x => (int)x).ToImmutableHashSet());
            }
        }

        // 4b) 解析 [amalgamation group]
        var groupTemplates = new Dictionary<byte, Client110FusionRecipe>();
        foreach (Match gm in Regex.Matches(normalized, @"(?ims)\[amalgamation group\](.*?)\[/amalgamation group\]"))
        {
            string blk = gm.Groups[1].Value;
            var idxMatch = Regex.Match(blk, @"(?im)\[index\]\s*(\d+)");
            if (!idxMatch.Success || !byte.TryParse(idxMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out byte grpIdx))
                continue;

            // 解析替换材料表: [replace need item] baseId \n [list] rep1 rep2 [/list]
            var replaceMap = new Dictionary<uint, ImmutableArray<uint>>();
            string repListBlk = ExtractBlock(blk, "replace need item list");
            if (!string.IsNullOrWhiteSpace(repListBlk))
            {
                foreach (Match rm in Regex.Matches(repListBlk, @"(?ims)\[replace need item\]\s*(\d+)\s*\[list\](.*?)\[/list\]"))
                {
                    if (uint.TryParse(rm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint baseId))
                    {
                        uint[] reps = ParseUInts(rm.Groups[2].Value);
                        if (baseId != 0 && reps.Length > 0)
                            replaceMap[baseId] = reps.Where(x => x != 0).Distinct().ToImmutableArray();
                    }
                }
            }

            var (gold, rawMats) = ParseGoldAndMaterials(ExtractBlock(blk, "need item"), replaceMap);

            uint[] rarities = ParseUInts(ExtractBlock(blk, "designate item rarity"));
            uint[] levels = ParseUInts(ExtractBlock(blk, "designate item level"));
            int minLv = levels.Length >= 2 ? (int)levels[0] : 105;
            int maxLv = levels.Length >= 2 ? (int)levels[1] : 110;
            string equipTypes = ExtractBlock(blk, "designate item equip type");
            bool isWeapon = equipTypes.Contains("[weapon]", StringComparison.OrdinalIgnoreCase);
            bool ignoreTexture = blk.Contains("[equipment texture ignore]", StringComparison.OrdinalIgnoreCase);
            bool isMistGear = grpIdx == 19 || blk.Contains("[using is reward epic]", StringComparison.OrdinalIgnoreCase);

            uint divReturnId = 0;
            var divMatch = Regex.Match(blk, @"(?im)\[division reward item\]\s*(\d+)");
            if (divMatch.Success)
                uint.TryParse(divMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out divReturnId);

            // Group 19 融合/分离额外兼容 mistgearupgrade.etc（250,000 金币 + 10344903）
            if (isMistGear && !string.IsNullOrWhiteSpace(mistGearUpgradeText))
            {
                string mistNorm = mistGearUpgradeText.Replace("\r", "");
                var mistGoldMatch = Regex.Match(mistNorm, @"(?im)\[required material\]\s*0\s+(\d+)");
                if (gold == 0 && mistGoldMatch.Success && long.TryParse(mistGoldMatch.Groups[1].Value, out long mg))
                    gold = mg;
                var mistItemMatch = Regex.Match(mistNorm, @"(?im)\[required item\]\s*(\d+)");
                if (divReturnId == 0 && mistItemMatch.Success && uint.TryParse(mistItemMatch.Groups[1].Value, out uint mi))
                    divReturnId = mi;
            }

            groupTemplates[grpIdx] = new Client110FusionRecipe(
                grpIdx,
                DonorTemplateId: 0,
                minLv, maxLv,
                rarities.Length > 0 ? rarities.Select(x => (int)x).ToImmutableHashSet() : [4, 6],
                ignoreTexture,
                isWeapon,
                isMistGear,
                gold,
                rawMats,
                // 普通贴膜分离免费。[need item] 和 [refusion need item] 属于融合与再融合。
                // 星辰提炼共用 C1739，保留其独立费用和部件返还。
                isMistGear ? gold : 0,
                isMistGear ? rawMats : [],
                divReturnId);
        }

        // 4c) 解析 [amalgamation item list] -> 绑定所有源道具/贴膜到组
        var recipes = ImmutableDictionary.CreateBuilder<uint, Client110FusionRecipe>();
        var sources = ImmutableHashSet.CreateBuilder<uint>();
        uint[] regPairs = ParseUInts(ExtractBlock(normalized, "amalgamation item list"));
        for (int i = 0; i + 1 < regPairs.Length; i += 2)
        {
            uint donorId = regPairs[i];
            byte grp = (byte)regPairs[i + 1];
            if (donorId == 0) continue;
            sources.Add(donorId);
            if (groupTemplates.TryGetValue(grp, out var tpl))
                recipes[donorId] = tpl with { DonorTemplateId = donorId };
        }

        return (recipes.ToImmutable(), sources.ToImmutable(), carving);
    }

    // ======================== 5. 巴卡尔融合武器全系统 ========================

    public static Client110BakalWeaponRules ParseBakalWeaponRules(
        string cosText,
        string? normalListText = null,
        string? upgradeListText = null)
    {
        string normalized = cosText.Replace("\r", "");

        var slot0 = ImmutableHashSet.CreateBuilder<uint>();
        var slot1 = ImmutableHashSet.CreateBuilder<uint>();
        var slot2 = ImmutableHashSet.CreateBuilder<uint>();
        var outputByKey = ImmutableDictionary.CreateBuilder<int, uint>();
        var outputList = ImmutableArray.CreateBuilder<uint>();
        var craftMats = ImmutableArray<Client110MaterialRequirement>.Empty;

        string converterBlk = ExtractBlock(normalized, "epic item converter table");
        if (!string.IsNullOrWhiteSpace(converterBlk))
        {
            uint[] slotPairs = ParseUInts(ExtractBlock(converterBlk, "slot list"));
            for (int i = 0; i + 1 < slotPairs.Length; i += 2)
            {
                uint slotIdx = slotPairs[i], weaponId = slotPairs[i + 1];
                if (weaponId == 0) continue;
                switch (slotIdx)
                {
                    case 0: slot0.Add(weaponId); break;
                    case 1: slot1.Add(weaponId); break;
                    case 2: slot2.Add(weaponId); break;
                }
            }
            (_, craftMats) = ParseGoldAndMaterials(ExtractBlock(converterBlk, "material"));
            uint[] outPairs = ParseUInts(ExtractBlock(converterBlk, "output"));
            for (int i = 0; i + 1 < outPairs.Length; i += 2)
            {
                int key = (int)outPairs[i];
                uint weaponId = outPairs[i + 1];
                if (weaponId != 0)
                {
                    outputByKey[key] = weaponId;
                    outputList.Add(weaponId);
                }
            }
        }

        string changeBlk = ExtractBlock(normalized, "change option ability");
        var (_, changeMats) = ParseGoldAndMaterials(ExtractBlock(changeBlk, "material"));

        var conflictMap = ImmutableDictionary.CreateBuilder<byte, byte>();
        uint[] matchPairs = ParseUInts(ExtractBlock(normalized, "upgrade matching option"));
        for (int i = 0; i + 1 < matchPairs.Length; i += 2)
        {
            if (matchPairs[i] is >= 1 and <= 255 && matchPairs[i + 1] is >= 1 and <= 255)
                conflictMap[(byte)matchPairs[i]] = (byte)matchPairs[i + 1];
        }

        var openCubes = ParseInlineUInts(normalized, "upgrade option open cube index").ToImmutableHashSet();
        var rerollCubes = ParseInlineUInts(normalized, "upgrade option cube index").ToImmutableHashSet();
        uint[] defOpts = ParseInlineUInts(normalized, "upgrade option default index");
        byte defaultUpgradeOpt = defOpts.Length > 0 && defOpts[0] <= 255 ? (byte)defOpts[0] : (byte)181;

        var normalPool = ParseOptionListKeys(normalListText, defaultMin: 1, defaultMax: 80);
        var upgradePool = ParseOptionListKeys(upgradeListText, defaultMin: 101, defaultMax: 181);

        return new Client110BakalWeaponRules(
            slot0.ToImmutable(),
            slot1.ToImmutable(),
            slot2.ToImmutable(),
            outputByKey.ToImmutable(),
            outputList.ToImmutable(),
            craftMats,
            changeMats,
            normalPool,
            upgradePool,
            conflictMap.ToImmutable(),
            openCubes.IsEmpty ? [10343706u] : openCubes,
            rerollCubes.IsEmpty ? [10340761u, 10340903u, 10340904u] : rerollCubes,
            defaultUpgradeOpt);
    }

    // ======================== 轻量解析辅助 ========================

    private static string ExtractBlock(string text, string tagName)
    {
        var m = Regex.Match(text, @"(?ims)\[" + Regex.Escape(tagName) + @"\](.*?)\[/" + Regex.Escape(tagName) + @"\]");
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    private static uint[] ParseUInts(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var list = new List<uint>();
        foreach (string token in raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint v))
                list.Add(v);
        }
        return list.ToArray();
    }

    private static uint[] ParseInlineUInts(string text, string tagName)
    {
        var m = Regex.Match(text, @"(?im)\[" + Regex.Escape(tagName) + @"\][ \t]*([^\r\n\[]+)");
        return m.Success ? ParseUInts(m.Groups[1].Value) : [];
    }

    private static (long Gold, ImmutableArray<Client110MaterialRequirement> Materials) ParseGoldAndMaterials(
        string raw,
        Dictionary<uint, ImmutableArray<uint>>? replaceMap = null)
    {
        uint[] nums = ParseUInts(raw);
        long gold = 0;
        var mats = ImmutableArray.CreateBuilder<Client110MaterialRequirement>();
        for (int i = 0; i + 1 < nums.Length; i += 2)
        {
            uint id = nums[i], count = nums[i + 1];
            if (count == 0) continue;
            if (id == 0) gold += count;
            else
            {
                ImmutableArray<uint> reps = replaceMap is not null && replaceMap.TryGetValue(id, out var found)
                    ? found
                    : ImmutableArray<uint>.Empty;
                mats.Add(new Client110MaterialRequirement(id, count, reps));
            }
        }
        return (gold, mats.ToImmutable());
    }

    private static ImmutableArray<byte> ParseOptionListKeys(string? lstText, byte defaultMin, byte defaultMax)
    {
        if (!string.IsNullOrWhiteSpace(lstText))
        {
            var keys = new SortedSet<byte>();
            // 110CN PVF .lst 解码后可能将多个 "id `path`" 铺在同一行，不可用行首锚 ^
            foreach (Match m in Regex.Matches(lstText, @"(?<![0-9A-Za-z_])(\d+)\s+`[^`]+`"))
            {
                if (byte.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out byte k) && k > 0)
                    keys.Add(k);
            }
            if (keys.Count > 0) return keys.ToImmutableArray();
        }
        var fallback = ImmutableArray.CreateBuilder<byte>(defaultMax - defaultMin + 1);
        for (int i = defaultMin; i <= defaultMax; i++) fallback.Add((byte)i);
        return fallback.ToImmutable();
    }
}
