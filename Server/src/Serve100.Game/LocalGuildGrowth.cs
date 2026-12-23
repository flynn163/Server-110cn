using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildMemberProgress(uint MonthlyContribution,int ContributionMonth);
public sealed record LocalGuildProgressState(uint GuildId,long Revision,uint GuildPoints,uint PublicFunds,ulong Experience,
    ushort MemberCapacity,ImmutableHashSet<uint> PurchasedContents,ImmutableDictionary<ushort,LocalGuildMemberProgress> Members)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalGuildRecruitment? Recruitment {get;init;}
    public ImmutableDictionary<uint,uint> DungeonGauges {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    // Local compatibility currency based on 86 gold donation. This is distinct
    // from the newer reform public funds and never grants other guild credit.
    public uint LegacyGoldFund {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint GuildCrystal {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalGuildGuardianProgress? Guardian {get;init;}
    // The starting membership limit is an explicit local policy based on the
    // completed 90 implementation. The matching PVF supplies the paid tiers.
    public static LocalGuildProgressState Empty(uint guild)=>new(guild,0,0,0,0,300,ImmutableHashSet<uint>.Empty,
        ImmutableDictionary<ushort,LocalGuildMemberProgress>.Empty);
}
public sealed record LocalGuildCargoUpgradeTier(ushort Capacity,uint Gold,uint PowerWarPoints,uint Coupons,ushort Add);
public sealed record LocalGuildGrowthContent(uint Id,byte Type,uint Value,int Days,byte Kind,uint ItemId,byte Flag,uint Price,string Text);
public sealed record LocalGuildLevelExperience(string Class,byte Level,uint Experience);
public sealed record LocalGuildGrowthDefinition(string ResourceHash,ushort InitialMemberCapacity,ushort MaximumCargoCapacity,
    ImmutableArray<LocalGuildCargoUpgradeTier> CargoUpgrade,ImmutableDictionary<uint,LocalGuildGrowthContent> Contents,
    ImmutableArray<LocalGuildLevelExperience> LevelExperience,uint DungeonClearGuildPoints,uint DonationUnit,uint ProperDungeonContribution)
{
    public ImmutableArray<LocalGuildHallNpcDefinition> HallNpcs {get;init;}=[];
    public uint HallCrystalLimit {get;init;}
}
public interface ILocalGuildGrowthCatalog {LocalGuildGrowthDefinition Definition {get;}}
public sealed record LocalGuildGrowthPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalGuildProgressState Progress,ushort? CargoCapacityNext=null);

public static partial class LocalGuildGrowthRules
{
    public const ushort InitialMemberCapacity=300,MaximumMemberCapacity=1000;
    public const string PowerWarStat="guild_power_war";
    public const uint CargoUpgradeCoupon=3261;
    public const string LegacyDonationPolicy="local-86-gold-donation/v1";
    public static void Validate(LocalGuildProgressState state)
    {
        if(state.Recruitment is {} recruitment&&!recruitment.Valid||state.GuildId is 0 or uint.MaxValue||state.Revision<0||state.LegacyGoldFund>int.MaxValue||state.MemberCapacity is <InitialMemberCapacity or >MaximumMemberCapacity
            ||state.Guardian is {} guardian&&(guardian.Level is <1 or >5||guardian.UpgradeEndsAt is <0 or >int.MaxValue
                ||guardian.Level==5&&guardian.UpgradeEndsAt!=0)
            ||state.PurchasedContents is null||state.PurchasedContents.Count>256||state.PurchasedContents.Contains(0)
            ||state.Members is null||state.Members.Count>MaximumMemberCapacity||state.DungeonGauges is null||state.DungeonGauges.Count>256
            ||state.DungeonGauges.Any(p=>p.Key==0||p.Value>10000)
            ||state.Members.Any(p=>p.Key==0||p.Value is null||p.Value.ContributionMonth==0&&p.Value.MonthlyContribution!=0
                ||p.Value.ContributionMonth!=0&&!ValidMonth(p.Value.ContributionMonth)))
            throw new InvalidDataException("Invalid complete guild progress state");
    }
    private static bool ValidMonth(int month)=>month is >=197001 and <=999912&&month%100 is >=1 and <=12;
    public static bool Same(LocalGuildProgressState a,LocalGuildProgressState b)=>a.GuildId==b.GuildId&&a.Revision==b.Revision
        &&a.Recruitment==b.Recruitment&&a.GuildPoints==b.GuildPoints&&a.PublicFunds==b.PublicFunds&&a.LegacyGoldFund==b.LegacyGoldFund&&a.Experience==b.Experience&&a.MemberCapacity==b.MemberCapacity
        &&a.GuildCrystal==b.GuildCrystal&&a.Guardian==b.Guardian
        &&a.PurchasedContents.SetEquals(b.PurchasedContents)&&a.Members.Count==b.Members.Count
        &&a.Members.All(p=>b.Members.TryGetValue(p.Key,out var member)&&member==p.Value)
        &&a.DungeonGauges.Count==b.DungeonGauges.Count&&a.DungeonGauges.All(p=>b.DungeonGauges.GetValueOrDefault(p.Key,uint.MaxValue)==p.Value);
    public static void RequireMember(LocalAccountSnapshot account,LocalGuildSnapshot guild,LocalGuildProgressState state,bool town=true)
    {
        Validate(state);if(town)LocalEquipmentCraftRules.RequireTown(account);
        var actor=account.Selected;var membership=actor?.Gameplay.Guild;
        if(actor is null||membership is null||membership.Id!=guild.Id||state.GuildId!=guild.Id
            ||!guild.Members.Any(m=>m.Id==actor.Id&&m.Grade==membership.Grade)||guild.Members.Length>state.MemberCapacity)
            throw new InvalidDataException("Guild progress requires current durable membership and capacity");
    }
    // The outer prepared transaction owns source receipts and increments the
    // revision once after combining credit with its other guild changes.
    public static LocalGuildProgressState Credit(LocalGuildProgressState before,ushort character,int month,
        uint guildPoints,uint contribution,ulong experience)
    {
        Validate(before);if(character==0||!ValidMonth(month))throw new InvalidDataException("Guild credit member or month is invalid");
        var members=before.Members;
        if(contribution!=0)
        {
            var prior=members.GetValueOrDefault(character,new(0,0));
            if(prior.ContributionMonth>month)throw new InvalidDataException("Guild contribution month cannot move backwards");
            uint total=checked((prior.ContributionMonth==month?prior.MonthlyContribution:0)+contribution);
            members=members.SetItem(character,new(total,month));
        }
        var next=before with{GuildPoints=checked(before.GuildPoints+guildPoints),Experience=checked(before.Experience+experience),Members=members};
        Validate(next);return next;
    }
    public static LocalGuildGrowthPlan BuyContent(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildSnapshot guild,
        LocalGuildProgressState before,LocalGuildCargoSnapshot cargo,uint contentId,LocalGuildGrowthDefinition definition)
    {
        LocalAssetsRules.Validate(assets,account);RequireMember(account,guild,before);
        if(account.Selected!.Gameplay.Guild!.Grade is not (1 or 2))throw new InvalidDataException("Guild content purchase requires master or vice master");
        if(definition.ResourceHash is not {Length:64}||!definition.ResourceHash.All(Uri.IsHexDigit)
            ||definition.InitialMemberCapacity!=InitialMemberCapacity||definition.MaximumCargoCapacity==0||definition.CargoUpgrade.IsDefaultOrEmpty
            ||cargo.GuildId!=guild.Id||cargo.Revision<0||cargo.Capacity>definition.MaximumCargoCapacity
            ||cargo.Items.IsDefault||cargo.Items.Length>cargo.Capacity||cargo.Items.Any(i=>i.Slot>=cargo.Capacity)
            ||!definition.Contents.TryGetValue(contentId,out var content)||content.Id!=contentId||content.Type is not (4 or 6)
            ||content.Days!=-1||content.Kind!=0||content.Flag!=0||content.Price==0||content.Value==0)
            throw new InvalidDataException("Guild expansion resource, product or cargo owner is invalid");
        if(before.GuildPoints<content.Price)throw new InvalidDataException("Guild points are insufficient");
        ushort? capacity=null;ushort members=before.MemberCapacity;
        if(content.Type==4)
        {
            if(cargo.Capacity<definition.CargoUpgrade.Min(t=>t.Capacity)||content.Value>definition.MaximumCargoCapacity-cargo.Capacity)
                throw new InvalidDataException("Guild cargo expansion exceeds its resource capacity");
            capacity=checked((ushort)(cargo.Capacity+content.Value));
        }
        else
        {
            var tiers=definition.Contents.Values.Where(c=>c.Type==6).Select(c=>c.Value).Distinct().Order().ToArray();
            uint previous=tiers.Where(v=>v<content.Value).DefaultIfEmpty(definition.InitialMemberCapacity).Max();
            if(content.Value>MaximumMemberCapacity||content.Value<=members||previous!=members||before.PurchasedContents.Contains(contentId))
                throw new InvalidDataException("Guild member expansion requires its unpurchased next tier");
            members=checked((ushort)content.Value);
        }
        var next=before with{Revision=checked(before.Revision+1),GuildPoints=before.GuildPoints-content.Price,MemberCapacity=members,
            PurchasedContents=before.PurchasedContents.Add(contentId)};
        Validate(next);return new(account.Selected,assets,next,capacity);
    }
    public static void ValidatePurchase(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildSnapshot guild,
        LocalGuildProgressState before,LocalGuildCargoSnapshot cargo,uint contentId,LocalGuildGrowthDefinition definition,LocalGuildGrowthPlan plan)
    {
        var expected=BuyContent(account,assets,guild,before,cargo,contentId,definition);
        if(expected.Character!=plan.Character||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!Same(expected.Progress,plan.Progress)||expected.CargoCapacityNext!=plan.CargoCapacityNext)
            throw new InvalidDataException("Guild expansion differs from its exact resource-paid plan");
    }
    public static LocalGuildGrowthPlan UpgradeCargo(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildSnapshot guild,
        LocalGuildProgressState before,LocalGuildCargoSnapshot cargo,LocalGuildGrowthDefinition definition)
    {
        LocalAssetsRules.Validate(assets,account);RequireMember(account,guild,before);
        if(account.Selected!.Gameplay.Guild!.Grade!=1)throw new InvalidDataException("Guild cargo tier upgrade requires the current master");
        if(definition.ResourceHash is not {Length:64}||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.CargoUpgrade.IsDefaultOrEmpty
            ||cargo.GuildId!=guild.Id||cargo.Revision<0||cargo.Items.IsDefault||cargo.Items.Length>cargo.Capacity
            ||cargo.Items.Any(i=>i.Slot>=cargo.Capacity)||cargo.Capacity>definition.MaximumCargoCapacity)
            throw new InvalidDataException("Guild cargo tier resource or complete owner is invalid");
        var tier=definition.CargoUpgrade.SingleOrDefault(t=>t.Capacity==cargo.Capacity)
            ??throw new InvalidDataException("Guild cargo capacity has no declared upgrade tier");
        if(tier.Add==0||tier.Gold==0||cargo.Capacity+tier.Add>definition.MaximumCargoCapacity)
            throw new InvalidDataException("Guild cargo upgrade exceeds its declared capacity or has no valid cost");
        // Missing history is explicitly unknown. It cannot authorize spending
        // personal power-war points or create a synthetic funded balance.
        if(!account.Selected.Stats.Values.TryGetValue(PowerWarStat,out long points)||points<0||points>uint.MaxValue||points<tier.PowerWarPoints)
            throw new InvalidDataException("Guild cargo personal power-war balance is unknown or insufficient");
        if(assets.Gold<tier.Gold)throw new InvalidDataException("Guild cargo upgrade gold is insufficient");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=tier.Coupons;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var row in LocalItemRules.All(assets).Where(r=>LocalItemQuickSlots.OpenInventory(r,assets)&&r.Template.Kind==LocalItemKind.Stackable
            &&r.Template.TemplateId==CargoUpgradeCoupon&&!r.Template.AccountCommonInventory&&!r.Template.FateCollection
            &&r.Detail.IsEmpty&&!r.Attributes.Locked&&(r.Attributes.ExpiresAt is null||r.Attributes.ExpiresAt>now)).OrderBy(r=>r.Slot))
        {
            uint count=Math.Min(remaining,row.Count);if(count!=0)debits.Add(new(row.InstanceId,count,row));remaining-=count;if(remaining==0)break;
        }
        if(remaining!=0)throw new InvalidDataException("Guild cargo upgrade coupons are insufficient");
        var character=account.Selected with{Stats=new(account.Selected.Stats.Values.SetItem(PowerWarStat,points-tier.PowerWarPoints))};
        var next=LocalAssetMutations.PlanChange(account,assets,debits.ToImmutable(),[],new(Gold:-(long)tier.Gold),nextCharacter:character);
        return new(character,next,before with{Revision=checked(before.Revision+1)},checked((ushort)(cargo.Capacity+tier.Add)));
    }
    public static LocalGuildGrowthPlan DonateGold(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildSnapshot guild,
        LocalGuildProgressState before,uint amount,LocalGuildGrowthDefinition definition)
    {
        LocalAssetsRules.Validate(assets,account);RequireMember(account,guild,before);
        if(account.Selected!.Gameplay.Guild!.Grade is <1 or >5||definition.ResourceHash is not {Length:64}
            ||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.DonationUnit!=1000||amount is 0 or >10000000
            ||amount%definition.DonationUnit!=0)
            throw new InvalidDataException("Local compatibility guild donation requires a positive signed amount up to 10000000 in 1000 gold units");
        uint fund=checked(before.LegacyGoldFund+amount);
        if(fund>int.MaxValue)throw new InvalidDataException("Local compatibility guild gold fund is full");
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:-(long)amount));
        return new(account.Selected,next,before with{Revision=checked(before.Revision+1),LegacyGoldFund=fund});
    }
}
