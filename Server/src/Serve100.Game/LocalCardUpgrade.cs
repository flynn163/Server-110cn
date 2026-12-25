using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCardUpgradeDefinition(byte Rarity, ImmutableArray<byte> Levels, string ResourceHash);
public interface ILocalCardUpgradeCatalog
{
    LocalCardUpgradeDefinition? Find(uint templateId);
    byte Chance(byte rarity, int materials);
}
public sealed record LocalCardUpgradeCommand(ushort Sequence, ushort TargetSlot, ImmutableArray<ushort> MaterialSlots) : SessionCommand;
public sealed record LocalCardUpgradePlan(LocalCardUpgradeCommand Request, LocalAssetsSnapshot Assets,
    LocalAssetsSnapshot Debited, ILocalCardUpgradeCatalog Catalog, long At, int Roll, bool Upgraded,
    uint TemplateId, byte Level, ushort ResultSlot)
{
    public long? Deadline { get; init; }
}

public static class LocalCardUpgradeRules
{
    public static LocalCardUpgradePlan Plan(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalCardUpgradeCommand request, ILocalCardUpgradeCatalog catalog, long at, Func<int> roll)
    {
        LocalEquipmentCraftRules.RequireTown(account);
        LocalAssetsRules.Validate(before,account);
        if (request.MaterialSlots.IsDefaultOrEmpty || request.MaterialSlots.Length > 4)
            throw Reject("Invalid card material count");
        var rows = before.Items.Where(row => row.Location == 0).ToDictionary(row => row.Slot);
        var target = Find(request.TargetSlot);
        var definition = Qualify(target);
        byte level = target.Attributes.EnchantUpgradeCount;
        if (!definition.Levels.Contains(level) || level == byte.MaxValue || !definition.Levels.Contains((byte)(level + 1)))
            throw Reject("Card has no further upgrade stage");
        byte chance = catalog.Chance(definition.Rarity, request.MaterialSlots.Length);
        if (chance == 0 || chance > 100)
            throw Reject("Material count is unavailable for this card rarity");

        var debits = request.MaterialSlots.GroupBy(slot => slot).Select(group =>
        {
            var material = Find(group.Key);
            if (material.Attributes.EnchantUpgradeCount != 0)
                throw Reject("Upgraded cards cannot be used as upgrade materials");
            if (Qualify(material).Rarity != definition.Rarity || (uint)group.Count() + (group.Key == request.TargetSlot ? 1u : 0u) > material.Count)
                throw Reject("Card material rarity or quantity differs");
            return new LocalAssetDebit(material.InstanceId, checked((uint)group.Count()), material);
        }).ToImmutableArray();
        var debited = LocalAssetMutations.PlanChange(account,before,debits,[],new(),
            debitTime:DateTimeOffset.FromUnixTimeSeconds(at));

        // Reserve a destination before rolling so no outcome permits a free retry.
        var (upgraded, resultSlot) = Improve(debited,target,(byte)(level+1));
        int sampled = chance == 100 ? 0 : roll();
        if (sampled is < 0 or >= 100)
            throw Reject("Card upgrade roll out of range");
        bool success = sampled < chance;
        return new(request,success?upgraded:debited,debited,catalog,at,sampled,success,target.Template.TemplateId,
            success?(byte)(level+1):level,success?resultSlot:target.Slot)
        {
            Deadline = request.MaterialSlots.Append(target.Slot).Select(slot => rows[slot].Attributes.ExpiresAt).Min()
        };

        LocalItemAsset Find(ushort slot) => rows.TryGetValue(slot,out var item) ? item : throw Reject("Card slot is empty");

        LocalCardUpgradeDefinition Qualify(LocalItemAsset item)
        {
            var policy = item.Template.Kind == LocalItemKind.Stackable ? catalog.Find(item.Template.TemplateId) : null;
            if (policy is null || policy.ResourceHash != item.Template.ResourceHash || item.Raw119.Length != 119
                || item.Raw119[18] != item.Attributes.EnchantUpgradeCount
                || item.Attributes.ExpiresAt is {} expiry && expiry <= at
                || !LocalItemRules.OrdinaryCore(WithLevel(item,0)))
                throw Reject("Item is not a supported unlocked monster card");
            return policy;
        }
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCardUpgradePlan plan)
    {
        var expected = Plan(account,before,plan.Request,plan.Catalog,plan.At,() => plan.Roll);
        if (expected.Deadline != plan.Deadline || expected.Upgraded != plan.Upgraded || expected.TemplateId != plan.TemplateId || expected.Level != plan.Level
            || expected.ResultSlot != plan.ResultSlot || expected.Roll != plan.Roll
            || !LocalItemRules.SameAssets(expected.Assets,plan.Assets) || !LocalItemRules.SameAssets(expected.Debited,plan.Debited))
            throw new InvalidDataException("Card upgrade plan differs from the complete asset transition");
    }

    private static (LocalAssetsSnapshot Assets, ushort Slot) Improve(LocalAssetsSnapshot debited, LocalItemAsset target, byte level)
    {
        var rows = debited.Items.ToList();
        int source = rows.FindIndex(row => row.InstanceId == target.InstanceId);
        var remaining = rows[source];
        var upgraded = WithLevel(target, level) with { Count = 1 };
        LocalItemRules.Validate(upgraded,debited,pending:true);
        ushort first = LocalItemRules.BagFirstSlot(target.Template), last = LocalItemRules.BagLastSlot(target,debited);
        int merge = rows.FindIndex(row => row.Location == 0 && row.Slot >= first && row.Slot <= last
            && row.Count < LocalItemRules.StackCapacity(row.Template) && LocalItemRules.CanReceiveStack(row, upgraded));
        if (merge >= 0)
        {
            var existing = rows[merge];
            rows[merge] = existing with { Count = existing.Count + 1 };
            if (remaining.Count == 1)
                rows.RemoveAt(source);
            else
                rows[source] = remaining with { Count = remaining.Count - 1 };
            return (debited with {Items = rows.ToImmutableArray()}, existing.Slot);
        }

        if (remaining.Count == 1)
        {
            rows[source] = upgraded;
            return (debited with {Items = rows.ToImmutableArray()}, target.Slot);
        }

        rows[source] = remaining with { Count = remaining.Count - 1 };

        int slot = Enumerable.Range(first,last-first+1)
            .FirstOrDefault(candidate => rows.All(row => row.Location != 0 || row.Slot != candidate), -1);
        if (slot < 0)
            throw new InvalidDataException("Card inventory is full");
        upgraded = upgraded with { Slot = checked((ushort)slot), InstanceId = Guid.Empty };
        LocalItemRules.Validate(upgraded,debited,pending:true);
        rows.Add(upgraded);
        return (debited with {Items = rows.ToImmutableArray()}, upgraded.Slot);
    }

    private static LocalItemAsset WithLevel(LocalItemAsset row, byte level) => row with
    {
        Attributes = row.Attributes with { EnchantUpgradeCount = level },
        Raw119 = row.Raw119.SetItem(18, level)
    };

    private static InvalidDataException Reject(string message) => new(message);
}

public sealed record LocalCardUpgradeOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets = null,
    LocalAssetsSnapshot? Before = null, LocalCardUpgradePlan? Plan = null, string? Reason = null,
    bool LeaseLost = false) : IModuleOutcome
{
    public string Status => Plan is null ? "Rejected" : Plan.Upgraded ? "Upgraded" : "RolledFailure";
    public ImmutableArray<IModuleState> StateChanges => Assets is null ? [] : [Account,Assets];
}

public sealed class LocalCardUpgradeExecutor(ILocalAssetsStore store, ILocalCardUpgradeCatalog catalog,
    ICommandExecutor inner, Func<int>? roll = null, Func<long>? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if (command is not LocalCardUpgradeCommand request) return await inner.ExecuteAsync(command,context,token);
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,bool leaseLost = false) =>
            new("LocalCardUpgrade",new LocalCardUpgradeOutcome(account, Reason:reason,LeaseLost:leaseLost));

        if (!LocalEntryRules.Owns(account,context.SessionId)) return Reject("Card upgrade account lease lost",leaseLost:true);
        if (!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject("Card upgrade requires a ready town");
        try
        {
            var before = await store.ReadAssetsAsync(account,token);
            var plan = LocalCardUpgradeRules.Plan(account,before,request,catalog,
                clock?.Invoke() ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),roll ?? (() => Random.Shared.Next(100)));
            var write = await store.PrepareCardUpgradeAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,plan.Assets);
                var applied = new CommandEffect("LocalCardUpgrade",
                    new LocalCardUpgradeOutcome(write.ProposedAccount,write.ProposedAssets,before,plan));
                return new("LocalCardUpgrade",Prepared:new LocalDungeonPreparedEffect(write,applied,Reject("Commit rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Reject("Card upgrade account lease lost",leaseLost:true); }
        catch (LocalEntryPersistenceException ex) { return Reject(ex.Phase); }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return Reject(ex.Message); }
    }
}
