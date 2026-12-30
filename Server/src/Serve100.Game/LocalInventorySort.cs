using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventorySortCommand(uint Category,uint Order) : SessionCommand
{public uint List {get;init;}}

/// <summary>110CN 原生 C20 槽位置换表整理命令：positions[oldSlot] = newSlot。</summary>
public sealed record LocalClient110PermutationSortCommand(byte List,byte Category,ImmutableArray<ushort> Positions) : SessionCommand;

public sealed record LocalClient110BagSortLockCommand(byte List, ushort Slot, bool Locked) : SessionCommand;

public sealed record LocalInventorySortSource(uint TemplateId,bool Equipment,string ResourceHash);
public sealed record LocalInventorySortMetadata(int Grade,string Type,ushort? EmblemColor=null);
public interface ILocalInventorySortCatalog
{LocalInventorySortMetadata? Get(LocalInventorySortSource source);}

public static class LocalInventorySortRules
{
    // Native 110CN row +0x60 maps to the flag skipped by inventory auto-sort.
    internal const int Client110BagSortLockOffset = 0x60;

    internal static bool IsBagSortLockContainer(byte list)
        => list is 0 or 2 or 7 or 12 or 47 or 48 or LocalItemRules.ExtendedPersonalCargoLocation;

    internal static bool IsSpecialBagSortLockContainer(byte list, ushort slot)
        => list is 1 or 46 || (list == 7 && slot < 216);

    internal static bool IsOnlySpecialBagSortLockChange(LocalSpecialAsset oldRow, LocalSpecialAsset newRow)
        => oldRow.InstanceId == newRow.InstanceId
           && oldRow.Location == newRow.Location
           && oldRow.Slot == newRow.Slot
           && oldRow.Template == newRow.Template
           && oldRow.Attributes == newRow.Attributes
           && IsSpecialBagSortLockContainer(oldRow.Location, oldRow.Slot)
           && oldRow.Core153.Length == 153
           && newRow.Core153.Length == 153
           && oldRow.Core153[Client110BagSortLockOffset] <= 1
           && newRow.Core153[Client110BagSortLockOffset] <= 1
           && LocalItemRules.Bytes(
               oldRow.Core153.SetItem(Client110BagSortLockOffset, newRow.Core153[Client110BagSortLockOffset]),
               newRow.Core153)
           && (oldRow.Avatar is null && newRow.Avatar is null
               || oldRow.Avatar is { } a && newRow.Avatar is { } b
                  && a.DetailId == b.DetailId && a.Option == b.Option
                  && LocalItemRules.Bytes(a.Sockets, b.Sockets) && LocalItemRules.Bytes(a.Colors, b.Colors))
           && oldRow.Pet == newRow.Pet
           && oldRow.Artifact == newRow.Artifact
           && oldRow.Rune == newRow.Rune
           && oldRow.RuneStone == newRow.RuneStone;

    internal static bool IsOnlyBagSortLockChange(LocalItemAsset oldRow, LocalItemAsset newRow)
        => oldRow.InstanceId == newRow.InstanceId
           && oldRow.Location == newRow.Location
           && oldRow.Slot == newRow.Slot
           && oldRow.Count == newRow.Count
           && oldRow.Template == newRow.Template
           && oldRow.Attributes == newRow.Attributes
           && IsBagSortLockContainer(oldRow.Location)
           && oldRow.Raw119.Length == 119
           && newRow.Raw119.Length == 119
           && oldRow.Raw119[Client110BagSortLockOffset] <= 1
           && newRow.Raw119[Client110BagSortLockOffset] <= 1
           && LocalItemRules.Bytes(
               oldRow.Raw119.SetItem(Client110BagSortLockOffset, newRow.Raw119[Client110BagSortLockOffset]),
               newRow.Raw119)
           && LocalItemRules.Bytes(oldRow.Detail, newRow.Detail);

    public static bool HasBagSortLock(LocalItemAsset row)
        => row.Raw119.Length == 119 && row.Raw119[Client110BagSortLockOffset] == 1;

    internal static LocalItemAsset WithoutBagSortLock(LocalItemAsset row)
        => HasBagSortLock(row)
            ? row with { Raw119 = row.Raw119.SetItem(Client110BagSortLockOffset, 0) }
            : row;

    public static LocalAssetsSnapshot PlanClient110BagSortLock(
        LocalAssetsSnapshot before, LocalClient110BagSortLockCommand command)
    {
        if (!IsBagSortLockContainer(command.List))
            throw new InvalidDataException("Unsupported 110CN bag sorting lock container");
        if (command.List == 2 && command.Slot >= before.PersonalCargoCapacity)
            throw new InvalidDataException("Personal cargo sorting lock slot is outside the open capacity");
        if (command.List == 12 && command.Slot >= before.AccountCargoCapacity)
            throw new InvalidDataException("Account cargo sorting lock slot is outside the open capacity");
        if (command.List == LocalItemRules.ExtendedPersonalCargoLocation
            && command.Slot >= before.ExtendedPersonalCargoCapacity)
            throw new InvalidDataException("Extended personal cargo sorting lock slot is outside the open capacity");

        var rows = LocalItemRules.All(before);
        var item = rows.SingleOrDefault(row => row.Location == command.List && row.Slot == command.Slot);
        if (item is null || item.Raw119.Length != 119)
            throw new InvalidDataException("No current item in the requested bag slot");

        byte value = command.Locked ? (byte)1 : (byte)0;
        if (item.Raw119[Client110BagSortLockOffset] == value)
            return before;

        var updated = item with { Raw119 = item.Raw119.SetItem(Client110BagSortLockOffset, value) };
        return LocalItemRules.WithItems(before, rows.Select(row => row.InstanceId == item.InstanceId ? updated : row))
            with { Revision = checked(before.Revision + 1) };
    }

    public static LocalCharacter PlanClient110SpecialBagSortLock(
        LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalClient110BagSortLockCommand command)
    {
        LocalAssetsRules.Validate(before, account);
        if (!IsSpecialBagSortLockContainer(command.List, command.Slot))
            throw new InvalidDataException("Unsupported 110CN special bag sorting lock container");
        var character = account.Selected ?? throw new InvalidDataException("No selected character");
        var state = character.Gameplay.SpecialAssets;
        LocalSpecialAssetsRules.Validate(state);

        var item = state.Items.SingleOrDefault(row => row.Location == command.List && row.Slot == command.Slot);
        if (item is null || item.Core153.Length != 153)
            throw new InvalidDataException("No current item in the requested special bag slot");

        byte value = command.Locked ? (byte)1 : (byte)0;
        if (item.Core153[Client110BagSortLockOffset] == value)
            return character;

        var updated = item with { Core153 = item.Core153.SetItem(Client110BagSortLockOffset, value) };
        var next = state with { Items = state.Items.Select(row => row.InstanceId == item.InstanceId ? updated : row).ToImmutableArray() };
        LocalSpecialAssetsRules.Validate(next);
        return character with { Gameplay = character.Gameplay with { SpecialAssets = next } };
    }

    public static IEnumerable<LocalInventorySortSource> MetadataSources(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalInventorySortCommand command)
    {
        if(command.Order==0||command.List==46)return [];
        if(command.List==1)return account.Selected?.Gameplay.SpecialAssets.Items.Where(r=>r.Location==1)
            .Select(r=>new LocalInventorySortSource(r.Template.TemplateId,true,r.Template.ResourceHash))??[];
        ushort first=command.Category switch {1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,_=>ushort.MaxValue};
        return LocalItemRules.All(assets).Where(r=>r.Location==command.List&&(command.List!=0||r.Template.FirstBagSlot==first))
            .Select(r=>new LocalInventorySortSource(r.Template.TemplateId,r.Template.Kind!=LocalItemKind.Stackable,r.Template.ResourceHash));
    }
    private static LocalInventorySortMetadata Metadata(uint id,bool equipment,string hash,ILocalInventorySortCatalog? catalog)
        =>catalog?.Get(new(id,equipment,hash))??throw new InvalidDataException("Sort metadata is unavailable or differs from the saved template");
    private static ushort Part(LocalItemAsset row)=>row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative
        ?row.Template.WornSlot:throw new InvalidDataException("Equipment has no verified native part for sorting");
    private static IEnumerable<LocalItemAsset> OrderOrdinary(IEnumerable<LocalItemAsset> rows,LocalInventorySortCommand command,ILocalInventorySortCatalog? catalog)
    {
        LocalInventorySortMetadata Info(LocalItemAsset row)=>Metadata(row.Template.TemplateId,row.Template.Kind!=LocalItemKind.Stackable,row.Template.ResourceHash,catalog);
        var ordered=command.Order switch
        {
            0 when command.List is 2 or 12=>rows.OrderBy(r=>r.Template.FirstBagSlot).ThenBy(r=>r.Template.TemplateId),
            0=>rows.OrderBy(r=>r.Slot),
            1 or 9=>rows.OrderByDescending(r=>Info(r).Grade).ThenBy(r=>r.Template.TemplateId),
            2=>rows.OrderByDescending(r=>r.Template.MinimumLevel).ThenBy(r=>r.Template.TemplateId),
            3 when command.Category==1=>rows.OrderBy(Part).ThenBy(r=>r.Template.TemplateId),
            3 or 5 or 6=>rows.OrderBy(r=>Info(r).Type,StringComparer.Ordinal).ThenBy(r=>r.Template.TemplateId),
            4=>rows.OrderBy(r=>r.Attributes.ExpiresAt??long.MaxValue).ThenBy(r=>r.Template.TemplateId),
            10=>rows.OrderBy(r=>Info(r).EmblemColor??throw new InvalidDataException("Emblem color is not prepared")).ThenBy(r=>r.Template.TemplateId),
            _=>throw new InvalidDataException("Inventory sort order is not supported")
        };
        return ordered.ThenBy(r=>r.Slot);
    }
    private static void ValidateOrder(LocalInventorySortCommand command)
    {
        bool valid=command.List is 2 or 12?command.Category==20&&command.Order==0:command.List==0&&command.Category switch
        {
            1=>command.Order is 0 or 1 or 2 or 3,
            2=>command.Order is 0 or 3 or 4,
            3=>command.Order is 0 or 6,
            4=>command.Order==0,
            9=>command.Order is 0 or 9 or 10,
            10=>command.Order is 0 or 1 or 5,
            _=>false
        };
        if(!valid)throw new InvalidDataException("Inventory sort category or order is not supported");
    }
    public static LocalCharacter PlanSpecial(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command,ILocalInventorySortCatalog? catalog=null)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("No selected character");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var kind=(command.List,command.Category) switch
        {
            (1,8)=>LocalSpecialItemKind.Avatar,
            (7,6)=>LocalSpecialItemKind.Pet,
            (46,19)=>LocalSpecialItemKind.RuneTotem,
            (46,18)=>LocalSpecialItemKind.RuneStone,
            _=>throw new InvalidDataException("Special inventory sort category is not supported")
        };
        bool valid=kind switch
        {
            LocalSpecialItemKind.Avatar=>command.Order is 0 or 1 or 3,
            LocalSpecialItemKind.Pet=>command.Order==0,
            LocalSpecialItemKind.RuneTotem=>command.Order is 0 or 1 or 2,
            LocalSpecialItemKind.RuneStone=>command.Order is 0 or 1 or 2 or 8,
            _=>false
        };
        if(!valid)
            throw new InvalidDataException("Special inventory sort order is not supported");
        var bag=LocalSpecialAssetsRules.Bag(kind,state.AvatarExpansion);
        var selected=state.Items.Where(r=>r.Location==bag.List&&r.Slot>=bag.First&&r.Slot<=bag.Last).OrderBy(r=>r.Slot).ToArray();
        if(selected.Any(r=>r.Template.Kind!=kind))
            throw new InvalidDataException("Special inventory sort contains an incompatible page; project the saved inventory first");
        var occupied=selected.Where(r=>r.Attributes.Locked).Select(r=>r.Slot).ToHashSet();
        var destinations=new Dictionary<Guid,ushort>();int slot=bag.First;
        var movable=selected.Where(r=>!r.Attributes.Locked);
        var ordered=command.Order switch
        {
            0=>movable.OrderBy(r=>r.Slot),
            1=>movable.OrderByDescending(r=>kind switch
                {LocalSpecialItemKind.RuneTotem=>r.Template.Rune!.Rarity,LocalSpecialItemKind.RuneStone=>r.Template.RuneStone!.Rarity,
                    _=>Metadata(r.Template.TemplateId,true,r.Template.ResourceHash,catalog).Grade}).ThenBy(r=>r.Template.TemplateId),
            2=>movable.OrderByDescending(r=>r.Template.MinimumLevel).ThenBy(r=>r.Template.TemplateId),
            3=>movable.OrderBy(r=>r.Template.WornSlot).ThenBy(r=>r.Template.TemplateId),
            8=>movable.OrderBy(r=>r.Template.RuneStone!.Camp).ThenBy(r=>r.Template.TemplateId),
            _=>throw new InvalidDataException("Special inventory sort order is not supported")
        };
        foreach(var row in ordered.ThenBy(r=>r.Slot))
        {
            while(occupied.Contains(checked((ushort)slot)))slot++;
            if(slot>bag.Last)throw new InvalidDataException("Special inventory sort exceeds capacity");
            if(row.Slot!=slot)destinations.Add(row.InstanceId,checked((ushort)slot));
            slot++;
        }
        if(destinations.Count==0)return character;
        var next=state with {Items=state.Items.Select(r=>destinations.TryGetValue(r.InstanceId,out var to)?r with {Slot=to}:r).ToImmutableArray()};
        LocalSpecialAssetsRules.Validate(next);
        return character with {Gameplay=character.Gameplay with {SpecialAssets=next}};
    }
    // Native ordinary tabs: equipment, consumables, materials, quests, professions.
    // Sorting compacts slots. Only explicitly supported golden books coalesce in the consumables tab.
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalInventorySortCommand command,ILocalInventorySortCatalog? catalog=null)
    {
        LocalAssetsRules.Validate(before,account);
        ValidateOrder(command);
        ushort first,last;
        if(command.List is 2 or 12)
        {
            ushort capacity=command.List==2?before.PersonalCargoCapacity:before.AccountCargoCapacity;
            if(capacity==0)throw new InvalidDataException("Cargo is not open");
            first=0;last=checked((ushort)(capacity-1));
        }
        else
        {
            first=command.Category switch {1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,
                _=>throw new InvalidDataException("Inventory sort category is not supported")};
            last=command.Category==9?(ushort)360:Math.Min(checked((ushort)(first+31+before.BagExpansion)),checked((ushort)(first+55)));
        }
        var all=LocalItemRules.All(before);
        var selected=all.Where(row=>row.Location==command.List&&row.Slot>=first&&row.Slot<=last).OrderBy(row=>row.Slot).ToArray();
        if(command.List==0&&selected.Any(row=>row.Template.FirstBagSlot!=first||row.Template.LastBagSlot!=(command.Category==9?360:first+55)||LocalSharedMaterialRules.IsShared(row)))
            throw new InvalidDataException("Inventory sort contains an incompatible category");
        var quantities=command.List==0&&command.Category==2?LocalGoldenAmplificationBooks.Pack(selected):new Dictionary<Guid,uint>();
        var occupied=selected.Where(row=>row.Attributes.Locked).Select(row=>row.Slot).ToHashSet();
        var destinations=new Dictionary<Guid,ushort>();int slot=first;
        foreach(var row in OrderOrdinary(selected.Where(row=>!row.Attributes.Locked&&quantities.GetValueOrDefault(row.InstanceId,row.Count)>0),command,catalog))
        {
            while(occupied.Contains(checked((ushort)slot)))slot++;
            if(slot>last)throw new InvalidDataException("Inventory sort exceeds category capacity");
            if(row.Slot!=slot)destinations.Add(row.InstanceId,checked((ushort)slot));
            slot++;
        }
        if(destinations.Count==0&&quantities.Count==0)return before;
        IEnumerable<LocalItemAsset> UpdatedItems()
        {
            foreach(var row in all)
            {
                uint count=quantities.GetValueOrDefault(row.InstanceId,row.Count);
                if(count==0)continue;
                ushort destination=destinations.GetValueOrDefault(row.InstanceId,row.Slot);
                yield return destination==row.Slot&&count==row.Count?row:row with{Slot=destination,Count=count};
            }
        }
        var next=LocalItemRules.WithItems(before,UpdatedItems()) with {Revision=checked(before.Revision+1)};
        LocalAssetsRules.Validate(next,LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next));
        return next;
    }

    // 110CN 原生 C20 置换表重排（普通背包 list=0、个人仓库 list=2/0x31、账号金库 list=12、辟邪玉 list=47）。
    // 语义（frames.jsonl 实证）：positions[oldSlot] = newSlot（正向槽位目标映射）。
    public static LocalAssetsSnapshot PlanClient110Permutation(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalClient110PermutationSortCommand command)
    {
        LocalAssetsRules.Validate(before,account);
        if(command.List is not (0 or 2 or 12 or 47 or 0x31))
            throw new InvalidDataException("Unsupported 110CN permutation sort container");
        var positions=command.Positions;
        if(positions.IsDefaultOrEmpty)return before;

        int count=positions.Length;
        if(command.List==LocalWeiyangAssetRules.OddInventory
            &&(command.Category is not (20 or 21)||count>LocalWeiyangAssetRules.OddSlotCount))
            throw new InvalidDataException("Invalid odd inventory sort category or size");
        ValidatePermutation(positions);
        ushort maxSlotExclusive=command.List switch
        {
            2=>before.PersonalCargoCapacity,
            LocalItemRules.ExtendedPersonalCargoLocation=>before.ExtendedPersonalCargoCapacity,
            12=>before.AccountCargoCapacity,
            _=>checked((ushort)count)
        };
        if(command.List is 2 or 12 && maxSlotExclusive==0)
            throw new InvalidDataException("Cargo is not open");

        var all=LocalItemRules.All(before);
        var containerItems=all.Where(r=>r.Location==command.List).ToArray();
        if(containerItems.Length==0)return before;

        var bySlot=containerItems.ToDictionary(r=>r.Slot);
        var destinations=BuildSafeSlotDestinations(
            containerItems,
            r=>r.Slot,
            r=>r.InstanceId,
            r=>!r.Attributes.Locked&&(command.List!=0||r.Slot>=9)
                &&(!IsBagSortLockContainer(command.List)||r.Raw119[Client110BagSortLockOffset]==0),
            slot=>slot<count&&slot<maxSlotExclusive
                &&(command.List!=LocalWeiyangAssetRules.OddInventory
                    ||(command.Category==20?slot<=LocalWeiyangAssetRules.RealBagLast
                        :slot is >=LocalWeiyangAssetRules.VirtualBagFirst and <=LocalWeiyangAssetRules.VirtualBagLast)),
            (item,targetSlot)=>command.List!=0||(targetSlot>=item.Template.FirstBagSlot&&targetSlot<=item.Template.LastBagSlot),
            positions,
            bySlot);
        if(destinations.Count==0)return before;

        var next=LocalItemRules.WithItems(before,all.Select(row=>destinations.TryGetValue(row.InstanceId,out var to)?row with {Slot=to}:row))
            with {Revision=checked(before.Revision+1)};
        LocalAssetsRules.Validate(next,LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next));
        return next;
    }

    // 110CN 原生 C20 置换表重排（特殊背包：时装 list=1、宠物 list=7、护石符文 list=46）。
    public static LocalCharacter PlanClient110SpecialPermutation(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalClient110PermutationSortCommand command)
    {
        LocalAssetsRules.Validate(before,account);
        if(command.List is not (1 or 7 or 46))
            throw new InvalidDataException("Unsupported 110CN special permutation sort container");
        var character=account.Selected??throw new InvalidDataException("No selected character");
        var positions=command.Positions;
        if(positions.IsDefaultOrEmpty)return character;

        var state=character.Gameplay.SpecialAssets;
        LocalSpecialAssetsRules.Validate(state);
        int count=positions.Length;
        ValidatePermutation(positions);

        var containerItems=state.Items.Where(r=>r.Location==command.List).ToArray();
        if(containerItems.Length==0)return character;

        var bySlot=containerItems.ToDictionary(r=>r.Slot);
        var destinations=BuildSafeSlotDestinations(
            containerItems,
            r=>r.Slot,
            r=>r.InstanceId,
            r=>!r.Attributes.Locked&&(r.Core153.Length!=153||r.Core153[Client110BagSortLockOffset]==0),
            slot=>slot<count,
            (item,targetSlot)=>
            {
                var bag=LocalSpecialAssetsRules.Bag(item.Template.Kind,state.AvatarExpansion);
                return item.Location==bag.List&&targetSlot>=bag.First&&targetSlot<=bag.Last;
            },
            positions,
            bySlot);
        if(destinations.Count==0)return character;

        var next=state with {Items=state.Items.Select(r=>destinations.TryGetValue(r.InstanceId,out var to)?r with {Slot=to}:r).ToImmutableArray()};
        LocalSpecialAssetsRules.Validate(next);
        return character with {Gameplay=character.Gameplay with {SpecialAssets=next}};
    }

    private static void ValidatePermutation(ImmutableArray<ushort> positions)
    {
        int count=positions.Length;
        var seen=new bool[count];
        for(int oldSlot=0;oldSlot<count;oldSlot++)
        {
            ushort newSlot=positions[oldSlot];
            if(newSlot>=count||seen[newSlot])
                throw new InvalidDataException("110CN sort permutation is invalid");
            seen[newSlot]=true;
        }
    }

    // 按置换环（cycle）整体校验安全性：若整条环内所有槽位均合法且无锁定/不可移动物品，则整体应用，
    // 否则整条环保持原位，从数学上保证零重槽、零丢物。
    private static Dictionary<Guid,ushort> BuildSafeSlotDestinations<T>(
        T[] containerItems,
        Func<T,ushort> getSlot,
        Func<T,Guid> getId,
        Func<T,bool> isMovable,
        Func<ushort,bool> inBounds,
        Func<T,ushort,bool> allowsTarget,
        ImmutableArray<ushort> targetBySlot,
        Dictionary<ushort,T> bySlot)
    {
        var destinations=new Dictionary<Guid,ushort>();
        var visited=new HashSet<ushort>();
        int count=targetBySlot.Length;

        foreach(var item in containerItems)
        {
            ushort start=getSlot(item);
            if(start>=count||visited.Contains(start))continue;

            var cycle=new List<ushort>();
            ushort cur=start;
            while(!visited.Contains(cur))
            {
                visited.Add(cur);
                cycle.Add(cur);
                cur=targetBySlot[cur];
            }
            if(cycle.Count<=1)continue;

            bool safe=true;
            foreach(ushort slot in cycle)
            {
                ushort target=targetBySlot[slot];
                if(!inBounds(slot)||!inBounds(target))
                {
                    safe=false;
                    break;
                }
                if(bySlot.TryGetValue(slot,out var occupant))
                {
                    if(!isMovable(occupant)||!allowsTarget(occupant,target))
                    {
                        safe=false;
                        break;
                    }
                }
            }
            if(!safe)continue;

            foreach(ushort slot in cycle)
            {
                if(bySlot.TryGetValue(slot,out var occupant))
                {
                    ushort target=targetBySlot[slot];
                    if(target!=slot)
                        destinations[getId(occupant)]=target;
                }
            }
        }
        return destinations;
    }
}
