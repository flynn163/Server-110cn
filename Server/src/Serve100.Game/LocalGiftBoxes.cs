using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalGiftBoxSelection(uint TemplateId,byte Option);
public sealed record LocalGiftBoxAttributeSelection(uint TemplateId,byte Ability);
public sealed record LocalGiftBoxRuneSelection(uint TemplateId,byte First,byte Second,byte Third);
public sealed record LocalGiftBoxRequestChoices(ImmutableArray<LocalGiftBoxSelection> Items,
    ImmutableArray<LocalGiftBoxAttributeSelection> Attributes)
{
    public ImmutableArray<LocalGiftBoxRuneSelection> Runes {get;init;}=[];
}
public sealed record LocalGiftUpgrade(byte Level,uint Weight);
public sealed record LocalGiftBoxReward(uint TemplateId,uint Count,LocalItemTemplate? Template,string? UnavailableReason=null)
{
    public byte AttachType { get; init; }
    public bool EpicPiece {get;init;}
    public LocalGiftSpecialProduct? SpecialProduct { get; init; }
    public byte? FixedAbility { get; init; }
    public ImmutableArray<LocalGiftUpgrade> Upgrades { get; init; }=[];
    public byte Forge { get; init; }
    public uint Enchantment { get; init; }
    public byte? BroadcastUpgrade { get; init; }
    public bool Broadcast { get; init; }
    public LocalWalletChange? Wallet { get; init; }
    public LocalClient110OptionLevelRule? OptionLevelRule { get; init; }
}
public sealed record LocalGiftBoxCategory(ImmutableArray<LocalGiftBoxReward> Rewards,ImmutableArray<uint> RequiredItems)
{
    public byte Index { get; init; }
    public byte SubIndex { get; init; }
    public string? UnavailableReason { get; init; }
}
public sealed record LocalGiftBoxRandomEntry(ulong Weight,LocalGiftBoxReward Reward);
public sealed record LocalGiftBoxRandomPool(int DrawCount,ImmutableArray<LocalGiftBoxRandomEntry> Entries)
{
    public ushort UsableJobs { get; init; }=ushort.MaxValue;
    public bool ArcherOnly { get; init; }
    public byte MinimumLevel { get; init; }=1;
    public byte MaximumLevel { get; init; }=byte.MaxValue;
    public byte? GrowType { get; init; }
    public string? UnavailableReason { get; init; }
    public bool PermitsJob(byte job)=>ArcherOnly?job==16:LocalItemRules.PermitsJob(UsableJobs,job);
}
public sealed record LocalGiftBoxMaterial(uint TemplateId,uint Count);
// -1: fixed package, 0: a complete category, positive: exact number of distinct choices.
public sealed record LocalGiftBoxDefinition(LocalItemTemplate Template,int SelectionCount,ImmutableArray<LocalGiftBoxCategory> Categories)
{
    public bool SetEpicExchangeInstanceType { get; init; }
    public bool SetDisjointInstanceType { get; init; }
    public bool SetBanTransportStone { get; init; }
    public bool RandomUse { get; init; }
    public LocalRuneRandomBoxDefinition? RuneRandom {get;init;}
    public ImmutableArray<LocalGiftBoxRandomPool> RandomPools { get; init; }=[];
    public ImmutableArray<LocalGiftBoxMaterial> Materials { get; init; }=[];
    public long? UsableFrom { get; init; }
    public byte MaximumLevel { get; init; }=byte.MaxValue;
    public bool OneShotEquipmentBox { get; init; }
    public bool Client110Verified { get; init; }
    public bool ArcherOnly { get; init; }
    public LocalGiftBoxUsagePolicy? Usage { get; init; }
    public LocalClient110OptionLevelRule? OptionLevelRule { get; init; }
    public ushort RequestOpcode=>OneShotEquipmentBox?(ushort)507:RandomUse || SelectionCount>=0?(ushort)160:(ushort)510;
}
public sealed record LocalGiftBoxPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,ImmutableArray<LocalGiftBoxReward> Rewards)
{
    public ImmutableArray<LocalAssetDebit> Debits { get; init; }=[];
}

public static partial class LocalGiftBoxRules
{
    public static LocalAssetsSnapshot Open(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        ImmutableArray<LocalGiftBoxSelection> selections,LocalGiftBoxDefinition definition,DateTimeOffset now,
        byte categoryIndex=0,byte categorySubIndex=0)
        =>Plan(account,before,slot,selections,definition,now,categoryIndex,categorySubIndex).Assets;

    public static LocalGiftBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        ImmutableArray<LocalGiftBoxSelection> selections,LocalGiftBoxDefinition definition,DateTimeOffset now,
        byte categoryIndex=0,byte categorySubIndex=0,ImmutableArray<LocalGiftBoxAttributeSelection> attributes=default,
        Func<ulong,ulong>? random=null,ImmutableArray<LocalGiftBoxRuneSelection> runes=default,uint openCount=1,
        ILocalClient110GrowthCatalog? growth110=null)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==slot)
            ??throw Reject(LocalGiftFailure.MissingSource,"Gift box source slot is empty");
        var character=account.Selected??throw new LocalEntryLeaseException();
        if(openCount is 0 or >4096 || source.Count<openCount)
            throw Reject(LocalGiftFailure.Quantity,"Gift batch count is invalid or exceeds the source quantity");
        if(openCount>1 && (!definition.RandomUse || definition.Usage is not null))
            throw Reject(LocalGiftFailure.RequestType,"This gift does not support batch use");
        CheckSource(source,character,now.ToUnixTimeSeconds(),definition.MaximumLevel,definition.UsableFrom,allowArcher:definition.Template.ArcherPermitted);
        if(definition.ArcherOnly && character.Job!=16) throw Reject(LocalGiftFailure.Job,"Gift box requires an archer");
        LocalItemTradeRules.ValidateState(source);
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Template) || !LocalItemRules.OrdinaryCore(source)
            || !LocalItemQuickSlots.OpenInventory(source,before))
            throw new InvalidDataException("Gift box source is unavailable");
        if(!definition.RandomUse && definition.Categories.IsDefaultOrEmpty || definition.SelectionCount is <-1 or >255)
            throw Reject(LocalGiftFailure.UnavailableReward,"Gift box category definition is unavailable");
        if(selections.IsDefault || selections.Length>255 || selections.Any(s=>s is null || s.TemplateId==uint.MaxValue || s.Option!=0)
            || selections.Select(s=>s.TemplateId).Distinct().Count()!=selections.Length)
            throw Reject(LocalGiftFailure.Selection,"Gift box choices are invalid");
        if(attributes.IsDefault)attributes=[];
        if(runes.IsDefault)runes=[];
        if(attributes.Any(a=>a is null) || attributes.Select(a=>a.TemplateId).Distinct().Count()!=attributes.Length)
            throw Reject(LocalGiftFailure.Selection,"Gift box attribute choices are invalid");
        if(runes.Any(r=>r is null || !selections.Any(s=>s.TemplateId==r.TemplateId))
            ||runes.Select(r=>r.TemplateId).Distinct().Count()!=runes.Length)
            throw new InvalidDataException("Gift talisman socket choices are invalid");
        if(definition.RuneRandom is {} rune && (!definition.RandomUse || !definition.RandomPools.IsEmpty
            ||!LocalItemRules.SameBoxSourceTemplate(definition.Template,rune.Source)))
            throw new InvalidDataException("Rune gift probability rules do not belong to this source template");
        var usage=PlanUsage(character.Gameplay,definition,now);
        var debits=MaterialDebits(before,source,definition.Materials,now,definition.Usage?.ConsumeSource??true,openCount);
        ImmutableArray<LocalGiftBoxReward> rewards;
        if(definition.RandomUse)
        {
            if(selections.Length!=0 || attributes.Length!=0 || runes.Length!=0)throw new InvalidDataException("Random gift cannot accept client reward choices");
            var pools=definition.RuneRandom is {} runeDefinition?LocalRuneGiftRules.Pools(character,runeDefinition):definition.RandomPools;
            rewards=Draw(character,pools,now,random,eligible=>
            {
                RequireRestrictedEquipment(definition,eligible.SelectMany(p=>p.Entries.Where(e=>e.Weight>0).Select(e=>e.Reward)).Concat(usage.Bonus));
                EnsureRandomCapacity(account,before,debits,eligible,usage.Bonus,now,openCount);
            },openCount);
        }
        else if(definition.SelectionCount==-1)
        {
            if(selections.Length!=0 || definition.Categories.Length!=1)
                throw new InvalidDataException("Fixed gift box cannot accept choices");
            var category=definition.Categories[0];
            if(category.UnavailableReason is {} reason)throw Reject(LocalGiftFailure.UnavailableReward,reason);
            rewards=category.Rewards;
        }
        else
        {
            if(selections.Length==0 || definition.SelectionCount>0 && selections.Length!=definition.SelectionCount)
                throw Reject(LocalGiftFailure.Selection,"Gift box requires its exact selection count");
            // Native request contains item identities, never client-supplied reward quantities.
            var ids=selections.Select(s=>s.TemplateId).ToHashSet();
            var matching=definition.Categories.Where(c=>c.Index==categoryIndex && c.SubIndex==categorySubIndex
                && !c.Rewards.IsDefaultOrEmpty && !c.RequiredItems.IsDefault
                && c.RequiredItems.All(ids.Contains) && selections.All(s=>c.Rewards.Any(r=>r.TemplateId==s.TemplateId))
                && (definition.SelectionCount!=0 || c.Rewards.Length==ids.Count)).ToArray();
            if(matching.Length==0)throw Reject(LocalGiftFailure.Selection,"Gift box choices do not belong to one resource category");
            var category=matching[0];
            if(category.UnavailableReason is {} reason)throw Reject(LocalGiftFailure.UnavailableReward,reason);
            rewards=selections.Select(s=>category.Rewards.Single(r=>r.TemplateId==s.TemplateId)).ToImmutableArray();
            if(matching.Skip(1).Any(c=>c.UnavailableReason is not null || rewards.Any(r=>
                c.Rewards.Single(other=>other.TemplateId==r.TemplateId)!=r)))
                throw new InvalidDataException("Gift box choices are ambiguous across resource categories");
        }
        rewards=rewards.AddRange(usage.Bonus);
        if(rewards.IsDefaultOrEmpty || rewards.Length>4096)
            throw Reject(LocalGiftFailure.UnavailableReward,"Gift box complete rewards are unavailable");
        if(attributes.Any(a=>!rewards.Any(r=>r.TemplateId==a.TemplateId && r.SpecialProduct?.Template.Kind==LocalSpecialItemKind.Avatar)))
            throw Reject(LocalGiftFailure.Selection,"Gift box attribute does not belong to a selected avatar");
        if(attributes.Any(a=>a.Ability==255&&!rewards.Any(r=>r.TemplateId==a.TemplateId
            &&r.SpecialProduct is {AllowsUnselectedAbility:true,Template.Kind:LocalSpecialItemKind.Avatar,Template.WornSlot:9 or 10} product
            &&product.Abilities.Count==1&&product.Abilities.ContainsKey(0))))
            throw Reject(LocalGiftFailure.Selection,"Unselected avatar ability requires a neutral weapon resource");
        if(runes.Any(a=>!rewards.Any(r=>r.TemplateId==a.TemplateId && r.SpecialProduct?.Template.Kind==LocalSpecialItemKind.RuneTotem)))
            throw Reject(LocalGiftFailure.Selection,"Gift talisman sockets do not belong to a selected talisman");
        RequireRestrictedEquipment(definition,rewards);
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var specials=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        var wallet=new LocalWalletChange();
        var pieces=before.EpicPieces;
        foreach(var reward in rewards)
        {
            if(reward.EpicPiece)
            {
                if(definition.RandomUse||definition.SelectionCount!=1||rewards.Length!=1||reward.Count==0
                    ||reward.Template is not {Kind:LocalItemKind.Stackable} piece||piece.TemplateId!=reward.TemplateId)
                    throw new InvalidDataException("Epic book gift needs one selected fragment");
                pieces=pieces.SetItem(reward.TemplateId,checked(pieces.GetValueOrDefault(reward.TemplateId)+(int)reward.Count));
            }
            else if(reward.Wallet is {} balance)
            {
                if(!ValidWalletReward(reward,balance))
                    throw new InvalidDataException("Gift virtual reward is not a verified wallet grant");
                wallet=wallet with {Gold=checked(wallet.Gold+balance.Gold),Coin=checked(wallet.Coin+balance.Coin)};
            }
            else if(reward.SpecialProduct is {} product)
            {
                var bag=LocalSpecialAssetsRules.Bag(product.Template.Kind,account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);
                if(product.Template.TemplateId!=reward.TemplateId || reward.Count==0 || reward.Count>bag.Last-bag.First+1)
                    throw new InvalidDataException("Gift special reward identity or quantity is invalid");
                var explicitAttribute=attributes.SingleOrDefault(a=>a.TemplateId==reward.TemplateId);
                byte ability=definition.SelectionCount==-1&&explicitAttribute is not null
                    ?explicitAttribute.Ability
                    :reward.FixedAbility??explicitAttribute?.Ability
                        ??(product.Abilities.Count==1?product.Abilities.Keys.Single():(byte)255);
                if(product.Template.Kind!=LocalSpecialItemKind.Avatar)ability=0;
                for(uint n=0;n<reward.Count;n++)
                {
                    var grant=LocalGiftSpecialRewards.Create(product,ability,now,
                        runeSelection:runes.SingleOrDefault(r=>r.TemplateId==reward.TemplateId),random:random);
                    if(definition.SetDisjointInstanceType || definition.SetBanTransportStone)
                        grant=grant with {Attributes=grant.Attributes with {DisjointRestricted=definition.SetDisjointInstanceType,
                            BanTransportStone=definition.SetBanTransportStone}};
                    specials.Add(grant);
                }
            }
            else if(reward.Template is {} template && template.TemplateId==reward.TemplateId)
            {
                if(template.Kind==LocalItemKind.Stackable)grants.Add(Grant(template,reward.Count,now));
                else
                {
                    if(reward.Count is 0 or >56)throw new InvalidDataException("Gift equipment quantity exceeds the bag capacity");
                    for(uint n=0;n<reward.Count;n++)
                    {
                        var grant=Grant(template,1,now);
                        if(definition.SetEpicExchangeInstanceType)
                            grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true}};
                        if(definition.SetDisjointInstanceType || definition.SetBanTransportStone)
                            grant=grant with {Attributes=grant.Attributes with {DisjointRestricted=definition.SetDisjointInstanceType,
                                BanTransportStone=definition.SetBanTransportStone}};
                        byte upgrade=DrawUpgrade(reward,random,definition.Client110Verified);
                        if(upgrade!=0)grant=grant with {Attributes=grant.Attributes with {Reinforcement=upgrade},Raw119=grant.Raw119.SetItem(10,upgrade)};
                        if(reward.Forge!=0)grant=grant with {Attributes=grant.Attributes with {Forge=reward.Forge},Raw119=grant.Raw119.SetItem(0x57,reward.Forge)};
                        if(reward.Enchantment!=0)
                        {
                            var raw=grant.Raw119.ToArray();
                            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),reward.Enchantment);
                            grant=grant with {Attributes=grant.Attributes with {Enchantment=reward.Enchantment},Raw119=raw.ToImmutableArray()};
                        }
                        var optionRule=reward.OptionLevelRule??definition.OptionLevelRule;
                        if(growth110 is not null)
                        {
                            bool isSeon110=template.MinimumLevel>=110;
                            int? rolledLevel=optionRule is {} rule
                                ?growth110.RollOptionLevel(rule,isSeon110,random)
                                :1;
                            if(rolledLevel is {} targetLevel
                                && LocalClient110GrowthRules.BuildSeededOptions(template,growth110,targetLevel) is {} seededOptions)
                            {
                                grant=grant with {Attributes=grant.Attributes with {Epic110Options=seededOptions}};
                            }
                        }
                        grants.Add(grant);
                    }
                }
            }
            else
                throw Reject(LocalGiftFailure.UnavailableReward,reward.UnavailableReason??"Gift box reward requires unsupported instance details");
        }
        var nextCharacter=character with {Gameplay=specials.Count==0?usage.Profile:LocalSpecialAssetsRules.PlanGrant(usage.Profile,specials.ToImmutable())};
        var assets=LocalAssetMutations.PlanChange(account,before,debits,grants.ToImmutable(),wallet,nextCharacter:nextCharacter,debitTime:now);
        return new(nextCharacter,assets with {EpicPieces=pieces},rewards){Debits=debits};
    }

    private static void RequireRestrictedEquipment(LocalGiftBoxDefinition definition,IEnumerable<LocalGiftBoxReward> rewards)
    {
        if(definition.SetEpicExchangeInstanceType && ((!definition.RandomUse && definition.SelectionCount<0)
            ||rewards.Any(r=>r.Template is not {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment}
                ||r.SpecialProduct is not null||r.Wallet is not null)))
            throw new InvalidDataException("Epic exchange gift requires ordinary equipment");
        if((definition.SetDisjointInstanceType || definition.SetBanTransportStone)
            && rewards.Any(r=>r.Wallet is not null || r.UnavailableReason is not null
                || !(r.Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} template
                    && LocalItemRules.ValidTemplate(template) && r.SpecialProduct is null
                    || definition.Client110Verified && r.Template is {Kind:LocalItemKind.Stackable} stackable
                    && LocalItemRules.ValidTemplate(stackable) && r.SpecialProduct is null
                    || r.Template is null && r.SpecialProduct is {} product
                    && (product.Template.Kind==LocalSpecialItemKind.RuneTotem || definition.Client110Verified)
                    && LocalSpecialAssetsRules.ValidTemplate(product.Template))))
            throw new InvalidDataException("Gift instance restrictions require complete ordinary or talisman equipment rewards");
    }

    private static byte DrawUpgrade(LocalGiftBoxReward reward,Func<ulong,ulong>? random,bool client110Verified=false)
    {
        if(reward.Upgrades.IsDefault)throw new InvalidDataException("Gift upgrade table is uninitialized");
        if(reward.Upgrades.IsEmpty)return 0;
        bool validTarget=client110Verified
            ?reward.Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} eq && LocalItemRules.ValidTemplate(eq)
            :reward.Template is {PvfGiftItem:true,Kind:not LocalItemKind.Stackable};
        if(!validTarget
            || reward.Upgrades.Length>32 || reward.Upgrades.Any(p=>p.Level>31)
            || reward.Upgrades.Select(p=>p.Level).Distinct().Count()!=reward.Upgrades.Length)
            throw new InvalidDataException("Gift upgrade table or equipment is invalid");
        ulong total=0;foreach(var row in reward.Upgrades)total=checked(total+row.Weight);
        if(total==0)throw new InvalidDataException("Gift upgrade weight sum is zero");
        ulong pick=reward.Upgrades.Count(p=>p.Weight>0)==1?0:random?.Invoke(total)??RandomBelow(total);
        if(pick>=total)throw new InvalidDataException("Gift upgrade random source is out of range");
        foreach(var row in reward.Upgrades){if(pick<row.Weight)return row.Level;pick-=row.Weight;}
        throw new InvalidDataException("Gift upgrade draw has no result");
    }

    public static LocalAssetGrant Grant(LocalItemTemplate template,uint count,DateTimeOffset now,uint? qualitySeed=null)
    {
        if(!LocalItemRules.ValidTemplate(template) || count==0 || LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} end && end<=now.ToUnixTimeSeconds())
            throw Reject(LocalGiftFailure.UnavailableReward,"Gift box reward template, quantity or expiry is unavailable");
        var raw=new byte[119];
        byte binding=template.InitialSealed?(byte)1:(byte)0;
        raw[13]=binding;
        long? expires=AcquisitionDeadline(template,now);
        if(expires is {} deadline && (deadline<=now.ToUnixTimeSeconds() || deadline>int.MaxValue))
            throw new InvalidDataException("Gift lifetime exceeds the native expiration range");
        if(expires is {} expiry)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
        uint quality=template.Kind==LocalItemKind.Stackable?0u:qualitySeed??(uint)RandomNumberGenerator.GetInt32(1,999999999);
        if(template.Kind!=LocalItemKind.Stackable && quality is 0 or >=999999999)
            throw new InvalidDataException("Gift equipment quality is outside the native range");
        return new(template,count,new(quality,template.MaximumDurability,Binding:binding,ExpiresAt:expires)
            {TradeState=LocalItemTradeRules.NewState(template)},raw.ToImmutableArray());
    }
    internal static long? AcquisitionDeadline(LocalItemTemplate template,DateTimeOffset now)
    {
        long? expires=LocalFixedExpirationPolicy.EffectiveResourceExpiration(template);
        if(template.RelativeLifetimeSeconds>0)
        {
            long relative=checked(now.ToUnixTimeSeconds()+template.RelativeLifetimeSeconds);
            expires=expires is {} absolute?Math.Min(absolute,relative):relative;
        }
        if(template.DailyDeletion || template.WeeklyDeletionDay is not null)
        {
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
            if(template.DailyDeletion)
            {
                if(reset<=local)reset=reset.AddDays(1);
            }
            else
            {
                reset=reset.AddDays((7+template.WeeklyDeletionDay!.Value-(int)reset.DayOfWeek)%7);
                if(reset<=local)reset=reset.AddDays(7);
            }
            expires=expires is {} absolute?Math.Min(absolute,reset.ToUnixTimeSeconds()):reset.ToUnixTimeSeconds();
        }
        if(LocalFixedExpirationPolicy.EffectiveMonthlyDeletion(template))
        {
            // Matched PVF [fatiguetime monthly delete]: even a grant on day1
            // before06:00 expires that morning (490709560's explicit explanation).
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,1,6,0,0,local.Offset);
            if(reset<=local)reset=reset.AddMonths(1);
            expires=expires is {} absolute?Math.Min(absolute,reset.ToUnixTimeSeconds()):reset.ToUnixTimeSeconds();
        }
        return expires;
    }
    private static bool ValidWalletReward(LocalGiftBoxReward reward,LocalWalletChange wallet)
        =>reward.Count>0 && wallet.Cera==0 && (reward.TemplateId==0 && wallet.Gold==reward.Count && wallet.Coin==0
            || reward.TemplateId==1 && wallet.Coin==reward.Count && wallet.Gold==0);
}
