using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>110CN 装扮自动拾物档位。</summary>
public enum Client110AvatarAutoPickupTier : byte
{
    /// <summary>未满足 8 件稀有/神器装扮条件，保持原生手动拾取。</summary>
    None = 0,

    /// <summary>穿戴 8 件稀有及以上装扮（稀有+神器合计 8 件，且神器不足 8 件）：基础自动拾物（延迟较慢，不含切房兜底）。</summary>
    Rare = 1,

    /// <summary>穿戴 8 件神器装扮（grade == 4）：全房极速自动拾物 + 切房前兜底扫光。</summary>
    Artifact = 2
}

/// <summary>各装扮档位对应的自动拾物策略参数。</summary>
public sealed record Client110AvatarAutoPickupPolicy(
    Client110AvatarAutoPickupTier Tier,
    TimeSpan Delay,
    bool SweepOnRoomMove,
    bool ChainOnManualPickup)
{
    public bool Enabled => Tier != Client110AvatarAutoPickupTier.None;
}

/// <summary>110CN 稀有/神器装扮自动拾物纯领域判定规则。</summary>
public static class Client110AvatarAutoPickupRules
{
    /// <summary>核心装扮 8 部位槽位范围（帽0/发1/脸2/上衣3/下装4/鞋5/胸6/腰7，不含皮肤8/光环9/武器装扮10）。</summary>
    public const int RequiredCoreAvatarPieces = 8;

    /// <summary>PVF 装扮稀有度：3=稀有（天空/透明克隆天空），4=神器（龙袍/神兽/机甲/透明克隆神器）。</summary>
    public const byte RareAvatarGrade = 3;
    public const byte ArtifactAvatarGrade = 4;

    public const byte WornAvatarLocation = 3;
    public const ushort MaxCoreAvatarSlot = 7;

    public static readonly Client110AvatarAutoPickupPolicy DisabledPolicy = new(
        Client110AvatarAutoPickupTier.None,
        TimeSpan.Zero,
        SweepOnRoomMove: false,
        ChainOnManualPickup: false);

    public static readonly Client110AvatarAutoPickupPolicy RarePolicy = new(
        Client110AvatarAutoPickupTier.Rare,
        TimeSpan.FromMilliseconds(1200),
        SweepOnRoomMove: false,
        ChainOnManualPickup: true);

    public static readonly Client110AvatarAutoPickupPolicy ArtifactPolicy = new(
        Client110AvatarAutoPickupTier.Artifact,
        TimeSpan.FromMilliseconds(450),
        SweepOnRoomMove: true,
        ChainOnManualPickup: true);

    public static Client110AvatarAutoPickupPolicy PolicyFor(Client110AvatarAutoPickupTier tier) => tier switch
    {
        Client110AvatarAutoPickupTier.Artifact => ArtifactPolicy,
        Client110AvatarAutoPickupTier.Rare => RarePolicy,
        _ => DisabledPolicy
    };

    /// <summary>
    /// 按角色当前穿戴的 8 部位核心装扮实时评估自动拾物档位。
    /// 8 件神器 -> 神器档；稀有+神器合计 8 件 -> 稀有档；其余 -> 未激活。
    /// </summary>
    public static Client110AvatarAutoPickupPolicy Evaluate(LocalCharacter? character, Func<uint, byte>? gradeLookup)
    {
        if (character is null || gradeLookup is null || !character.Gameplay.Initialized)
            return DisabledPolicy;

        var items = character.Gameplay.SpecialAssets.Items;
        if (items.IsDefaultOrEmpty)
            return DisabledPolicy;

        int seenSlotMask = 0;
        int rareOrHigher = 0;
        int artifact = 0;

        foreach (var item in items)
        {
            if (item.Location != WornAvatarLocation
                || item.Slot > MaxCoreAvatarSlot
                || item.Template.Kind != LocalSpecialItemKind.Avatar)
            {
                continue;
            }

            int bit = 1 << item.Slot;
            if ((seenSlotMask & bit) != 0)
                continue;
            seenSlotMask |= bit;

            byte grade = gradeLookup(item.Template.TemplateId);
            if (grade >= ArtifactAvatarGrade)
            {
                artifact++;
                rareOrHigher++;
            }
            else if (grade >= RareAvatarGrade)
            {
                rareOrHigher++;
            }
        }

        if (artifact >= RequiredCoreAvatarPieces)
            return ArtifactPolicy;
        if (rareOrHigher >= RequiredCoreAvatarPieces)
            return RarePolicy;
        return DisabledPolicy;
    }

    /// <summary>筛选当前房间内归属本人、可自动拾取的地面掉落（按 SceneSlot 稳定排序）。</summary>
    public static ImmutableArray<LocalDungeonGroundDrop> SelectEligibleDrops(
        LocalDungeonState? run,
        ushort characterId,
        int maxCount = LocalDungeonPickupExecutor.MaximumBatchItems,
        LocalAssetsSnapshot? assets = null)
    {
        if (run is null
            || run.Phase != LocalDungeonPhase.Ready
            || run.Death is not null
            || run.Room is not { } room
            || run.GroundDrops.IsEmpty
            || maxCount <= 0)
        {
            return [];
        }

        return run.GroundDrops.Values
            .Where(drop => drop.RoomX == room.X
                && drop.RoomY == room.Y
                && (drop.OwnerActorKey == 0 || drop.OwnerActorKey == characterId)
                && (!LocalGrandineStone.Applies(run, room, drop.MonsterActor)
                    || LocalGrandineStone.CanSweep(run, room, drop.MonsterActor, assets)))
            .OrderBy(drop => drop.SceneSlot)
            .ThenBy(drop => drop.ObjectKey)
            .Take(maxCount)
            .ToImmutableArray();
    }

    /// <summary>构造满足原生 20B C43 校验契约的内部拾取命令（走完整权威事务与持久收据）。</summary>
    public static LocalDungeonPickupCommand BuildSyntheticPickupCommand(LocalDungeonGroundDrop drop)
    {
        byte[] body = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), drop.ObjectKey);
        return new LocalDungeonPickupCommand(drop.ObjectKey, body.ToImmutableArray());
    }
}
