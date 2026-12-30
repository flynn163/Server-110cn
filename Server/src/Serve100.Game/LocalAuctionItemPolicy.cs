using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuctionItemPermission(uint TemplateId,string ResourceHash,LocalMailAttachmentRule Rule,
    bool LifetimeRestricted=false,int TradeLimit=0,bool AccountAfterTrade=false,bool DailyDeletion=false,bool TradeOnlyAuction=false)
{
    public LocalItemTemplate? WearLimitedEquipment {get;init;}
}

public static class LocalAuctionItemRules
{
    // These three guild construction tickets have a verified daily-delete PVF and ordinary inventory owner.
    public static bool DailyTicket(uint id)=>id is 10157012 or 10157013 or 10157014;

    internal static bool DailyDeadline(LocalItemAsset row,long listedAt)
    {
        if(!DailyTicket(row.Template.TemplateId)||row.Template is not {Kind:LocalItemKind.Stackable,PvfGiftItem:true,DailyDeletion:true,
                RelativeLifetimeSeconds:0,ResourceExpiration:null,WeeklyDeletionDay:null,FatigueTimeMonthlyDeletion:false,TradePolicy:null}
            ||row.Attributes.ExpiresAt is not (>0 and <=int.MaxValue)||!LocalItemRules.OrdinaryNew(row))return false;
        long expiry=row.Attributes.ExpiresAt.Value;
        // The acquisition owner freezes the next 06:00 UTC+8. Reject later days and non-reset timestamps.
        return expiry>listedAt&&expiry-listedAt<=LocalAuctionRules.LifetimeSeconds&&(expiry+2*3600)%86400==0;
    }
    internal static bool EscrowDeadline(LocalItemAsset row,long listedAt)=>DailyDeadline(row,listedAt)
        ||row.Template.TradePolicy is not null&&row.Attributes.TradeState is not null&&LocalItemTradeRules.SupportedDeadline(row,listedAt);

    public static void RequireTradable(LocalItemAsset row,ILocalAuctionPolicy policy,long now)
        =>PrepareTradable(row,policy,now,forTransfer:false);
    private static LocalItemAsset PrepareTradable(LocalItemAsset row,ILocalAuctionPolicy policy,long now,bool forTransfer)
    {
        LocalItemTradeRules.ValidateState(row);
        if(row.Attributes.Locked)throw new InvalidDataException("Auction item is locked");
        if(LocalWeiyangAssetRules.IsWeiyang(row.Template))
        {
            if(now<=0||row.Count!=1||LocalWeiyangAssetRules.Worn(row)||!LocalWeiyangAssetRules.SupportedNew(row))
                throw new InvalidDataException("Auction cannot prove complete Weiyang instance transfer permission");
            var verified=policy.WeiyangTradeTemplate(row.Template.TemplateId);
            if(verified is null||!LocalItemRules.SameBoxSourceTemplate(row.Template,verified))
                throw new InvalidDataException("Auction cannot prove complete Weiyang instance transfer permission");
            if(row.Template.Kind==LocalItemKind.WeiyangOdd)
            {
                bool oddTradable=row.Template.Weiyang!.AttachType=="[trade]"&&row.Attributes.Binding==0
                    ||row.Template.Weiyang.AttachType=="[sealing]"&&row.Attributes.Binding==1;
                if(!oddTradable)throw new InvalidDataException("Auction attachment permission differs from the current seal or binding");
            }
            else if(row.Template.Weiyang!.AttachType=="[account]"||row.Attributes.Binding!=0||row.Attributes.TradeState is {Completed:>0})
            {
                throw new InvalidDataException("Auction attachment permission differs from the current seal or binding");
            }
            return row;
        }
        var rule=policy.AuctionAttachment(row.Template.TemplateId);
        if(now<=0||row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable)
            ||row.Attributes.Amalgamation is not null||row.Attributes.Selection is not null||!row.Detail.IsDefaultOrEmpty
            ||rule is null||rule.TemplateId!=row.Template.TemplateId||rule.ResourceHash!=row.Template.ResourceHash
            ||rule.Rule==LocalMailAttachmentRule.TradeLimit&&rule.TradeLimit==0
            ||row.Raw119.Length!=119||row.Raw119[13]!=row.Attributes.Binding)
            throw new InvalidDataException("Auction cannot prove complete ordinary instance transfer permission");
        var source=rule.TradeLimit==1&&!rule.TradeOnlyAuction?LocalItemTradeRules.PrepareOneTradeMaterial(row,policy):row;
        var effectiveRow=rule.WearLimitedEquipment is not null?PrepareWearLimitedTransfer(row,rule,policy):NormalizeLegacyClient110Trade(source,rule,policy);
        long? effectiveExpiry=LocalFixedExpirationPolicy.EffectiveExpiry(row);
        bool hasLifetime=LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(row.Template);
        bool ruleLifetimeRestricted=!LocalFixedExpirationPolicy.DisableAllItemExpirations&&rule.LifetimeRestricted;
        bool rawExpiryRestricted=!(LocalFixedExpirationPolicy.DisableFixedExpirations||LocalFixedExpirationPolicy.DisableAllItemExpirations)
            &&BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))!=0;
        if(ruleLifetimeRestricted||effectiveExpiry is not null||hasLifetime||rawExpiryRestricted)
        {
            bool finite=rule.TradeLimit>0&&policy.TradeTemplate(effectiveRow.Template.TemplateId) is {} prepared
                &&LocalItemRules.SameBoxSourceTemplate(effectiveRow.Template,prepared)&&LocalItemTradeRules.SupportedDeadline(effectiveRow,now)
                &&rule.Rule is LocalMailAttachmentRule.Free or LocalMailAttachmentRule.TradeLimit;
            if(!rule.LifetimeRestricted||!(rule.DailyDeletion&&rule.Rule==LocalMailAttachmentRule.Free&&DailyDeadline(effectiveRow,now)||finite))
                throw new InvalidDataException("Auction item lifetime is unsupported or has no matching unexpired deadline");
        }
        if(LocalSharedMaterialRules.TrySlot(row.Template.TemplateId,out _)&&(!LocalSharedMaterialRules.Plain(row)||rule.TradeLimit!=0))
            throw new InvalidDataException("Auction shared material cannot be claimed into its native fixed slot");
        if(rule.TradeLimit!=0)
        {
            if(rule.TradeLimit is <1 or >15||effectiveRow.Attributes.TradeState is not {} state||state.Completed>=state.Limit
                ||state.Limit!=rule.TradeLimit||state.ResourceHash!=rule.ResourceHash||state.AccountAfterTrade!=rule.AccountAfterTrade)
                throw new InvalidDataException("Auction finite trade has no initial creation proof or is exhausted");
        }
        else if(effectiveRow.Attributes.TradeState is not null||rule.AccountAfterTrade||effectiveRow.Template.AccountAfterFirstTrade)
            throw new InvalidDataException("Auction resource lost its finite trade policy");
        bool equipment=effectiveRow.Template.Kind!=LocalItemKind.Stackable;
        if(rule.Rule is LocalMailAttachmentRule.Free or LocalMailAttachmentRule.TradeLimit?effectiveRow.Attributes.Binding!=0
            :rule.Rule!=LocalMailAttachmentRule.Sealed||!equipment||effectiveRow.Attributes.Binding!=1||!effectiveRow.Template.InitialSealed)
            throw new InvalidDataException("Auction attachment permission differs from the current seal or binding");
        if(equipment&&((effectiveRow.Raw119[10]&31)!=(effectiveRow.Attributes.Reinforcement&31)
            ||effectiveRow.Attributes.Reinforcement>31&&effectiveRow.Attributes.Reinforcement!=effectiveRow.Raw119[10]||effectiveRow.Raw119[87]!=effectiveRow.Attributes.Forge
            ||BinaryPrimitives.ReadUInt32LittleEndian(effectiveRow.Raw119.AsSpan(14,4))!=effectiveRow.Attributes.Enchantment
            ||effectiveRow.Raw119[18]!=effectiveRow.Attributes.EnchantUpgradeCount||effectiveRow.Raw119[19]!=effectiveRow.Attributes.VisibleAmplificationType
            ||BinaryPrimitives.ReadUInt16LittleEndian(effectiveRow.Raw119.AsSpan(20,2))!=effectiveRow.Attributes.VisibleAmplificationValue))
            throw new InvalidDataException("Auction native core differs from its complete saved equipment attributes");
        return !forTransfer&&(rule.WearLimitedEquipment is not null||!ReferenceEquals(source,row))?row:effectiveRow;
    }
    internal static LocalItemAsset PrepareEscrow(LocalItemAsset source,ILocalAuctionPolicy policy,long now)
        =>LocalInventorySortRules.WithoutBagSortLock(PrepareTradable(source,policy,now,forTransfer:false));
    private static LocalItemAsset PrepareWearLimitedTransfer(LocalItemAsset row,LocalAuctionItemPermission rule,ILocalAuctionPolicy policy)
    {
        // These 110CN drops have no initial trade counter. Wearing one already writes
        // BoundByWear. Keep the seller's original template on cancellation or expiry.
        if(!policy.AllowClient110ExtendedMail||!rule.TradeOnlyAuction||rule.Rule!=LocalMailAttachmentRule.TradeLimit
            ||rule.TradeLimit!=1||!rule.AccountAfterTrade||rule.LifetimeRestricted
            ||row.Template!=rule.WearLimitedEquipment||row.Template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)
            ||row.Template.InitialSealed||row.Template.AccountAfterFirstTrade||row.Template.TradePolicy is not null
            ||row.Attributes.TradeState is not null||row.Attributes.Binding!=0||row.Raw119[89]!=0)
            throw new InvalidDataException("Auction wear-limited equipment is bound or differs from its original resource");
        var template=row.Template with {PvfGiftItem=true,AccountAfterFirstTrade=true,TradePolicy=new(1,true,rule.ResourceHash)};
        return row with {Template=template,Attributes=row.Attributes with {TradeState=LocalItemTradeRules.NewState(template)}};
    }
    private static LocalItemAsset NormalizeLegacyClient110Trade(LocalItemAsset row,LocalAuctionItemPermission rule,ILocalAuctionPolicy policy)
    {
        // 110CN 历史存量中带 [trade only auction] 的有限交易礼盒曾因解析降级缺少 TradePolicy/TradeState；
        // 在严格核验 PVF 权威模板一致且未绑定后，仅对 110CN 自动补齐初始 0 次交易证明。
        if(!policy.AllowClient110ExtendedMail||!rule.TradeOnlyAuction||rule.TradeLimit is <1 or >15
            ||row.Attributes.TradeState is not null||row.Template.TradePolicy is not null||row.Attributes.Binding!=0
            ||row.Template.AccountAfterFirstTrade!=rule.AccountAfterTrade
            ||policy.TradeTemplate(row.Template.TemplateId) is not {TradePolicy: {} verifiedPolicy} verified
            ||verifiedPolicy.Limit!=rule.TradeLimit||verifiedPolicy.AccountAfterTrade!=rule.AccountAfterTrade
            ||verifiedPolicy.ResourceHash!=rule.ResourceHash)
            return row;
        var patchedTemplate=row.Template with {TradePolicy=verifiedPolicy};
        if(!LocalItemRules.SameBoxSourceTemplate(patchedTemplate,verified))
            return row;
        return row with
        {
            Template=patchedTemplate,
            Attributes=row.Attributes with {TradeState=LocalItemTradeRules.NewState(patchedTemplate)}
        };
    }
    public static LocalItemAsset Transfer(LocalItemAsset source,ILocalAuctionPolicy policy,long now)
    {
        var prepared=LocalInventorySortRules.WithoutBagSortLock(PrepareTradable(source,policy,now,forTransfer:true));
        return LocalItemTradeRules.AdvanceTransfer(prepared);
    }
    public static ImmutableHashSet<byte> MagicOptionIds(LocalItemAsset source)
    {
        if(source.Attributes.MagicSeal is {} typed)return typed.Options.Select(o=>o.Id).ToImmutableHashSet();
        if(source.Raw119.Length!=119)throw new InvalidDataException("Auction option matching requires a complete item core");
        var raw=source.Raw119.AsSpan();var options=new List<byte>();
        for(int i=0;i<3;i++)if(raw[72+i]!=0)options.Add(raw[72+i]);
        if(raw[71]!=options.Count)throw new InvalidDataException("Auction option count differs from its complete saved item");
        if(options.Count>0&&raw[82]!=byte.MaxValue)
        {
            if(raw[82]>=options.Count||raw[82]!=(raw[83]&3)||raw[84]==0)
                throw new InvalidDataException("Auction changed option index differs from its actual replacement");
            options[raw[82]]=raw[84];
        }
        return options.ToImmutableHashSet();
    }
}
