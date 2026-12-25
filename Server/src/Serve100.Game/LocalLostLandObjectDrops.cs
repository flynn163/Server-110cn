using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalLostLandItemRow(uint ItemId, int Weight);
public sealed record LocalLostLandItemTable(int Index, ImmutableArray<LocalLostLandItemRow> Rows);
public sealed record LocalLostLandObjectDrop(uint Code, ImmutableArray<int> TableIndexes, int ObjectIndex = 0);

public static class LocalLostLandObjectDrops
{
    public static bool Owns(LocalDungeonRoom room, uint code)
        => !room.LostLandObjectDrops.IsDefaultOrEmpty
           && room.LostLandObjectDrops.Any(drop => drop.Code == code);

    public static ImmutableArray<int> BoxTables(LocalDungeonRoom room)
    {
        if (room.LostLandObjectDrops.IsDefaultOrEmpty)
            return [];
        var first = room.LostLandObjectDrops[0].TableIndexes;
        if (room.LostLandObjectDrops.All(drop => drop.TableIndexes.SequenceEqual(first)))
            return first;
        var indexes = ImmutableArray.CreateBuilder<int>();
        var seen = new HashSet<string>();
        foreach (var drop in room.LostLandObjectDrops)
        {
            string key = string.Join(',', drop.TableIndexes);
            if (seen.Add(key))
                indexes.AddRange(drop.TableIndexes);
        }
        return indexes.ToImmutable();
    }

    public static ImmutableArray<LocalDungeonDropReward> RollTables(
        LocalDungeonState run, LocalDungeonRoom room, uint actor, ImmutableArray<int> tableIndexes, Func<uint, LocalItemTemplate?>? items)
    {
        if (run.Definition is not { LostLandItemTables: var tables } || tables.IsDefaultOrEmpty || tableIndexes.IsDefaultOrEmpty)
            return [];
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(tableIndexes.Length);
        int cursor = 0;
        foreach (int index in tableIndexes)
        {
            var table = tables.FirstOrDefault(row => row.Index == index)
                ?? throw new InvalidDataException("Lost Land box references a missing item table");
            int roll = Basis(run.RunId, room.X, room.Y, actor, cursor++);
            int covered = 0;
            foreach (var row in table.Rows)
            {
                covered += row.Weight;
                if (roll >= covered)
                    continue;
                var template = items?.Invoke(row.ItemId);
                if (template is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(template))
                    rewards.Add(new LocalDungeonDropReward(0, template) { StackCount = 1 });
                break;
            }
        }
        return rewards.ToImmutable();
    }

    public static ImmutableArray<LocalDungeonDropReward> Roll(
        LocalDungeonState run, LocalDungeonRoom room, uint code, Func<uint, LocalItemTemplate?>? items)
    {
        if (run.Definition is not { LostLandItemTables: var tables } || tables.IsDefaultOrEmpty)
            return [];
        var plan = room.LostLandObjectDrops.FirstOrDefault(drop => drop.Code == code);
        if (plan is null)
            return [];
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(plan.TableIndexes.Length);
        int cursor = 0;
        foreach (int index in plan.TableIndexes)
        {
            var table = tables.FirstOrDefault(row => row.Index == index)
                ?? throw new InvalidDataException("Lost Land box references a missing item table");
            int roll = Basis(run.RunId, room.X, room.Y, code, cursor++);
            int covered = 0;
            foreach (var row in table.Rows)
            {
                covered += row.Weight;
                if (roll >= covered)
                    continue;
                var template = items?.Invoke(row.ItemId);
                if (template is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(template))
                    rewards.Add(new LocalDungeonDropReward(0, template) { StackCount = 1 });
                break;
            }
        }
        return rewards.ToImmutable();
    }

    public const string BoxDropPrefix = "lostland-box:";

    public static bool IsBoxDrop(LocalDungeonGroundDrop drop)
        => drop.DeathKey.StartsWith(BoxDropPrefix, StringComparison.Ordinal)||LocalNativeSpecialObjectDrops.IsDrop(drop);

    public static byte ObjectIndex(LocalDungeonGroundDrop drop)
        =>LocalNativeSpecialObjectDrops.IsDrop(drop)?LocalNativeSpecialObjectDrops.ObjectIndex(drop)
            :byte.Parse(drop.DeathKey.AsSpan(BoxDropPrefix.Length),System.Globalization.CultureInfo.InvariantCulture);

    // GroundDrops spans all rooms. Keep the actor in the high word and reserve one
    // block per coordinate sharing that actor, independent of visit order or pickups.
    private static uint BoxKeyBase(LocalDungeonDefinition definition, LocalDungeonRoom room, uint actor)
    {
        int earlier = definition.Rooms.Prepend(definition.Start)
            .Where(r => (r.X < room.X || (r.X == room.X && r.Y < room.Y)) && Owns(r, actor))
            .Select(r => (r.X, r.Y)).Distinct().Count();
        if (earlier >= ushort.MaxValue / LocalDungeonDropRules.MaximumDropsPerDeath)
            throw new InvalidDataException("Lost Land box room exceeds the ground object identity range");
        return (uint)(earlier * LocalDungeonDropRules.MaximumDropsPerDeath);
    }

    // Box rewards are sealed on room entry, without a passive-object death receipt.
    // Supply the original drop only to the existing complete-input and grant replay checks.
    internal static LocalDungeonGroundDrop? ReadClaimedBox(LocalDungeonState run, LocalDungeonRoom room,
        uint objectKey, LocalRewardReceipt receipt)
    {
        if(LocalNativeSpecialObjectDrops.Enabled(run.Definition))
            return LocalNativeSpecialObjectDrops.ReadClaimed(run,room,objectKey,receipt);
        uint actor = objectKey >> 16;
        if (run.Definition is not { Id: 4000 } definition || !run.LostLandBoxesPlanned.Contains((room.X, room.Y))
            || !Owns(room, actor))
            return null;
        LocalDungeonGroundDrop? drop;
        try { drop = JsonSerializer.Deserialize<LocalDungeonPickupReceiptResult>(receipt.Result)?.Drop; }
        catch (JsonException error) { throw new InvalidDataException("Lost Land pickup result is malformed", error); }
        if (drop?.DeathKey is null || !IsBoxDrop(drop))
            return null;
        uint offset = BoxKeyBase(definition, room, actor);
        if (drop.ObjectKey != objectKey || drop.MonsterActor != actor || drop.OwnerActorKey != run.CharacterId
            || drop.RoomX != room.X || drop.RoomY != room.Y || drop.SceneSlot == 0 || drop.SceneSlot >= run.NextGroundSlot
            || (objectKey & 0xffff) <= offset || (objectKey & 0xffff) > offset + LocalDungeonDropRules.MaximumDropsPerDeath
            || drop.Reward?.Template is not { Kind: LocalItemKind.Stackable } template || !LocalItemRules.ValidTemplate(template)
            || drop.Reward != new LocalDungeonDropReward(0, template) { StackCount = 1 }
            || !room.LostLandObjectDrops.Any(plan => plan.Code == actor
                && drop.DeathKey == BoxDropPrefix + plan.ObjectIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && definition.LostLandItemTables.Any(table => plan.TableIndexes.Contains(table.Index)
                    && table.Rows.Any(row => row.ItemId == template.TemplateId && row.Weight > 0))))
            throw new InvalidDataException("Lost Land pickup no longer matches its sealed room box");
        return drop;
    }

    public static LocalDungeonState SealRoom(LocalDungeonState run, LocalDungeonRoom room, ushort owner, Func<uint, LocalItemTemplate?>? items)
    {
        if(LocalNativeSpecialObjectDrops.Enabled(run.Definition))
            return LocalNativeSpecialObjectDrops.SealRoom(run,room,owner,items);
        if (items is null || run.Definition is not { Id: 4000, LostLandItemTables: var tables } || tables.IsDefaultOrEmpty
            || run.LostLandBoxesPlanned.Contains((room.X, room.Y)))
            return run;
        var drops = run.GroundDrops;
        int slot = run.NextGroundSlot;
        var used = new Dictionary<uint, int>();
        foreach (var plan in room.LostLandObjectDrops.OrderBy(drop => drop.ObjectIndex))
        {
            if (plan.Code is < 402 or >= ushort.MaxValue || plan.ObjectIndex is < 0 or > byte.MaxValue)
                continue;
            uint offset = BoxKeyBase(run.Definition, room, plan.Code);
            int cursor = 0;
            foreach (int index in plan.TableIndexes)
            {
                int next = used.GetValueOrDefault(plan.Code);
                if (next >= LocalDungeonDropRules.MaximumDropsPerDeath)
                    break;
                var table = tables.FirstOrDefault(row => row.Index == index);
                if (table is null)
                    continue;
                int total = 0;
                foreach (var row in table.Rows)
                    total += row.Weight;
                if (total <= 0)
                    continue;
                int roll = BasisSpan(run.RunId, room.X, room.Y, (uint)plan.ObjectIndex, cursor++, Math.Max(10000, total));
                foreach (var row in table.Rows)
                {
                    if (roll >= row.Weight)
                    {
                        roll -= row.Weight;
                        continue;
                    }
                    var template = items(row.ItemId);
                    if (template is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(template))
                    {
                        var reward = new LocalDungeonDropReward(0, template) { StackCount = 1 };
                        uint key = LocalDungeonDropRules.ObjectKey((ushort)plan.Code, next) + offset;
                        if (!drops.ContainsKey(key))
                        {
                            drops = drops.Add(key, new LocalDungeonGroundDrop(key, room.X, room.Y, (ushort)plan.Code, owner,
                                BoxDropPrefix + plan.ObjectIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), reward)
                            { SceneSlot = checked((ushort)slot) });
                            slot++;
                        }
                        used[plan.Code] = next + 1;
                    }
                    break;
                }
            }
        }
        return run with
        {
            GroundDrops = drops,
            NextGroundSlot = slot,
            LostLandBoxesPlanned = run.LostLandBoxesPlanned.Add((room.X, room.Y))
        };
    }

    // 90CN 的怪物 [item] 没有转移晶石。任务正文写明从指定区域的怪物身上获得，
    // 区域材料外层判定原为 1000/10000。本地小怪晶石改为 3000/10000。这里只覆盖普通小怪，宝箱表保持原样。
    public const uint SmallMonsterCrystalChance = 3000;
    public const uint SmallMonsterCrystalDenominator = 10000;
    public const string SmallMonsterCrystalPolicy = "LostLandAreaCrystal/small-monster-3000-of-10000/v1";
    public const uint BlueCrystal = 10092844;
    public const uint RedCrystal = 10092845;
    public const uint WhiteCrystal = 10092846;
    public const uint BlackCrystal = 10092847;
    public const uint GoldCrystal = 10092848;
    public const uint RainbowCrystal = 10092849;

    public static uint? CrystalItem(uint mapId) => mapId switch
    {
        // 死亡港口，以及从港口进入的混乱之海。
        >= 11200 and <= 11203 or >= 11205 and <= 11219 or >= 11251 and <= 11253 => BlueCrystal,
        // 纷争之森。11204 的地图标题也是纷争之森。
        11204 or >= 38030 and <= 38048 or >= 38076 and <= 38090 or 38110 or 38111 or 38114 => RedCrystal,
        // 云雾雪山。
        >= 38000 and <= 38021 or >= 38091 and <= 38108 or 38113 => WhiteCrystal,
        // 消失的村庄。
        >= 38050 and <= 38075 or 11250 or 38112 => BlackCrystal,
        // 魔女庄园与黄金祭坛。
        >= 11220 and <= 11232 or >= 11238 and <= 11246 or 11254 => GoldCrystal,
        // 监视者之塔。
        >= 11247 and <= 11249 => RainbowCrystal,
        _ => null
    };

    public static uint? SmallMonsterCrystalItem(LocalDungeonState run, ushort actor, LocalDungeonMonster monster)
    {
        if (run.RunId == Guid.Empty || run.Definition is not { Id: 4000 } definition) return null;
        if (monster is not { Dummy: false, BlocksRoom: true, AiScriptIndex: null, HellPhase: 0, Type: 0 }) return null;
        var room = run.Room ?? definition.Start;
        if (CrystalItem(room.MapId) is not uint item) return null;
        int index = actor - LocalDungeonNavigation.ActorBase(run);
        if (index < 0 || index >= room.Monsters.Length || room.Monsters[index] != monster)
            throw new InvalidDataException("Lost Land crystal actor is not in the current room");
        return item;
    }

    public static LocalDungeonDropReward? RollSmallMonsterCrystal(
        LocalDungeonState run, ushort actor, LocalDungeonMonster monster, LocalItemTemplate template)
    {
        if (SmallMonsterCrystalItem(run, actor, monster) != template.TemplateId) return null;
        if (template.Kind != LocalItemKind.Stackable || !LocalItemRules.ValidTemplate(template)) return null;
        if (Sample(run, actor, monster) >= SmallMonsterCrystalChance) return null;
        return new LocalDungeonDropReward(0, template) { StackCount = 1 };
    }

    private static uint Sample(LocalDungeonState run, ushort actor, LocalDungeonMonster monster)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{SmallMonsterCrystalPolicy}:{run.RunId:N}:{run.Seed}:{actor}:{monster.Code}:{monster.Level}"), hash);
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) % SmallMonsterCrystalDenominator;
    }

    internal static int Basis(Guid runId, byte x, byte y, uint code, int cursor)
        => BasisSpan(runId, x, y, code, cursor, 10000);

    internal static int BasisSpan(Guid runId, byte x, byte y, uint code, int cursor, int span)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"lostland-box:{runId:N}:{x}:{y}:{code}:{cursor}"), hash);
        return (int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) % (uint)span);
    }
}
