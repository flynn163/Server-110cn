using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalItemTradePolicy(int Limit,bool AccountAfterTrade,string ResourceHash);
public sealed record LocalItemTradeState(int Completed,int Limit,bool AccountAfterTrade,string ResourceHash)
{
    // The same exhausted counter can mean account-bound by trade or character-bound by wear.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool BoundByWear {get;init;}
}
public sealed partial record LocalItemTemplate
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalItemTradePolicy? TradePolicy {get;init;}
}
public sealed partial record LocalItemAttributes
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalItemTradeState? TradeState {get;init;}
}
public static class LocalItemTradeRules
{
    internal static LocalItemAsset PrepareOneTradeMaterial(LocalItemAsset row,ILocalPlayerMailPolicy policy)
    {
        var template=row.Template;
        if(template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,PvfGiftItem:false,
                InitialSealed:false,AccountAfterFirstTrade:false,TradePolicy:null}
            ||row.Attributes.TradeState is not null||!policy.AllowClient110ExtendedMail
            ||policy.Attachment(template.TemplateId) is not {OneTradeMaterial:true,TradeOnlyAuction:false} permission
            ||permission.ResourceHash!=template.ResourceHash||permission.TemplateId!=template.TemplateId
            ||policy.TradeTemplate(template.TemplateId) is not {TradePolicy:{Limit:1,AccountAfterTrade:true} trade} verified
            ||verified!=(template with {TradePolicy=trade,AccountAfterFirstTrade=true,PvfGiftItem=true})
            ||!LocalItemRules.OrdinaryCore(row))return row;
        return row with {Template=verified,Attributes=row.Attributes with {TradeState=NewState(verified)}};
    }
    public static bool SupportedDeadline(LocalItemAsset row,long at)
    {
        var t=row.Template;
        if(at is <=0 or >int.MaxValue||row.Attributes.ExpiresAt is not {} end||end<=at||end>int.MaxValue
            ||t.Kind!=LocalItemKind.Stackable||!(t.PvfGiftItem||t.CashPackage||t.CashPackageReward)||!LocalItemRules.ValidTemplate(t)
            ||!LocalItemRules.OrdinaryCore(row))return false;
        long? latest=LocalGiftBoxRules.AcquisitionDeadline(t,DateTimeOffset.FromUnixTimeSeconds(at));
        // A relative-period instance could have been acquired before the current quote.
        // A fixed or calendar deadline must equal this period's original cutoff.
        return latest is {} bound&&(t.RelativeLifetimeSeconds==0?end==bound:end<=bound);
    }
    internal static LocalItemAsset AdvanceTransfer(LocalItemAsset source)
    {
        var state=source.Attributes.TradeState;
        if(state is null&&source.Template.Kind==LocalItemKind.WeiyangCompass&&source.Template.Weiyang?.AccountAfterFirstTrade==true)
            state=new(0,1,true,source.Template.ResourceHash);
        if(state is null)return source;
        ValidateState(source);
        if(state.Completed>=state.Limit)throw new InvalidDataException("Saved item has exhausted its finite trade count");
        return source with {Attributes=source.Attributes with {TradeState=state with {Completed=checked(state.Completed+1)}}};
    }
    public static bool ValidPolicy(LocalItemTemplate template)=>template.TradePolicy is null
        ||template.TradePolicy is {Limit:>=1 and <=15} policy&&policy.ResourceHash==template.ResourceHash
            &&(!policy.AccountAfterTrade||template.AccountAfterFirstTrade);
    public static LocalItemTradeState? NewState(LocalItemTemplate template)
    {
        if(!ValidPolicy(template))throw new InvalidDataException("New trade state requires its exact frozen resource policy");
        return template.TradePolicy is {} policy?new(0,policy.Limit,policy.AccountAfterTrade,policy.ResourceHash):null;
    }
    public static bool InitialOrAbsent(LocalItemAsset row)=>row.Attributes.TradeState is null
        ||ValidPolicy(row.Template)&&row.Attributes.TradeState==NewState(row.Template);
    internal static LocalItemAsset BindByWear(LocalItemAsset row,byte destination,ILocalItemTemplates? templates)
    {
        if((destination!=3&&row.Location!=3)||row.Attributes.TradeState is {BoundByWear:true}
            ||row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||templates?.BindsOnWear(row.Template)!=true)return row;
        // Keep the original frozen template, including for equipment acquired before this rule.
        var state=new LocalItemTradeState(1,1,true,row.Template.ResourceHash){BoundByWear=true};
        var result=row with {Attributes=row.Attributes with {TradeState=state}};
        ValidateState(result);
        return result;
    }
    public static bool IsValidState(LocalItemAsset row)
    {
        if(!ValidPolicy(row.Template))return false;
        if(row.Attributes.TradeState is not {} state)return true;
        var policy=row.Template.TradePolicy;
        if(state.BoundByWear)
            return row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
                &&!row.Template.InitialSealed&&row.Attributes.Binding==0
                &&state is {Completed:1,Limit:1,AccountAfterTrade:true}&&state.ResourceHash==row.Template.ResourceHash
                &&(policy is null or {Limit:1,AccountAfterTrade:true});
        if(policy is null&&row.Template.Kind==LocalItemKind.WeiyangCompass&&row.Template.Weiyang?.AccountAfterFirstTrade==true)
            policy=new(1,true,row.Template.ResourceHash);
        return policy is not null&&state.Limit==policy.Limit&&state.AccountAfterTrade==policy.AccountAfterTrade
            &&state.ResourceHash==policy.ResourceHash&&state.Completed>=0&&state.Completed<=state.Limit;
    }
    public static void ValidateState(LocalItemAsset row)
    {
        if(!ValidPolicy(row.Template))throw new InvalidDataException("Saved item trade policy differs from its frozen template");
        if(!IsValidState(row))
            throw new InvalidDataException("Saved item finite trade state is absent or inconsistent");
    }
}
