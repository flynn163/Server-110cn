using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalFateRewardBoxDefinition(ImmutableDictionary<uint,LocalFateBoxRule> Boxes,
    string ResourceHash,bool ArchivedEventReactivated)
{
    public bool Client110 {get;init;}
}
public interface ILocalFateRewardBoxCatalog { LocalFateRewardBoxDefinition? Definition { get; } }

public static class LocalFateRewardBoxRules
{
    // Each booster has one frozen candidate. Its native weight need not use a
    // common denominator; acquisition does not perform the reward's later use.
    public static readonly ImmutableDictionary<uint,(uint Reward,uint Count)> Products=
        new Dictionary<uint,(uint,uint)>{[490023504]=(490023505,1),[490023506]=(10319615,50),
            [490023507]=(490023508,1)}.ToImmutableDictionary();
    public static readonly ImmutableDictionary<uint,(uint Reward,uint Count)> Client110Products=
        new Dictionary<uint,(uint,uint)>{[490023504]=(10336286,10),[490023506]=(10345004,36),
            [490023507]=(10336286,2),[490023509]=(10327281,500),[490023510]=(10334795,100),
            [490023514]=(10344910,200),[490023515]=(10327282,150)}.ToImmutableDictionary();

    // Only the seven exact source scripts from the first 110CN release may retain
    // their original inventory identity. Purchases and their receipts are immutable.
    private static readonly ImmutableDictionary<uint,string> PreviousSources=
        new Dictionary<uint,string>
        {
            [490023504]="A0C080EDC1F9A5FCDA73DF3F6BC5DBE26DCA8C9EF3B695D4813D51AE2D17A0EF",
            [490023506]="1F124D9669F92369362A9F1EEF4F3A1A53386911B406346189D59B6D9972E876",
            [490023507]="BB2D9BD9160D23C228DD8818A1EF742AA468C62B825CA99676A4DEA168D01570",
            [490023509]="0D9F10FD9F79A0E39DC7443A14DD9628AFC973C45C695CE545FB607EFA675594",
            [490023510]="DC76526B2AB571FB346545244435DF33C9DB5A1CFF0B1A6288099B358F825E0F",
            [490023514]="EE8E6046E5AC5C86B57F373DA9E8EAB810080E129491F014BF6DB29A72FFD1A5",
            [490023515]="CCBE9FBE398D2EA5CBA6BD31E12D8AE8A21FFA8B52D273FD2BA207D62863CEA1",
        }.ToImmutableDictionary();

    public static void ValidateDefinition(LocalFateRewardBoxDefinition definition)
    {
        var products=definition.Client110?Client110Products:Products;
        if(definition.ResourceHash is not {Length:64} || !definition.ResourceHash.All(Uri.IsHexDigit)
            || !definition.ArchivedEventReactivated || definition.Boxes is null || definition.Boxes.Count!=products.Count)
            throw new InvalidDataException("Frozen activity reward box definition is incomplete");
        foreach(var pair in definition.Boxes)
        {
            var rule=pair.Value;
            if(rule is null || rule.Source is null || rule.Reward is null || !products.TryGetValue(pair.Key,out var expected) || rule.Source.TemplateId!=pair.Key
                || rule.Reward.TemplateId!=expected.Reward || rule.RewardCount!=expected.Count
                || rule.RewardAttachType!=(expected.Reward==490023505?(byte)5:(byte)1)
                || !Ordinary(rule.Source,65,120))
                throw new InvalidDataException("Unsupported frozen activity reward box rule");
            bool material=definition.Client110?expected.Reward!=10336286:expected.Reward==10319615;
            if(!Ordinary(rule.Reward,material?(ushort)121:(ushort)65,material?(ushort)176:(ushort)120)
                || definition.Client110 && (rule.Reward.PvfGiftItem!=!material || rule.Reward.AccountMaterialInventory
                    || rule.Reward.ResourceExpiration!=null || rule.Reward.RelativeLifetimeSeconds!=0
                    || rule.Reward.DailyDeletion || rule.Reward.WeeklyDeletionDay!=null
                    || rule.RewardCount>LocalItemRules.StackCapacity(rule.Reward)))
                throw new InvalidDataException("Unsupported frozen activity reward box rule");
        }
        static bool Ordinary(LocalItemTemplate template,ushort first,ushort last)=>LocalItemRules.ValidTemplate(template)
            && template.Kind==LocalItemKind.Stackable && !template.AccountCommonInventory && !template.FateCollection
            && template.FirstBagSlot==first && template.LastBagSlot==last && template.MinimumLevel==1
            && template.UsableJobs==ushort.MaxValue;
    }
    public static (LocalAssetsSnapshot Next,LocalFateBoxRule Rule,uint Granted) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalFateRewardBoxDefinition definition,LocalFateBoxCommand command)
    {
        ValidateDefinition(definition);
        var boxes=definition.Boxes;
        if(definition.Client110)
        {
            LocalAssetsRules.Validate(before,account);
            var item=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.Slot);
            if(item is not null && boxes.TryGetValue(item.Template.TemplateId,out var rule)
                && item.Template!=rule.Source && PreviousSources.TryGetValue(item.Template.TemplateId,out var hash)
                && item.Template==rule.Source with {ResourceHash=hash})
                boxes=boxes.SetItem(item.Template.TemplateId,rule with {Source=item.Template});
        }
        return LocalFateBoxRules.Plan(account,before,boxes,definition.ResourceHash,definition.ArchivedEventReactivated,command,false);
    }
}
