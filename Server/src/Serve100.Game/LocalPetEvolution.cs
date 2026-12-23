using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPetEvolutionTarget(LocalSpecialTemplate Template, string Name);
public sealed record LocalPetEvolutionDefinition(LocalItemTemplate Source, ImmutableDictionary<uint, uint> Replacements, bool ResetLevel)
{
    public ImmutableHashSet<uint> EquipmentInputs { get; init; } = [];
    public ImmutableArray<(uint TemplateId, uint Weight)> EquipmentOutputs { get; init; } = [];
    public bool IsEquipmentConverter => !EquipmentInputs.IsEmpty && !EquipmentOutputs.IsDefaultOrEmpty;
}

public interface ILocalPetEvolutionCatalog
{
    LocalPetEvolutionDefinition? GetEvolution(uint id);
    LocalPetEvolutionTarget? GetTarget(uint id);
    LocalItemTemplate? GetEquipmentTemplate(uint id) => null;
}

public sealed record LocalPetEvolutionCommand(ushort Sequence, ushort SourceSlot, byte List, uint Reserved, uint Action, uint Argument0, uint Argument1) : SessionCommand
{
    public uint? ExpectedTargetTemplate {get;init;}
}
public sealed record LocalPetEvolutionPlan(LocalPetEvolutionCommand Request, long UsedAt, LocalCharacter Character, LocalAssetsSnapshot Assets,
    ILocalPetEvolutionCatalog Catalog, byte TargetLocation, ushort TargetSlot, LocalChannelTownScene? TownScene = null);

public enum LocalPetEvolutionStatus { Used, Replay, Rejected, LeaseLost, PersistenceFailure }
public sealed record LocalPetEvolutionReplay(Guid Owner, long Epoch, int CharacterId, LocalPetEvolutionCommand Request,
    long Revision, long AccountRevision, byte TargetLocation, ushort TargetSlot) : IModuleState;
public sealed record LocalPetEvolutionOutcome(LocalPetEvolutionStatus Result, LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets,
    string? Reason = null, LocalPetEvolutionReplay? Replay = null, byte TargetLocation = 0, ushort TargetSlot = 0) : IModuleOutcome
{
    public string Status => Result.ToString();
    public ImmutableArray<IModuleState> StateChanges => Result == LocalPetEvolutionStatus.Used && Assets is not null && Replay is not null ? [Account, Assets, Replay] : [];
}

public static class LocalPetEvolutionRules
{
    public const uint AutumnAuraTicket = 490713704;
    private const uint AutumnAuraBox = 490713667;

    public static bool IsAutumnAura(uint id) => id is >= 401590233 and <= 401590236;

    public static LocalSpecialAsset? FindTarget(LocalSpecialAssetsState state, LocalPetEvolutionDefinition definition, LocalPetEvolutionCommand request)
    {
        if (request.Argument0 is 3 or 7 && request.Argument1 <= ushort.MaxValue)
            return state.Items.SingleOrDefault(x => x.Location == (byte)request.Argument0 && x.Slot == (ushort)request.Argument1);
        if (request.Argument0 == 0 && request.Argument1 <= 159)
        {
            var bag = state.Items.SingleOrDefault(x => x.Location == 7 && x.Slot == (ushort)request.Argument1 && x.Pet is not null);
            if (bag is not null && definition.Replacements.ContainsKey(bag.Template.TemplateId)) return bag;
            if (request.Argument1 is 0 or 26)
            {
                var worn = state.Items.SingleOrDefault(x => x.Location == 3 && x.Slot == 26 && x.Pet is not null);
                if (worn is not null && definition.Replacements.ContainsKey(worn.Template.TemplateId)) return worn;
            }
            return bag;
        }
        return null;
    }

    public static LocalItemAsset? FindEquipmentTarget(LocalAssetsSnapshot assets, LocalPetEvolutionDefinition definition, LocalPetEvolutionCommand request)
    {
        var items = LocalItemRules.All(assets).Where(x => LocalItemQuickSlots.OpenInventory(x, assets)
            && definition.EquipmentInputs.Contains(x.Template.TemplateId)
            && (x.Template.Kind != LocalItemKind.Stackable || LocalItemRules.OrdinaryUsable(x))
            && !x.Attributes.DisjointRestricted && !x.Attributes.BanTransportStone && !x.Attributes.EpicExchangeInstance).ToArray();
        if (request.Argument0 == 0 && request.Argument1 <= ushort.MaxValue)
        {
            var byArg1 = items.SingleOrDefault(x => x.Slot == (ushort)request.Argument1);
            if (byArg1 is not null) return byArg1;
        }
        if (request.Argument0 > 0 && request.Argument0 <= ushort.MaxValue && request.Argument1 == 0)
        {
            var byArg0 = items.SingleOrDefault(x => x.Slot == (ushort)request.Argument0);
            if (byArg0 is not null) return byArg0;
        }
        // Never substitute another item when the selected slot is stale or invalid.
        return null;
    }

    public static LocalPetEvolutionPlan Plan(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalPetEvolutionCommand request,
        ILocalPetEvolutionCatalog catalog, long now, LocalChannelTownScene? townScene = null)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected ?? throw new InvalidDataException("Pet evolution requires a selected character");
        if (!LocalChannelTownScene.ReadyTownOrClient110Lobby(account, townScene) || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp == 0
            || now <= 0 || request.List != 0 || request.Reserved != 0)
            throw new InvalidDataException("Pet evolution requires a living town character and ordinary source list");
        var source = LocalItemRules.All(before).SingleOrDefault(x => x.Location == 0 && x.Slot == request.SourceSlot)
            ?? throw new InvalidDataException("Pet evolution source slot is empty");
        var definition = catalog.GetEvolution(source.Template.TemplateId)
            ?? throw new InvalidDataException("Pet evolution source is unavailable");
        if (source.Template.Kind != LocalItemKind.Stackable || !LocalItemRules.SameBoxSourceTemplate(source.Template, definition.Source)
            || !LocalItemQuickSlots.OpenInventory(source, before) || !LocalItemRules.OrdinaryUsable(source)
            || LocalFixedExpirationPolicy.IsExpired(source, now)
            || character.Level < source.Template.MinimumLevel || !LocalItemRules.PermitsJob(source.Template.UsableJobs, character.Job))
            throw new InvalidDataException("Pet evolution source identity or qualification changed");
        if (source.Template.TemplateId == AutumnAuraTicket)
        {
            // 2023 金秋券使用装扮栏指定的光环，产物为普通背包的自选礼盒。
            if (request.Argument0 != 1 || request.Argument1 >= 480 || request.ExpectedTargetTemplate is not { } id
                || !IsAutumnAura(id) || !definition.EquipmentInputs.Contains(id)
                || definition.EquipmentOutputs is not [(AutumnAuraBox, > 0)])
                throw new InvalidDataException("Autumn aura conversion requires a listed avatar and the single box reward");
            var avatars = character.Gameplay.SpecialAssets;
            LocalSpecialAssetsRules.Validate(avatars);
            var aura = avatars.Items.SingleOrDefault(x => x.Location == 1 && x.Slot == request.Argument1);
            if (aura is not { Avatar: not null, Template: { Kind: LocalSpecialItemKind.Avatar, WornSlot: 9 } }
                || aura.InstanceId == Guid.Empty || aura.Template.TemplateId != id
                || aura.Template.ResourceHash != catalog.GetTarget(id)?.Template.ResourceHash
                || aura.Attributes.Locked || aura.Attributes.Binding != 0 || LocalFixedExpirationPolicy.IsExpired(aura, now)
                || LocalFixedExpirationPolicy.EffectiveResourceExpiration(aura.Template) is { } expiry && expiry <= now)
                throw new InvalidDataException("Selected Autumn aura is unavailable or changed");
            if (catalog.GetEquipmentTemplate(AutumnAuraBox) is not
                { TemplateId: AutumnAuraBox, Kind: LocalItemKind.Stackable, FirstBagSlot: 65 } box)
                throw new InvalidDataException("Autumn aura box template is unavailable");
            var remaining = avatars with { Items = avatars.Items.Remove(aura) };
            LocalSpecialAssetsRules.Validate(remaining);
            var changed = character with { Gameplay = character.Gameplay with { SpecialAssets = remaining } };
            var assets = LocalAssetMutations.PlanChange(account, before, [new(source.InstanceId, 1, source)],
                [LocalGiftBoxRules.Grant(box, 1, DateTimeOffset.FromUnixTimeSeconds(now))], new());
            var received = assets.Items.Single(x => x.Location == 0 && x.Template.TemplateId == AutumnAuraBox
                && !before.Items.Any(old => old.InstanceId == x.InstanceId && old.Count == x.Count));
            return new(request, now, changed, assets, catalog, 0, received.Slot, townScene);
        }
        if (definition.IsEquipmentConverter)
        {
            var equipTarget = FindEquipmentTarget(before, definition, request)
                ?? throw new InvalidDataException("Equipment converter target is absent or ineligible");
            if(request.ExpectedTargetTemplate is {} expected && (request.Argument0!=0||equipTarget.Template.TemplateId!=expected))
                throw new InvalidDataException("Equipment transformation target identity changed");
            if (equipTarget.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(equipTarget, now))
                throw new InvalidDataException("Equipment converter target is locked or expired");
            var candidates = definition.EquipmentOutputs.Where(x => x.TemplateId != equipTarget.Template.TemplateId && x.Weight > 0).ToArray();
            if (candidates.Length == 0) throw new InvalidDataException("Equipment converter output pool is empty");
            ulong seed = unchecked((ulong)HashCode.Combine(account.OwnerGuid, before.Revision, equipTarget.InstanceId, request.Sequence));
            long totalWeight = candidates.Sum(x => (long)x.Weight);
            long roll = (long)(seed % (ulong)totalWeight);
            uint chosenId = candidates[^1].TemplateId;
            long acc = 0;
            foreach (var c in candidates) { acc += c.Weight; if (roll < acc) { chosenId = c.TemplateId; break; } }
            var outTemplate = catalog.GetEquipmentTemplate(chosenId)
                ?? throw new InvalidDataException("Equipment converter output template is unavailable");
            uint qSeed = (uint)((seed / 97u) % 999999990u) + 1u;
            var grant = outTemplate.Kind == LocalItemKind.Stackable
                ? LocalGiftBoxRules.Grant(outTemplate, 1, DateTimeOffset.FromUnixTimeSeconds(now))
                : new LocalAssetGrant(outTemplate, 1, new(qSeed, outTemplate.MaximumDurability));
            var eqAssets = LocalAssetMutations.PlanChange(account, before,
                [new(source.InstanceId, 1, source), new(equipTarget.InstanceId, 1, equipTarget)],
                [grant], new());
            // A one-item reward may merge into an existing stack. The first stack of
            // that template can be full and is not necessarily the changed slot.
            var previous = LocalItemRules.All(before).Where(row => row.Location == 0 && row.Template.TemplateId == chosenId)
                .ToDictionary(row => row.InstanceId, row => row.Count);
            var received = LocalItemRules.All(eqAssets).SingleOrDefault(row => row.Location == 0
                && row.Template.TemplateId == chosenId && row.Count > previous.GetValueOrDefault(row.InstanceId))
                ?? throw new InvalidDataException("Transformation result has no ordinary inventory destination");
            return new(request, now, character, eqAssets, catalog, 0, received.Slot, townScene);
        }
        var state = character.Gameplay.SpecialAssets;
        LocalSpecialAssetsRules.Validate(state);
        var target = FindTarget(state, definition, request)
            ?? throw new InvalidDataException("Pet evolution target slot is empty");
        if(request.ExpectedTargetTemplate is {} expectedPet && (request.Argument0!=target.Location||target.Template.TemplateId!=expectedPet))
            throw new InvalidDataException("Pet transformation target identity changed");
        if (target.Template.Kind != LocalSpecialItemKind.Pet || target.Pet is not { } detail || target.InstanceId == Guid.Empty
            || target.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(target, now)
            || LocalFixedExpirationPolicy.EffectiveResourceExpiration(target.Template) is { } targetResExp && targetResExp <= now
            || !definition.Replacements.TryGetValue(target.Template.TemplateId, out uint outputId))
            throw new InvalidDataException("Pet evolution target is not listed by this item");
        var inputDef = catalog.GetTarget(target.Template.TemplateId)
            ?? throw new InvalidDataException("Pet evolution input metadata is unavailable");
        var outputDef = catalog.GetTarget(outputId)
            ?? throw new InvalidDataException("Pet evolution output metadata is unavailable");
        if (target.Template.ResourceHash != inputDef.Template.ResourceHash
            || outputDef.Template.Kind != LocalSpecialItemKind.Pet || outputDef.Template.TemplateId == target.Template.TemplateId)
            throw new InvalidDataException("Pet evolution target resource changed");
        var nextAssets = LocalAssetsRules.Consume(account, before, new LocalAssetDebit(source.InstanceId, 1));
        byte[] core = target.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), outputDef.Template.TemplateId);
        byte binding = outputDef.Template.InitialSealed ? (byte)1 : (byte)0;
        core[13] = binding;
        string nextName = string.IsNullOrEmpty(detail.Name) || detail.Name == inputDef.Name ? outputDef.Name : detail.Name;
        var nextDetail = definition.ResetLevel
            ? detail with { Name = nextName, Level = 1, Exp = 0 }
            : detail with { Name = nextName };
        var evolved = target with
        {
            Template = outputDef.Template,
            Core153 = core.ToImmutableArray(),
            Attributes = target.Attributes with { Binding = binding },
            Pet = nextDetail
        };
        var nextSpecial = state with { Items = state.Items.Select(x => x.InstanceId == target.InstanceId ? evolved : x).ToImmutableArray() };
        LocalSpecialAssetsRules.Validate(nextSpecial);
        var nextCharacter = character with { Gameplay = character.Gameplay with { SpecialAssets = nextSpecial } };
        return new(request, now, nextCharacter, nextAssets, catalog, target.Location, target.Slot, townScene);
    }

    public static LocalCharacter RestoreDetails(LocalCharacter changed, LocalCharacter original)
        => changed with { Gameplay = changed.Gameplay with { SpecialAssets = original.Gameplay.SpecialAssets } };

    public static void ValidatePlan(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalPetEvolutionPlan plan)
    {
        var expected = Plan(account, before, plan.Request, plan.Catalog, plan.UsedAt, plan.TownScene);
        if (expected.TargetLocation != plan.TargetLocation || expected.TargetSlot != plan.TargetSlot
            || !LocalItemRules.SameAssets(expected.Assets, plan.Assets)
            || !LocalAssetsRules.SameAccountFacts(account with { Selected = expected.Character }, account with { Selected = plan.Character }))
            throw new InvalidDataException("Pet evolution plan changes unrelated identities or character facts");
        LocalAssetsRules.ValidateGameplayPlan(account, before, RestoreDetails(plan.Character, account.Selected!), plan.Assets, townScene: plan.TownScene);
    }
}

public sealed class LocalPetEvolutionExecutor(ILocalAssetsStore store, ILocalPetEvolutionCatalog catalog, ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not LocalPetEvolutionCommand use) return await inner.ExecuteAsync(command, context, token);
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPetEvolutionStatus status, string? reason = null)
            => new("LocalPetEvolution", new LocalPetEvolutionOutcome(status, account, assets, reason));
        if (!LocalEntryRules.Owns(account, context.SessionId)) return Reject(LocalPetEvolutionStatus.LeaseLost);
        var townScene = LocalChannelTownScene.CaptureTown(context, account) is { IsClient110Scene: true } lobby ? lobby : null;
        if (!LocalAssetsRules.CanMove(account, context.Snapshot.Get<LocalDungeonState>(), context.Snapshot.Get<LocalTownRecovery>(), townScene))
            return Reject(LocalPetEvolutionStatus.Rejected, "Pet evolution requires a ready town");
        try
        {
            assets = await store.ReadAssetsAsync(account, token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets, account);
            if (context.Snapshot.Get<LocalPetEvolutionReplay>() is { } replay && replay.Owner == account.OwnerGuid && replay.Epoch == account.Epoch
                && replay.CharacterId == account.Selected!.Id && replay.Request == use && replay.Revision == assets.Revision
                && replay.AccountRevision == assets.AccountRevision)
                return new("LocalPetEvolution", new LocalPetEvolutionOutcome(LocalPetEvolutionStatus.Replay, account, assets,
                    TargetLocation: replay.TargetLocation, TargetSlot: replay.TargetSlot));
            var plan = LocalPetEvolutionRules.Plan(account, assets, use, catalog, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), townScene);
            var write = await store.PreparePetEvolutionAsync(account, assets, plan, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, assets, plan.Character, plan.Assets);
                var next = write.ProposedAccount;
                var saved = write.ProposedAssets;
                var success = new CommandEffect("LocalPetEvolution", new LocalPetEvolutionOutcome(
                    LocalPetEvolutionStatus.Used, next, saved,
                    Replay: new(next.OwnerGuid, next.Epoch, next.Selected!.Id, use, saved.Revision, saved.AccountRevision,
                        plan.TargetLocation, plan.TargetSlot),
                    TargetLocation: plan.TargetLocation, TargetSlot: plan.TargetSlot));
                return new("LocalPetEvolution", Prepared: new LocalDungeonPreparedEffect(write, success, Reject(LocalPetEvolutionStatus.PersistenceFailure, "Commit rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Reject(LocalPetEvolutionStatus.LeaseLost); }
        catch (LocalEntryPersistenceException ex) { return Reject(LocalPetEvolutionStatus.PersistenceFailure, ex.Phase); }
        catch (InvalidDataException ex) { return Reject(LocalPetEvolutionStatus.Rejected, ex.Message); }
    }
}
