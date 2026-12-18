using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Full 110CN Skin Storage PVF catalog:
/// - list/skin.lst (all 888 .skn definitions across party frame / skill cutscene / damage font /
///   instant emoticon / weapon skin / spray)
/// - etc/skillcutscenejobtable.etc (cross-job skill cutscene group mapping)
/// - etc/emotionexpressiondata.etc (built-in &amp; unlockable emotions for C507 Action=264 / C254)
/// - skin/weaponskincontainer.etc &amp; etc/weaponskiniteminfo.dat (weapon skin crafting C1591)
/// - lazy-parsed &amp; cached [add skin storage] (801 items) and [use emotion expression] (9 items)
/// </summary>
public sealed class Client110SkinStorageCatalog : IClient110SkinStorageCatalog
{
    private readonly CommerceResourceTexts? _resources;
    private readonly LocalPvfItemTemplates? _items;
    private readonly object _gate = new();

    private ImmutableDictionary<uint, Client110SkinTemplate> _skins = ImmutableDictionary<uint, Client110SkinTemplate>.Empty;
    private ImmutableDictionary<uint, uint> _cutInSkinToGroup = ImmutableDictionary<uint, uint>.Empty;
    private ImmutableDictionary<(uint GroupId, byte Job), uint> _cutInGroupJobToSkin = ImmutableDictionary<(uint, byte), uint>.Empty;
    private ImmutableDictionary<uint, Client110WeaponSkinRecipe> _weaponRecipes = ImmutableDictionary<uint, Client110WeaponSkinRecipe>.Empty;
    private ImmutableHashSet<uint> _weaponSkinCandidates = ImmutableHashSet<uint>.Empty;
    private ImmutableDictionary<ushort, bool> _emotionsRequiresUnlock = ImmutableDictionary<ushort, bool>.Empty;
    private ImmutableDictionary<uint, Client110SkinVoucherDefinition?> _voucherCache = ImmutableDictionary<uint, Client110SkinVoucherDefinition?>.Empty;
    private bool _prepared;

    public Client110SkinStorageCatalog(PvfResourceProvider provider, LocalPvfItemTemplates? itemTemplates = null)
    {
        _resources = new CommerceResourceTexts(provider);
        _items = itemTemplates ?? new LocalPvfItemTemplates(provider);
    }

    private Client110SkinStorageCatalog() { }

    public int SkinCount => _skins.Count;
    public int CutInGroupMappingCount => _cutInSkinToGroup.Count;
    public int WeaponRecipeCount => _weaponRecipes.Count;
    public int WeaponCandidateCount => _weaponSkinCandidates.Count;
    public int EmotionCount => _emotionsRequiresUnlock.Count;

    public static Client110SkinStorageCatalog Synthetic(
        IEnumerable<Client110SkinTemplate> skins,
        IEnumerable<Client110SkinVoucherDefinition> vouchers,
        IEnumerable<Client110WeaponSkinRecipe>? weaponRecipes = null,
        IEnumerable<uint>? weaponCandidates = null,
        IReadOnlyDictionary<ushort, bool>? emotions = null,
        string? cutInJobTableText = null)
    {
        var catalog = new Client110SkinStorageCatalog
        {
            _skins = skins.ToImmutableDictionary(s => s.SkinId),
            _voucherCache = vouchers.ToImmutableDictionary(v => v.Template.TemplateId, v => (Client110SkinVoucherDefinition?)v),
            _weaponRecipes = (weaponRecipes ?? []).ToImmutableDictionary(r => r.MakeMode),
            _weaponSkinCandidates = (weaponCandidates ?? []).ToImmutableHashSet(),
            _emotionsRequiresUnlock = emotions is null
                ? DefaultFallbackEmotions()
                : emotions.ToImmutableDictionary(),
            _prepared = true
        };
        if (!string.IsNullOrWhiteSpace(cutInJobTableText))
            (catalog._cutInSkinToGroup, catalog._cutInGroupJobToSkin) = ParseCutInJobTable(cutInJobTableText);
        return catalog;
    }

    public int Prepare()
    {
        if (_resources is null) return _skins.Count;
        lock (_gate)
        {
            if (_prepared) return _skins.Count;

            var skinBuilder = ImmutableDictionary.CreateBuilder<uint, Client110SkinTemplate>();
            IReadOnlyDictionary<long, string> index;
            try
            {
                index = _resources.Index("skin");
            }
            catch (IOException)
            {
                index = ImmutableDictionary<long, string>.Empty;
            }

            foreach (var (rawId, relPath) in index)
            {
                if (rawId <= 0 || rawId > int.MaxValue) continue;
                uint skinId = (uint)rawId;
                try
                {
                    string text = _resources.Text(relPath);
                    if (TryParseSkinTemplate(skinId, text, out var tpl))
                        skinBuilder[skinId] = tpl;
                }
                catch (InvalidDataException) { }
                catch (IOException) { }
            }
            _skins = skinBuilder.ToImmutable();

            if (_resources.OptionalText("etc/skillcutscenejobtable.etc") is { } cutInText)
                (_cutInSkinToGroup, _cutInGroupJobToSkin) = ParseCutInJobTable(cutInText);

            if (_resources.OptionalText("skin/weaponskincontainer.etc") is { } recipeText)
                _weaponRecipes = ParseWeaponSkinRecipes(recipeText);

            if (_resources.OptionalText("etc/weaponskiniteminfo.dat") is { } weaponInfoText)
                _weaponSkinCandidates = ParseWeaponSkinCandidates(weaponInfoText);

            if (_resources.OptionalText("etc/emotionexpressiondata.etc") is { } emotionText)
                _emotionsRequiresUnlock = ParseEmotionExpressionData(emotionText);
            else
                _emotionsRequiresUnlock = DefaultFallbackEmotions();

            _prepared = true;
            return _skins.Count;
        }
    }

    public Client110SkinTemplate? GetSkin(uint skinId)
    {
        EnsurePrepared();
        return _skins.GetValueOrDefault(skinId);
    }

    public uint ToCutInGroupId(uint skinId)
    {
        EnsurePrepared();
        return _cutInSkinToGroup.TryGetValue(skinId, out uint groupId) ? groupId : skinId;
    }

    public uint ResolveCutInForJob(byte job, uint skinOrGroupId)
    {
        EnsurePrepared();
        uint groupId = ToCutInGroupId(skinOrGroupId);
        if (_cutInGroupJobToSkin.TryGetValue((groupId, job), out uint mapped))
            return mapped;
        return skinOrGroupId;
    }

    public Client110WeaponSkinRecipe? GetWeaponSkinRecipe(uint makeMode)
    {
        EnsurePrepared();
        return _weaponRecipes.GetValueOrDefault(makeMode);
    }

    public bool IsWeaponSkinCandidate(uint equipmentTemplateId)
    {
        EnsurePrepared();
        // If etc/weaponskiniteminfo.dat is loaded, check membership; if empty (synthetic/minimal PVF), allow any equipment weapon.
        return _weaponSkinCandidates.IsEmpty || _weaponSkinCandidates.Contains(equipmentTemplateId);
    }

    public bool CanJobUseWeaponSkin(byte characterJob, uint equipmentTemplateId)
    {
        if (_items is null || equipmentTemplateId == 0)
            return true;
        // Conversion can consume the last physical copy, leaving the skin outside startup item preparation.
        // Check the PVF allowlist before Get, which can otherwise lazy-load unrelated stackables.
        if (!_items.PreparedTemplateIds.Contains(equipmentTemplateId))
        {
            EnsurePrepared();
            if (!_weaponSkinCandidates.Contains(equipmentTemplateId)
                || _resources?.TryResolve("equipment", equipmentTemplateId) is null)
                return false;
            _items.Prepare([equipmentTemplateId]);
        }
        var template = _items.Get(equipmentTemplateId);
        return template is { Kind: LocalItemKind.Weapon } && LocalItemRules.PermitsJob(template, characterJob);
    }

    public bool IsKnownEmotion(ushort emotionId, out bool requiresUnlock)
    {
        EnsurePrepared();
        return _emotionsRequiresUnlock.TryGetValue(emotionId, out requiresUnlock);
    }

    public Client110SkinVoucherDefinition? GetVoucher(uint itemTemplateId)
    {
        EnsurePrepared();
        if (_voucherCache.TryGetValue(itemTemplateId, out var cached))
            return cached;
        if (_resources is null)
            return null;

        lock (_gate)
        {
            if (_voucherCache.TryGetValue(itemTemplateId, out cached))
                return cached;

            var parsed = LoadVoucherLocked(itemTemplateId);
            _voucherCache = _voucherCache.SetItem(itemTemplateId, parsed);
            return parsed;
        }
    }

    private void EnsurePrepared()
    {
        if (!_prepared && _resources is not null)
            Prepare();
    }

    private Client110SkinVoucherDefinition? LoadVoucherLocked(uint itemTemplateId)
    {
        if (_resources is null) return null;
        string? path;
        try
        {
            path = _resources.TryResolve("stackable", itemTemplateId);
        }
        catch (IOException)
        {
            return null;
        }
        if (path is null) return null;

        try
        {
            string text = _resources.Text(path);
            string hash = _resources.Hash(path);
            return ParseVoucher(itemTemplateId, text, hash);
        }
        catch (InvalidDataException) { return null; }
        catch (IOException) { return null; }
    }

    public Client110SkinVoucherDefinition? ParseVoucher(uint itemTemplateId, string text, string hash)
    {
        var script = new GiftResourceScript(text);
        string actionSection = script.Section("action type").Trim();
        if (actionSection.Length == 0)
            return null;

        string stackableType = script.Section("stackable type").Trim();
        if (!stackableType.StartsWith("`[waste]`", StringComparison.Ordinal))
            return null;

        // 1. [add skin storage] <skinId1> [<skinId2> ...]
        if (actionSection.StartsWith("`[add skin storage]`", StringComparison.Ordinal))
        {
            var idMatches = Regex.Matches(actionSection["`[add skin storage]`".Length..], @"\d+", RegexOptions.CultureInvariant);
            if (idMatches.Count == 0)
                return null;

            var skinIds = ImmutableArray.CreateBuilder<uint>(idMatches.Count);
            byte? skinType = null;
            foreach (Match m in idMatches)
            {
                if (!uint.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint skinId)
                    || skinId == 0 || skinId > int.MaxValue)
                    return null;
                var tpl = GetSkin(skinId);
                if (tpl is null)
                    return null; // Dangling reference (not in list/skin.lst): reject safely without consuming item.
                if (skinType is null)
                    skinType = tpl.SkinType;
                else if (skinType.Value != tpl.SkinType)
                    return null; // DNF.exe 0x4577100 requires uniform skinType across all IDs in one voucher.
                if (!skinIds.Contains(skinId))
                    skinIds.Add(skinId);
            }
            if (skinType is null || skinIds.Count == 0)
                return null;

            var template = ResolveItemTemplate(itemTemplateId, text, hash);
            if (template is null)
                return null;

            // [action target]: [account] -> account storage; [character] / [trade] / omitted (e.g. 10340783) -> character storage.
            string targetSection = script.Section("action target").Trim();
            bool isAccount = targetSection.Equals("`[account]`", StringComparison.OrdinalIgnoreCase);

            var (expKind, expVal) = ParseExpiration(script.Section("action expiration info"));
            var places = ReadPlaces(script);
            return new Client110SkinVoucherDefinition(
                template,
                skinType.Value,
                skinIds.ToImmutable(),
                isAccount,
                expKind,
                expVal,
                places,
                IsEmotionExpression: false);
        }

        // 2. [use emotion expression] <emotionId>  (C507 Action=264 -> skinType=5 account segment)
        if (actionSection.StartsWith("`[use emotion expression]`", StringComparison.Ordinal))
        {
            var m = Regex.Match(actionSection, @"^`\[use emotion expression\]`\s+(\d+)$", RegexOptions.CultureInvariant);
            if (!m.Success || !ushort.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort emotionId)
                || emotionId == 0)
                return null;

            var template = ResolveItemTemplate(itemTemplateId, text, hash);
            if (template is null)
                return null;

            string targetSection = script.Section("action target").Trim();
            // 8/9 PVF items specify [account]; the 9th (10319247) omits [action target] and also targets account emotion storage.
            bool isAccount = targetSection.Length == 0 || targetSection.Equals("`[account]`", StringComparison.OrdinalIgnoreCase);
            var (expKind, expVal) = ParseExpiration(script.Section("action expiration info"));
            var places = ReadPlaces(script);
            return new Client110SkinVoucherDefinition(
                template,
                Client110SkinStorageRules.TypeEmotionExpression,
                [emotionId],
                isAccount,
                expKind,
                expVal,
                places,
                IsEmotionExpression: true);
        }

        return null;
    }

    private LocalItemTemplate? ResolveItemTemplate(uint itemTemplateId, string text, string hash)
    {
        if (_items?.Get(itemTemplateId) is { } existing
            && existing.Kind == LocalItemKind.Stackable
            && existing.FirstBagSlot == 65
            && existing.LastBagSlot == 120)
        {
            return existing;
        }

        byte minLevel = 1;
        if (int.TryParse(CommerceResourceTexts.Section(text, "minimum level").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int lv)
            && lv is >= 1 and <= 110)
            minLevel = (byte)lv;

        uint stackLimit = 1;
        if (uint.TryParse(CommerceResourceTexts.Section(text, "stack limit").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint sl)
            && sl is >= 1 and <= 1_000_000)
            stackLimit = sl;

        ushort usableJobs = ParseUsableJobsMask(text);
        return new LocalItemTemplate(itemTemplateId, LocalItemKind.Stackable, 65, 120, usableJobs, stackLimit, 0, minLevel, ushort.MaxValue, hash)
        {
            PvfGiftItem = true
        };
    }

    public static bool TryParseSkinTemplate(uint skinId, string text, out Client110SkinTemplate template)
    {
        template = null!;
        var script = new GiftResourceScript(text);
        string type = script.Section("type").Trim();
        switch (type)
        {
            case "`party frame`":
            {
                string subTypeStr = script.Section("sub type").Trim();
                byte subType = subTypeStr switch
                {
                    "" => Client110SkinStorageRules.PartyFrameSubTypeMain,
                    "`character info BG`" => Client110SkinStorageRules.PartyFrameSubTypeCharInfoBg,
                    "`party request frame`" => Client110SkinStorageRules.PartyFrameSubTypeRequest,
                    "`party list frame`" => Client110SkinStorageRules.PartyFrameSubTypeList,
                    _ => Client110SkinStorageRules.PartyFrameSubTypeMain
                };
                template = new Client110SkinTemplate(skinId, Client110SkinStorageRules.TypePartyFrame, subType);
                return true;
            }
            case "`skill cutscene`":
                template = new Client110SkinTemplate(skinId, Client110SkinStorageRules.TypeSkillCutIn);
                return true;
            case "`damage font`":
                template = new Client110SkinTemplate(skinId, Client110SkinStorageRules.TypeDamageFont);
                return true;
            case "`instant emoticon`":
                template = new Client110SkinTemplate(skinId, Client110SkinStorageRules.TypeEmoticon);
                return true;
            case "`weapon skin`":
                template = new Client110SkinTemplate(skinId, Client110SkinStorageRules.TypeWeaponSkin);
                return true;
            case "`spray`":
                template = new Client110SkinTemplate(skinId, Client110SkinStorageRules.TypeSpray);
                return true;
            default:
                return false;
        }
    }

    public static (Client110SkinExpirationKind Kind, long Value) ParseExpiration(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Equals("`[unlimit]`", StringComparison.OrdinalIgnoreCase))
            return (Client110SkinExpirationKind.Unlimit, 0);

        if (trimmed.Equals("`[fatigue time monthly]`", StringComparison.OrdinalIgnoreCase))
            return (Client110SkinExpirationKind.FatigueTimeMonthly, 0);

        var period = Regex.Match(trimmed, @"^`\[period\]`\s+(\d+)$", RegexOptions.CultureInvariant);
        if (period.Success && long.TryParse(period.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long days))
            return (Client110SkinExpirationKind.PeriodDays, days);

        var date = Regex.Match(trimmed, @"^`\[date\]`\s+`([^`]+)`$", RegexOptions.CultureInvariant);
        if (date.Success && DateTime.TryParseExact(
                date.Groups[1].Value.Trim(),
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var dt))
        {
            var dto = new DateTimeOffset(dt, TimeSpan.FromHours(8));
            return (Client110SkinExpirationKind.FixedDate, dto.ToUnixTimeSeconds());
        }

        return (Client110SkinExpirationKind.Unlimit, 0);
    }

    private static ImmutableArray<string> ReadPlaces(GiftResourceScript script)
    {
        var places = script.Fields
            .Where(f => f.Name.Equals("action usable place", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => Regex.Matches(f.Value, @"`\[([^\]]+)\]`").Select(m => m.Groups[1].Value))
            .Where(p => p is "village" or "seria room" or "dont use assult")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
        return places.IsEmpty ? ["village", "seria room"] : places;
    }

    private static ushort ParseUsableJobsMask(string text)
    {
        string section = CommerceResourceTexts.Block(text, "usable job").Trim();
        if (section.Length == 0 || section.Contains("`[all]`", StringComparison.OrdinalIgnoreCase))
            return ushort.MaxValue;

        ushort mask = 0;
        foreach (Match m in Regex.Matches(section, @"`\[([^\]]+)\]`"))
        {
            int bit = m.Groups[1].Value.ToLowerInvariant() switch
            {
                "swordman" => 0,
                "fighter" => 1,
                "gunner" => 2,
                "mage" => 3,
                "priest" => 4,
                "at gunner" => 5,
                "thief" => 6,
                "at fighter" => 7,
                "at mage" => 8,
                "demonic swordman" => 9,
                "creator mage" => 10,
                "at swordman" => 11,
                "knight" => 12,
                "demonic lancer" => 13,
                "at priest" => 14,
                "gun blader" => 15,
                _ => -1
            };
            if (bit >= 0) mask |= (ushort)(1 << bit);
        }
        return mask == 0 ? ushort.MaxValue : mask;
    }

    public static (ImmutableDictionary<uint, uint> SkinToGroup, ImmutableDictionary<(uint, byte), uint> GroupJobToSkin)
        ParseCutInJobTable(string text)
    {
        var skinToGroup = ImmutableDictionary.CreateBuilder<uint, uint>();
        var groupJobToSkin = ImmutableDictionary.CreateBuilder<(uint, byte), uint>();
        var fields = new GiftResourceScript(text).Fields;

        uint currentGroup = 0;
        foreach (var field in fields)
        {
            if (field.Name.Equals("cut scene group", StringComparison.OrdinalIgnoreCase))
            {
                currentGroup = uint.TryParse(field.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint g) ? g : 0;
            }
            else if (field.Name.Equals("/cut scene group", StringComparison.OrdinalIgnoreCase))
            {
                currentGroup = 0;
            }
            else if (currentGroup != 0 && field.Name.Equals("job", StringComparison.OrdinalIgnoreCase))
            {
                var parts = field.Value.Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2
                    && byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte job)
                    && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int skinId)
                    && skinId > 0)
                {
                    uint uid = (uint)skinId;
                    skinToGroup[uid] = currentGroup;
                    groupJobToSkin[(currentGroup, job)] = uid;
                }
            }
        }

        return (skinToGroup.ToImmutable(), groupJobToSkin.ToImmutable());
    }

    public static ImmutableDictionary<uint, Client110WeaponSkinRecipe> ParseWeaponSkinRecipes(string text)
    {
        var result = ImmutableDictionary.CreateBuilder<uint, Client110WeaponSkinRecipe>();
        var fields = new GiftResourceScript(text).Fields;

        uint mode = 0;
        uint enchantedResult = 0;
        uint materialId = 0;
        uint materialCount = 0;

        foreach (var field in fields)
        {
            if (field.Name.Equals("recipe", StringComparison.OrdinalIgnoreCase))
            {
                mode = uint.TryParse(field.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint m) ? m : 0;
                enchantedResult = 0;
                materialId = 0;
                materialCount = 0;
            }
            else if (mode != 0 && field.Name.Equals("enchanted result", StringComparison.OrdinalIgnoreCase))
            {
                uint.TryParse(field.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out enchantedResult);
            }
            else if (mode != 0 && field.Name.Equals("material", StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(field.Value, @"(\d+)\s+`[^`]*`\s+(\d+)", RegexOptions.CultureInvariant);
                if (m.Success)
                {
                    uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out materialId);
                    uint.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out materialCount);
                }
            }
            else if (mode != 0 && field.Name.Equals("/recipe", StringComparison.OrdinalIgnoreCase))
            {
                if (materialId != 0 && materialCount != 0)
                    result[mode] = new Client110WeaponSkinRecipe(mode, enchantedResult, materialId, materialCount);
                mode = 0;
            }
        }

        return result.ToImmutable();
    }

    public static ImmutableHashSet<uint> ParseWeaponSkinCandidates(string text)
    {
        // Format: <itemId> <level> `<name>` <subTypeId> <flag> ...
        var builder = ImmutableHashSet.CreateBuilder<uint>();
        foreach (Match m in Regex.Matches(text, @"(\d+)\s+\d+\s+`[^`]*`\s+\d+\s+\d+", RegexOptions.CultureInvariant))
        {
            if (uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId) && itemId != 0)
                builder.Add(itemId);
        }
        return builder.ToImmutable();
    }

    public static ImmutableDictionary<ushort, bool> ParseEmotionExpressionData(string text)
    {
        // [EMOTION INFO] entries: <id> <category> <flag> `ani1` `ani2` ... `$END`
        // Category 10 (IDs 40..47) are adventure-collection / voucher-unlocked emotions (requiresUnlock=true);
        // [SPECIAL EMOTION INFO] entries (1000..1002) and categories <10 are built-in/base emotions.
        var builder = ImmutableDictionary.CreateBuilder<ushort, bool>();
        string normal = CommerceResourceTexts.Block(text, "EMOTION INFO");
        if (normal.Length > 0)
        {
            foreach (string chunk in normal.Split("`$END`", StringSplitOptions.RemoveEmptyEntries))
            {
                var m = Regex.Match(chunk.TrimStart(), @"^(\d+)\s+(\d+)\b", RegexOptions.CultureInvariant);
                if (m.Success
                    && ushort.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort id)
                    && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int category))
                {
                    builder[id] = category >= 10;
                }
            }
        }

        string special = CommerceResourceTexts.Block(text, "SPECIAL EMOTION INFO");
        if (special.Length > 0)
        {
            foreach (string chunk in special.Split("`$END`", StringSplitOptions.RemoveEmptyEntries))
            {
                var m = Regex.Match(chunk.TrimStart(), @"^(\d+)\b", RegexOptions.CultureInvariant);
                if (m.Success && ushort.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort id))
                {
                    builder[id] = false;
                }
            }
        }

        return builder.Count > 0 ? builder.ToImmutable() : DefaultFallbackEmotions();
    }

    private static ImmutableDictionary<ushort, bool> DefaultFallbackEmotions()
    {
        var b = ImmutableDictionary.CreateBuilder<ushort, bool>();
        for (ushort i = 0; i <= 39; i++) b[i] = false;
        for (ushort i = 40; i <= 47; i++) b[i] = true;
        b[1000] = false;
        b[1001] = false;
        b[1002] = false;
        return b.ToImmutable();
    }
}
