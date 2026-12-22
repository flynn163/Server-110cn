using System.Collections.Concurrent;

namespace Serve100.Game;

/// <summary>
/// 固定日期期限（[expiration date] / [fatiguetime monthly delete]）全局去除策略。
/// 仅去除固定日期与月删期限，保留相对期限（[usable period]）以及每日/每周删除（[daily delete item] / [weekly delete item]）。
/// 默认关闭以保持既有期限回归测试严格验证原始行为；宿主配置 server.json 默认开启。
/// </summary>
public static class LocalFixedExpirationPolicy
{
    /// <summary>110CN 客户端 32 位有符号时间戳安全上限：2037-12-31 23:59:59 UTC+8。</summary>
    public const uint Client110ExtendedFixedExpirySeconds = 2145887999u;

    private static readonly ConcurrentDictionary<uint, byte> FixedExpirationTemplates = new();

    public static bool DisableFixedExpirations { get; set; }

    /// <summary>
    /// 110CN 取消普通/特殊物品使用期限，租借武器与四种周删勇者光迹仍使用原实例期限。
    /// 默认关闭以保证 100 级既有期限单测零回归；110CN 宿主随 DisableFixedExpirations 联动开启。
    /// </summary>
    public static bool DisableAllItemExpirations { get; set; }

    /// <summary>
    /// 110CN 客户端在 PVF 声明期限标签时会按 raw119[56..60] - now 计算剩余时间；
    /// 当开启 DisableFixedExpirations 且此开关为 true 时，对带期限标签的模板（或全面去期限下曾带到期时间戳的实例）在发包层写入 2037-12-31 23:59:59，
    /// 避免写入 0 或历史过去时间戳被客户端判定为已过期。100 级保持 false 零回归。
    /// </summary>
    public static bool ExtendFixedExpirationsOnWire { get; set; }

    public static void MarkFixedExpirationTemplate(uint templateId)
    {
        if (templateId is > 0 and < uint.MaxValue)
            FixedExpirationTemplates[templateId] = 1;
    }

    public static void MarkFixedExpirationTemplates(IEnumerable<uint> templateIds)
    {
        foreach (uint templateId in templateIds)
        {
            if (templateId is > 0 and < uint.MaxValue)
                FixedExpirationTemplates[templateId] = 1;
        }
    }

    public static bool IsFixedExpirationTemplate(uint templateId)
        => FixedExpirationTemplates.ContainsKey(templateId);

    public static bool ShouldExtendFixedExpiryOnWire(uint templateId)
        => (DisableFixedExpirations || DisableAllItemExpirations) && ExtendFixedExpirationsOnWire && FixedExpirationTemplates.ContainsKey(templateId);

    public static uint ResolveWireExpiry(uint templateId, uint currentRawExpiry, bool hadSuppressedExpiry = false)
        => currentRawExpiry == 0 && (ShouldExtendFixedExpiryOnWire(templateId) || DisableAllItemExpirations && ExtendFixedExpirationsOnWire && hadSuppressedExpiry)
            ? Client110ExtendedFixedExpirySeconds
            : currentRawExpiry;

    public static bool IsLegacyFixedExpiry(LocalItemAsset row)
    {
        if (row.Attributes.ExpiresAt is null || row.Template.RentalWeapon)
            return false;
        if (DisableAllItemExpirations)
            return !LocalValorTraceTrade.IsWeeklyTrace(row.Template);
        return DisableFixedExpirations
               && !row.Attributes.CompoundEmblemDeadline
               && row.Template.RelativeLifetimeSeconds == 0
               && !row.Template.DailyDeletion
               && row.Template.WeeklyDeletionDay is null
               && (row.Template.ResourceExpiration is not null
                   || row.Template.FatigueTimeMonthlyDeletion
                   || FixedExpirationTemplates.ContainsKey(row.Template.TemplateId));
    }

    public static bool IsLegacyFixedExpiry(LocalSpecialAsset row)
    {
        if (row.Attributes.ExpiresAt is null)
            return false;
        if (DisableAllItemExpirations)
            return true;
        return DisableFixedExpirations
               && row.Template.RelativeLifetimeSeconds == 0
               && !row.Template.DailyDeletion
               && row.Template.WeeklyDeletionDay is null
               && (row.Template.ResourceExpiration is not null
                   || FixedExpirationTemplates.ContainsKey(row.Template.TemplateId));
    }

    public static long? EffectiveExpiry(LocalItemAsset row)
        => IsLegacyFixedExpiry(row) ? null : row.Attributes.ExpiresAt;

    public static long? EffectiveExpiry(LocalSpecialAsset row)
        => IsLegacyFixedExpiry(row) ? null : row.Attributes.ExpiresAt;

    public static long? EffectiveResourceExpiration(LocalItemTemplate template)
        => DisableFixedExpirations || DisableAllItemExpirations ? null : template.ResourceExpiration;

    public static long? EffectiveResourceExpiration(LocalSpecialTemplate template)
        => DisableFixedExpirations || DisableAllItemExpirations ? null : template.ResourceExpiration;

    public static bool EffectiveMonthlyDeletion(LocalItemTemplate template)
        => !(DisableFixedExpirations || DisableAllItemExpirations) && template.FatigueTimeMonthlyDeletion;

    public static bool HasActiveLifetimeRestriction(LocalItemTemplate template)
        => (!DisableAllItemExpirations || LocalValorTraceTrade.IsWeeklyTrace(template))
           && (EffectiveResourceExpiration(template) is not null
               || template.RelativeLifetimeSeconds != 0
               || template.DailyDeletion
               || template.WeeklyDeletionDay is not null
               || EffectiveMonthlyDeletion(template));

    internal static long? EffectiveDeadline(LocalItemAsset row)
    {
        long? instance = EffectiveExpiry(row);
        long? resource = EffectiveResourceExpiration(row.Template);
        return instance is { } stamp && resource is { } end ? Math.Min(stamp, end) : instance ?? resource;
    }

    public static bool IsExpired(LocalItemAsset row, long nowSeconds)
        => EffectiveDeadline(row) is { } expiry && expiry <= nowSeconds;

    public static bool IsExpired(LocalSpecialAsset row, long nowSeconds)
        => EffectiveExpiry(row) is { } expiry && expiry <= nowSeconds
           || EffectiveResourceExpiration(row.Template) is { } end && end <= nowSeconds;
}
