using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// A clear-time reward owned by the settlement transaction.  It is deliberately
/// separate from the daily special-card entitlement: receiving this material
/// must never advance that daily counter.
/// </summary>
public sealed record LocalDungeonCompletionItemReward(LocalItemTemplate Template,uint Count,
    LocalItemAttributes Attributes,ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);

public sealed record LocalDungeonCompletionRewardPlan(string Policy,string ResourceHash,uint DungeonId,
    byte Maze,byte Tier,uint Total,ImmutableArray<LocalDungeonCompletionItemReward> Items);

public interface ILocalDungeonCompletionRewardCatalog
{
    string Hash { get; }
    LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight);
}

public static class LocalDungeonCompletionRewardRules
{
    public const uint TimeGuideStone=10312874;
    // Completion plans are owned by the PVF reward source.  Keep this policy
    // as an identity for the native source; do not encode a locally invented
    // total, probability range or stack split here.
    public const string Policy="PVF-native-completion/v1;source-item-quantity;source-weight;no-fixed-total";
    public const string CompletionVersion="pvf-native-completion/v1";

    // Stackables may use their native quick/shared slot or account inventory. Equipment and
    // weapons are ordinary one-item inventory grants and must remain in the
    // template's PVF bag range. Keep the receipt validator aligned with
    // LocalAssetMutations.PlanChange for every supported PVF row.
    internal static bool GrantSlot(LocalItemTemplate template,byte location,ushort slot)
        =>location==LocalItemRules.GrantLocation(template)
            &&(template.AccountCommonInventory?slot<LocalItemRules.CommonInventorySlotCount
                :template.AccountMaterialInventory?slot is >=LocalAccountMaterialInventory.FirstSlot and <=LocalAccountMaterialInventory.LastSlot
                :template.Kind==LocalItemKind.Stackable
                ?LocalSharedMaterialRules.GrantSlot(template,slot)
                :slot>=template.FirstBagSlot&&slot<=template.LastBagSlot);

    public static void Validate(LocalDungeonCompletionRewardPlan plan)
    {
        if(plan is null||plan.Policy!=Policy||plan.ResourceHash is not {Length:64}
            ||plan.ResourceHash.Any(c=>!Uri.IsHexDigit(c))||plan.DungeonId==0
            ||plan.Tier>4||plan.Total==0
            ||plan.Items.IsDefault||plan.Items.IsEmpty||plan.Items.Length>1024
            ||plan.Items.Aggregate(0UL,(sum,item)=>checked(sum+item.Count))!=(ulong)plan.Total)
            throw new InvalidDataException("Completion reward lacks its PVF source qualification");
        foreach(var item in plan.Items)
        {
            if(item is null||item.Template is null||!LocalItemRules.ValidTemplate(item.Template)
                ||item.Count==0||item.Count>item.Template.StackLimit
                ||item.Raw119.IsDefault||item.Raw119.Length!=119||item.Detail.IsDefault
                ||!LocalItemRules.SupportedNew(new(Guid.Empty,item.Template,item.Count,0,item.Template.FirstBagSlot,
                    item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Completion reward contains an invalid PVF item grant");
        }
    }

    public static ImmutableArray<LocalAssetGrant> Grants(LocalDungeonCompletionRewardPlan? plan)
    {
        if(plan is null)return [];
        Validate(plan);
        return plan.Items.Select(item=>new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
    }

    public static void ValidateGrants(LocalDungeonCompletionRewardPlan? plan,ImmutableArray<LocalAssetGrantResult> grants)
    {
        if(grants.IsDefault)throw new InvalidDataException("Completion actual grants are absent");
        if(plan is null)
        {
            if(!grants.IsEmpty)throw new InvalidDataException("Settlement acquired an unexpected completion item");
            return;
        }
        Validate(plan);
        var expected=plan.Items.GroupBy(item=>item.Template.TemplateId)
            .ToDictionary(group=>group.Key,group=>group.Sum(item=>(long)item.Count));
        var templates=plan.Items.GroupBy(item=>item.Template.TemplateId)
            .ToDictionary(group=>group.Key,group=>group.First().Template);
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Granted==0
                ||!expected.ContainsKey(grant.TemplateId)||grant.Granted>templates[grant.TemplateId].StackLimit
                ||!GrantSlot(templates[grant.TemplateId],grant.Location,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.GroupBy(grant=>grant.TemplateId).Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(grant=>(long)grant.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Completion actual grants differ from the frozen PVF item plan");
    }

    public static void ValidateCombinedGrants(LocalDungeonSpecialRewardPlan? special,
        LocalDungeonCompletionRewardPlan? completion,ImmutableArray<LocalAssetGrantResult> grants)
    {
        if(grants.IsDefault)throw new InvalidDataException("Settlement actual grants are absent");
        var expected=new Dictionary<uint,long>();
        var templates=new Dictionary<uint,LocalItemTemplate>();
        if(special is not null)
        {
            LocalDungeonSpecialRewardRules.Validate(special);
            foreach(var row in special.Items)
            {
                expected[row.Template.TemplateId]=expected.GetValueOrDefault(row.Template.TemplateId)+row.Count;
                templates[row.Template.TemplateId]=row.Template;
            }
        }
        if(completion is not null)
        {
            Validate(completion);
            foreach(var row in completion.Items)
            {
                uint templateId=row.Template.TemplateId;
                expected[templateId]=expected.GetValueOrDefault(templateId)+row.Count;
                templates[templateId]=row.Template;
            }
        }
        if(expected.Count==0)
        {
            if(!grants.IsEmpty)throw new InvalidDataException("Legacy gold-only card acquired unexpected items");
            return;
        }
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Granted==0||!expected.ContainsKey(grant.TemplateId)
                ||!GrantSlot(templates[grant.TemplateId],grant.Location,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.GroupBy(grant=>grant.TemplateId).Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(grant=>(long)grant.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Settlement actual grants differ from its frozen item plans");
    }
}
