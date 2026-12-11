using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalAdventureState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalAccountFlagState? AccountFlag { get; init; }

    public bool SameAccountFlag(LocalAdventureState other)
        => AccountFlag == other.AccountFlag;
}

/// <summary>
/// 110CN 账号勋章与 4 颗守护珠持久化状态（随 LocalAdventureState.state_json 落盘，兼容老存档）。
/// </summary>
public sealed record LocalAccountFlagState(
    uint FlagItemId = Client110AccountFlagCatalog.DefaultFlagId,
    byte UpgradeLevel = 0,
    int UpgradeBonusRatePpm = 0,
    uint Gem0ItemId = Client110AccountFlagCatalog.DefaultGem0Id,
    uint Gem1ItemId = Client110AccountFlagCatalog.DefaultGem1Id,
    uint Gem2ItemId = Client110AccountFlagCatalog.DefaultGem2Id,
    uint Gem3ItemId = Client110AccountFlagCatalog.DefaultGem3Id)
{
    public uint GetGem(int slot) => slot switch
    {
        0 => Gem0ItemId,
        1 => Gem1ItemId,
        2 => Gem2ItemId,
        3 => Gem3ItemId,
        _ => 0u
    };

    public LocalAccountFlagState WithGem(int slot, uint itemId) => slot switch
    {
        0 => this with { Gem0ItemId = itemId },
        1 => this with { Gem1ItemId = itemId },
        2 => this with { Gem2ItemId = itemId },
        3 => this with { Gem3ItemId = itemId },
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };
}

public sealed record Client110AccountFlagAdvancementRule(
    uint CurrentItemId,
    uint NextItemId,
    uint Material1ItemId,
    uint Material1Count,
    uint Material2ItemId,
    uint Material2Count,
    uint GoldCost);

public sealed record Client110AccountFlagUpgradeRule(
    byte CurrentLevel,
    int FailRatePpm,
    int BonusRatePpm,
    uint MaterialItemId,
    uint MaterialCount,
    uint GoldCost);

/// <summary>
/// 110CN 账号勋章配置目录（源自 PVF etc/accountflagsystem.cos，内置官方兜底表）。
/// </summary>
public sealed class Client110AccountFlagCatalog
{
    public const string ResourcePath = "etc/accountflagsystem.cos";
    public const byte DefaultLimitLevel = 110;
    public const uint EnergyCoreItemId = 10341835u;
    public const uint SuperEnergyCoreItemId = 10341836u;
    public const uint DefaultFlagId = 100380070u;
    public const uint DefaultGem0Id = 90004u;
    public const uint DefaultGem1Id = 90008u;
    public const uint DefaultGem2Id = 90016u;
    public const uint DefaultGem3Id = 90024u;

    public static Client110AccountFlagCatalog Default { get; } = CreateDefault();

    public byte LimitLevel { get; }
    public uint DefaultFlagItemId { get; }
    public ImmutableArray<uint> DefaultGemItemIds { get; }
    public ImmutableDictionary<uint, Client110AccountFlagAdvancementRule> FlagAdvancements { get; }
    public ImmutableDictionary<uint, Client110AccountFlagAdvancementRule> GemAdvancements { get; }
    public ImmutableDictionary<byte, Client110AccountFlagUpgradeRule> FlagUpgrades { get; }

    public Client110AccountFlagCatalog(
        byte limitLevel,
        uint defaultFlagItemId,
        ImmutableArray<uint> defaultGemItemIds,
        ImmutableDictionary<uint, Client110AccountFlagAdvancementRule> flagAdvancements,
        ImmutableDictionary<uint, Client110AccountFlagAdvancementRule> gemAdvancements,
        ImmutableDictionary<byte, Client110AccountFlagUpgradeRule> flagUpgrades)
    {
        if (defaultGemItemIds.IsDefault || defaultGemItemIds.Length != 4)
            throw new ArgumentException("Account flag requires exactly 4 default gem IDs", nameof(defaultGemItemIds));
        LimitLevel = limitLevel;
        DefaultFlagItemId = defaultFlagItemId;
        DefaultGemItemIds = defaultGemItemIds;
        FlagAdvancements = flagAdvancements;
        GemAdvancements = gemAdvancements;
        FlagUpgrades = flagUpgrades;
    }

    public LocalAccountFlagState ResolveEffective(LocalAccountFlagState? saved)
    {
        if (saved is null)
        {
            return new LocalAccountFlagState(
                DefaultFlagItemId, 0, 0,
                DefaultGemItemIds[0], DefaultGemItemIds[1], DefaultGemItemIds[2], DefaultGemItemIds[3]);
        }

        uint flagId = saved.FlagItemId != 0 ? saved.FlagItemId : DefaultFlagItemId;
        byte upgrade = saved.UpgradeLevel > 12 ? (byte)12 : saved.UpgradeLevel;
        int bonus = Math.Max(0, saved.UpgradeBonusRatePpm);
        return new LocalAccountFlagState(
            flagId,
            upgrade,
            bonus,
            saved.Gem0ItemId != 0 ? saved.Gem0ItemId : DefaultGemItemIds[0],
            saved.Gem1ItemId != 0 ? saved.Gem1ItemId : DefaultGemItemIds[1],
            saved.Gem2ItemId != 0 ? saved.Gem2ItemId : DefaultGemItemIds[2],
            saved.Gem3ItemId != 0 ? saved.Gem3ItemId : DefaultGemItemIds[3]);
    }

    public static Client110AccountFlagCatalog ParseCos(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Default;

        static string Section(string source, string tag)
        {
            string open = $"[{tag}]";
            string close = $"[/{tag}]";
            int start = source.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return string.Empty;
            start += open.Length;
            int end = source.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            return end < 0 ? source[start..] : source[start..end];
        }

        static long[] LineNumbers(string source, string tag)
        {
            string open = $"[{tag}]";
            int start = source.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return [];
            start += open.Length;
            int nl = source.IndexOf('\n', start);
            string line = nl < 0 ? source[start..] : source[start..nl];
            return ParseLongs(line);
        }

        static long[] ParseLongs(string chunk)
        {
            var tokens = chunk.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<long>(tokens.Length);
            foreach (var tok in tokens)
            {
                if (long.TryParse(tok.Trim('`'), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v))
                    list.Add(v);
            }
            return [.. list];
        }

        byte limitLevel = DefaultLimitLevel;
        var lim = LineNumbers(text, "limit level");
        if (lim.Length >= 1 && lim[0] is >= 1 and <= 255)
            limitLevel = (byte)lim[0];

        uint defFlag = DefaultFlagId;
        var defGems = new uint[] { DefaultGem0Id, DefaultGem1Id, DefaultGem2Id, DefaultGem3Id };
        var defs = LineNumbers(text, "default items");
        if (defs.Length >= 5 && defs[0] > 0)
        {
            defFlag = (uint)defs[0];
            for (int i = 0; i < 4; i++)
                if (defs[i + 1] > 0) defGems[i] = (uint)defs[i + 1];
        }

        var flagAdv = ImmutableDictionary.CreateBuilder<uint, Client110AccountFlagAdvancementRule>();
        var flagRows = ParseLongs(Section(text, "flag advancement"));
        for (int i = 0; i + 7 < flagRows.Length; i += 8)
        {
            uint cur = (uint)flagRows[i];
            flagAdv[cur] = new Client110AccountFlagAdvancementRule(
                cur, (uint)flagRows[i + 1],
                (uint)flagRows[i + 2], (uint)flagRows[i + 3],
                (uint)flagRows[i + 4], (uint)flagRows[i + 5],
                (uint)flagRows[i + 7]);
        }

        var gemAdv = ImmutableDictionary.CreateBuilder<uint, Client110AccountFlagAdvancementRule>();
        var gemRows = ParseLongs(Section(text, "gem advancement"));
        for (int i = 0; i + 7 < gemRows.Length; i += 8)
        {
            uint cur = (uint)gemRows[i];
            gemAdv[cur] = new Client110AccountFlagAdvancementRule(
                cur, (uint)gemRows[i + 1],
                (uint)gemRows[i + 2], (uint)gemRows[i + 3],
                (uint)gemRows[i + 4], (uint)gemRows[i + 5],
                (uint)gemRows[i + 7]);
        }

        var upgrades = ImmutableDictionary.CreateBuilder<byte, Client110AccountFlagUpgradeRule>();
        var upRows = ParseLongs(Section(text, "flag upgrade"));
        for (int i = 0; i + 8 < upRows.Length; i += 9)
        {
            byte lv = checked((byte)upRows[i]);
            upgrades[lv] = new Client110AccountFlagUpgradeRule(
                lv,
                checked((int)upRows[i + 1]),
                checked((int)upRows[i + 4]),
                (uint)upRows[i + 5],
                (uint)upRows[i + 6],
                (uint)upRows[i + 8]);
        }

        if (flagAdv.Count == 0 || gemAdv.Count == 0 || upgrades.Count == 0)
            return Default;

        return new Client110AccountFlagCatalog(
            limitLevel,
            defFlag,
            [.. defGems],
            flagAdv.ToImmutable(),
            gemAdv.ToImmutable(),
            upgrades.ToImmutable());
    }

    private static Client110AccountFlagCatalog CreateDefault()
    {
        var flagAdv = new Client110AccountFlagAdvancementRule[]
        {
            new(100380070u, 100380067u, EnergyCoreItemId, 825u,  SuperEnergyCoreItemId, 11u, 100_000u),
            new(100380067u, 100380068u, EnergyCoreItemId, 1125u, SuperEnergyCoreItemId, 15u, 250_000u),
            new(100380068u, 100380069u, EnergyCoreItemId, 1500u, SuperEnergyCoreItemId, 20u, 400_000u),
            new(100380069u, 100380066u, EnergyCoreItemId, 1875u, SuperEnergyCoreItemId, 25u, 550_000u),
            new(100380066u, 100380071u, EnergyCoreItemId, 2625u, SuperEnergyCoreItemId, 35u, 700_000u),
        }.ToImmutableDictionary(r => r.CurrentItemId);

        var gemChains = new uint[][]
        {
            [90004u, 90005u, 90006u, 90007u, 90028u],
            [90008u, 90009u, 90014u, 90015u, 90029u],
            [90016u, 90017u, 90018u, 90019u, 90034u],
            [90024u, 90025u, 90026u, 90027u, 90035u],
        };
        (uint M1, uint M2, uint Gold)[] gemCosts =
        [
            (98u,  1u, 112_500u),
            (173u, 2u, 162_500u),
            (323u, 4u, 212_500u),
            (398u, 5u, 262_500u),
        ];
        var gemAdv = ImmutableDictionary.CreateBuilder<uint, Client110AccountFlagAdvancementRule>();
        foreach (var chain in gemChains)
        {
            for (int step = 0; step < 4; step++)
            {
                var c = gemCosts[step];
                gemAdv[chain[step]] = new Client110AccountFlagAdvancementRule(
                    chain[step], chain[step + 1], EnergyCoreItemId, c.M1, SuperEnergyCoreItemId, c.M2, c.Gold);
            }
        }

        var upgrades = new Client110AccountFlagUpgradeRule[]
        {
            new(0,  0,      0,       SuperEnergyCoreItemId, 2u,  579_800u),
            new(1,  0,      0,       SuperEnergyCoreItemId, 4u,  695_741u),
            new(2,  0,      0,       SuperEnergyCoreItemId, 6u,  913_460u),
            new(3,  0,      0,       SuperEnergyCoreItemId, 8u,  1_178_532u),
            new(4,  500000, 100000,  SuperEnergyCoreItemId, 9u,  1_540_840u),
            new(5,  700000, 50000,   SuperEnergyCoreItemId, 10u, 1_950_120u),
            new(6,  750000, 30000,   SuperEnergyCoreItemId, 11u, 2_280_286u),
            new(7,  800000, 20000,   SuperEnergyCoreItemId, 12u, 2_760_222u),
            new(8,  850000, 20000,   SuperEnergyCoreItemId, 13u, 2_970_197u),
            new(9,  850000, 20000,   SuperEnergyCoreItemId, 14u, 3_720_310u),
            new(10, 900000, 10000,   SuperEnergyCoreItemId, 16u, 4_255_540u),
            new(11, 900000, 10000,   SuperEnergyCoreItemId, 18u, 4_945_665u),
        }.ToImmutableDictionary(r => r.CurrentLevel);

        return new Client110AccountFlagCatalog(
            DefaultLimitLevel,
            DefaultFlagId,
            [DefaultGem0Id, DefaultGem1Id, DefaultGem2Id, DefaultGem3Id],
            flagAdv,
            gemAdv.ToImmutable(),
            upgrades);
    }
}

public sealed record LocalClient110AccountFlagUpgradeCommand(
    int OperationType,
    int Slot,
    ushort Sequence,
    int? DeterministicRoll = null) : SessionCommand;

public sealed record LocalClient110AccountFlagPlan(
    LocalClient110AccountFlagUpgradeCommand Request,
    DateTimeOffset At,
    int Roll,
    bool Succeeded,
    LocalAdventureState Adventure,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    bool TouchedOrdinaryBag,
    bool TouchedCommonInventory,
    bool TouchedAccountCargo);

public sealed record LocalClient110AccountFlagOutcome(
    int Error,
    int OperationType,
    int Slot,
    bool UpgradeSucceeded,
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot? BeforeAssets,
    LocalAssetsSnapshot? Assets,
    bool TouchedOrdinaryBag = false,
    bool TouchedCommonInventory = false,
    bool TouchedAccountCargo = false,
    bool Publish = false,
    string Reason = "") : IModuleOutcome
{
    public string Status => Error == 0 ? (UpgradeSucceeded ? "Succeeded" : "FailedRoll") : "Rejected";

    public ImmutableArray<IModuleState> StateChanges =>
        Publish && Assets is not null ? [Account, Assets] : [];
}

public interface ILocalClient110AccountFlagStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountFlagUpgradeAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        LocalClient110AccountFlagPlan plan,
        Client110AccountFlagCatalog catalog,
        CancellationToken token);
}

public static class LocalClient110AccountFlagRules
{
    private const byte AccountCargoLocation = 12;

    public static LocalClient110AccountFlagPlan? Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalClient110AccountFlagUpgradeCommand request,
        Client110AccountFlagCatalog catalog,
        DateTimeOffset now,
        int roll,
        out int error,
        out string reason)
    {
        error = 3;
        reason = string.Empty;
        if (account.Selected is not { } character)
        {
            reason = "No selected character";
            return null;
        }
        LocalAssetsRules.Validate(before, account);
        if (character.Level < catalog.LimitLevel)
        {
            error = 14;
            reason = $"Requires level {catalog.LimitLevel}";
            return null;
        }

        var currentFlag = catalog.ResolveEffective(account.Adventure.AccountFlag);
        LocalAccountFlagState nextFlag;
        bool succeeded;
        uint mat1Id = 0, mat1Count = 0, mat2Id = 0, mat2Count = 0, goldCost = 0;

        if (request.OperationType == 0 && request.Slot == 4)
        {
            // 勋章升级
            if (!catalog.FlagAdvancements.TryGetValue(currentFlag.FlagItemId, out var rule))
            {
                error = 19;
                reason = $"Flag {currentFlag.FlagItemId} is already at maximum grade";
                return null;
            }
            mat1Id = rule.Material1ItemId;
            mat1Count = rule.Material1Count;
            mat2Id = rule.Material2ItemId;
            mat2Count = rule.Material2Count;
            goldCost = rule.GoldCost;
            nextFlag = currentFlag with { FlagItemId = rule.NextItemId };
            succeeded = true;
        }
        else if (request.OperationType == 0 && request.Slot is >= 0 and <= 3)
        {
            // 守护珠升级
            uint currentGemId = currentFlag.GetGem(request.Slot);
            if (!catalog.GemAdvancements.TryGetValue(currentGemId, out var rule))
            {
                error = 19;
                reason = $"Gem slot {request.Slot} ({currentGemId}) is already at maximum grade";
                return null;
            }
            mat1Id = rule.Material1ItemId;
            mat1Count = rule.Material1Count;
            mat2Id = rule.Material2ItemId;
            mat2Count = rule.Material2Count;
            goldCost = rule.GoldCost;
            nextFlag = currentFlag.WithGem(request.Slot, rule.NextItemId);
            succeeded = true;
        }
        else if (request.OperationType == 1 && request.Slot == 4)
        {
            // 勋章强化 (+0 -> +12)
            if (!catalog.FlagUpgrades.TryGetValue(currentFlag.UpgradeLevel, out var rule))
            {
                error = 19;
                reason = $"Flag reinforcement +{currentFlag.UpgradeLevel} is already at maximum";
                return null;
            }
            mat1Id = rule.MaterialItemId;
            mat1Count = rule.MaterialCount;
            goldCost = rule.GoldCost;

            int effectiveFail = Math.Max(0, rule.FailRatePpm - currentFlag.UpgradeBonusRatePpm);
            int normalizedRoll = Math.Abs(roll % 1_000_000);
            if (effectiveFail == 0 || normalizedRoll >= effectiveFail)
            {
                nextFlag = currentFlag with
                {
                    UpgradeLevel = checked((byte)(currentFlag.UpgradeLevel + 1)),
                    UpgradeBonusRatePpm = 0
                };
                succeeded = true;
            }
            else
            {
                int nextBonus = Math.Min(rule.FailRatePpm, currentFlag.UpgradeBonusRatePpm + rule.BonusRatePpm);
                nextFlag = currentFlag with { UpgradeBonusRatePpm = nextBonus };
                succeeded = false;
            }
        }
        else
        {
            error = 3;
            reason = $"Unsupported account flag operation ({request.OperationType}, {request.Slot})";
            return null;
        }

        // 规划材料扣除（顺序：账号通用材料栏 -> 普通背包 -> 账号金库）
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        bool touchedOrdinary = false;
        bool touchedCommon = false;
        bool touchedAccountCargo = false;
        var consumedByInstance = new Dictionary<Guid, uint>();

        bool TryPlanMaterial(uint templateId, uint required)
        {
            if (templateId == 0 || required == 0) return true;
            uint remaining = required;
            byte[] searchOrder = [LocalAccountMaterialInventory.Location, LocalItemRules.CommonInventoryLocation, 0, AccountCargoLocation];
            var allRows = LocalItemRules.All(before);
            foreach (byte loc in searchOrder)
            {
                foreach (var row in allRows
                    .Where(r => r.Location == loc
                        && r.Template.TemplateId == templateId
                        && r.Count > 0
                        && !r.Attributes.Locked
                        && !LocalFixedExpirationPolicy.IsExpired(r, now.ToUnixTimeSeconds()))
                    .OrderBy(r => r.Slot))
                {
                    uint already = consumedByInstance.GetValueOrDefault(row.InstanceId);
                    uint avail = row.Count > already ? row.Count - already : 0;
                    if (avail == 0) continue;
                    uint take = Math.Min(avail, remaining);
                    consumedByInstance[row.InstanceId] = already + take;
                    remaining -= take;
                    if (loc == 0) touchedOrdinary = true;
                    else if (loc is LocalItemRules.CommonInventoryLocation or LocalAccountMaterialInventory.Location) touchedCommon = true;
                    else if (loc == AccountCargoLocation) touchedAccountCargo = true;
                    if (remaining == 0) return true;
                }
            }
            return false;
        }

        if (!TryPlanMaterial(mat1Id, mat1Count) || !TryPlanMaterial(mat2Id, mat2Count))
        {
            error = 22;
            reason = "Insufficient account flag upgrade materials";
            return null;
        }

        var rowMap = LocalItemRules.All(before).ToDictionary(r => r.InstanceId);
        foreach (var (instanceId, count) in consumedByInstance)
            debits.Add(new LocalAssetDebit(instanceId, count, rowMap[instanceId]));

        // 规划金币扣除（优先角色背包金币，不足部分从账号金库金币补扣）
        long bagGoldTake = Math.Min(before.Gold, goldCost);
        long cargoGoldTake = goldCost - bagGoldTake;
        if (cargoGoldTake > before.AccountCargoGold)
        {
            error = 22;
            reason = "Insufficient gold for account flag upgrade";
            return null;
        }
        if (bagGoldTake > 0) touchedOrdinary = true;
        if (cargoGoldTake > 0) touchedAccountCargo = true;

        var nextAssets = LocalAssetMutations.PlanChange(
            account,
            before,
            debits.ToImmutable(),
            [],
            new LocalWalletChange(Gold: -bagGoldTake),
            debitTime: now);
        if (cargoGoldTake > 0)
        {
            nextAssets = nextAssets with { AccountCargoGold = checked(before.AccountCargoGold - cargoGoldTake) };
        }

        var nextAdventure = account.Adventure with { AccountFlag = nextFlag };
        error = 0;
        return new LocalClient110AccountFlagPlan(
            request,
            now,
            roll,
            succeeded,
            nextAdventure,
            character,
            nextAssets,
            touchedOrdinary,
            touchedCommon,
            touchedAccountCargo);
    }

    public static void ValidatePlan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalClient110AccountFlagPlan plan,
        Client110AccountFlagCatalog catalog)
    {
        var rebuilt = Plan(account, before, plan.Request, catalog, plan.At, plan.Roll, out _, out string reason);
        if (rebuilt is null
            || rebuilt.Succeeded != plan.Succeeded
            || !rebuilt.Adventure.Same(plan.Adventure)
            || !LocalItemRules.SameAssets(rebuilt.Assets, plan.Assets))
        {
            throw new InvalidDataException("Account flag upgrade plan mismatch: " + reason);
        }
    }
}

public sealed class LocalClient110AccountFlagExecutor(
    ILocalAssetsStore assets,
    ILocalClient110AccountFlagStore store,
    Client110AccountFlagCatalog catalog,
    ICommandExecutor inner,
    TimeProvider? time = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not LocalClient110AccountFlagUpgradeCommand request)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(int err, string reason) => new(
            "Client110AccountFlag",
            new LocalClient110AccountFlagOutcome(err, request.OperationType, request.Slot, false, account, null, null, Reason: reason));

        if (!LocalEntryRules.Owns(account, context.SessionId) || account.Selected is null)
            return Reject(3, "Session does not own selected character");

        var run = context.Snapshot.Get<LocalDungeonState>();
        var townScene = LocalChannelTownScene.CaptureTown(context, account);
        if (!LocalAssetsRules.CanMove(account, run, context.Snapshot.Get<LocalTownRecovery>(), townScene)
            || (run?.Current(account) == true && run.Phase != LocalDungeonPhase.Idle))
        {
            return Reject(19, "Account flag upgrade is only allowed in town or lobby");
        }

        try
        {
            var before = await assets.ReadAssetsAsync(account, token);
            int roll = request.DeterministicRoll ?? RandomNumberGenerator.GetInt32(0, 1_000_000);
            var now = (time ?? TimeProvider.System).GetUtcNow();
            var plan = LocalClient110AccountFlagRules.Plan(account, before, request, catalog, now, roll, out int err, out string reason);
            if (plan is null)
                return Reject(err, reason);

            var write = await store.PrepareAccountFlagUpgradeAsync(account, before, plan, catalog, token);
            try
            {
                var expected = LocalAssetsRules.ProposedGameplayAccount(account, before, plan.Character, write.ProposedAssets)
                    with { Adventure = plan.Adventure };
                if (!expected.Adventure.Same(write.ProposedAccount.Adventure)
                    || !LocalAssetsRules.SameAccountFacts(expected, write.ProposedAccount)
                    || !LocalAssetsRules.MatchesMaterialization(before, plan.Assets, write.ProposedAssets))
                {
                    throw new InvalidDataException("Account flag upgrade returned unrelated account or asset changes");
                }

                var success = new CommandEffect(
                    "Client110AccountFlag",
                    new LocalClient110AccountFlagOutcome(
                        0,
                        request.OperationType,
                        request.Slot,
                        plan.Succeeded,
                        write.ProposedAccount,
                        before,
                        write.ProposedAssets,
                        plan.TouchedOrdinaryBag,
                        plan.TouchedCommonInventory,
                        plan.TouchedAccountCargo,
                        Publish: true));
                return new("Client110AccountFlag", Prepared: new LocalDungeonPreparedEffect(write, success, Reject(3, "Commit failed")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (InvalidDataException ex) { return Reject(3, ex.Message); }
        catch (LocalEntryPersistenceException ex) { return Reject(3, ex.Message); }
    }
}
