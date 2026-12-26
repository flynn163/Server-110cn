using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum Client110SkinExpirationKind
{
    Unlimit = 0,
    PeriodDays = 1,
    FixedDate = 2,
    FatigueTimeMonthly = 3
}

public sealed record Client110SkinTemplate(uint SkinId, byte SkinType, byte SubType = 0);

public sealed record Client110SkinVoucherDefinition(
    LocalItemTemplate Template,
    byte SkinType,
    ImmutableArray<uint> SkinIds,
    bool IsAccount,
    Client110SkinExpirationKind ExpirationKind,
    long ExpirationValue,
    ImmutableArray<string> Places,
    bool IsEmotionExpression = false);

public sealed record Client110WeaponSkinRecipe(
    uint MakeMode,
    uint ResultItemId,
    uint MaterialItemId,
    uint MaterialCount);

public interface IClient110SkinStorageCatalog
{
    Client110SkinTemplate? GetSkin(uint skinId);
    Client110SkinVoucherDefinition? GetVoucher(uint itemTemplateId);
    uint ToCutInGroupId(uint skinId);
    uint ResolveCutInForJob(byte job, uint skinOrGroupId);
    Client110WeaponSkinRecipe? GetWeaponSkinRecipe(uint makeMode);
    bool IsWeaponSkinCandidate(uint equipmentTemplateId);
    bool CanJobUseWeaponSkin(byte characterJob, uint equipmentTemplateId) => true;
    bool IsKnownEmotion(ushort emotionId, out bool requiresUnlock);
}

public readonly record struct Client110OwnedSkinEntry(byte SkinType, uint SkinId, long ExpiresAt);

public sealed record Client110EmoticonShortcutEntry(uint SkinId, string KeywordBase64);

public readonly record struct Client110RecentAddedSkinEntry(byte SkinType, uint SkinId);

public sealed record Client110AccountSkinStorageState
{
    public static Client110AccountSkinStorageState Empty { get; } = new();

    public ImmutableArray<Client110OwnedSkinEntry> Owned { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<Client110EmoticonShortcutEntry> EmoticonShortcuts { get; init; } = [];
}

public sealed record Client110CharacterSkinStorageState
{
    public static Client110CharacterSkinStorageState Empty { get; } = new();

    public ImmutableArray<Client110OwnedSkinEntry> Owned { get; init; } = [];
    public uint PartyFrame { get; init; } = Client110SkinStorageRules.DefaultPartyFrame;
    public uint PartyRequestFrame { get; init; } = Client110SkinStorageRules.DefaultRequestFrame;
    public uint CharacterInfoBg { get; init; } = Client110SkinStorageRules.DefaultCharacterInfoBg;
    public uint PartyListFrame { get; init; } = Client110SkinStorageRules.DefaultPartyListFrame;
    public ImmutableArray<uint> SkillCutIns { get; init; } = [Client110SkinStorageRules.DefaultSkillCutIn];
    public uint DamageFont { get; init; } = Client110SkinStorageRules.DefaultDamageFont;
    public ImmutableArray<uint> EmoticonSlots { get; init; } = [0, 0, 0, 0];
    public uint WeaponSkin { get; init; }
    public uint BuffDamageFont { get; init; } = Client110SkinStorageRules.DefaultBuffDamageFont;
    public uint Spray { get; init; } = Client110SkinStorageRules.DefaultSpray;
    public ushort EmotionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<Client110EmoticonShortcutEntry> EmoticonShortcuts { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<Client110RecentAddedSkinEntry> RecentAdded { get; init; } = [];
}

/// <summary>
/// Live session-attached projection of the current character's 110CN skin storage,
/// allowing LocalActorProjection (N2 Mode 0) to read PartyFrame / WeaponSkin with zero DB round-trips.
/// </summary>
public sealed record Client110SkinStorageSnapshot(
    ushort CharacterId,
    Client110AccountSkinStorageState Account,
    Client110CharacterSkinStorageState Character) : IModuleState
{
    public static Client110SkinStorageSnapshot Empty(ushort characterId = 0)
        => new(characterId, Client110AccountSkinStorageState.Empty, Client110CharacterSkinStorageState.Empty);

    internal static Client110SkinStorageSnapshot Cleared { get; } = Empty();
}

public sealed class Client110SkinStorageRefusal(ushort errorCode, string message) : Exception(message)
{
    public ushort ErrorCode { get; } = errorCode;
    public bool RequiresVillage { get; init; }
}

public sealed record Client110SkinStorageSyncCommand() : SessionCommand;

public sealed record Client110SkinVoucherUseCommand(
    ushort Sequence,
    ushort Slot,
    byte List,
    uint Reserved,
    uint Action,
    uint Argument0,
    uint Argument1) : SessionCommand;

public sealed record Client110SkinSelectCommand(
    ushort Sequence,
    int Type,
    ImmutableArray<uint> Skins) : SessionCommand;

public sealed record Client110MakeWeaponSkinCommand(
    ushort Sequence,
    byte SkinType,
    uint MakeMode,
    byte ListType,
    ushort ItemSlot) : SessionCommand;

public sealed record Client110EmoticonShortcutSaveCommand(
    ushort Sequence,
    ImmutableArray<Client110EmoticonShortcutEntry> Entries,
    bool IsAccount) : SessionCommand;

public sealed record Client110ChangeEmotionCommand(
    ushort Sequence,
    ushort EmotionId) : SessionCommand;

public sealed record Client110SkinStorageOutcome(
    ushort Error,
    Client110SkinStorageSnapshot Snapshot,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Assets = null,
    byte AffectedSkinType = byte.MaxValue,
    ImmutableArray<uint> GrantedSkins = default,
    ImmutableArray<uint> AppliedSkins = default,
    ushort AppliedEmotionId = 0,
    bool AppearanceChanged = false,
    bool TouchedOrdinaryBag = false,
    string? Reason = null) : IModuleOutcome
{
    public string Status => Error == 0 ? "Applied" : "Rejected";
    public bool RequiresVillage { get; init; }

    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if (Error != 0) return [];
            var list = ImmutableArray.CreateBuilder<IModuleState>(3);
            if (Account is not null) list.Add(Account);
            if (Assets is not null) list.Add(Assets);
            if (Snapshot.CharacterId != 0) list.Add(Snapshot);
            return list.ToImmutable();
        }
    }
}

public interface IClient110SkinStorageStore
{
    Task<Client110SkinStorageSnapshot> ReadSkinStorageAsync(LocalAccountSnapshot expected, CancellationToken token);
    Task<IReadOnlyDictionary<ushort, uint>> ReadRosterWeaponSkinsAsync(
        string account,
        IReadOnlyList<ushort> characterIds,
        CancellationToken token)
        => Task.FromResult<IReadOnlyDictionary<ushort, uint>>(ImmutableDictionary<ushort, uint>.Empty);
    ValueTask<IPreparedCommandEffect> PrepareVoucherUseAsync(
        LocalAccountSnapshot expected,
        Client110SkinVoucherUseCommand command,
        LocalChannelTownScene? townScene,
        CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareSelectAsync(
        LocalAccountSnapshot expected,
        Client110SkinSelectCommand command,
        CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareMakeWeaponSkinAsync(
        LocalAccountSnapshot expected,
        Client110MakeWeaponSkinCommand command,
        CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareEmoticonShortcutSaveAsync(
        LocalAccountSnapshot expected,
        Client110EmoticonShortcutSaveCommand command,
        CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareChangeEmotionAsync(
        LocalAccountSnapshot expected,
        Client110ChangeEmotionCommand command,
        CancellationToken token);
}

public static class Client110SkinStorageRules
{
    public const byte TypePartyFrame = 0;
    public const byte TypeSkillCutIn = 1;
    public const byte TypeDamageFont = 2;
    public const byte TypeEmoticon = 3;
    public const byte TypeWeaponSkin = 4;
    public const byte TypeEmotionExpression = 5;
    public const byte TypeBuffDamageFont = 6;
    public const byte TypeSpray = 7;

    public const byte PartyFrameSubTypeMain = 0;
    public const byte PartyFrameSubTypeCharInfoBg = 1;
    public const byte PartyFrameSubTypeRequest = 2;
    public const byte PartyFrameSubTypeList = 3;

    public const uint DefaultPartyFrame = 20000;
    public const uint DefaultSkillCutIn = 30000;
    public const uint DefaultDamageFont = 1;
    public const uint DefaultRequestFrame = 50000;
    public const uint DefaultCharacterInfoBg = 60000;
    public const uint DefaultSpray = 70000;
    public const uint DefaultPartyListFrame = 80000;
    public const uint DefaultBuffDamageFont = 99999999;

    public const int MaxRecentAdded = 20;
    public const int MaxEmoticonShortcuts = 100;

    public static void RequireVoucherPlace(Client110SkinVoucherDefinition definition, bool inSeriaRoom)
    {
        var place = inSeriaRoom ? "seria room" : "village";
        if (definition.Places.IsDefaultOrEmpty || definition.Places.Contains(place, StringComparer.OrdinalIgnoreCase))
            return;

        throw new Client110SkinStorageRefusal(3, $"Skin voucher cannot be used in {place}")
        {
            RequiresVillage = inSeriaRoom && definition.Places.Contains("village", StringComparer.OrdinalIgnoreCase)
        };
    }

    public static bool IsActive(Client110OwnedSkinEntry entry, long nowUnix)
        => entry.ExpiresAt == 0 || entry.ExpiresAt > nowUnix;

    public static long ComputeExpiresAt(Client110SkinExpirationKind kind, long value, long nowUnix)
    {
        return kind switch
        {
            Client110SkinExpirationKind.Unlimit => 0,
            Client110SkinExpirationKind.PeriodDays => value <= 0 ? 0 : checked(nowUnix + value * 86400L),
            Client110SkinExpirationKind.FixedDate => value,
            Client110SkinExpirationKind.FatigueTimeMonthly => NextMonthlyFatigueResetUnix(nowUnix),
            _ => 0
        };
    }

    // CN server monthly fatigue reset: 1st day of next month at 06:00 UTC+8 (= 22:00 UTC on last day of current month).
    public static long NextMonthlyFatigueResetUnix(long nowUnix)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(nowUnix);
        var cst = utc.ToOffset(TimeSpan.FromHours(8));
        var resetThisMonth = new DateTimeOffset(cst.Year, cst.Month, 1, 6, 0, 0, TimeSpan.FromHours(8));
        var nextReset = cst < resetThisMonth ? resetThisMonth : resetThisMonth.AddMonths(1);
        return nextReset.ToUnixTimeSeconds();
    }

    public static ImmutableArray<Client110OwnedSkinEntry> PruneExpired(
        ImmutableArray<Client110OwnedSkinEntry> owned, long nowUnix)
    {
        if (owned.IsDefaultOrEmpty) return [];
        bool anyExpired = false;
        foreach (var row in owned)
        {
            if (!IsActive(row, nowUnix))
            {
                anyExpired = true;
                break;
            }
        }
        if (!anyExpired) return owned;
        return owned.Where(row => IsActive(row, nowUnix)).ToImmutableArray();
    }

    public static bool TryMergeOwned(
        ImmutableArray<Client110OwnedSkinEntry> existing,
        byte skinType,
        IEnumerable<uint> skinIds,
        long newExpiresAt,
        long nowUnix,
        out ImmutableArray<Client110OwnedSkinEntry> merged,
        out ImmutableArray<uint> granted)
    {
        var map = new Dictionary<(byte Type, uint Id), long>();
        if (!existing.IsDefaultOrEmpty)
        {
            foreach (var row in existing)
            {
                if (IsActive(row, nowUnix))
                    map[(row.SkinType, row.SkinId)] = BetterExpiry(map.GetValueOrDefault((row.SkinType, row.SkinId), -1), row.ExpiresAt);
            }
        }

        var grantedList = ImmutableArray.CreateBuilder<uint>();
        bool anyChange = false;
        foreach (uint skinId in skinIds.Distinct())
        {
            var key = (skinType, skinId);
            if (!map.TryGetValue(key, out long currentExpiry))
            {
                map[key] = newExpiresAt;
                grantedList.Add(skinId);
                anyChange = true;
            }
            else if (currentExpiry != 0 && (newExpiresAt == 0 || newExpiresAt > currentExpiry))
            {
                // Upgrade temporary skin to permanent or extend expiration.
                map[key] = newExpiresAt;
                grantedList.Add(skinId);
                anyChange = true;
            }
        }

        if (!anyChange)
        {
            merged = existing.IsDefault ? [] : existing;
            granted = [];
            return false;
        }

        merged = map
            .OrderBy(kv => kv.Key.Type)
            .ThenBy(kv => kv.Key.Id)
            .Select(kv => new Client110OwnedSkinEntry(kv.Key.Type, kv.Key.Id, kv.Value))
            .ToImmutableArray();
        granted = grantedList.ToImmutable();
        return true;
    }

    private static long BetterExpiry(long existing, long incoming)
    {
        if (existing < 0) return incoming;
        if (existing == 0 || incoming == 0) return 0;
        return Math.Max(existing, incoming);
    }

    /// <summary>
    /// Backfills any skins previously saved in legacy LocalGameplayProfile.DamageFonts so existing
    /// characters migrate seamlessly without losing owned fonts, Siroco/Ozma frames or cut-ins.
    /// </summary>
    public static Client110CharacterSkinStorageState MergeLegacyDamageFonts(
        Client110CharacterSkinStorageState current,
        LocalDamageFontState? legacy,
        long nowUnix)
    {
        current = NormalizeCharacter(current, nowUnix);
        if (legacy is null) return current;

        var owned = current.Owned;
        if (!legacy.Owned.IsDefaultOrEmpty)
        {
            TryMergeOwned(owned, TypeDamageFont, legacy.Owned, 0, nowUnix, out owned, out _);
        }
        if (legacy.OwnsSirocoCutIn)
            TryMergeOwned(owned, TypeSkillCutIn, [LocalDamageFontRules.SirocoCutIn], 0, nowUnix, out owned, out _);
        if (legacy.OwnsSirocoPartyFrame)
            TryMergeOwned(owned, TypePartyFrame, [LocalDamageFontRules.SirocoPartyFrame], 0, nowUnix, out owned, out _);
        if (legacy.OwnsOzmaPartyFrame)
            TryMergeOwned(owned, TypePartyFrame, [LocalDamageFontRules.OzmaPartyFrame], 0, nowUnix, out owned, out _);

        uint dmgFont = current.DamageFont == DefaultDamageFont && legacy.Selected > DefaultDamageFont
            ? legacy.Selected
            : current.DamageFont;
        uint buffFont = current.BuffDamageFont == DefaultBuffDamageFont && legacy.SelectedBuffFont > 0
            ? legacy.SelectedBuffFont
            : current.BuffDamageFont;
        uint reqFrame = current.PartyRequestFrame == DefaultRequestFrame && legacy.SelectedRequestFrame != DefaultRequestFrame && legacy.SelectedRequestFrame != 0
            ? legacy.SelectedRequestFrame
            : current.PartyRequestFrame;
        var cutIns = current.SkillCutIns;
        if (cutIns.Length == 1 && cutIns[0] == DefaultSkillCutIn && legacy.SelectedCutIn != DefaultSkillCutIn && legacy.SelectedCutIn != 0)
        {
            cutIns = legacy.AdditionalCutIn != 0
                ? [legacy.SelectedCutIn, legacy.AdditionalCutIn]
                : [legacy.SelectedCutIn];
        }

        return current with
        {
            Owned = owned,
            DamageFont = dmgFont,
            BuffDamageFont = buffFont,
            PartyRequestFrame = reqFrame,
            SkillCutIns = cutIns
        };
    }

    public static Client110CharacterSkinStorageState NormalizeCharacter(
        Client110CharacterSkinStorageState state,
        long nowUnix)
    {
        var owned = PruneExpired(state.Owned, nowUnix);
        var slots = state.EmoticonSlots;
        if (slots.IsDefault || slots.Length != 4)
        {
            var b = ImmutableArray.CreateBuilder<uint>(4);
            for (int i = 0; i < 4; i++)
                b.Add(!slots.IsDefault && i < slots.Length ? slots[i] : 0u);
            slots = b.MoveToImmutable();
        }
        var cutIns = state.SkillCutIns.IsDefaultOrEmpty
            ? ImmutableArray.Create(DefaultSkillCutIn)
            : state.SkillCutIns;
        return state with
        {
            Owned = owned,
            PartyFrame = state.PartyFrame == 0 ? DefaultPartyFrame : state.PartyFrame,
            PartyRequestFrame = state.PartyRequestFrame == 0 ? DefaultRequestFrame : state.PartyRequestFrame,
            CharacterInfoBg = state.CharacterInfoBg == 0 ? DefaultCharacterInfoBg : state.CharacterInfoBg,
            PartyListFrame = state.PartyListFrame == 0 ? DefaultPartyListFrame : state.PartyListFrame,
            SkillCutIns = cutIns,
            DamageFont = state.DamageFont == 0 ? DefaultDamageFont : state.DamageFont,
            EmoticonSlots = slots,
            BuffDamageFont = state.BuffDamageFont == 0 ? DefaultBuffDamageFont : state.BuffDamageFont,
            Spray = state.Spray == 0 ? DefaultSpray : state.Spray,
            EmoticonShortcuts = state.EmoticonShortcuts.IsDefault ? [] : state.EmoticonShortcuts,
            RecentAdded = state.RecentAdded.IsDefault ? [] : state.RecentAdded
        };
    }

    public static Client110AccountSkinStorageState NormalizeAccount(
        Client110AccountSkinStorageState state,
        long nowUnix)
        => state with
        {
            Owned = PruneExpired(state.Owned, nowUnix),
            EmoticonShortcuts = state.EmoticonShortcuts.IsDefault ? [] : state.EmoticonShortcuts
        };

    public static ImmutableArray<Client110RecentAddedSkinEntry> AppendRecentAdded(
        ImmutableArray<Client110RecentAddedSkinEntry> existing,
        byte skinType,
        IEnumerable<uint> skinIds)
    {
        var list = existing.IsDefaultOrEmpty
            ? new List<Client110RecentAddedSkinEntry>()
            : new List<Client110RecentAddedSkinEntry>(existing);
        foreach (uint id in skinIds)
        {
            list.RemoveAll(e => e.SkinType == skinType && e.SkinId == id);
            list.Insert(0, new Client110RecentAddedSkinEntry(skinType, id));
        }
        if (list.Count > MaxRecentAdded)
            list.RemoveRange(MaxRecentAdded, list.Count - MaxRecentAdded);
        return list.ToImmutableArray();
    }

    public static bool OwnsSkin(
        Client110SkinStorageSnapshot snapshot,
        byte skinType,
        uint skinId,
        long nowUnix,
        IClient110SkinStorageCatalog? catalog = null,
        byte characterJob = 0)
    {
        if (IsBuiltInDefault(skinType, skinId))
            return true;

        byte lookupType = skinType == TypeBuffDamageFont ? TypeDamageFont : skinType;

        if (ContainsActive(snapshot.Character.Owned, lookupType, skinId, nowUnix)
            || ContainsActive(snapshot.Account.Owned, lookupType, skinId, nowUnix))
            return true;

        if (lookupType == TypeSkillCutIn && catalog is not null)
        {
            uint groupId = catalog.ToCutInGroupId(skinId);
            if (groupId != skinId
                && (ContainsActive(snapshot.Character.Owned, TypeSkillCutIn, groupId, nowUnix)
                    || ContainsActive(snapshot.Account.Owned, TypeSkillCutIn, groupId, nowUnix)))
                return true;

            uint jobSpecific = catalog.ResolveCutInForJob(characterJob, skinId);
            if (jobSpecific != 0 && jobSpecific != skinId
                && (ContainsActive(snapshot.Character.Owned, TypeSkillCutIn, jobSpecific, nowUnix)
                    || ContainsActive(snapshot.Account.Owned, TypeSkillCutIn, jobSpecific, nowUnix)))
                return true;
        }

        return false;
    }

    public static bool IsBuiltInDefault(byte skinType, uint skinId) => skinType switch
    {
        TypePartyFrame => skinId is DefaultPartyFrame or DefaultRequestFrame or DefaultCharacterInfoBg or DefaultPartyListFrame,
        TypeSkillCutIn => skinId == DefaultSkillCutIn,
        TypeDamageFont => skinId == DefaultDamageFont,
        TypeBuffDamageFont => skinId is DefaultDamageFont or DefaultBuffDamageFont,
        TypeSpray => skinId == DefaultSpray,
        TypeWeaponSkin => skinId == 0,
        TypeEmoticon => skinId == 0,
        _ => false
    };

    private static bool ContainsActive(ImmutableArray<Client110OwnedSkinEntry> owned, byte type, uint id, long nowUnix)
    {
        if (owned.IsDefaultOrEmpty) return false;
        foreach (var row in owned)
        {
            if (row.SkinType == type && row.SkinId == id && IsActive(row, nowUnix))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Validates and applies a C1565 selection request across all 110CN skin types (0..7).
    /// Returns the updated character state, normalized ACK1565 skins[10], and whether town-visible
    /// appearance (main party frame or weapon skin) changed.
    /// </summary>
    public static (Client110CharacterSkinStorageState Next, ImmutableArray<uint> AckSkins, bool AppearanceChanged) ApplySelect(
        Client110SkinStorageSnapshot snapshot,
        Client110SkinSelectCommand request,
        byte characterJob,
        long nowUnix,
        IClient110SkinStorageCatalog? catalog)
    {
        var current = NormalizeCharacter(snapshot.Character, nowUnix);
        var skins = request.Skins.IsDefault ? [] : request.Skins;

        switch (request.Type)
        {
            case TypePartyFrame:
            {
                uint main = DefaultPartyFrame;
                uint req = DefaultRequestFrame;
                uint bg = DefaultCharacterInfoBg;
                uint list = DefaultPartyListFrame;

                var nonZero = skins.Where(id => id != 0).Distinct().ToArray();
                if (nonZero.Length > 4)
                    throw new Client110SkinStorageRefusal(3, "Too many party-frame selections");

                var seenSubTypes = new HashSet<byte>();
                foreach (uint id in nonZero)
                {
                    if (!OwnsSkin(snapshot, TypePartyFrame, id, nowUnix, catalog, characterJob))
                        throw new Client110SkinStorageRefusal(21, $"Party frame {id} is not owned");
                    byte subType = ResolvePartyFrameSubType(id, catalog);
                    if (!seenSubTypes.Add(subType))
                        throw new Client110SkinStorageRefusal(3, $"Duplicate party-frame subtype {subType}");
                    switch (subType)
                    {
                        case PartyFrameSubTypeMain: main = id; break;
                        case PartyFrameSubTypeCharInfoBg: bg = id; break;
                        case PartyFrameSubTypeRequest: req = id; break;
                        case PartyFrameSubTypeList: list = id; break;
                    }
                }

                bool appearanceChanged = main != current.PartyFrame
                    || req != current.PartyRequestFrame
                    || bg != current.CharacterInfoBg
                    || list != current.PartyListFrame;
                var next = current with
                {
                    PartyFrame = main,
                    PartyRequestFrame = req,
                    CharacterInfoBg = bg,
                    PartyListFrame = list
                };
                return (next, Pad10(nonZero.Length == 0 ? [DefaultPartyFrame] : nonZero), appearanceChanged);
            }

            case TypeSkillCutIn:
            {
                var nonZero = skins.Where(id => id != 0).Distinct().ToArray();
                if (nonZero.Length == 0)
                    nonZero = [DefaultSkillCutIn];
                if (nonZero.Length > 10)
                    throw new Client110SkinStorageRefusal(3, "Too many skill cut-ins");

                var canonical = new List<uint>(nonZero.Length);
                foreach (uint id in nonZero)
                {
                    if (!OwnsSkin(snapshot, TypeSkillCutIn, id, nowUnix, catalog, characterJob))
                        throw new Client110SkinStorageRefusal(21, $"Skill cut-in {id} is not owned");
                    uint canonicalId = catalog?.ToCutInGroupId(id) ?? id;
                    if (!canonical.Contains(canonicalId))
                        canonical.Add(canonicalId);
                }

                var next = current with { SkillCutIns = canonical.ToImmutableArray() };
                return (next, Pad10(canonical), false);
            }

            case TypeDamageFont:
            {
                uint font = skins.Length > 0 && skins[0] != 0 ? skins[0] : DefaultDamageFont;
                if (!OwnsSkin(snapshot, TypeDamageFont, font, nowUnix, catalog, characterJob))
                    throw new Client110SkinStorageRefusal(21, $"Damage font {font} is not owned");
                var next = current with { DamageFont = font };
                return (next, Pad10([font]), false);
            }

            case TypeEmoticon:
            {
                var slots = new uint[4];
                for (int i = 0; i < 4; i++)
                {
                    uint id = i < skins.Length ? skins[i] : 0u;
                    if (id != 0 && !OwnsSkin(snapshot, TypeEmoticon, id, nowUnix, catalog, characterJob))
                        throw new Client110SkinStorageRefusal(21, $"Emoticon {id} is not owned");
                    slots[i] = id;
                }
                var next = current with { EmoticonSlots = slots.ToImmutableArray() };
                return (next, Pad10(slots), false);
            }

            case TypeWeaponSkin:
            {
                uint weaponId = skins.Length > 0 ? skins[0] : 0u;
                if (weaponId != 0 && !OwnsSkin(snapshot, TypeWeaponSkin, weaponId, nowUnix, catalog, characterJob))
                    throw new Client110SkinStorageRefusal(21, $"Weapon skin {weaponId} is not owned");
                if (weaponId != 0 && catalog is not null && !catalog.CanJobUseWeaponSkin(characterJob, weaponId))
                    throw new Client110SkinStorageRefusal(21, $"Weapon skin {weaponId} is not usable by job {characterJob}");
                bool appearanceChanged = weaponId != current.WeaponSkin;
                var next = current with { WeaponSkin = weaponId };
                return (next, Pad10([weaponId]), appearanceChanged);
            }

            case TypeEmotionExpression:
            {
                // Native 0x32bb223: type 5 has no C1565 selection slot; accept no-op cleanly.
                return (current, Pad10([]), false);
            }

            case TypeBuffDamageFont:
            {
                uint buffFont = skins.Length > 0 && skins[0] != 0 ? skins[0] : DefaultBuffDamageFont;
                if (!OwnsSkin(snapshot, TypeBuffDamageFont, buffFont, nowUnix, catalog, characterJob))
                    throw new Client110SkinStorageRefusal(21, $"Buff damage font {buffFont} is not owned");
                var next = current with { BuffDamageFont = buffFont };
                return (next, Pad10([buffFont]), false);
            }

            case TypeSpray:
            {
                uint sprayId = skins.Length > 0 && skins[0] != 0 ? skins[0] : DefaultSpray;
                if (!OwnsSkin(snapshot, TypeSpray, sprayId, nowUnix, catalog, characterJob))
                    throw new Client110SkinStorageRefusal(21, $"Spray {sprayId} is not owned");
                var next = current with { Spray = sprayId };
                return (next, Pad10([sprayId]), false);
            }

            default:
                throw new Client110SkinStorageRefusal(3, $"Unsupported skin type {request.Type}");
        }
    }

    public static byte ResolvePartyFrameSubType(uint skinId, IClient110SkinStorageCatalog? catalog)
    {
        if (catalog?.GetSkin(skinId) is { SkinType: TypePartyFrame } tpl)
            return tpl.SubType;
        return skinId switch
        {
            DefaultPartyFrame or (>= 20000 and < 30000) or (>= 420000000 and < 430000000) => PartyFrameSubTypeMain,
            DefaultRequestFrame or (>= 50000 and < 60000) or (>= 440000000 and < 450000000) => PartyFrameSubTypeRequest,
            DefaultCharacterInfoBg or (>= 60000 and < 70000) => PartyFrameSubTypeCharInfoBg,
            DefaultPartyListFrame or (>= 80000 and < 90000) => PartyFrameSubTypeList,
            _ => PartyFrameSubTypeMain
        };
    }

    /// <summary>
    /// Apply the same ownership, expiry and job rules to the roster and town entry.
    /// </summary>
    public static uint SelectedWeaponSkin(Client110SkinStorageSnapshot snapshot, byte characterJob,
        long nowUnix, IClient110SkinStorageCatalog? catalog)
    {
        uint weapon = snapshot.Character.WeaponSkin;
        return weapon != 0 && OwnsSkin(snapshot, TypeWeaponSkin, weapon, nowUnix, catalog, characterJob)
            && (catalog is null || catalog.CanJobUseWeaponSkin(characterJob, weapon)) ? weapon : 0u;
    }

    /// <summary>Ensures every active selection is still owned and unexpired before sending N1546.</summary>
    public static Client110CharacterSkinStorageState SanitizeSelections(
        Client110SkinStorageSnapshot snapshot,
        byte characterJob,
        long nowUnix,
        IClient110SkinStorageCatalog? catalog)
    {
        var c = NormalizeCharacter(snapshot.Character, nowUnix);
        uint main = OwnsSkin(snapshot, TypePartyFrame, c.PartyFrame, nowUnix, catalog, characterJob) ? c.PartyFrame : DefaultPartyFrame;
        uint req = OwnsSkin(snapshot, TypePartyFrame, c.PartyRequestFrame, nowUnix, catalog, characterJob) ? c.PartyRequestFrame : DefaultRequestFrame;
        uint bg = OwnsSkin(snapshot, TypePartyFrame, c.CharacterInfoBg, nowUnix, catalog, characterJob) ? c.CharacterInfoBg : DefaultCharacterInfoBg;
        uint list = OwnsSkin(snapshot, TypePartyFrame, c.PartyListFrame, nowUnix, catalog, characterJob) ? c.PartyListFrame : DefaultPartyListFrame;

        var cutIns = c.SkillCutIns.Where(id => OwnsSkin(snapshot, TypeSkillCutIn, id, nowUnix, catalog, characterJob)).ToImmutableArray();
        if (cutIns.IsEmpty) cutIns = [DefaultSkillCutIn];

        uint dmg = OwnsSkin(snapshot, TypeDamageFont, c.DamageFont, nowUnix, catalog, characterJob) ? c.DamageFont : DefaultDamageFont;
        uint buff = OwnsSkin(snapshot, TypeBuffDamageFont, c.BuffDamageFont, nowUnix, catalog, characterJob) ? c.BuffDamageFont : DefaultBuffDamageFont;
        uint weapon = SelectedWeaponSkin(snapshot, characterJob, nowUnix, catalog);
        uint spray = OwnsSkin(snapshot, TypeSpray, c.Spray, nowUnix, catalog, characterJob) ? c.Spray : DefaultSpray;

        var emo = ImmutableArray.CreateBuilder<uint>(4);
        for (int i = 0; i < 4; i++)
        {
            uint id = i < c.EmoticonSlots.Length ? c.EmoticonSlots[i] : 0u;
            emo.Add(id != 0 && OwnsSkin(snapshot, TypeEmoticon, id, nowUnix, catalog, characterJob) ? id : 0u);
        }

        return c with
        {
            PartyFrame = main,
            PartyRequestFrame = req,
            CharacterInfoBg = bg,
            PartyListFrame = list,
            SkillCutIns = cutIns,
            DamageFont = dmg,
            BuffDamageFont = buff,
            WeaponSkin = weapon,
            Spray = spray,
            EmoticonSlots = emo.MoveToImmutable()
        };
    }

    public static ImmutableArray<uint> Pad10(IReadOnlyList<uint> skins)
    {
        var b = ImmutableArray.CreateBuilder<uint>(10);
        for (int i = 0; i < 10; i++)
            b.Add(i < skins.Count ? skins[i] : 0u);
        return b.MoveToImmutable();
    }
}

public sealed class Client110SkinStorageExecutor(
    IClient110SkinStorageStore store,
    ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (Client110SkinStorageSyncCommand
            or Client110SkinVoucherUseCommand
            or Client110SkinSelectCommand
            or Client110MakeWeaponSkinCommand
            or Client110EmoticonShortcutSaveCommand
            or Client110ChangeEmotionCommand))
        {
            return await inner.ExecuteAsync(command, context, token);
        }

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        if (!LocalEntryRules.Owns(account, context.SessionId))
            throw new LocalEntryLeaseException();
        if (account.Selected is null)
        {
            return new("Client110SkinStorage", new Client110SkinStorageOutcome(
                3, Client110SkinStorageSnapshot.Empty(), Reason: "No character selected"));
        }

        try
        {
            switch (command)
            {
                case Client110SkinStorageSyncCommand:
                {
                    var snapshot = await store.ReadSkinStorageAsync(account, token);
                    return new("Client110SkinStorage", new Client110SkinStorageOutcome(0, snapshot));
                }

                case Client110SkinVoucherUseCommand use:
                {
                    var townScene = LocalChannelTownScene.CaptureTown(context, account);
                    var prepared = await store.PrepareVoucherUseAsync(account, use, townScene, token);
                    return new("Client110SkinStorage", Prepared: prepared);
                }

                case Client110SkinSelectCommand select:
                {
                    var prepared = await store.PrepareSelectAsync(account, select, token);
                    return new("Client110SkinStorage", Prepared: prepared);
                }

                case Client110MakeWeaponSkinCommand make:
                {
                    var prepared = await store.PrepareMakeWeaponSkinAsync(account, make, token);
                    return new("Client110SkinStorage", Prepared: prepared);
                }

                case Client110EmoticonShortcutSaveCommand shortcut:
                {
                    var prepared = await store.PrepareEmoticonShortcutSaveAsync(account, shortcut, token);
                    return new("Client110SkinStorage", Prepared: prepared);
                }

                case Client110ChangeEmotionCommand emotion:
                {
                    var prepared = await store.PrepareChangeEmotionAsync(account, emotion, token);
                    return new("Client110SkinStorage", Prepared: prepared);
                }

                default:
                    return await inner.ExecuteAsync(command, context, token);
            }
        }
        catch (Client110SkinStorageRefusal refusal)
        {
            var existing = context.Snapshot.Get<Client110SkinStorageSnapshot>()
                ?? Client110SkinStorageSnapshot.Empty(account.Selected.Id);
            return new("Client110SkinStorage", new Client110SkinStorageOutcome(
                refusal.ErrorCode, existing, Reason: refusal.Message) { RequiresVillage = refusal.RequiresVillage });
        }
    }
}
