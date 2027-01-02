using System.Collections.Immutable;

namespace Serve100.Game;

// The local server advertises Destiny2, the requested BattlePass UI preview,
// the restored 2021 Autumn flower basket, Weiyang town NPCs and Prey channel entry.
// BattlePass visibility does not enable purchases, mission rewards or entitlements.
// Current controls server-side event businesses.
// Mileage266 is backed by the account wallet, item72 and cash checkout owners.
public static class LocalServerActivities
{
    // Native Prey selection still checks quest8935, then requires event414.
    // This visibility does not grant raid admission, tickets or clear counts.
    public static ImmutableArray<ushort> Current { get; } = [4171,2520,2554,2156,266,2535,414];
    /// <summary>110CN 扩展活动开关集合（土罐笔记本、2023金秋瑞兔送福、节日礼包材料兑换2687、公会庆典2528 + 2023 耕耘/罪恶装备、15周年/夏日、奥特曼/金秋、冬季寻物与神界前瞻）。</summary>
    public static ImmutableArray<ushort> Client110Extra { get; } = [2636,2699,2687,2528,2677,2682,428,4123,349,389,2696,2693,2691,2692,426,10006,826,2514,2532];
    public static bool IsActive(ushort eventId,bool isClient110)
        =>Current.Contains(eventId)||(isClient110&&Client110Extra.Contains(eventId));
    // Event2284 also appears on unrelated historical items. Advertise it to
    // the client for C44, without authorizing their server-side event owners.
    // The Siroco, Ozma and Fiend War channel buttons check these three events.
    public static ImmutableArray<ushort> ClientVisibility { get; } = [..Current,2284,462,482,2449];
    public const ushort MileageEvent = 266;

    public static uint InactivePurchaseMileage(uint configuredAward,ImmutableArray<ushort> activities)
    {
        if(activities.IsDefault||activities.Any(id=>id==0)||activities.Distinct().Count()!=activities.Length)
            throw new InvalidDataException("Purchase activity configuration is invalid");
        if(activities.Contains(MileageEvent))
            throw new InvalidDataException("Active mileage purchases require the complete mileage wallet owner");
        // Matched04CF2250 calls02BDB360 first and returns0 while266 is absent.
        // Preserve the configured award at the resource boundary; do not treat
        // the inactive result as proof that the source has no mileage policy.
        _=configuredAward;
        return 0;
    }
}
