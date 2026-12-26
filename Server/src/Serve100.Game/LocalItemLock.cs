using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalItemLockOperation { Lock, Unlock, CancelUnlock }

public sealed record LocalClient110ItemLockCommand(byte List, ushort Slot, LocalItemLockOperation Operation, long NowUnix) : SessionCommand;
public sealed record LocalClient110ItemLockExpireCommand(long NowUnix) : SessionCommand;

public static class LocalItemLockRules
{
    // 110CN 单机/私服安全锁解锁倒计时（60 秒），既还原完整解锁倒计时与取消解锁流程，又无需等待 72 小时。
    public const uint UnlockDelaySeconds = 60;

    internal static LocalItemAsset WithoutItemLock(LocalItemAsset row)
        => row.Attributes.Locked || row.Attributes.UnlockAt is not null
            ? row with { Attributes = row.Attributes with { Locked = false, UnlockAt = null } }
            : row;

    public static bool IsOnlyItemLockChange(LocalItemAsset old, LocalItemAsset row)
    {
        if (old.InstanceId == Guid.Empty || old.InstanceId != row.InstanceId
            || old.Location != row.Location || old.Slot != row.Slot)
            return false;
        if (old.Attributes.Locked == row.Attributes.Locked && old.Attributes.UnlockAt == row.Attributes.UnlockAt)
            return false;
        return LocalItemRules.Same(
            old with { Attributes = old.Attributes with { Locked = row.Attributes.Locked, UnlockAt = row.Attributes.UnlockAt } },
            row);
    }

    public static bool IsOnlySpecialItemLockChange(LocalSpecialAsset old, LocalSpecialAsset row)
    {
        if (old.InstanceId == Guid.Empty || old.InstanceId != row.InstanceId
            || old.Location != row.Location || old.Slot != row.Slot)
            return false;
        if (old.Attributes.Locked == row.Attributes.Locked && old.Attributes.UnlockAt == row.Attributes.UnlockAt)
            return false;
        return LocalSpecialAssetsRules.Same(
            old with { Attributes = old.Attributes with { Locked = row.Attributes.Locked, UnlockAt = row.Attributes.UnlockAt } },
            row);
    }

    public static bool IsSupportedOrdinaryList(byte list)
        => list is 0 or 2 or 3 or 7 or 12 or 47 or LocalItemRules.ExtendedPersonalCargoLocation;

    public static bool IsSpecialLockTarget(LocalCharacter character, byte list, ushort slot)
        => list is 1 or 3 or 7 or 46
           && character.Gameplay.SpecialAssets.Items.Any(item => item.Location == list && item.Slot == slot);

    private static (bool Locked, long? UnlockAt) ApplyOperation(
        bool currentLocked,
        long? currentUnlockAt,
        LocalItemLockOperation operation,
        long nowUnix)
    {
        switch (operation)
        {
            case LocalItemLockOperation.Lock:
                if (currentLocked)
                    throw new InvalidDataException("Item is already locked");
                return (true, null);

            case LocalItemLockOperation.Unlock:
                if (!currentLocked)
                    throw new InvalidDataException("Item is not locked");
                if (currentUnlockAt is { } existing)
                {
                    if (existing <= nowUnix)
                        return (false, null); // 已到期，立即解锁
                    throw new InvalidDataException("Item unlock is already in progress");
                }
                return (true, checked(nowUnix + UnlockDelaySeconds));

            case LocalItemLockOperation.CancelUnlock:
                if (!currentLocked || currentUnlockAt is null)
                    throw new InvalidDataException("Item is not in unlocking state");
                return (true, null);

            default:
                throw new InvalidDataException("Unsupported item lock operation");
        }
    }

    public static (LocalAssetsSnapshot Next, long? UnlockAt, bool ImmediatelyUnlocked) PlanOrdinary(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalClient110ItemLockCommand command)
    {
        LocalAssetsRules.Validate(before, account);
        if (!IsSupportedOrdinaryList(command.List))
            throw new InvalidDataException("Unsupported item lock container");

        var all = LocalItemRules.All(before);
        var target = all.SingleOrDefault(item => item.Location == command.List && item.Slot == command.Slot)
            ?? throw new InvalidDataException("Item lock target is absent");

        var (nextLocked, nextUnlockAt) = ApplyOperation(target.Attributes.Locked, target.Attributes.UnlockAt, command.Operation, command.NowUnix);
        var updated = target with { Attributes = target.Attributes with { Locked = nextLocked, UnlockAt = nextUnlockAt } };
        var next = LocalItemRules.WithItems(before, all.Select(row => row.InstanceId == target.InstanceId ? updated : row))
            with { Revision = checked(before.Revision + 1), LastMove = null };
        return (next, nextUnlockAt, command.Operation == LocalItemLockOperation.Unlock && !nextLocked);
    }

    public static (LocalCharacter NextCharacter, long? UnlockAt, bool ImmediatelyUnlocked) PlanSpecial(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalClient110ItemLockCommand command)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected ?? throw new InvalidDataException("Item lock requires a selected character");
        var items = character.Gameplay.SpecialAssets.Items;
        var target = items.SingleOrDefault(item => item.Location == command.List && item.Slot == command.Slot)
            ?? throw new InvalidDataException("Special item lock target is absent");

        var (nextLocked, nextUnlockAt) = ApplyOperation(target.Attributes.Locked, target.Attributes.UnlockAt, command.Operation, command.NowUnix);
        var updated = target with { Attributes = target.Attributes with { Locked = nextLocked, UnlockAt = nextUnlockAt } };
        var nextSpecial = character.Gameplay.SpecialAssets with
        {
            Items = items.Select(row => row.InstanceId == target.InstanceId ? updated : row).ToImmutableArray()
        };
        LocalSpecialAssetsRules.Validate(nextSpecial);
        var nextCharacter = character with { Gameplay = character.Gameplay with { SpecialAssets = nextSpecial } };
        return (nextCharacter, nextUnlockAt, command.Operation == LocalItemLockOperation.Unlock && !nextLocked);
    }

    public static bool HasExpiredUnlock(LocalAccountSnapshot? account, LocalAssetsSnapshot? assets, long nowUnix)
    {
        if (account?.Selected is not { } selected)
            return false;
        if (assets is not null && assets.BelongsTo(account))
        {
            foreach (var item in LocalItemRules.All(assets))
            {
                if (item.Attributes.Locked && item.Attributes.UnlockAt is { } at && at <= nowUnix)
                    return true;
            }
        }
        foreach (var special in selected.Gameplay.SpecialAssets.Items)
        {
            if (special.Attributes.Locked && special.Attributes.UnlockAt is { } at && at <= nowUnix)
                return true;
        }
        return false;
    }

    public static (LocalCharacter Character, LocalAssetsSnapshot Assets, ImmutableArray<(byte List, ushort Slot)> Unlocked) PlanExpire(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        long nowUnix)
    {
        var character = account.Selected ?? throw new InvalidDataException("Item lock expiry requires a selected character");
        var unlocked = ImmutableArray.CreateBuilder<(byte List, ushort Slot)>();

        var all = LocalItemRules.All(before);
        bool ordinaryChanged = false;
        var nextOrdinaryList = new List<LocalItemAsset>(all.Length);
        foreach (var item in all)
        {
            if (item.Attributes.Locked && item.Attributes.UnlockAt is { } at && at <= nowUnix)
            {
                nextOrdinaryList.Add(item with { Attributes = item.Attributes with { Locked = false, UnlockAt = null } });
                unlocked.Add((item.Location, item.Slot));
                ordinaryChanged = true;
            }
            else
            {
                nextOrdinaryList.Add(item);
            }
        }

        var specialItems = character.Gameplay.SpecialAssets.Items;
        bool specialChanged = false;
        var nextSpecialBuilder = ImmutableArray.CreateBuilder<LocalSpecialAsset>(specialItems.Length);
        foreach (var item in specialItems)
        {
            if (item.Attributes.Locked && item.Attributes.UnlockAt is { } at && at <= nowUnix)
            {
                nextSpecialBuilder.Add(item with { Attributes = item.Attributes with { Locked = false, UnlockAt = null } });
                unlocked.Add((item.Location, item.Slot));
                specialChanged = true;
            }
            else
            {
                nextSpecialBuilder.Add(item);
            }
        }

        if (!ordinaryChanged && !specialChanged)
            return (character, before, []);

        var nextCharacter = specialChanged
            ? character with { Gameplay = character.Gameplay with { SpecialAssets = character.Gameplay.SpecialAssets with { Items = nextSpecialBuilder.ToImmutable() } } }
            : character;
        var nextAssets = ordinaryChanged
            ? LocalItemRules.WithItems(before, nextOrdinaryList) with { Revision = checked(before.Revision + 1), LastMove = null }
            : before;
        return (nextCharacter, nextAssets, unlocked.ToImmutable());
    }
}
