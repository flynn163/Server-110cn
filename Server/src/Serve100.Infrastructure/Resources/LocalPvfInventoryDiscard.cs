using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfInventoryDiscard
{
    private static readonly Regex Restriction=new(@"(?i)delet|discard|drop|quest|lock|period|expir|contract");
    // Disposal is independent of acquisition, binding and a future expiry.
    // Only complete ordinary bag instances enter this path; explicit deletion
    // restrictions and unknown lifecycle fields still do not grant permission.
    internal static LocalInventoryDiscardDefinition? Parse(LocalItemTemplate template,string text,bool isClient110=false)
    {
        string normalized=isClient110?LocalPvfItemTemplates.NormalizeGmFields(text):text;
        string attach=(template.PvfGiftItem?new GiftResourceScript(normalized).Section("attach type"):CommerceResourceTexts.Section(normalized,"attach type")).Trim();
        // Some fully parsed one-trade gifts omit attach type. Their frozen trade
        // policy is explicit; absence of this field is not a deletion restriction.
        bool hasAttachField=Regex.IsMatch(normalized,@"(?im)^\[attach type\]");
        bool oneTradeAccount=Regex.IsMatch(CommerceResourceTexts.Section(normalized,"trade limit").Trim(),@"^1\s+`\[account\]`$");
        bool tradeOnlyAuction=Regex.IsMatch(normalized,@"(?im)^\[trade only auction\]");
        bool defaultTrade=attach.Length==0&&!hasAttachField&&template.Kind==LocalItemKind.Stackable&&oneTradeAccount
            &&template.AccountAfterFirstTrade
            &&(tradeOnlyAuction||template.TradePolicy is {Limit:1,AccountAfterTrade:true} policy&&policy.ResourceHash==template.ResourceHash);
        bool validStackableBag=isClient110
            ? template.FirstBagSlot is 65 or 121 or 216 or 233 or 289
            : template.FirstBagSlot is 65 or 121 or 233;
        if(template.FateCollection || template.AccountCommonInventory || (!isClient110 && template.PetConsumable)
            || template.Kind==LocalItemKind.Stackable && !validStackableBag
            || !defaultTrade&&attach is not ("`[free]`" or "`[account]`" or "`[trade]`" or "`[trade delete]`" or "`[sealing]`" or "`[seal]`"))return null;
        foreach(Match field in Regex.Matches(text,@"(?im)^\[/?([^\]\r\n]+)\]"))
        {
            string name=field.Groups[1].Value.ToLowerInvariant();
            if(name=="item drop effect"
                || name=="expiration date" && (isClient110 || template.ResourceExpiration is not null || LocalFixedExpirationPolicy.DisableFixedExpirations)
                || name=="usable period" && (isClient110 || template.RelativeLifetimeSeconds>0)
                || name=="daily delete item" && (isClient110 || template.DailyDeletion)
                || name=="weekly delete item" && (isClient110 || template.WeeklyDeletionDay is not null)
                || name=="fatiguetime monthly delete" && (isClient110 || template.FatigueTimeMonthlyDeletion || LocalFixedExpirationPolicy.DisableFixedExpirations)
                || isClient110 && name is "linking quest index" or "quest receive" or "contract" or "contract info")continue;
            if(Restriction.IsMatch(name))return null;
        }
        return new(template.TemplateId,template.ResourceHash);
    }
    internal static LocalInventoryDiscardDefinition? ParseLegacyMainBagCompass(uint id,string text,string hash)
    {
        if(hash is not {Length:64}||!hash.All(Uri.IsHexDigit)||!text.Contains("`[compass]`",StringComparison.Ordinal))
            return null;
        try
        {
            if(!Regex.IsMatch(CommerceResourceTexts.Section(text,"stackable type").Trim(),@"^`\[compass\]`\s+\d+$")
                ||!Regex.IsMatch(CommerceResourceTexts.Section(text,"miang devil palace floor").Trim(),@"^\d+$"))return null;
            string attach=CommerceResourceTexts.Section(text,"attach type").Trim();
            string trade=CommerceResourceTexts.Section(text,"trade limit").Trim();
            bool hasAttachField=Regex.IsMatch(text,@"(?im)^\[attach type\]");
            bool hasTradeField=Regex.IsMatch(text,@"(?im)^\[trade limit\]");
            if(Regex.Matches(text,@"(?im)^\[trade limit\]").Count>1||Regex.Matches(text,@"(?im)^\[attach type\]").Count>1)
                return null;
            bool validTrade=!hasTradeField&&trade.Length==0||Regex.IsMatch(trade,@"^1\s+`\[account\]`$");
            if(!validTrade)return null;
            bool validAttach=!hasAttachField&&attach.Length==0
                ||attach is "`[free]`" or "`[account]`" or "`[trade]`" or "`[trade delete]`";
            if(!validAttach)return null;
            foreach(Match field in Regex.Matches(text,@"(?im)^\[/?([^\]\r\n]+)\]"))
            {
                string name=field.Groups[1].Value.ToLowerInvariant();
                if(name=="item drop effect")continue;
                if(Restriction.IsMatch(name))return null;
            }
            return new(id,hash){LegacyMainBagCompass=true};
        }
        catch(InvalidDataException){return null;}
    }
}
