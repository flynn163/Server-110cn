using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalQuestKind { MeetNpc,ClearMap,HuntEnemy,HuntMonster,Seeking,SeekAndMeetNpc,QuestClear,ReachRange,ClearCondition,Unsupported,Cinematic,Question,UseItemAndMeetNpc,DuelTraining,UiClick,RaidPhaseClear,ExpertTutorial,ClearDungeonIndex,LegionContentClear,ClientAction }
public enum LocalQuestDungeonEventKind { MonsterKilled,RoomCleared,DungeonCleared }
public sealed record LocalQuestDungeonEvent(string Key,int Dungeon,LocalQuestDungeonEventKind Kind,int MonsterCode=0,int MonsterKind=1,uint MapId=0,int Difficulty=0)
{
    // The accepted combat owner supplies the frozen spawn type, never C33.
    public byte MonsterType {get;init;}
    public short DuskyOperation {get;init;}

    internal static LocalQuestDungeonEvent Cleared(LocalDungeonState run,uint mapId)
        =>new($"dungeon-clear:{run.RunId:N}",checked((int)run.Definition!.Id),LocalQuestDungeonEventKind.DungeonCleared,
            MapId:mapId,Difficulty:run.Definition.Difficulty) { DuskyOperation=run.DuskyOperation };
}
public sealed record LocalQuestTarget(int Job,int Grow,int Awakening)
{public bool Matches(LocalCharacter c)=> (Job<0||Job==c.Job)&&(Grow<0||Grow==(c.Gameplay.Progression.GrowType&15))&&(Awakening<0||Awakening==(c.Gameplay.Progression.GrowType>>4));}
public sealed record LocalQuestItemRequirement(uint Template,uint Count);
public sealed record LocalQuestDungeonRequirement(int Dungeon,int MinimumDifficulty);
public sealed record LocalQuestRewardRow(LocalQuestItemRequirement Item,int Job=-1,int Grow=-1);
public sealed record LocalQuestAwakening(int Job,int Grow,byte Stage=1);
public sealed record LocalQuestNpcRangeTarget(uint NpcId,ushort Town,ushort Area,ushort X,ushort Y,string ResourceHash)
{
    public LocalQuestNpcVisibilityPolicy? Visibility {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110Dynamic {get;init;}
}
public sealed record LocalQuestTownCinematicTarget(uint Movie,ushort Town,ushort Area);
public sealed record LocalQuestDungeonCinematicTarget(uint Movie,uint Map,string ResourceHash);
public sealed record LocalQuestDefinition(ushort Id,LocalQuestKind Kind,int Subtype,ImmutableArray<int> Data,string Hash,
    byte MinimumLevel,byte MaximumLevel,int Job,int Grow,int GrowNumber,string Grade,ushort Parent,
    ImmutableArray<ImmutableArray<ushort>> Required,ImmutableArray<(ushort Quest,byte Answer)> Answers,
    ImmutableArray<ushort> Collisions,ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets,
    ImmutableArray<ushort> Children,ImmutableArray<LocalQuestItemRequirement> Materials,ImmutableArray<LocalQuestItemRequirement> Rewards,
    LocalQuestAwakening? AwakeningAward,string? UnsupportedReason=null)
{
    public LocalCommunicatorTarget? CommunicatorTarget {get;init;}
    public byte QuestionChoices {get;init;}
    public LocalQuestChildRangeBinding? ChildRangeBinding {get;init;}
    public bool CanAbandon {get;init;}=true;
    public ImmutableArray<LocalQuestDropRule> DropRules {get;init;}=[];
    public ImmutableArray<LocalQuestItemRequirement> AcceptItems {get;init;}=[];
    public int AdvancementChain {get;init;}
    public byte ExpertJobAward {get;init;}
    public LocalExpertJobState? ExpertJobInitialState {get;init;}
    public ImmutableArray<LocalSkillQuestEffect> SkillEffects {get;init;}=[];
    public ImmutableArray<ushort> CascadeClear {get;init;}=[];
    public ImmutableArray<LocalQuestRewardRow> RewardRows {get;init;}=[];
    public ImmutableArray<LocalQuestRewardRow> SelectionRewardRows {get;init;}=[];
    public ImmutableArray<int> DestinationDungeons {get;init;}=[];
    public ImmutableArray<LocalQuestDungeonRequirement> DestinationRequirements {get;init;}=[];
    public LocalQuestNpcRangeTarget? NpcRangeTarget {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestNpcRangeTarget? HopeZasura {get;init;}
    public LocalQuestTownCinematicTarget? TownCinematicTarget {get;init;}
    public LocalQuestDungeonCinematicTarget? DungeonCinematicTarget {get;init;}
    public bool FateIntroduction {get;init;}
    public bool HasUnsupportedEligibility {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestCreatureRequirement? CreatureRequirement {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint CreatureEvolutionAward {get;init;}
    public bool AccountStory {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool AccountShared {get;init;}
    public byte ExpertTutorialJob {get;init;}
    public bool LegacyUpperAwakening {get;init;}
    public uint GoldAward {get;init;}
    // Native slot-expansion collection quests (649/650/2636) also charge gold as part
    // of the hand-in; the cleared quest itself is the durable unlock fact.
    public uint GoldRequirement {get;init;}
    public ushort TpAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110Verified {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool HiddenFromNpc {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? ObjectiveType {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte PercentExperienceAward {get;init;}
}
public interface ILocalQuestCatalog
{
    LocalQuestDefinition? Get(ushort id);
    ImmutableArray<LocalQuestDefinition> All {get;}
    // A prepared catalog may omit statically ineligible rows. The manual adds
    // all persisted active IDs separately, including archived objectives.
    ImmutableArray<LocalQuestDefinition> ManualCandidates=>All;
    uint ExperienceReward(LocalQuestDefinition quest,byte level);
    uint GoldReward(LocalQuestDefinition quest,byte level)=>quest.GoldAward;
    int ReadEquipmentEnchantmentFame(LocalItemAsset item)=>0;
    int ReadEquipmentGrowthGuideCraftFame(LocalItemAsset item,LocalAssetsSnapshot assets)=>ReadEquipmentEnchantmentFame(item);
    int ReadEquipmentOptionLevel(LocalItemAsset item)=>0;
    LocalGiftSpecialProduct? FindPetReward(ushort questId,uint templateId)=>null;
    bool TolerateCrossVersionActive=>false;
    bool Client110FateReady=>false;
}
public sealed record LocalQuestAcceptCommand(ushort Id) : SessionCommand
{
    public bool OpenHidden { get; init; }
}
public sealed record LocalQuestAbandonCommand(ushort Id) : SessionCommand;
public sealed record LocalQuestTriggerCommand(ushort Id,byte Trigger,byte Increment) : SessionCommand
{ public bool HasExplicitTrigger {get;init;} }
public sealed record LocalQuestCompleteCommand(ushort Id,ushort Selection=ushort.MaxValue,ushort Multiplier=1,ushort Tail=ushort.MaxValue) : SessionCommand;
public sealed record LocalDailyQuestRefreshCommand(bool CheckRaid=false) : SessionCommand;
public sealed record LocalImageCommunicationCommand(ushort Sequence,uint FeeGold=10_000) : SessionCommand;
public sealed record LocalQuestCompletionReceipt(ushort QuestId,string ObjectiveHash,uint ExperienceAward,byte Level,ushort Sp,byte GrowType,
    ImmutableArray<LocalAssetGrant> Rewards)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public Guid DungeonRunId { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? QuestionAnswer { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAdventureExperienceCredit? AdventureCredit {get;init;}

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort ParentQuestId { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort TerminalQuestId { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalExpertJobState? ExpertJob {get;init;}
    public uint GoldAward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint DiscardedGoldAward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyDay {get;init;}
}

public static partial class LocalQuestsRules
{
    public const string UnsupportedEligibilityReason="Event/account/creature/profession quest eligibility is unsupported";
    public const string UnsupportedRewardReason="Quest reward item is unsupported or not prepared";
    // Local launcher extension; native ACK34 still uses its 0 + U16 failure body.
    public const ushort UnsupportedRewardError=0x7F01;
    public static uint GoldReward(LocalCharacter character,LocalAssetsSnapshot assets,uint requested)
    {
        long limit=assets.CarryLimits is {} carry?LocalGoldExpansionRules.CarryLimit(character,carry.Policy):uint.MaxValue;
        if(limit<0)throw new InvalidDataException("Prepared quest gold carrying limit is negative");
        long capacity=Math.Max(0,Math.Min(limit,uint.MaxValue)-assets.Gold);
        return (uint)Math.Min(requested,capacity);
    }

    public static string? AcceptanceIssue(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog,IReadOnlySet<ushort>? accountCleared=null)
    {
        var state=c.Gameplay.Quests;
        bool IsCleared(ushort questId)=>state.Cleared.GetValueOrDefault(questId)!=0||accountCleared?.Contains(questId)==true;
        if(!c.Gameplay.Initialized)return "Gameplay is not initialized";
        if(q.UnsupportedReason is {} unsupported)return unsupported;
        if(q.HasUnsupportedEligibility)return UnsupportedEligibilityReason;
        if(q is {Client110Verified:true,FateIntroduction:true}
            &&(!catalog.Client110FateReady||q.Id==8885&&!IsCleared(8884)))
            return "Activity introduction requires an open event and its preceding quest";
        if(LocalQuestCreatureRules.Eligibility(c,q) is {} creatureIssue)return creatureIssue;
        if(q.Id==6170&&(q.NpcRangeTarget is not {NpcId:611}||q.HopeZasura is not {NpcId:100000175}))
            return "Operation Hope dialogue has no prepared Black Market NPCs";
        int maxQuestId=q.Client110Verified?40000:30000;
        if(q.Id==0 || q.Id>=maxQuestId || q.Kind==LocalQuestKind.Unsupported)return "Quest has no supported objective owner";
        if(q.Kind==LocalQuestKind.ReachRange&&q.Subtype==0&&!LocalQuestTownRange.SupportedNpcObjective(q))
            return "Quest NPC range target has no frozen resource owner";
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc&&!LocalCommunicatorRules.Supported(q))return "Communicator resources are not frozen";
        if(q.Kind==LocalQuestKind.Question&&!LocalQuestQuestions.Supported(q))return "Question has no frozen NPC choice owner";
        if(IsCleared(q.Id))return "Quest is already cleared";
        if(c.Level<q.MinimumLevel || c.Level>q.MaximumLevel || q.Job>=0&&q.Job!=c.Job
            || q.Grow>=0&&q.Grow!=(c.Gameplay.Progression.GrowType&15))return "Quest level or character branch does not match";
        if(LocalExpertJobRules.AcceptanceIssue(c,q) is {} expertIssue)return expertIssue;
        if(LocalExpertJobTutorialRules.Eligibility(c,q) is {} tutorialIssue)return tutorialIssue;
        if(LocalQuestAdvancement.AcceptanceIssue(c,q) is {} advancement)return advancement;
        if(!q.Targets.IsEmpty&&!q.Targets.Any(t=>t.Matches(c)) || q.NonTargets.Any(t=>t.Matches(c)))return "Quest target character does not match";
        // Retain the exact already-active archived objective after6410..6412
        // were removed. Fresh acceptance follows the replacement story instead
        // of reopening its fourth step without predecessors.
        bool retiredUpper=q.LegacyUpperAwakening&&q.Id==6413
            &&catalog.Get(6410) is null&&catalog.Get(6411) is null&&catalog.Get(6412) is null
            &&state.Active.TryGetValue(q.Id,out var retainedUpper)&&retainedUpper.ObjectiveHash==q.Hash;
        bool anyCatalogRequired=q.Required.Any(group=>group.Any(id=>catalog.Get(id) is not null));
        if(!retiredUpper&&!q.Required.IsEmpty
            &&!(q.Client110Verified&&!anyCatalogRequired)
            &&!q.Required.Any(group=>(!q.Client110Verified||group.Any(id=>catalog.Get(id) is not null))
                &&group.All(id=>catalog.Get(id) is null?q.Client110Verified:IsCleared(id))))
            return "Quest prerequisite is not cleared";
        if(q.Answers.Any(a=>state.Cleared.GetValueOrDefault(a.Quest)!=a.Answer+1))return "Quest answer branch does not match";
        if(q.Collisions.Any(id=>IsCleared(id) || state.Active.ContainsKey(id)))return "Quest collision is active or cleared";
        if(q.Parent!=0)
        {
            var parent=catalog.Get(q.Parent);int at=parent?.Children.IndexOf(q.Id)??-1;
            if(!state.Active.ContainsKey(q.Parent)||at<0||parent!.Children.Take(at).Any(id=>state.Cleared.GetValueOrDefault(id)==0))return "Quest parent or preceding child is not cleared";
        }
        return null;
    }
    public static LocalCharacter Accept(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,ILocalTownRoutes? towns=null,bool advanceTownRange=true,DateTimeOffset? acceptedAt=null)
    {
        if(q.HasUnsupportedEligibility)throw new InvalidDataException(UnsupportedEligibilityReason);
        if(LocalQuestCreatureRules.Eligibility(c,q) is {} creatureIssue)throw new InvalidDataException(creatureIssue);
        if(LocalExpertJobRules.AcceptanceIssue(c,q) is {} expertIssue)throw new InvalidDataException(expertIssue);
        if(LocalExpertJobTutorialRules.Eligibility(c,q) is {} tutorialIssue)throw new InvalidDataException(tutorialIssue);
        if(c.Gameplay.Quests.Active.TryGetValue(q.Id,out var existing))
        {
            if(catalog.TolerateCrossVersionActive&&existing.ObjectiveHash!=q.Hash
                &&q.UnsupportedReason is null&&!q.HasUnsupportedEligibility)
            {
                var rebound=InitialActive(q,acceptedAt);
                var updated=Set(c,q.Id,rebound);
                return advanceTownRange?LocalQuestTownRange.Advance(c,updated,[q],towns):updated;
            }
            ValidateActive(q,existing);return c;
        }
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0)return c;
        if(AcceptanceIssue(c,q,catalog) is {} issue)throw new InvalidDataException(issue);
        if(!IsGrowthGuide(q)&&c.Gameplay.Quests.Active.Keys.Count(id=>!IsGrowthGuide(catalog.Get(id)))>=20)
            throw new InvalidDataException("Active quest capacity is full");
        var active=InitialActive(q,acceptedAt);
        var accepted=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(q.Id,active)}}};
        return advanceTownRange?LocalQuestTownRange.Advance(c,accepted,[q],towns):accepted;
    }
    public static bool IsCurrentDungeonCandidate(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)||AcceptanceIssue(c,q,catalog) is not null)return false;
        try{ValidateActive(q,active);return true;}catch(InvalidDataException){return false;}
    }
    /// <summary>
    /// 110CN 显式升级胶囊/过去任务跳过的前置桥接节点：
    /// 12167（洞察主线）→ 12301（解锁三觉 Q12313「领悟者卷轴」→ Q6420..6423）；
    /// 12422（奥兹玛主线终章，解锁 110 级主线入口 Q12876「不祥之光」）。
    /// 普通升级、登录和每日刷新不能授予这些剧情完成事实。
    /// </summary>
    public static readonly ImmutableArray<ushort> Client110Level100PrerequisiteQuests=[12167,12301,12422];
    public const int MaximumOrdinaryActive = 20;
    public const int MaximumActiveWithGrowthGuide = 512;

    public static bool IsGrowthGuide(LocalQuestDefinition? q)
        =>q is {Client110Verified:true,Grade:"110lv growth guide"};

    public static int CountOrdinaryActive(LocalCharacter c,ILocalQuestCatalog catalog)
        =>c.Gameplay.Quests.Active.Keys.Count(id=>!IsGrowthGuide(catalog.Get(id)));

    public static bool NeedsGrowthGuideSync(LocalCharacter c,ILocalQuestCatalog catalog)
    {
        if(!catalog.TolerateCrossVersionActive||!c.Gameplay.Initialized||c.Level<110)return false;
        var state=c.Gameplay.Quests;
        foreach(var q in catalog.ManualCandidates)
        {
            if(!IsGrowthGuide(q)||q.UnsupportedReason is not null||q.HasUnsupportedEligibility)continue;
            if(state.Cleared.GetValueOrDefault(q.Id)!=0||state.Active.ContainsKey(q.Id))continue;
            if(AcceptanceIssue(c,q,catalog) is null)return true;
        }
        return false;
    }

    public static LocalCharacter SyncGrowthGuideActive(LocalCharacter c,ILocalQuestCatalog catalog)
    {
        if(!catalog.TolerateCrossVersionActive||!c.Gameplay.Initialized||c.Level<110)return c;
        var state=c.Gameplay.Quests;
        var active=state.Active;
        foreach(var q in catalog.ManualCandidates)
        {
            if(!IsGrowthGuide(q)||q.UnsupportedReason is not null||q.HasUnsupportedEligibility)continue;
            if(state.Cleared.GetValueOrDefault(q.Id)!=0||active.ContainsKey(q.Id))continue;
            if(AcceptanceIssue(c,q,catalog) is not null)continue;
            try{active=active.Add(q.Id,InitialActive(q));}
            catch(InvalidDataException){/* Skip any malformed objective without breaking town entry. */}
        }
        return ReferenceEquals(active,state.Active)?c
            :c with {Gameplay=c.Gameplay with {Quests=state with {Active=active}}};
    }

    public static bool NeedsCrossVersionRebind(LocalCharacter c,ILocalQuestCatalog catalog)
        =>catalog.TolerateCrossVersionActive&&c.Gameplay.Initialized&&!c.Gameplay.Quests.Active.IsEmpty
            &&c.Gameplay.Quests.Active.Any(pair=>catalog.Get(pair.Key) is {UnsupportedReason:null,HasUnsupportedEligibility:false} q
                &&pair.Value.ObjectiveHash!=q.Hash);
    public static LocalCharacter RebindCrossVersionActive(LocalCharacter c,ILocalQuestCatalog catalog)
    {
        if(!NeedsCrossVersionRebind(c,catalog))return c;
        var active=c.Gameplay.Quests.Active;
        foreach(var (id,existing) in c.Gameplay.Quests.Active)
        {
            if(catalog.Get(id) is not {UnsupportedReason:null,HasUnsupportedEligibility:false} q
                ||existing.ObjectiveHash==q.Hash)continue;
            try{active=active.SetItem(id,InitialActive(q));}
            catch(InvalidDataException){/* Keep untouched when objective shape cannot initialize cleanly. */}
        }
        return ReferenceEquals(active,c.Gameplay.Quests.Active)?c
            :c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=active}}};
    }
    internal static int HuntStride(LocalQuestDefinition q)
        =>LocalDailyHuntQuestRules.Regional(q)||q.Kind==LocalQuestKind.HuntEnemy
            ||q.Client110Verified&&q.Kind==LocalQuestKind.HuntMonster&&q.Data.Length>=5&&q.Data.Length%5==0&&q.Data[0] is -2 or -4?5:4;
    internal static bool ReadsGrowthGuideProgress(LocalQuestDefinition q)
        =>q.Client110Verified&&q.Grade=="110lv growth guide"&&q.Kind==LocalQuestKind.ClientAction
            &&q.ObjectiveType is "new clear quest" or "awakening";

    public const uint BeginnerWeaponOrbCardId = 10327798;
    public static bool IsClient110GuideAction(LocalQuestDefinition? q, string objectiveType)
        => q is { Client110Verified: true, Kind: LocalQuestKind.ClientAction,
            UnsupportedReason: null, HasUnsupportedEligibility: false }
            && q.ObjectiveType == objectiveType;
    public static bool IsClient110EnchantQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "enchant");
    public static bool IsClient110UpgradeItemQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "upgrade item");
    public static bool IsClient110UpgradeItemSeparateQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "upgrade item separate");
    public static bool IsClient110ChangeEquipmentTextureQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "change equipment texture");
    public static bool IsClient110OptionUpgradeQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "use option upgrade");
    public static bool IsClient110MainMissionQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "clear main mission");
    public static bool IsClient110UseMonsterPieceQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "use monster piece");
    public static bool IsClient110EncyclopediaBookmarkQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "encyclopedia bookmark");
    public static bool IsClient110EquippedSwitchItemQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "equipped switch item index");
    public static bool IsClient110EquippedItemIndexQuest(LocalQuestDefinition? q) => IsClient110GuideAction(q, "equipped item index");
    public static bool IsClient110EquipmentSystemQuest(LocalQuestDefinition? q, int subtype)
        => IsClient110GuideAction(q, "equipment system") && q!.Subtype == subtype;

    public static bool HasWornTalisman(LocalCharacter c)
        => c.Gameplay.SpecialAssets.Items.Any(i => i.Location == 3 && i.Template.Kind == LocalSpecialItemKind.RuneTotem);
    public static bool HasSocketedRune(LocalCharacter c)
        => c.Gameplay.SpecialAssets.Items.Any(i => i.Location == 46 && i.Slot is >= 320 and <= 328 && i.Template.Kind == LocalSpecialItemKind.RuneStone);
    private static bool HasActiveContract(LocalCharacter c, LocalAssetsSnapshot assets)
    {
        if (c.Gameplay.CrystalContractSelection <= 5) return true;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var p = assets.Premium;
        return p.CrystalExpiresAt > now || p.ConquerorExpiresAt > now || p.SkillMasterExpiresAt > now
            || p.GrowthExpiresAt > now || p.BlackDiamondExpiresAt > now;
    }

    internal static bool IsSatisfiedClientStateObjective(LocalCharacter c,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(!q.Client110Verified||q.Kind!=LocalQuestKind.ClientAction)return false;
        if(ReadsGrowthGuideProgress(q)&&q.ObjectiveType=="new clear quest")
            return !q.Data.IsEmpty&&q.Data.All(id=>id is >0 and <40000&&catalog.Get((ushort)id) is not null
                &&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)id)!=0);
        return q.ObjectiveType switch
        {
            "clear quest" or "new clear quest" or "clear multi quest"=>q.Data.IsEmpty
                ||q.Data.All(id=>id<=0||id>=40000||catalog.Get((ushort)id) is null||c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)id)!=0),
            "first grow"=>(c.Gameplay.Progression.GrowType&15)>0,
            "awakening"=>(c.Gameplay.Progression.GrowType>>4)>=(q.Data.IsEmpty?1:Math.Max(1,q.Data[0])),
            "level up"=>!q.Data.IsEmpty&&q.Data[0] is >0 and <=110&&c.Level>=q.Data[0],
            "play only"=>true,
            _=>false
        };
    }
    internal static LocalActiveQuest InitialActive(LocalQuestDefinition q,DateTimeOffset? acceptedAt=null)
    {
        ImmutableArray<uint> remaining=q.Kind==LocalQuestKind.RaidPhaseClear?(q.Id==8746?[2u,2u]:[1u])
            :q.Kind==LocalQuestKind.DuelTraining?q.Data.Take(3).Select(n=>checked((uint)n)).ToImmutableArray()
            :q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster
                ?q.Data.Chunk(HuntStride(q)).Select(r=>checked((uint)Math.Clamp(r[^1],1,511))).ToImmutableArray()
            :q.Kind==LocalQuestKind.ClearDungeonIndex
                ?(q.Client110Verified&&q.Subtype==2?[1u]:q.Data.Length>=2&&q.Data[1]>1?[checked((uint)Math.Min(q.Data[1],511))]:[1u])
            :q.Kind==LocalQuestKind.LegionContentClear
                ?[LegionRequiredCount(q)]
            :[checked((uint)(q.Kind==LocalQuestKind.ClearCondition&&q.Subtype is 6 or 11&&q.Data.Length==3&&q.Data[2] is >1 and <=511?q.Data[2]:1))];
        var receipts=q.Kind==LocalQuestKind.DuelTraining?ImmutableHashSet.Create("duel-accept:"+Guid.NewGuid().ToString("N"))
            :q.Kind==LocalQuestKind.ExpertTutorial?ImmutableHashSet.Create("expert-accept:"+Guid.NewGuid().ToString("N")):ImmutableHashSet<string>.Empty;
        var active=new LocalActiveQuest(q.Hash,remaining,receipts);
        if(q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id==8746)active=active with {RaidAcceptedAt=(acceptedAt??DateTimeOffset.UtcNow).ToUniversalTime()};
        ValidateActive(q,active);return active;
    }
    public static LocalCharacter Abandon(LocalCharacter c,ushort id,ILocalQuestCatalog catalog)
    {
        if(!c.Gameplay.Quests.Active.ContainsKey(id))throw new InvalidDataException("Quest is not active");
        var quest=catalog.Get(id);
        if(quest is not {CanAbandon:true})throw new InvalidDataException("PVF quest cannot be abandoned");
        if(IsGrowthGuide(quest))throw new InvalidDataException("Growth guide quest cannot be abandoned");
        if(c.Gameplay.Quests.Active.Keys.Any(k=>catalog.Get(k)?.Parent==id))throw new InvalidDataException("Abandon active child quests first");
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Remove(id)}}};
    }
    public static uint Remaining(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,bool inDungeon=false)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Quest is not active");ValidateActive(q,active);
        if(q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster or LocalQuestKind.DuelTraining or LocalQuestKind.RaidPhaseClear)
        {uint packed=0;for(int i=0;i<active.Remaining.Length;i++)packed|=active.Remaining[i]<<(9*i);return packed;}
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)return active.Remaining[0]|(active.NpcMet||LocalCommunicatorRules.Client110UseOnly(q)?0u:1u<<9);
        if(q.Kind is LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc)
        {
            var held=Held(assets,q);uint mask=0;var requirements=Requirements(q.Materials);
            if(q.Kind==LocalQuestKind.SeekAndMeetNpc)
            {ulong missing=0;foreach(var r in requirements)missing+=r.Value-Math.Min(r.Value,held.GetValueOrDefault(r.Key));return (uint)Math.Min(511UL,missing)|(active.NpcMet?0u:1u<<9);}
            for(int i=0;i<q.Materials.Length;i++)if(held.GetValueOrDefault(q.Materials[i].Template)<requirements[q.Materials[i].Template])mask|=1u<<i;
            return mask;
        }
        if(q.Kind==LocalQuestKind.QuestClear)
        {
            if(!inDungeon&&LocalQuestTownHandInParent.Supported(q,catalog)&&LocalQuestTownHandInParent.Ready(c,assets,q,catalog))
                return 0;
            uint remaining=(uint)q.Children.Count(id=>c.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0);
            // The native subtype-2 wrapper claims the parent for its ready last
            // child. This projection reads committed progress; claim eligibility
            // separately verifies the complete current-run room receipts.
            if(remaining==1&&IsOrderedDungeonParent(q,catalog)&&q.Children.Length>1
                &&c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Children[^1])==0
                &&c.Gameplay.Quests.Active.TryGetValue(q.Children[^1],out var terminal))
            {
                var child=catalog.Get(q.Children[^1])!;ValidateActive(child,terminal);
                bool preceding=true;
                foreach(ushort id in q.Children.Take(q.Children.Length-1))
                {
                    var receipt=ReadChildCompletion(c,assets,catalog.Get(id)!);
                    if(receipt is null||receipt.DungeonRunId==Guid.Empty&&!LocalQuestMixedDungeonParents.AllowsOutsideDungeonClaim(catalog.Get(id)!)){preceding=false;break;}
                }
                if(preceding&&terminal.Remaining.All(n=>n==0)&&terminal.Receipts.Any(key=>
                    key.StartsWith("dungeon-room-clear:",StringComparison.Ordinal)&&key.Length>"dungeon-room-clear:".Length+33))remaining=0;
            }
            return remaining;
        }
        if(q.Kind==LocalQuestKind.ReachRange && q.Subtype==1)
            return LocalQuestTownRange.HasArrival(active,q)||!inDungeon&&LocalQuestTownRange.InRange(c,q)?0u:1u;
        if(q.Kind==LocalQuestKind.ReachRange && q.Subtype==0)
            return LocalQuestTownRange.HasArrival(active,q)?0u:1u;
        if(LocalGrowthGuideEquipmentRules.Supports(q))
            return LocalGrowthGuideEquipmentRules.Complete(c,assets,q,active,catalog)?0u:1u;
        if(q.Kind==LocalQuestKind.ClientAction)
        {
            if(active.Remaining[0]!=0)
            {
                if(IsClient110EnchantQuest(q)
                    &&LocalItemRules.All(assets).Any(row=>row.Attributes.Enchantment==BeginnerWeaponOrbCardId))
                    return 0u;
                if(IsClient110EquippedSwitchItemQuest(q)
                    &&c.Gameplay.BuffRegistration is {Items.Count:>0})
                    return 0u;
                if(IsClient110EquippedItemIndexQuest(q)&&q.Subtype==2
                    &&(q.Id==21343?HasSocketedRune(c):HasWornTalisman(c)))
                    return 0u;
                if(IsClient110GuideAction(q,"contract")&&HasActiveContract(c,assets))
                    return 0u;
                if(IsClient110EquipmentSystemQuest(q,14)
                    &&!q.Data.IsDefaultOrEmpty&&q.Data[0]>0
                    &&LocalItemRules.All(assets).Any(row=>row.Template.TemplateId==(uint)q.Data[0]))
                    return 0u;
            }
            bool satisfied=IsSatisfiedClientStateObjective(c,q,catalog);
            // Older active quests can have zero stored from a client callback. These
            // guide objectives read the character's saved facts on every projection.
            if(satisfied||ReadsGrowthGuideProgress(q))return satisfied?0u:1u;
        }
        // Old operation quests stored the operation id as the count when the required count was one.
        if(q.Kind==LocalQuestKind.LegionContentClear)return Math.Min(active.Remaining[0],LegionRequiredCount(q));
        return active.Remaining[0];
    }
    // NPC dialogue and the narrowly supported native movie-end callback are
    // explicit local policies; neither authorizes combat or arbitrary increments.
    public static LocalCharacter Trigger(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,byte trigger,byte increment,ILocalQuestCatalog catalog,LocalDungeonState? run=null,LocalAccountSnapshot? account=null,bool hasExplicitTrigger=false,ILocalTownRoutes? towns=null)
    {
        if(q.HasUnsupportedEligibility)throw new InvalidDataException(UnsupportedEligibilityReason);
        if(LocalQuestCreatureRules.Eligibility(c,q) is {} creatureIssue)throw new InvalidDataException(creatureIssue);
        if(LocalExpertJobTutorialRules.Eligibility(c,q) is {} tutorialIssue)throw new InvalidDataException(tutorialIssue);
        if(increment!=0&&!(q.Client110Verified&&q.Kind==LocalQuestKind.ClientAction))
            throw new InvalidDataException("Client increments cannot create quest progress");
        if(q.Kind==LocalQuestKind.ExpertTutorial)
        {
            if(trigger!=0)throw new InvalidDataException("Unsupported profession tutorial callback");
            LocalExpertJobTutorialRules.RequireCompleted(c,assets,q);return c;
        }
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)
        {
            if(!hasExplicitTrigger&&!LocalCommunicatorRules.Client110UseOnly(q))throw new InvalidDataException("Communicator callback requires its explicit native trigger");
            return LocalCommunicatorRules.Trigger(c,assets,q,trigger,increment,towns);
        }
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
            return LocalQuestCinematic.Trigger(c,assets,q,trigger,run,account,hasExplicitTrigger);
        if(q.Kind==LocalQuestKind.UiClick&&(!q.Client110Verified||q.Id==12196))
            return LocalWatcherQuestRules.Trigger(c,assets,q,trigger,increment,hasExplicitTrigger,catalog,run,account);
        if(q.Client110Verified&&(q.Kind==LocalQuestKind.ClientAction||q.Kind==LocalQuestKind.UiClick))
        {
            if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var clientActive))throw new InvalidDataException("Quest is not active");
            ValidateActive(q,clientActive);
            if(LocalGrowthGuideEquipmentRules.Supports(q))
            {
                if(!LocalGrowthGuideEquipmentRules.Complete(c,assets,q,clientActive,catalog))
                    throw new InvalidDataException("Quest objective is not complete");
                if(clientActive.Receipts.Contains(LocalGrowthGuideEquipmentRules.ConfirmedFact))return c;
                return Set(c,q.Id,clientActive with
                {
                    Remaining=[0],Receipts=clientActive.Receipts.Add(LocalGrowthGuideEquipmentRules.ConfirmedFact)
                });
            }
            if(ReadsGrowthGuideProgress(q))
            {
                if(!IsSatisfiedClientStateObjective(c,q,catalog))throw new InvalidDataException("Quest objective is not complete");
                return c;
            }
            if(clientActive.Remaining[0]==0)return c;
            uint step=increment>0?Math.Min((uint)increment,clientActive.Remaining[0]):clientActive.Remaining[0];
            uint left=clientActive.Remaining[0]-step;
            return Set(c,q.Id,clientActive with {Remaining=[left],Receipts=clientActive.Receipts.Add($"client-action:{trigger}")});
        }
        // 0x10 回调目前用于被动目标确认；SeekAndMeetNpc/MeetNpc 的 0x10 是 NPC 交付/见面确认，
        // 交给后面的任务分支处理，不能落到“城镇被动确认”规则。
        if(trigger==0x10&&q.Kind is not (LocalQuestKind.SeekAndMeetNpc or LocalQuestKind.MeetNpc))
        {
            // 110CN 重制主线（如 3571「免费搭乘海上列车」、3596「终结的传说」）的 [hunt monster] / [hunt enemy](kind=1)
            // 任务在副本内也会发 trigger=0x10 确认回调（increment=0）；击杀进度仍由服务端独占写入，此处只校验副本归属并确认放行。
            if(run is not null&&q.Client110Verified
                &&(q.Kind==LocalQuestKind.HuntMonster
                    ||q.Kind==LocalQuestKind.HuntEnemy&&q.Data.Length>=5&&q.Data[3]==1)
                &&c.Gameplay.Quests.Active.ContainsKey(q.Id))
            {
                RequireDungeonObjective(q,run,catalog);
                return c;
            }
            if(run is null)
            {
                if(account is null)throw new InvalidDataException("Town passive confirmation has no current account");
                RequireCompletedTownPassive(c,assets,q,catalog,account);
            }
            else RequireCompletedPassiveTarget(c,assets,q,run,account);
            return c;
        }
        if(run is null&&LocalQuestTownHandInParent.Supported(q,catalog))
        {
            if(trigger!=0)throw new InvalidDataException("Unsupported town hand-in parent callback");
            LocalQuestTownHandInParent.RequireCompleted(c,assets,q,catalog);return c;
        }
        if(run is null&&IsOrderedDungeonParent(q,catalog))
        {
            if(trigger!=0||account is null)throw new InvalidDataException("Unsupported completed parent callback");
            RequireCompletedTownTerminal(c,assets,q,catalog,account);return c;
        }
        // 副本内独立被动目标(如3577小美人鱼)与有序被动首子的每次摧毁，客户端会再发
        // 一条 trigger=0x40 的确认回调。进度只由被动事件 owner 按目标码写入，这里
        // 只确认、不写任何进度，否则会当成不支持的回调抛异常刷屏。
        if(trigger==0x40&&run is not null&&q.Kind==LocalQuestKind.HuntEnemy
            &&(IsDungeonStandaloneHuntPassive(q)||IsOrderedPassiveFirstChild(q,catalog)))
            return c;
        if(IsDungeonObjective(q)||run is not null&&q.Kind==LocalQuestKind.QuestClear)
        {
            if(trigger!=0&&!q.Client110Verified)throw new InvalidDataException("Unsupported completed dungeon quest callback");
            if(q.Client110Verified&&Remaining(c,assets,q,catalog)!=0)return c;
            RequireCompletedDungeonObjective(c,assets,q,catalog,run,account);
            // The callback acknowledges progress already committed by the
            // dungeon event owner. It never writes another progress fact.
            return c;
        }
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Quest is not active");ValidateActive(q,active);
        if(q.Kind==LocalQuestKind.Cinematic)
        {
            if(!SupportedCinematic(q)||!q.Client110Verified&&(run is not null
                ||c.Town!=q.TownCinematicTarget!.Town||c.Area!=q.TownCinematicTarget.Area||trigger!=0||hasExplicitTrigger))
                throw new InvalidDataException("Cinematic callback does not match the supported movie and town");
            if(active.Remaining[0]==0)return c;
            active=active with {Remaining=[0],Receipts=active.Receipts.Add($"cinematic:{q.Data[0]}")};
        }
        else if(q.Kind==LocalQuestKind.MeetNpc&&(trigger==0||q.Client110Verified&&trigger is 0x10 or 0x20))
        {
            if(q is {Client110Verified:true,FateIntroduction:true} && (run is not null||!catalog.Client110FateReady
                ||c.Level<q.MinimumLevel||q.Id==8885&&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8884)==0))
                throw new InvalidDataException("Activity dialogue requires the qualified town character");
            if(q.FateIntroduction && (q.Id==8884?(c.Town!=38 || c.Area!=1):(c.Town!=135 || c.Area!=0)))
                throw new InvalidDataException("Activity introduction callback is outside its source NPC town");
            if(active.NpcMet&&active.Remaining[0]==0)return c;
            active=active with {Remaining=[0],NpcMet=true};
        }
        else if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&trigger is 0 or 0x10 or 0x20)
        {
            var held=Held(assets,q);
            if(Requirements(q.Materials).Any(r=>held.GetValueOrDefault(r.Key)<r.Value))throw new InvalidDataException("NPC hand-in materials are missing");
            if(active.NpcMet)return c;
            active=active with {NpcMet=true};
        }
        else if(q.Kind==LocalQuestKind.ReachRange&&trigger==0)
        {
            if(q.Client110Verified&&run is not null)
            {
                string key=$"town-range:{q.Id}:{q.Hash}";
                if(active.Receipts.Contains(key))return c;
                active=active with {Remaining=[0],Receipts=active.Receipts.Add(key)};
            }
            else if(q.Client110Verified&&q.Subtype==0&&q.NpcRangeTarget is {Client110Dynamic:true,Town:0}
                &&c.Town>0&&(towns is null||towns.AllowsPosition(c,LocalTownRules.Point(c))))
            {
                if(LocalQuestTownRange.HasArrival(active,q))return c;
                string key=$"town-range:{q.Id}:{q.Hash}:{c.Town}:{c.Area}:{c.X}:{c.Y}";
                active=active with {Remaining=[0],Receipts=active.Receipts.WithComparer(StringComparer.Ordinal).Add(key)};
            }
            else return LocalQuestTownRange.Advance(c,c,[q],towns);
        }
        else if(q.Kind==LocalQuestKind.Seeking&&(trigger is 0 or 1||q.Client110Verified) || q.Kind==LocalQuestKind.QuestClear&&trigger==0)
            // These callbacks confirm authoritative inventory, child flags or
            // saved position; rebuilding an equal profile is not a progress write.
            return c;
        else if(q.Client110Verified&&q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id!=8746)
            return c;
        else throw new InvalidDataException("Quest callback does not have a supported local owner");
        return Set(c,q.Id,active);
    }
    // The dialogue callback carries a quest ID, without a clicked NPC ID.
    // Resolve the native quest replacement against the current Black Market scene.
    internal static void RequireHopeScene(LocalCharacter c,LocalQuestDefinition q,ILocalTownRoutes? towns)
    {
        var target=c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6356)!=0?q.HopeZasura:q.NpcRangeTarget;
        if(target is null||towns is null||!towns.HasNpc(c,target))
            throw new InvalidDataException("Operation Hope dialogue requires its current Black Market NPC scene");
    }
    public static bool IsDungeonObjective(LocalQuestDefinition q)=>q.Kind is LocalQuestKind.ClearMap
        or LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster or LocalQuestKind.ClearCondition
        or LocalQuestKind.ClearDungeonIndex or LocalQuestKind.LegionContentClear;
    private static uint LegionRequiredCount(LocalQuestDefinition quest)
        =>quest.Data.Length<2?1u:(uint)Math.Clamp(quest.ObjectiveType=="legion operation clear"?quest.Data[^1]:quest.Data[1],1,511);

    private static bool MatchesLegionClear(LocalQuestDefinition quest,LocalQuestDungeonEvent evidence)
    {
        // 幽暗岛因果毁灭之力 [103, 17, 1]：作战卡 17 只对应最终关，不计前两关或普通拉尔戈。
        if(quest.ObjectiveType=="legion operation clear" && quest.Data is [103, 17, _])
            return evidence.Dungeon==100003433 && evidence.DuskyOperation==17;
        return !quest.Data.IsEmpty && MatchesClient110LegionDungeon(quest.Data[0],evidence.Dungeon);
    }

    internal static bool MatchesClient110LegionDungeon(int legionId,int dungeonId)=>legionId switch
    {
        0=>dungeonId is 100002985 or 100002986 or 100002987 or 100002988 or 100003223,
        1=>dungeonId is 100003180 or 100003185 or 100003190 or 100003195 or 100003200 or 100003213,
        2=>dungeonId is 100003431 or 100003432 or 100003433 or 100003434,
        3 or 103=>dungeonId is 100003382 or 100003383 or 100003384 or 100003385 or 100003431 or 100003432 or 100003433 or 100003434,
        _=>dungeonId is 100002985 or 100002986 or 100002987 or 100002988 or 100003180 or 100003185 or 100003190 or 100003195 or 100003200 or 100003213 or 100003223 or 100003382 or 100003383 or 100003384 or 100003385 or 100003431 or 100003432 or 100003433 or 100003434
    };
    private static bool MatchesClearMapDestination(LocalQuestDefinition q,uint dungeon,int difficulty)
        =>(q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Any(id=>id==dungeon))
            &&(!q.Client110Verified||q.DestinationRequirements.IsDefaultOrEmpty
                ||q.DestinationRequirements.Any(row=>row.Dungeon==dungeon&&LocalQuestDrops.MeetsDifficulty(row.MinimumDifficulty,difficulty,9)));
    internal static bool MatchesClearDungeonIndex(LocalQuestDefinition q,int dungeonId)
        =>q.Client110Verified&&q.Subtype==2?q.Data.Contains(dungeonId)
            :q.Data.Length>=2&&(q.Data[0]==dungeonId
                ||q.Client110Verified&&q.Data[0]==100000386&&dungeonId is 100000381 or 100002668);
    private static bool MatchesClearConditionDungeon(LocalQuestDefinition q,int dungeonId,int? difficulty=null)
    {
        if(q.Client110Verified)
        {
            if(q.Data.IsEmpty)return true;
            if(q.Subtype==6&&q.Data.Length>=4&&q.Data.Length%2==0)
            {
                for(int i=0;i<q.Data.Length;i+=2)
                    if((q.Data[i]==-1||q.Data[i]==dungeonId)&&(difficulty is null||q.Data[i+1] is <0 or >9||q.Data[i+1]<=difficulty.Value))return true;
                return false;
            }
            return (q.Data[0]==-1||q.Data[0]==dungeonId)&&(difficulty is null||q.Data.Length<2||q.Data[1] is <0 or >9||q.Data[1]<=difficulty.Value);
        }
        return !q.Data.IsEmpty&&q.Data[0]==dungeonId&&(difficulty is null||q.Data.Length<2||q.Data[1]==-1||q.Data[1]<=difficulty.Value);
    }
    // A scripted room may be marked cleared before its native quest objects are
    // removed (Abnoba 水晶矿脉 146 map53627：仪式被动对象 80454 本身就是任务目标）。
    // 房间里还有活动目标指向未解决的目标时，先别进结算。
    public static bool HasPendingRoomObjective(LocalCharacter character,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} definition)return false;
        var roomMaps=LocalDungeonCombatRules.RoomMaps(room);
        foreach(var (id,active) in character.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {} quest||quest.UnsupportedReason is not null||active.Remaining.IsDefault
                ||LocalDailyHuntQuestRules.Supported(quest))continue;
            switch(quest.Kind)
            {
                case LocalQuestKind.HuntEnemy:
                    for(int row=0;row+4<quest.Data.Length;row+=5)
                    {
                        if(row/5>=active.Remaining.Length||active.Remaining[row/5]==0)continue;
                        int dungeon=quest.Data[row],code=quest.Data[row+2],kind=quest.Data[row+3];
                        if(dungeon!=-1&&dungeon!=definition.Id||quest.Data[row+1]>definition.Difficulty)continue;
                        if(kind==3
                            ?code>0&&room.PassiveObjectCodes.Contains((uint)code)
                            :room.Monsters.Any(monster=>MatchesHuntRoomTarget(quest,code,kind,monster)))return true;
                    }
                    break;
                case LocalQuestKind.HuntMonster:
                    int stride=HuntStride(quest);
                    for(int row=0;row+stride<=quest.Data.Length;row+=stride)
                    {
                        if(row/stride>=active.Remaining.Length||active.Remaining[row/stride]==0)continue;
                        int dungeon=quest.Data[row];
                        bool regional=stride==5&&dungeon is -2 or -4;
                        if(regional?(!quest.DestinationDungeons.IsEmpty&&!quest.DestinationDungeons.Any(id=>id==definition.Id))
                            :dungeon!=-1&&dungeon!=definition.Id)continue;
                        int minimum=quest.Data[row+(regional?2:1)],code=quest.Data[row+(regional?3:2)];
                        if(minimum<=definition.Difficulty&&room.Monsters.Any(monster=>MatchesHuntRoomTarget(quest,code,1,monster)))return true;
                    }
                    break;
                case LocalQuestKind.ClearMap:
                    if(active.Remaining.Length>0&&active.Remaining[0]!=0&&quest.Data.Length>0&&!roomMaps.IsDefault
                        &&MatchesClearMapDestination(quest,definition.Id,definition.Difficulty)
                        &&roomMaps.Contains(checked((uint)quest.Data[0])))return true;
                    break;
                case LocalQuestKind.ClearCondition:
                    if(active.Remaining.Length>0&&active.Remaining[0]!=0&&quest.Data.Length>0&&quest.Data[0]==definition.Id)return true;
                    break;
            }
        }
        return false;
    }
    public static void RequireDungeonObjective(LocalQuestDefinition q,LocalDungeonState run,ILocalQuestCatalog? catalog=null)
    {
        if(q.Kind==LocalQuestKind.Cinematic&&(q.DungeonCinematicTarget is not null||q.Client110Verified))
        {if(q.DungeonCinematicTarget is not null)LocalQuestCinematic.RequireDefinition(q,run);return;}
        if(q.Client110Verified&&q.Kind is LocalQuestKind.MeetNpc or LocalQuestKind.ReachRange or LocalQuestKind.ClientAction or LocalQuestKind.UiClick)return;
        // Mainline collection progress is the authoritative inventory, not a
        // synthetic kill counter. Every hand-in material must have a frozen
        // drop source in this dungeon; NPC hand-ins retain their town contract.
        if(q.Kind==LocalQuestKind.Seeking&&(q.Client110Verified||(q.Grade is "epic" or "side" or "mission" or "achievement" or "daily mission")&&q.AwakeningAward is null
            &&!q.Materials.IsEmpty&&!q.DropRules.IsDefaultOrEmpty&&run.Definition is {} collection
            &&LocalQuestDrops.BelongsToDungeon(q,collection.Id,collection.Difficulty)
            &&q.Materials.All(material=>q.AcceptItems.Any(item=>item.Template==material.Template&&item.Count>=material.Count)
                ||q.DropRules.Any(row=>row.Template==material.Template
                    &&(row.Dungeon==-1||row.Dungeon==collection.Id)&&LocalQuestDrops.MeetsDifficulty(row.Difficulty,collection.Difficulty)))))return;
        if(run.Definition is not {} definition)throw new InvalidDataException("Only server-owned dungeon objectives without hand-in materials can be claimed in a dungeon");
        // 副本内NPC交材料任务(如3634「民兵队长贺加斯」，副本71 maze2 的剧情NPC；
        // 以及 3688「吉赛尔博士」这类 QuestClear(2) 父任务的子任务)：NPC 由地图脚本
        // 放置、不在 spawn 列表，客户端用 op33 trigger=0x20 交付材料。只接受本迷宫
        // QuestConnections 声明的任务，材料仍由完成事务扣除。
        if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&(q.Client110Verified||!q.Materials.IsEmpty
            &&definition.QuestConnections.Contains(q.Id)
            &&(q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Contains(checked((int)definition.Id)))
            &&(q.Parent==0?q.Grade=="epic"
                :catalog is {} dungeonQuests&&dungeonQuests.Get(q.Parent) is {Kind:LocalQuestKind.QuestClear,Subtype:2} dungeonParent
                 &&dungeonParent.Children.Contains(q.Id))))return;
        if(!(IsDungeonObjective(q)||q.Kind==LocalQuestKind.QuestClear)||!q.Materials.IsEmpty)
            throw new InvalidDataException("Only server-owned dungeon objectives without hand-in materials can be claimed in a dungeon");
        // The two 110CN independent-class awakenings declare an award but no [job change quest].
        // Their actual Northmyre mazes still carry distinct quest connection rows.
        bool northmyreIndependentAwakening=q.Client110Verified&&q.AdvancementChain==0&&definition.Id==7123
            &&q.Data.SequenceEqual([100008696])
            &&(q.Id==3423&&q.AwakeningAward is {Job:9,Grow:0,Stage:1}
                ||q.Id==3424&&q.AwakeningAward is {Job:10,Grow:0,Stage:1});
        if(q.AwakeningAward is {} awakening&&(q.Kind!=LocalQuestKind.ClearMap||awakening.Stage is not (1 or 2)
            ||q.AdvancementChain!=awakening.Stage+1&&!northmyreIndependentAwakening||!definition.QuestConnections.Contains(q.Id)))
            throw new InvalidDataException("Dungeon awakening requires its exact connected first or second awakening map quest");
        int stride=HuntStride(q);
        bool matches=q.Kind switch
        {
            LocalQuestKind.ClearMap=>(q.Data.Length==1||q.Data.Length==2&&q.Data[1]==-1)&&q.Data[0]>0
                &&MatchesClearMapDestination(q,definition.Id,definition.Difficulty)
                &&ClearMapObjectiveRooms(definition).Any(room=>MatchesClearMapRoom(definition,room,(uint)q.Data[0])),
            LocalQuestKind.HuntMonster when LocalDailyHuntQuestRules.Regional(q)=>q.DestinationDungeons.Contains(checked((int)definition.Id)),
            LocalQuestKind.HuntMonster when q.Client110Verified&&stride==5&&q.Data[0] is -2 or -4=>q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Contains(checked((int)definition.Id)),
            LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster=>q.Data.Chunk(stride)
                .Any(row=>row.Length==stride&&(row[0]==-1||row[0]==definition.Id)),
            LocalQuestKind.ClearCondition=>MatchesClearConditionDungeon(q,checked((int)definition.Id)),
            LocalQuestKind.ClearDungeonIndex=>MatchesClearDungeonIndex(q,checked((int)definition.Id)),
            LocalQuestKind.LegionContentClear=>!q.Data.IsEmpty&&MatchesClient110LegionDungeon(q.Data[0],checked((int)definition.Id)),
            LocalQuestKind.QuestClear=>catalog is not null&&(q.Client110Verified||q.DestinationDungeons.Contains(checked((int)definition.Id))
                &&(LocalQuestMixedDungeonParents.Connected(q,definition,catalog)&&IsOrderedDungeonParent(q,catalog)
                    ||IsDungeonNpcHandInParent(q,catalog)
                      &&(definition.QuestConnections.Contains(q.Id)||definition.QuestConnections.Contains(q.Children[^1])))),
            _=>false
        };
        if(!matches)throw new InvalidDataException("Quest objective does not belong to the current dungeon definition");
    }
    public static void RequireCompletedDungeonObjective(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalDungeonState? run=null,LocalAccountSnapshot? account=null)
    {
        if(q.Id==3275&&!q.Client110Verified)
        {
            if(account is null)throw new InvalidDataException("Noire completion requires its current owner");
            var completed=RequireCompletedNoire(c,assets,q,catalog,account);
            if(run is not null&&(run.RunId!=completed||!run.Current(account)))
                throw new InvalidDataException("Noire completion belongs to another run");
            return;
        }
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
        {LocalQuestCinematic.RequireCompleted(c,assets,q,run,account);return;}
        if(q.Client110Verified&&q.Kind is LocalQuestKind.MeetNpc or LocalQuestKind.ReachRange or LocalQuestKind.Cinematic or LocalQuestKind.UiClick)
        {
            if(Remaining(c,assets,q,catalog,inDungeon:run is not null)!=0)throw new InvalidDataException("Dungeon quest objective is not complete");
            return;
        }
        if(q.Client110Verified&&q.Kind==LocalQuestKind.ClientAction)return;
        if(q.Kind==LocalQuestKind.Seeking&&run is not null)
        {
            RequireDungeonObjective(q,run,catalog);
            if(Remaining(c,assets,q,catalog)!=0)throw new InvalidDataException("Dungeon collection materials are not complete");
            return;
        }
        // 副本内NPC交材料：材料已持有且NPC已确认(NpcMet)才允许完成；材料由
        // 完成事务(LocalQuestsRules.Materials)扣除并写入 quest: 回执。
        if(q.Kind==LocalQuestKind.SeekAndMeetNpc&&run is not null)
        {
            RequireDungeonObjective(q,run,catalog);
            if(Remaining(c,assets,q,catalog)!=0)throw new InvalidDataException("Dungeon NPC hand-in objective is not complete");
            return;
        }
        if(q.Kind==LocalQuestKind.QuestClear&&run is not null)
        {
            if(q.Client110Verified&&!IsOrderedDungeonParent(q,catalog))
            {
                if(q.Children.Any(child=>c.Gameplay.Quests.Cleared.GetValueOrDefault(child)==0))
                    throw new InvalidDataException("Dungeon parent objective is not complete");
                return;
            }
            RequireCompletedDungeonTerminal(c,assets,q,catalog,run,account);
            return;
        }
        if(!IsDungeonObjective(q)||Remaining(c,assets,q,catalog)!=0)
            throw new InvalidDataException("Dungeon quest objective is not complete");
        // AdvanceDungeon validates event identity before these keys are saved
        // together with progress; a client callback cannot create either fact.
        if(run is not null)RequireDungeonObjective(q,run);
        string deathPrefix=$"dungeon-death:{run?.RunId:N}:",roomPrefix=$"dungeon-room-clear:{run?.RunId:N}:",passivePrefix=$"dungeon-passive-death:{run?.RunId:N}:";
        bool HasEvent(string key)=>!string.IsNullOrWhiteSpace(key)&&key.Length<=256&&(run is null
            ||key==$"dungeon-clear:{run.RunId:N}"
            ||key.Length>deathPrefix.Length&&key.StartsWith(deathPrefix,StringComparison.Ordinal)
            ||key.Length>roomPrefix.Length&&key.StartsWith(roomPrefix,StringComparison.Ordinal)
            ||key.Length>passivePrefix.Length&&key.StartsWith(passivePrefix,StringComparison.Ordinal));
        if(!c.Gameplay.Quests.Active[q.Id].Receipts.Any(HasEvent))
            throw new InvalidDataException("Dungeon quest completion has no saved server event");
        if(run is not null&&q.Kind==LocalQuestKind.HuntEnemy)
            for(int i=0;i<q.Data.Length/5;i++)if(q.Data[i*5+3]==3)RequireCompletedPassiveTarget(c,assets,q,run,account,i);
        if(run is not null&&q.Kind==LocalQuestKind.ClearMap&&account is not null)
        {
            var active=c.Gameplay.Quests.Active[q.Id];
            if(!ClearMapObjectiveRooms(run.Definition!).Any(room=>run.ClearedRooms.Contains((room.X,room.Y))
                &&MatchesClearMapRoom(run.Definition!,room,(uint)q.Data[0])
                &&active.Receipts.Contains(LocalDungeonCombatRules.RoomKey(run,room)+":"+q.Data[0])
                &&RequireCommittedRoomClear(account,c,assets,run,room)))
                throw new InvalidDataException("Map objective lacks its committed current-run room clear");
        }
    }
    // 副本内剧情链：QuestClear(2) 父任务的末子若是在副本里向 NPC 交材料
    // （seek n meet npc，如 3640→3688 机械吉赛尔的零件），父任务也属于该迷宫。
    public static bool IsDungeonNpcHandInParent(LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(q is not {Kind:LocalQuestKind.QuestClear,Subtype:2,Grade:"epic"}||q.AwakeningAward is not null
            ||q.UnsupportedReason is not null||!q.Materials.IsEmpty||q.Children.IsEmpty
            ||!q.Data.SequenceEqual(q.Children.Select(id=>(int)id)))return false;
        if(catalog.Get(q.Children[^1]) is not {} last||last.Parent!=q.Id||last.Kind!=LocalQuestKind.SeekAndMeetNpc
            ||last.Materials.IsEmpty||last.AwakeningAward is not null||last.UnsupportedReason is not null
            ||!last.DestinationDungeons.All(id=>q.DestinationDungeons.Contains(id)))return false;
        foreach(ushort id in q.Children.Take(q.Children.Length-1))
        {
            if(catalog.Get(id) is not {} child||child.Parent!=q.Id||!IsDungeonObjective(child)
                ||!child.Materials.IsEmpty||child.UnsupportedReason is not null)return false;
        }
        return true;
    }
    // A joint [quest clear] parent can own hidden delivery/clear-map children whose
    // server objective is already satisfied but whose completion request never
    // arrives (e.g. 3521/3557 root of 根特的守护神). Complete only reward-free,
    // material-free Seeking/ClearMap children with a satisfied objective so the
    // parent can finish when the client finally clicks 完成.
    public static LocalCharacter AutoCompleteSatisfiedTownChildren(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition parent,ILocalQuestCatalog catalog)
    {
        if(parent.Kind!=LocalQuestKind.QuestClear||parent.Subtype!=2)return c;
        foreach(ushort childId in parent.Children)
        {
            if(c.Gameplay.Quests.Cleared.GetValueOrDefault(childId)!=0)continue;
            if(!c.Gameplay.Quests.Active.ContainsKey(childId)||catalog.Get(childId) is not {HasUnsupportedEligibility:false} child)continue;
            if(child.Kind is not (LocalQuestKind.Seeking or LocalQuestKind.ClearMap)||!child.Materials.IsEmpty
                ||child.GoldAward!=0||child.GoldRequirement!=0||child.PercentExperienceAward!=0||child.TpAward!=0
                ||child.AwakeningAward is not null||child.ExpertJobAward!=0||child.CreatureEvolutionAward!=0
                ||!child.SkillEffects.IsEmpty||!child.CascadeClear.IsEmpty)continue;
            uint remaining;
            try
            {
                remaining=Remaining(c,assets,child,catalog);
                // Match normal claims: a choice for another job does not require this character to choose.
                if(remaining==0&&!Rewards(c,child).IsEmpty)continue;
            }
            catch(InvalidDataException){continue;}
            if(remaining!=0)continue;
            // Only a separate child claim applies level-dependent rewards and saves their receipt.
            if(catalog.GoldReward(child,c.Level)!=0||catalog.ExperienceReward(child,c.Level)!=0)continue;
            c=MarkCompleted(c,child);
        }
        return c;
    }
    public static bool IsOrderedDungeonParent(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>q.Kind==LocalQuestKind.QuestClear
        &&q.Subtype==2&&q.Materials.IsEmpty&&q.AwakeningAward is null&&!q.Children.IsEmpty&&q.Data.SequenceEqual(q.Children.Select(id=>(int)id))
        &&q.Children.Distinct().Count()==q.Children.Length
        &&(LocalQuestMixedDungeonParents.Supported(q,catalog)||q.Children.All(id=>catalog.Get(id) is {} child
            &&child.Parent==q.Id&&IsDungeonObjective(child)&&child.Materials.IsEmpty&&child.AwakeningAward is null&&child.UnsupportedReason is null))
        &&catalog.Get(q.Children[^1])!.Kind==LocalQuestKind.ClearMap;
    public static bool IsOrderedPassiveFirstChild(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>q.Kind==LocalQuestKind.HuntEnemy
        &&q.Data.Length>=5&&q.Data.Length%5==0&&q.Data[3]==3&&q.Parent!=0&&catalog.Get(q.Parent) is {} parent
        &&IsOrderedDungeonParent(parent,catalog)&&parent.Children[0]==q.Id;
    public static bool IsStandalonePassiveObjective(LocalQuestDefinition q)=>q is {Parent:0,Kind:LocalQuestKind.HuntEnemy,AwakeningAward:null,UnsupportedReason:null}
        &&q.Materials.IsEmpty&&(q.Client110Verified&&q.Subtype is -1 or 0&&q.Data.Length>=5&&q.Data.Length%5==0&&q.Data.Chunk(5).All(row=>row[3]==3)
            ||q.Grade=="epic"&&q.Subtype==-1&&(q.Id==3205&&q.Data.SequenceEqual(new[]{25,-1,80458,3,1})&&q.DestinationDungeons.Contains(25)
                ||q.Id==3210&&q.Data.SequenceEqual(new[]{27,-1,80456,3,1})&&q.DestinationDungeons.Contains(27)
                ||q.Id==3258&&q.Data.SequenceEqual(new[]{152,-1,69268,3,1})&&q.DestinationDungeons.Contains(152)
                // I-0052 quest3425 destroys the poison bog wide passive 109001851 three times
                ||q.Id==3425&&WidePassiveRow(q,61,109001851)&&q.DestinationDungeons.Contains(61)
                // I-0062/0063/0064 quest3446 purifies the crystal vein wide passive 80454
                ||q.Id==3446&&WidePassiveRow(q,146,80454)&&q.DestinationDungeons.Contains(146)
                // I-0069 quest3455 clears five ant nests 18568 in dungeon157
                ||q.Id==3455&&WidePassiveRow(q,157,18568)&&q.DestinationDungeons.Contains(157)
                // I-0075 quest3519 frees fifteen iron cages 8824 in Ghent outskirts 80
                ||q.Id==3519&&WidePassiveRow(q,80,8824)&&q.DestinationDungeons.Contains(80)));
    // 主线副本里独立存在的被动目标任务（无父任务，如 3577「小美人鱼」在副本87
    // 摧毁 10199/10197/10198 兵器）。与上面按 id+固定值白名单的旧判定不同，这里
    // 按行形状约束：每个 5 元组都是 kind3 目标。实际副本身份仍由调用方要求迷宫
    // QuestConnections 包含该任务，进度只由被动事件 owner 写入。
    public static bool IsDungeonStandaloneHuntPassive(LocalQuestDefinition q)
        =>q is {Parent:0,Kind:LocalQuestKind.HuntEnemy,AwakeningAward:null,UnsupportedReason:null}
            &&(q.Grade=="epic"||q.Client110Verified&&q.Subtype is -1 or 0)
            &&(q.Client110Verified||q.Subtype==-1)
            &&q.Materials.IsEmpty&&q.Data.Length>=5&&q.Data.Length%5==0
            &&q.Data.Chunk(5).All(row=>row[3]==3);
    // 剧本 Boss 房会用 [monster team] 0 把生成行标成非阻塞占位（如夜之摩天楼中心
    // 291100374 map292106200 的 107009977 是任务6210 [hunt monster] 目标）。此时
    // 房间不能按"空房"提前通关，必须先拿到该目标的击杀收据。
    public static bool HasPendingMonsterKillInRoom(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} definition||room.Monsters.IsDefaultOrEmpty)return false;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        bool AliveMatch(LocalQuestDefinition quest,int targetCode,int targetKind)
            =>room.Monsters.Select((monster,index)=>(monster,index)).Any(row=>
                MatchesHuntRoomTarget(quest,targetCode,targetKind,row.monster)
                &&!run.DeadActors.Contains(checked((ushort)(first+row.index))));
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {} quest||active.Remaining.IsDefault||LocalDailyHuntQuestRules.Supported(quest)
                ||!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            if(quest.Kind==LocalQuestKind.HuntMonster)
            {
                for(int row=0;row<quest.Data.Length/4&&row<active.Remaining.Length;row++)
                    if(active.Remaining[row]>0&&(quest.Data[row*4]==-1||quest.Data[row*4]==definition.Id)
                        &&(quest.Data[row*4+1]==-1||quest.Data[row*4+1]==definition.Difficulty)
                        &&AliveMatch(quest,quest.Data[row*4+2],1))return true;
            }
            else if(quest.Kind==LocalQuestKind.HuntEnemy&&quest.Client110Verified)
            {
                for(int row=0;row<quest.Data.Length/5&&row<active.Remaining.Length;row++)
                    if(active.Remaining[row]>0&&quest.Data[row*5+3]==1
                        &&(quest.Data[row*5]==-1||quest.Data[row*5]==definition.Id)
                        &&(quest.Data[row*5+1]==-1||quest.Data[row*5+1]==definition.Difficulty)
                        &&AliveMatch(quest,quest.Data[row*5+2],1))return true;
            }
        }
        return false;
    }
    // 本次死亡（含剧本零行 reason7 移除）是否正好是活动 [hunt monster] 或 110CN [hunt enemy](kind=1) 的当前目标。
    public static bool IsPendingMonsterKillTarget(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,uint code)
    {
        if(run.Definition is not {} definition)return false;
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {} quest||active.Remaining.IsDefault||LocalDailyHuntQuestRules.Supported(quest)
                ||!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            if(quest.Kind==LocalQuestKind.HuntMonster)
            {
                for(int row=0;row<quest.Data.Length/4&&row<active.Remaining.Length;row++)
                    if(active.Remaining[row]>0&&(quest.Data[row*4]==-1||quest.Data[row*4]==definition.Id)
                        &&(quest.Data[row*4+1]==-1||quest.Data[row*4+1]==definition.Difficulty)
                        &&MatchesHuntKillCode(quest,quest.Data[row*4+2],1,code))return true;
            }
            else if(quest.Kind==LocalQuestKind.HuntEnemy&&quest.Client110Verified)
            {
                for(int row=0;row<quest.Data.Length/5&&row<active.Remaining.Length;row++)
                    if(active.Remaining[row]>0&&quest.Data[row*5+3]==1
                        &&(quest.Data[row*5]==-1||quest.Data[row*5]==definition.Id)
                        &&(quest.Data[row*5+1]==-1||quest.Data[row*5+1]==definition.Difficulty)
                        &&MatchesHuntKillCode(quest,quest.Data[row*5+2],1,code))return true;
            }
        }
        return false;
    }    // 本次死亡是否满足当前房间里最后一个 [hunt monster] / 110CN [hunt enemy](kind=1) 待击杀目标（用于放行清房）。
    public static bool CompletesPendingMonsterKillInRoom(LocalCharacter c,ILocalQuestCatalog quests,LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        if(run.Definition is not {} definition)return false;
        bool matched=false;
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {} quest||active.Remaining.IsDefault||LocalDailyHuntQuestRules.Supported(quest)
                ||!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            if(quest.Kind==LocalQuestKind.HuntMonster)
            {
                for(int row=0;row<quest.Data.Length/4&&row<active.Remaining.Length;row++)
                {
                    if(active.Remaining[row]<=0||(quest.Data[row*4]!=-1&&quest.Data[row*4]!=definition.Id))continue;
                    if(quest.Data[row*4+1]!=-1&&quest.Data[row*4+1]!=definition.Difficulty)continue;
                    int target=quest.Data[row*4+2];
                    if(!MatchesHuntKillCode(quest,target,1,code)||!room.Monsters.Any(m=>MatchesHuntRoomTarget(quest,target,1,m)))continue;
                    if(active.Remaining[row]>1)continue;
                    matched=true;
                }
            }
            else if(quest.Kind==LocalQuestKind.HuntEnemy&&quest.Client110Verified)
            {
                for(int row=0;row<quest.Data.Length/5&&row<active.Remaining.Length;row++)
                {
                    if(active.Remaining[row]<=0||quest.Data[row*5+3]!=1||(quest.Data[row*5]!=-1&&quest.Data[row*5]!=definition.Id))continue;
                    if(quest.Data[row*5+1]!=-1&&quest.Data[row*5+1]!=definition.Difficulty)continue;
                    int target=quest.Data[row*5+2];
                    if(!MatchesHuntKillCode(quest,target,1,code)||!room.Monsters.Any(m=>MatchesHuntRoomTarget(quest,target,1,m)))continue;
                    if(active.Remaining[row]>1)continue;
                    matched=true;
                }
            }
        }
        return matched;
    }

    // (dungeon157 boss room holds two ant nests). Native reports carry only the
    // template code, so the accepted owner must allow the duplicate room row while
    // keeping a single receipt identity.
    public static bool IsActiveHuntPassiveTarget(LocalAccountSnapshot account,ILocalQuestCatalog quests,LocalDungeonState run,uint code)
    {
        if(account.Selected is not {} character||run.Definition is not {} definition)return false;
        foreach(var (id,active) in character.Gameplay.Quests.Active)
        {
            if(quests.Get(id) is not {} quest||quest.Kind!=LocalQuestKind.HuntEnemy||active.Remaining.IsDefault
                ||!(IsStandalonePassiveObjective(quest)||IsDungeonStandaloneHuntPassive(quest))
                ||!quest.DestinationDungeons.Contains(checked((int)definition.Id)))continue;
            for(int i=0;i<quest.Data.Length/5&&i<active.Remaining.Length;i++)
                if(quest.Data[5*i]==definition.Id&&quest.Data[5*i+2]==(int)code&&quest.Data[5*i+3]==3&&active.Remaining[i]>0)return true;
        }
        return false;
    }

    // Only the fields confirmed from the ledger are asserted here: dungeon, wildcard
    // difficulty, wide passive code and the hunt kind byte. The trailing required count
    // differs per quest and is validated by the normal objective accounting.
    private static bool WidePassiveRow(LocalQuestDefinition q,int dungeon,uint code)=>q.Data.Length==5
        &&q.Data[0]==dungeon&&q.Data[1]==-1&&q.Data[2]==checked((int)code)&&q.Data[3]==3;
    public static Guid RequireCompletedTownPassive(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        bool standalone=IsStandalonePassiveObjective(q);
        if(!assets.Current(account)||assets.CharacterId!=c.Id||!standalone&&!IsOrderedPassiveFirstChild(q,catalog)
            ||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Town passive confirmation requires a supported active objective");
        ValidateActive(q,active);
        if(!standalone)
        {
            if(!c.Gameplay.Quests.Active.TryGetValue(q.Parent,out var parent))throw new InvalidDataException("Town passive parent is absent");
            ValidateActive(catalog.Get(q.Parent)!,parent);
        }
        Guid run=Guid.Empty;
        for(int target=0;target<q.Data.Length/5;target++)
        {
            int at=target*5;if(q.Data[at+3]!=3)continue;
            if(active.Remaining[target]!=0)throw new InvalidDataException("Town passive hunt target is not complete");
            int facts=0;
            foreach(string key in active.Receipts.Where(key=>key.StartsWith("dungeon-passive-death:",StringComparison.Ordinal)))
            {
                if(!assets.Receipts.TryGetValue(key,out var receipt))continue;
                try
                {
                    var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input);
                    if(input is null)throw new InvalidDataException("Town passive source is missing");
                    if(input.Code!=q.Data[at+2])continue;
                    var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result);
                    if(!PermanentSource(receipt,key,assets)||JsonSerializer.Serialize(input)!=receipt.Input||result is null
                        ||JsonSerializer.Serialize(result)!=receipt.Result||input.Source!=LocalDungeonCombatRules.Source
                        ||input.Version!=LocalDungeonCombatRules.PassiveSourceVersion(input.Code)
                            &&input.Version!=LocalDungeonCombatRules.PassiveSourceVersion(input.Code,nativeObject:true)
                        ||input.Account!=account.Account
                        ||input.OwnerGuid==Guid.Empty||input.Epoch<=0||input.Character!=c.Id||input.RunId==Guid.Empty
                        ||input.Dungeon is 0 or >int.MaxValue||q.Data[at]!=-1&&input.Dungeon!=q.Data[at]
                        ||!q.Client110Verified&&(!q.DestinationDungeons.Contains(checked((int)input.Dungeon))||q.Data[at+1]!=-1)
                        ||input.MapId==0||input.PassiveOrdinal<0||input.Class!=1||input.Opcode!=39
                        ||!q.Client110Verified&&(!(input.Code is >0 and <ushort.MaxValue or 80458 or 80456 or 69268 or 109000551 or 109034854 or 109022849)
                            ||input.Code>=ushort.MaxValue&&LocalDungeonCombatRules.WidePassiveQuest(input.Code,input.Dungeon,input.MapId)!=q.Id)
                        ||input.Code==0||input.ResourceHash is not {Length:64}||!input.ResourceHash.All(Uri.IsHexDigit)
                        ||key!=$"dungeon-passive-death:{input.RunId:N}:{input.MazeIndex}:{input.RoomX}:{input.RoomY}:{input.Code}"
                        ||result.Actor!=input.Code||result.ExperienceAward!=0||!result.QuestChanged)
                        throw new InvalidDataException("Town passive confirmation differs from its complete permanent source");
                    var body=Convert.FromBase64String(input.Body).ToImmutableArray();
                    var report=new LocalDungeonDeathCommand(input.Code,ushort.MaxValue,body);
                    if(!LocalDungeonCombatRules.PassiveBodyMatches(report))throw new InvalidDataException("Town passive death report is incomplete or inconsistent");
                    if(run!=Guid.Empty&&run!=input.RunId)throw new InvalidDataException("Town passive targets belong to different dungeon runs");
                    run=input.RunId;facts++;
                }
                catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
                {throw new InvalidDataException("Town passive death receipt is malformed",error);}
            }
            if(facts<q.Data[at+4])throw new InvalidDataException("Town passive target has insufficient permanent death facts");
        }
        if(run==Guid.Empty)throw new InvalidDataException("Town passive confirmation has no saved permanent death source");
        return run;
    }
    public static LocalQuestDefinition? RequireCompletedDungeonTerminal(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        ILocalQuestCatalog catalog,LocalDungeonState run,LocalAccountSnapshot? account)
    {
        RequireDungeonObjective(q,run,catalog);
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var parent))throw new InvalidDataException("Quest is not active");
        ValidateActive(q,parent);
        foreach(ushort id in q.Children.Take(q.Children.Length-1))RequireChildCompletion(c,assets,catalog.Get(id)!,account:account);
        var terminal=catalog.Get(q.Children[^1])!;RequireDungeonObjective(terminal,run);
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(terminal.Id)!=0){RequireChildCompletion(c,assets,terminal,run);return null;}
        if(account is null)throw new InvalidDataException("Dungeon parent confirmation requires the current account's committed room facts");
        RequireCompletedDungeonObjective(c,assets,terminal,catalog,run,account);
        return terminal;
    }
    public static (LocalQuestDefinition? Terminal,Guid RunId) RequireCompletedTownTerminal(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        if(!assets.Current(account)||assets.CharacterId!=c.Id||!IsOrderedDungeonParent(q,catalog)
            ||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Town parent claim has no supported active ordered chain");
        ValidateActive(q,active);
        foreach(ushort id in q.Children.Take(q.Children.Length-1))RequireChildCompletion(c,assets,catalog.Get(id)!,account:account);
        var terminal=catalog.Get(q.Children[^1])!;
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(terminal.Id)!=0)
        {
            var claimed=ReadChildCompletion(c,assets,terminal)
                ??throw new InvalidDataException("Town terminal claim has no matching permanent completion receipt");
            return(null,claimed.DungeonRunId!=Guid.Empty?claimed.DungeonRunId
                :RequireLegacyTownTerminalRun(c,assets,q,terminal,claimed,account));
        }
        if(!c.Gameplay.Quests.Active.TryGetValue(terminal.Id,out var objective))throw new InvalidDataException("Terminal child is not active");
        ValidateActive(terminal,objective);
        if(objective.Remaining.Any(n=>n!=0))throw new InvalidDataException("Terminal child is not ready");
        foreach(string key in objective.Receipts)
        {
            string[] fields=key.Split(':');
            if(fields.Length!=6||fields[0]!="dungeon-room-clear"||!Guid.TryParseExact(fields[1],"N",out var run)||run==Guid.Empty
                ||!byte.TryParse(fields[2],out var maze)||!byte.TryParse(fields[3],out var x)||!byte.TryParse(fields[4],out var y)
                ||!uint.TryParse(fields[5],out var map)||map!=terminal.Data[0]
                ||key!=$"dungeon-room-clear:{run:N}:{maze}:{x}:{y}:{map}")continue;
            string roomKey=$"dungeon-room-clear:{run:N}:{maze}:{x}:{y}";
            if(assets.Receipts.TryGetValue(roomKey,out var empty))
            {
                if(!PermanentSource(empty,roomKey,assets)||empty.Result!="room-cleared:no-blocking-spawns")
                    throw new InvalidDataException("Town parent claim has an invalid permanent empty-room receipt");
                try
                {
                    var input=JsonSerializer.Deserialize<EmptyRoomInput>(empty.Input);
                    if(input is null||JsonSerializer.Serialize(input)!=empty.Input||input.Source!="ServerGeneratedEmptyRoom"
                        ||input.Version!=LocalDungeonCombatRules.Version||!HistoricalSource(input.Account,input.OwnerGuid,input.Epoch,input.Character,
                            input.RunId,input.Id,input.MazeIndex,input.X,input.Y,input.MapId,input.Maps,input.ResourceHash,account,c,terminal,run,maze,x,y,map)
                        ||input.Spawns.IsDefault||input.Spawns.Any(spawn=>spawn is null||spawn.BlocksRoom))
                        throw new InvalidDataException("Town parent claim differs from its complete empty-room source");
                    return(terminal,run);
                }
                catch(JsonException error){throw new InvalidDataException("Town empty-room completion receipt is malformed",error);}
            }
            string prefix=$"dungeon-death:{run:N}:{maze}:{x}:{y}:";
            foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(prefix,StringComparison.Ordinal)))
            {
                try{if(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(pair.Value.Result)?.RoomCleared!=true)continue;}
                catch(JsonException){continue;}
                var death=HistoricalDeath(pair.Key,pair.Value,assets,account,c,terminal,run,maze,x,y,map);
                if(death.Result.RoomCleared)return(terminal,run);
            }
        }
        throw new InvalidDataException("Town parent claim has no permanent terminal room completion source");
    }
    public static Guid RequireCompletedNoire(LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest,
        ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        if(!LocalNoireCinematic.Quest(quest)||!assets.Current(account)||Remaining(character,assets,quest,catalog)!=0)
            throw new InvalidDataException("Noire claim has no completed current objective");
        foreach(string key in character.Gameplay.Quests.Active[quest.Id].Receipts)
        {
            if(!assets.Receipts.TryGetValue(key,out var receipt))continue;
            LocalDungeonDeathReceiptInput? input;
            try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);}
            catch(JsonException error){throw new InvalidDataException("Noire source is malformed",error);}
            if(input?.ScriptTerminal?.QuestId!=3275)continue;
            LocalNoireCinematic.ValidateSource(input);
            var proof=HistoricalDeath(key,receipt,assets,account,character,quest,input.RunId,2,5,0,70168);
            if(proof.Result.RoomCleared&&proof.Result.DungeonCleared)return input.RunId;
        }
        throw new InvalidDataException("Noire claim lacks its permanent final movie destruction");
    }
    public static Guid RequireCompletedScriptTerminal(LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest,
        ILocalQuestCatalog catalog,LocalAccountSnapshot account)
    {
        if(quest.Id is not (12301 or 6413 or 6422 or 3213)||quest.Kind!=LocalQuestKind.ClearMap||quest.Data.Length!=1
            ||!assets.Current(account)||Remaining(character,assets,quest,catalog)!=0)
            throw new InvalidDataException("Script terminal town claim has no current completed objective");
        foreach(string key in character.Gameplay.Quests.Active[quest.Id].Receipts)
        {
            string[] fields=key.Split(':');
            if(fields.Length!=6||fields[0]!="dungeon-room-clear"||!Guid.TryParseExact(fields[1],"N",out var run)||run==Guid.Empty
                ||!byte.TryParse(fields[2],out var maze)||!byte.TryParse(fields[3],out var x)||!byte.TryParse(fields[4],out var y)
                ||!uint.TryParse(fields[5],out var map)||map!=quest.Data[0]
                ||key!=$"dungeon-room-clear:{run:N}:{maze}:{x}:{y}:{map}")continue;
            string prefix=$"dungeon-death:{run:N}:{maze}:{x}:{y}:";
            foreach(var receipt in assets.Receipts.Values.Where(row=>row.Key.StartsWith(prefix,StringComparison.Ordinal)))
            {
                LocalDungeonDeathReceiptInput? input;
                try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);}
                catch(JsonException error){throw new InvalidDataException("Script terminal source is malformed",error);}
                if(input?.ScriptTerminal is null)continue;
                var proof=HistoricalDeath(receipt.Key,receipt,assets,account,character,quest,run,maze,x,y,map);
                if(proof.Result.RoomCleared&&proof.Result.DungeonCleared)return run;
            }
        }
        throw new InvalidDataException("Script terminal town claim lacks its permanent completion source");
    }
    private sealed record EmptyRoomInput(string Source,string Version,string Account,Guid OwnerGuid,long Epoch,ushort Character,
        Guid RunId,uint Id,byte MazeIndex,byte X,byte Y,uint MapId,ImmutableArray<uint> Maps,string ResourceHash,ImmutableArray<LocalDungeonMonster> Spawns);
    private static bool PermanentSource(LocalRewardReceipt receipt,string key,LocalAssetsSnapshot assets)=>receipt.Key==key
        &&receipt.Revision>0&&receipt.Revision<=assets.Revision&&!receipt.Grants.IsDefault&&receipt.Grants.IsEmpty;
    private static bool HistoricalSource(string account,Guid owner,long epoch,ushort character,Guid run,uint dungeon,byte maze,byte x,byte y,
        uint map,ImmutableArray<uint> maps,string hash,LocalAccountSnapshot current,LocalCharacter c,LocalQuestDefinition terminal,
        Guid expectedRun,byte expectedMaze,byte expectedX,byte expectedY,uint target)=>account==current.Account&&owner!=Guid.Empty&&epoch>0
        &&character==c.Id&&run==expectedRun&&maze==expectedMaze&&x==expectedX&&y==expectedY&&dungeon is >0 and <=int.MaxValue
        &&(terminal.DestinationDungeons.IsEmpty||terminal.DestinationDungeons.Contains(checked((int)dungeon)))
        &&!maps.IsDefault&&!maps.IsEmpty&&maps.Contains(map)&&maps.Contains(target)&&maps.SequenceEqual(maps.Distinct().Order())
        &&hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private static (LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result) HistoricalDeath(string key,LocalRewardReceipt receipt,
        LocalAssetsSnapshot assets,LocalAccountSnapshot account,LocalCharacter c,LocalQuestDefinition terminal,Guid run,byte maze,byte x,byte y,uint map,bool allowCleanup=true)
    {
        if(!PermanentSource(receipt,key,assets))throw new InvalidDataException("Town terminal death has an invalid permanent receipt");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result);
            if(input is null||result is null||JsonSerializer.Serialize(input)!=receipt.Input||!LocalDungeonCombatRules.SupportedDeathSource(input)
                ||!HistoricalSource(input.Account,input.OwnerGuid,input.Epoch,input.Character,input.RunId,input.Dungeon,input.MazeIndex,
                    input.RoomX,input.RoomY,input.MapId,input.Maps,input.ResourceHash,account,c,terminal,run,maze,x,y,map)
                ||key!=$"dungeon-death:{run:N}:{maze}:{x}:{y}:{input.Actor}"||input.Actor is <402 or >=ushort.MaxValue
                ||input.Code==0||input.Level==0||input.Type>3||input.RewardLevel==0||input.ExperienceMultiplier<=0
                ||input.ExperienceHash is not {Length:64}||!input.ExperienceHash.All(Uri.IsHexDigit)||result.Actor!=input.Actor
                ||result.ExperienceAward>input.ExperienceAward||result.Maps.IsDefault||!result.Maps.SequenceEqual(input.Maps)
                ||result.Totals.IsDefault||result.Totals.Length!=4||result.DungeonCleared&&!result.RoomCleared||result.Drops.IsDefault
                ||result.DropRuleHash is null||result.DropRuleHash.Length!=0&&(result.DropRuleHash.Length!=64||!result.DropRuleHash.All(Uri.IsHexDigit))
                ||!result.Drops.IsEmpty&&result.DropRuleHash.Length!=64)
                throw new InvalidDataException("Town terminal death differs from its complete frozen source");
            var storyDefinition=new LocalDungeonDefinition(input.Dungeon,0,input.MazeIndex,0,0,
                new LocalDungeonRoom(input.RoomX,input.RoomY,input.MapId,ImmutableArray<LocalDungeonMonster>.Empty))
                {QuestConnections=ImmutableHashSet.Create(terminal.Id),ResourceHash=input.ResourceHash};
            LocalDungeonCombatRules.RequireActorRewardShape(input,result,null,0,storyDefinition);
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            if(body.Length<74)throw new InvalidDataException("Town terminal death report is incomplete");
            if(input.Source==LocalDungeonCombatRules.GmSource&&(body.Length!=74||body[30]!=0))throw new InvalidDataException("Town terminal GM death source is invalid");
            var report=new LocalDungeonDeathCommand(input.Actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
            if(!LocalDungeonCombatRules.BodyMatches(report))throw new InvalidDataException("Town terminal death report differs from its actor");
            if(input.ScriptTerminal is not null)
            {
                if(!allowCleanup)throw new InvalidDataException("Script terminal cannot be another terminal's prerequisite");
                LocalDungeonScriptTerminal.ValidateHistorical(input,result,receipt,terminal,dependency=>
                {
                    string dependencyKey=$"dungeon-death:{run:N}:{maze}:{x}:{y}:{dependency}";
                    if(!assets.Receipts.TryGetValue(dependencyKey,out var dependencyReceipt))
                        throw new InvalidDataException("Town terminal lacks an earlier APC receipt");
                    var proof=HistoricalDeath(dependencyKey,dependencyReceipt,assets,account,c,terminal,run,maze,x,y,map,false);
                    return(proof.Input,proof.Result,dependencyReceipt);
                });
            }
            else if(input.SummonedActor is not null)
                LocalDungeonSummonRules.ValidateCommitted(input,assets,receipt.Revision);
            else if(input.CompanionActor!=0)
            {if(!LocalDungeonCombatRules.HasCompanionParticipation(report,input.CompanionActor))throw new InvalidDataException("Town terminal death has invalid companion attribution");}
            else if(input.Version==LocalDungeonCombatRules.UnattributedVersion)
            {
                // The complete zero-reward Ghent source was validated above.
                // This records room removal, without granting a player kill.
                // RequireActorRewardShape has already checked the native report
                // and zero-reward contract; this is a room-clear fact, not a kill.
            }
            else if(input.CleanupBossActor==0)
            {if(report.ReportedOwnerKey!=c.Id)throw new InvalidDataException("Town terminal death has invalid player attribution");}
            else
            {
                if(!allowCleanup||!LocalDungeonCombatRules.IsBossCleanupReport(report,new(input.Code,input.Level,input.Type,input.BlocksRoom)
                    {Dummy=input.Dummy,AiScriptIndex=input.AiScriptIndex})
                    ||input.ExperienceAward!=0||result.ExperienceAward!=0||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0
                    ||input.CleanupBossActor==input.Actor||!assets.Receipts.TryGetValue($"dungeon-death:{run:N}:{maze}:{x}:{y}:{input.CleanupBossActor}",out var boss)
                    ||boss.Revision>=receipt.Revision)throw new InvalidDataException("Town terminal cleanup lacks its earlier boss death");
                var proof=HistoricalDeath(boss.Key,boss,assets,account,c,terminal,run,maze,x,y,map,false);
                if(proof.Input.CleanupBossActor!=0||proof.Input.Type!=3||proof.Input.Dummy||proof.Input.ResourceHash!=input.ResourceHash
                    ||proof.Input.OwnerGuid!=input.OwnerGuid||proof.Input.Epoch!=input.Epoch)
                    throw new InvalidDataException("Town terminal cleanup differs from its boss dependency");
            }
            return(input,result);
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Town terminal death receipt is malformed",error);}
    }
    private static void RequireCompletedPassiveTarget(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        LocalDungeonState? run,LocalAccountSnapshot? account,int target=0)
    {
        int at=target*5;
        // kind3=被动对象；kind1=普通/战斗怪（例如93阿登高地Boss 75043由结尾电影销毁，
        // 客户端用同一个 trigger=0x10 回调确认该hunt目标）。
        if(q.Kind!=LocalQuestKind.HuntEnemy||target<0||q.Data.Length<at+5||q.Data[at+3] is not (1 or 3)||run?.Definition is not {} definition||account is null
            ||q.Data[at]!=-1&&q.Data[at]!=definition.Id||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Dungeon hunt callback does not name the first current task target");
        ValidateActive(q,active);
        if(active.Remaining[target]!=0)throw new InvalidDataException("Passive hunt target is not complete");
        int targetCode=q.Data[at+2];
        if(q.Data[at+3]==1)
        {
            // 普通目标：进度必须已由击杀owner提交；这里只核对当前run确有该spawn的
            // 永久死亡收据（正常击杀或冻结电影销毁均可），不写新的进度事实。
            foreach(var room in LocalDungeonNavigation.OrderedRooms(definition))
            {
                ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    if(!MatchesHuntRoomTarget(q,targetCode,1,room.Monsters[i]))continue;
                    ushort actor=checked((ushort)(first+i));
                    if(!run.DeadActors.Contains(actor))continue;
                    LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                    return;
                }
            }
            throw new InvalidDataException("Dungeon hunt confirmation has no committed current-run spawn death");
        }
        if(targetCode<=0)throw new InvalidDataException("Dungeon hunt confirmation has no committed current-run spawn death");
        uint code=checked((uint)targetCode);
        foreach(var room in LocalDungeonNavigation.OrderedRooms(definition).Where(room=>room.PassiveObjectCodes.Contains(code)))
        {
            string key=LocalDungeonCombatRules.PassiveKey(run,room,code);
            // 同码多实例（5947 奴隶/3519 铁笼）的收据 key 带正文摘要后缀；任一实例
            // 存在即可满足完成确认，实际数量已由 Remaining==0 约束。
            bool repeated=LocalDungeonCombatRules.RepeatedQuestPassive(run,room,code);
            bool present=repeated?active.Receipts.Any(saved=>saved.StartsWith(key+":",StringComparison.Ordinal))
                :active.Receipts.Contains(key);
            if(!present)continue;
            if(LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,code) is not null)return;
        }
        throw new InvalidDataException("Passive hunt confirmation has no committed current-run object death");
    }
    public static void RequireDungeonChildAcceptance(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,
        ILocalQuestCatalog catalog,LocalDungeonState run,LocalAccountSnapshot? account=null)
    {
        RequireDungeonObjective(q,run);
        if(q.Parent==0||catalog.Get(q.Parent) is not {Kind:LocalQuestKind.QuestClear} parent
            ||!LocalQuestMixedDungeonParents.Connected(parent,run.Definition!,catalog)
            ||!c.Gameplay.Quests.Active.TryGetValue(parent.Id,out var active))
            throw new InvalidDataException("Dungeon acceptance requires an active parent connected to the current task maze");
        ValidateActive(parent,active);RequireDungeonObjective(parent,run,catalog);
        int at=parent.Children.IndexOf(q.Id);
        if(at<0)throw new InvalidDataException("Dungeon child is absent from its parent's ordered objectives");
        foreach(ushort id in parent.Children.Take(at))RequireChildCompletion(c,assets,catalog.Get(id)!,account:account);
    }
    private static void RequireChildCompletion(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child,LocalDungeonState? run=null,LocalAccountSnapshot? account=null)
    {
        var result=ReadChildCompletion(c,assets,child);
        if(result is not null&&(LocalQuestMixedDungeonParents.TownPredecessor(child)||LocalQuestMixedDungeonParents.MedicinePredecessor(child)))
        {
            if(result.DungeonRunId!=Guid.Empty)throw new InvalidDataException("Town predecessor has an unexpected dungeon claim source");
            return;
        }
        if(result is not null&&LocalQuestMixedDungeonParents.CinematicPredecessor(child))
        {
            LocalQuestCinematic.RequireCompleted(c,assets,child,null,account,claimed:true);
            return;
        }
        if(result is null||result.DungeonRunId==Guid.Empty||run is not null&&result.DungeonRunId!=run.RunId)
            throw new InvalidDataException("Dungeon child claim does not belong to the current run and objective");
    }
    private static LocalQuestCompletionReceipt? ReadChildCompletion(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        string key=LocalDailyQuestRules.CompletionKey(c.Gameplay,child);
        if(assets.CharacterId!=c.Id||c.Gameplay.Quests.Cleared.GetValueOrDefault(child.Id)==0||!assets.Receipts.TryGetValue(key,out var receipt)
            ||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision)
            return null;
        try
        {
            var request=JsonSerializer.Deserialize<LocalQuestCompleteCommand>(receipt.Input);
            if(request is null||request.Id!=child.Id||request.Multiplier!=1||request.Tail!=ushort.MaxValue)return null;
            var result=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result);
            if(result is null||result.GrowType>0x3f||(result.GrowType&15)>5)return null;
            // A later class change does not invalidate the branch that earned the frozen reward.
            var awardedCharacter=c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=result.GrowType}}};
            var expected=Rewards(awardedCharacter,child,request.Selection);
            var granted=result.Rewards.Select(grant=>new LocalQuestItemRequirement(grant.Template.TemplateId,grant.Count)).ToArray();
            bool rewardsMatch=granted.SequenceEqual(expected);
            if(!rewardsMatch&&child.Client110Verified&&granted.Length<=expected.Length)
            {
                int gi=0;
                for(int ei=0;ei<expected.Length&&gi<granted.Length;ei++)
                    if(expected[ei]==granted[gi])gi++;
                rewardsMatch=gi==granted.Length;
            }
            return result.QuestId==child.Id&&result.ObjectiveHash==child.Hash&&result.Level>0
                &&!result.Rewards.IsDefault&&!receipt.Grants.IsDefault
                &&result.Rewards.All(grant=>grant is not null&&grant.Template is not null&&grant.Count>0&&LocalItemRules.ValidTemplate(grant.Template))
                &&rewardsMatch?result:null;
        }
        catch(Exception error) when(error is JsonException or InvalidDataException){return null;}
    }
    public static LocalQuestCompletionReceipt? ChildCompletion(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
        =>ReadChildCompletion(c,assets,child);
    internal static bool MatchesClearMapRoom(LocalDungeonDefinition definition,LocalDungeonRoom room,uint mapId)
        =>LocalDungeonCombatRules.RoomMaps(room).Contains(mapId)
            ||(room.CinematicLayer is {} layer&&layer.MapId==mapId
                &&!LocalAventusStory.Layer(definition,room)
                &&(!LocalWisdomStory.Layer(definition,room)||layer.Monsters.All(monster=>!monster.BlocksRoom))
                &&!LocalWeiyangStory.Layer(definition,room)
                &&!LocalStormLaneStory.Layer(definition,room)&&!LocalSkyTowerOpeningStory.Layer(definition,room)&&!LocalSkyTowerFinaleStory.Layer(definition,room)
                &&LocalDungeonNavigation.SkyTowerCombatLayer(definition,room) is null)
            ||!room.ExtraCinematicLayers.IsDefaultOrEmpty&&room.ExtraCinematicLayers.Any(extra=>extra.MapId==mapId)
                &&!LocalDungeonCinematicClear.EndingOwnedByBattleLayer(definition,room,mapId);
    private static IEnumerable<LocalDungeonRoom> ClearMapObjectiveRooms(LocalDungeonDefinition definition)
        =>LocalDungeonCinematicClear.EvidenceRooms(definition).SelectMany(room=>
            LocalDungeonNavigation.SkyTowerCombatLayer(definition,room) is {} layer?new[]{room,layer}:new[]{room});
    public static LocalCharacter ApplyClearedRoomToNewChild(LocalAccountSnapshot account,LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition q,ILocalQuestCatalog catalog,LocalDungeonState run)
    {
        if(q.Kind!=LocalQuestKind.ClearMap)return c;
        foreach(var room in ClearMapObjectiveRooms(run.Definition!).Where(room=>MatchesClearMapRoom(run.Definition!,room,(uint)q.Data[0])
            &&run.ClearedRooms.Contains((room.X,room.Y))))
        {
            RequireCommittedRoomClear(account,c,assets,run,room);
            c=LocalDungeonCombatRules.AdvanceRoom(c,assets,run,room,catalog);
        }
        return c;
    }
    internal static bool RequireCommittedRoomClear(LocalAccountSnapshot account,LocalCharacter c,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition?.Client110RelaxedStory==true)
        {
            string storyKey=LocalDungeonCombatRules.RoomKey(run,room);
            if(assets.Receipts.TryGetValue(storyKey,out var storyMoveReceipt)&&storyMoveReceipt.Key==storyKey
                &&storyMoveReceipt.Revision>0&&storyMoveReceipt.Revision<=assets.Revision
                &&storyMoveReceipt.Result=="room-cleared:client110-story-move")
                return true;
            // 110CN 剧情本（如均衡仲裁者 100003399 / Quest 21115）在 Boss 房过场层(CinematicLayer)
            // 或剧情演出怪清理提交真实 RoomCleared/DungeonCleared 永久死亡收据时，基座房的普通演出怪
            // 可能无独立死亡收据；校验本房或任一过场层确有已提交的清房永久死亡收据即可放行。
            if(HasCommittedRelaxedStoryRoomClear(account,assets,run,room))
                return true;
        }
        if(room.Monsters.All(monster=>!monster.BlocksRoom))
        {
            string key=LocalDungeonCombatRules.RoomKey(run,room);
            string input=JsonSerializer.Serialize(new {Source="ServerGeneratedEmptyRoom",Version=LocalDungeonCombatRules.Version,
                account.Account,account.OwnerGuid,account.Epoch,Character=c.Id,run.RunId,run.Definition!.Id,
                run.Definition.MazeIndex,room.X,room.Y,room.MapId,Maps=LocalDungeonCombatRules.RoomMaps(room),
                run.Definition.ResourceHash,Spawns=room.Monsters});
            if(assets.Receipts.TryGetValue(key,out var receipt)&&receipt.Key==key&&receipt.Revision>0&&receipt.Revision<=assets.Revision
                &&receipt.Input==input&&receipt.Result=="room-cleared:no-blocking-spawns")
                return true;
            // 非阻塞房（如 [monster team] 0 剧情房）若加载时因存在活动 [hunt monster] 目标而延迟清房，
            // 清房事实由击杀目标怪时的永久死亡收据（RoomCleared=true）承载，而非 ServerGeneratedEmptyRoom 收据。
            ushort emptyFirst=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(emptyFirst+i));
                if(run.DeadActors.Contains(actor)
                    &&assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,actor))
                    &&LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).RoomCleared)
                    return true;
            }
            throw new InvalidDataException("Map objective has no committed empty-room clear");
        }
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});bool clear=false;
        // 光之城主(15/maze5/3190/map57979)：结尾电影只销毁 Boss 组，其余小怪由
        // 通关通知清除，没有独立死亡收据。只在精确绑定成立时改用三只 Boss 的真实
        // 永久收据 + 已提交的 RoomCleared 事实作为清图证据；其余一切场景仍逐只
        // 校验，不因电影清理放宽别的目标。
        if(LocalDungeonCombatRules.CityLordBossesDefeated(run,room))
        {
            if(!LocalDungeonCombatRules.CityLordCommittedBossRoomClear(account,assets,run,room))
                throw new InvalidDataException("City lord map objective has no committed boss-room clear");
            return true;
        }
        if(LocalDungeonCombatRules.CommittedBossClearRoom(account,assets,run,room))
            return true;
        var skyTowerBase=run.Definition?.Rooms.FirstOrDefault(r=>LocalDungeonNavigation.SkyTowerCombatLayer(run.Definition,r)==room);
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i].BlocksRoom)
            {
                ushort actor=checked((ushort)(first+i));
                var origin=room;
                if(skyTowerBase is not null&&assets.Receipts.TryGetValue(LocalDungeonCombatRules.DeathKey(run,room,actor),out var receipt)
                    &&JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input) is {} input&&input.MapId==skyTowerBase.MapId)
                    origin=skyTowerBase;
                clear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,origin,actor).RoomCleared;
            }
        if(!clear)throw new InvalidDataException("Map objective has no committed blocking-spawn room clear");
        return true;
    }
    private static bool HasCommittedRelaxedStoryRoomClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room)
    {
        bool CheckScene(LocalDungeonRoom scene,bool inLayer,byte layerIndex)
        {
            var probeRun=run with {Room=room,InCinematicLayer=inLayer,CinematicLayerIndex=layerIndex};
            ushort first=LocalDungeonNavigation.ActorBase(probeRun);
            for(int i=0;i<scene.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(first+i));
                if(!run.DeadActors.Contains(actor))continue;
                if(!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,scene,actor)))continue;
                var committed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,probeRun,scene,actor);
                if(committed.RoomCleared||committed.DungeonCleared)return true;
            }
            return false;
        }
        if(CheckScene(room,false,0))return true;
        if(room.CinematicLayer is {} layer&&CheckScene(layer,true,0))return true;
        if(!room.ExtraCinematicLayers.IsDefaultOrEmpty)
        {
            for(int i=0;i<room.ExtraCinematicLayers.Length;i++)
                if(CheckScene(room.ExtraCinematicLayers[i],true,checked((byte)(i+1))))return true;
        }
        return false;
    }
    static int HuntSpawnKind(LocalDungeonMonster monster)=>monster.AiScriptIndex is null?1:2;
    static bool MatchesHuntKillCode(LocalQuestDefinition quest,int targetCode,int targetKind,uint monsterCode,int monsterKind=1,byte monsterType=0)
        =>monsterCode>0&&monsterCode<=int.MaxValue
            &&MatchesHuntCodeAndKind(quest,targetCode,targetKind,
                new("",1,LocalQuestDungeonEventKind.MonsterKilled,(int)monsterCode,monsterKind){MonsterType=monsterType});
    static bool MatchesHuntRoomTarget(LocalQuestDefinition quest,int targetCode,int targetKind,LocalDungeonMonster monster)
        =>MatchesHuntKillCode(quest,targetCode,targetKind,monster.Code,HuntSpawnKind(monster),monster.Type);
    private static bool MatchesHuntCodeAndKind(LocalQuestDefinition q,int targetCode,int targetKind,LocalQuestDungeonEvent evidence)
    {
        if(targetCode>0)return targetCode==evidence.MonsterCode&&(targetKind==evidence.MonsterKind||q.Client110Verified&&targetKind==10&&evidence.MonsterKind==1);
        if(q.Kind==LocalQuestKind.HuntMonster&&targetCode==-5)return evidence.MonsterKind==1&&evidence.MonsterCode>0;
        if(!q.Client110Verified||evidence.MonsterCode<=0)return false;
        return targetCode switch
        {
            -1=>targetKind==evidence.MonsterKind||targetKind==10&&evidence.MonsterKind==1,
            -3=>evidence.MonsterKind==1&&evidence.MonsterType==3,
            -11=>evidence.MonsterKind==1&&evidence.MonsterType is 1 or 2 or 3,
            _=>false
        };
    }
    public static LocalCharacter AdvanceDungeon(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDungeonEvent evidence,ILocalQuestCatalog catalog)
    {
        int maxDifficulty=catalog.TolerateCrossVersionActive?9:4;
        if(string.IsNullOrWhiteSpace(evidence.Key)||evidence.Key.Length>256 || evidence.Dungeon<=0 || evidence.Difficulty<0 || evidence.Difficulty>maxDifficulty || !Enum.IsDefined(evidence.Kind))throw new InvalidDataException("Dungeon quest evidence has no stable identity");
        foreach(var pair in c.Gameplay.Quests.Active)
        {
            var q=catalog.Get(pair.Key);
            if(q is null)
            {
                if(catalog.TolerateCrossVersionActive)continue;
                throw new InvalidDataException("Active quest definition disappeared");
            }
            var active=pair.Value;
            if(catalog.TolerateCrossVersionActive)
            {
                try{ValidateActive(q,active);}catch(InvalidDataException){continue;}
            }
            else ValidateActive(q,active);
            if(q.HasUnsupportedEligibility||active.Receipts.Contains(evidence.Key))continue;
            var next=active.Remaining.ToArray();bool changed=false;
            if(q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster && evidence.Kind==LocalQuestDungeonEventKind.MonsterKilled)
            {
                if(LocalDailyHuntQuestRules.Supported(q))
                {
                    for(int i=0;i<next.Length;i++)
                        if(next[i]>0&&LocalDailyHuntQuestRules.Matches(q,i,evidence)){next[i]--;changed=true;}
                    if(changed)c=Set(c,q.Id,active with {Remaining=next.ToImmutableArray(),Receipts=active.Receipts.Add(evidence.Key)});
                    continue;
                }
                int stride=HuntStride(q);
                for(int i=0;i<next.Length;i++)
                {
                    var row=q.Data.AsSpan(i*stride,stride);
                    if(q.Client110Verified&&q.Kind==LocalQuestKind.HuntMonster&&stride==5&&row[0] is -2 or -4)
                    {
                        if((q.DestinationDungeons.IsEmpty||q.DestinationDungeons.Contains(evidence.Dungeon))
                            &&(row[2]==-1||row[2]<=evidence.Difficulty)
                            &&MatchesHuntCodeAndKind(q,row[3],1,evidence)&&next[i]>0){next[i]--;changed=true;}
                        continue;
                    }
                    int code=row[2],kind=q.Kind==LocalQuestKind.HuntEnemy?row[3]:1;
                    // The row names the minimum difficulty ("勇士级以上"); a harder clear
                    // also satisfies it. Exact equality dropped 王者/地狱 kills.
                    if((row[0]==-1||row[0]==evidence.Dungeon)&&(row[1]==-1||row[1]<=evidence.Difficulty)&&MatchesHuntCodeAndKind(q,code,kind,evidence)&&next[i]>0){next[i]--;changed=true;}
                }
            }
            // [clear map] names a room map, whereas hunt/clear-condition rows
            // name a dungeon. Only a server-confirmed cleared room owns it.
            // Q7924 (暗精灵特工的背后) 在 110CN PVF 中指向已移除的旧地图 655956 (D36 暗黑城入口)，
            // 改为通关 D36 即可推进。
            else if(q.Kind==LocalQuestKind.ClearMap&&next[0]>0
                &&(evidence.Kind==LocalQuestDungeonEventKind.RoomCleared&&q.Data[0]==evidence.MapId
                    &&MatchesClearMapDestination(q,(uint)evidence.Dungeon,evidence.Difficulty)
                    ||q.Client110Verified&&q.Id==7924&&evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared&&evidence.Dungeon==36))
            {next[0]=0;changed=true;}
            else if(q.Kind==LocalQuestKind.ClearCondition&&MatchesClearConditionDungeon(q,evidence.Dungeon,evidence.Difficulty)&&next[0]>0
                &&(q.Subtype==11&&q.Data.Length==3&&q.Data[2]>1?evidence.Kind==LocalQuestDungeonEventKind.RoomCleared:evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared))
            {next[0]--;changed=true;}
            else if(q.Kind==LocalQuestKind.ClearDungeonIndex&&evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared&&MatchesClearDungeonIndex(q,evidence.Dungeon)&&next[0]>0)
            {next[0]--;changed=true;}
            else if(q.Kind==LocalQuestKind.LegionContentClear&&evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared&&MatchesLegionClear(q,evidence)&&next[0]>0)
            {next[0]=Math.Min(next[0],LegionRequiredCount(q))-1;changed=true;}
            else if(q.Client110Verified&&q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id!=8746&&evidence.Kind==LocalQuestDungeonEventKind.DungeonCleared&&next[0]>0)
            {next[0]--;changed=true;}
            if(changed)c=Set(c,q.Id,active with {Remaining=next.ToImmutableArray(),Receipts=active.Receipts.Add(evidence.Key)});
        }
        return c;
    }
    public static ImmutableArray<LocalQuestItemRequirement> Rewards(LocalCharacter c,LocalQuestDefinition q,ushort selection=ushort.MaxValue)
    {
        byte packed=c.Gameplay.Progression.GrowType;int grow=packed&15;
        if(c.Job>16||packed>0x3f||grow>5)throw new InvalidDataException("Quest reward character branch is invalid");
        bool Matches(LocalQuestRewardRow r)=>r.Job==-1||r.Job==c.Job&&(r.Grow==-1||r.Grow==grow);
        var rewards=q.RewardRows.IsEmpty?q.Rewards:q.RewardRows.Where(Matches).Select(r=>r.Item).ToImmutableArray();
        if(q.SelectionRewardRows.IsEmpty)
        {
            if(selection!=ushort.MaxValue)throw new InvalidDataException("Quest has no selectable reward");
            return rewards;
        }
        if(selection==ushort.MaxValue)
        {
            if(q.SelectionRewardRows.Any(Matches))throw new InvalidDataException("Quest requires a reward selection");
            return rewards;
        }
        // Native C34 carries the original resource-row index. Do not compact
        // the list by job/grow before interpreting the index sent by the UI.
        if(selection>=q.SelectionRewardRows.Length||!Matches(q.SelectionRewardRows[selection]))
            throw new InvalidDataException("Selected quest reward does not match this character");
        return rewards.Add(q.SelectionRewardRows[selection].Item);
    }
    public static ImmutableArray<LocalAssetDebit> Materials(LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        if(q.Materials.IsEmpty)return [];
        var candidates=HandInRows(assets,q);
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var requirement in Requirements(q.Materials))
        {
            ulong left=requirement.Value;
            foreach(var row in candidates.Where(r=>r.Template.TemplateId==requirement.Key).OrderBy(r=>r.Slot))
            {uint take=(uint)Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
            if(left!=0)throw new InvalidDataException("Quest materials are missing");
        }
        return debits.ToImmutable();
    }
    // 110CN [use stackable] 的进度由使用成功写入。客户端只在物品确认标记通过时才发 C33，
    // 属性药这条路径不会上报，所以扣药事务直接把列出该模板的进行中目标记为完成。
    public static LocalCharacter RecordClient110StackableUse(LocalCharacter c,ILocalQuestCatalog catalog,uint templateId)
    {
        if(templateId==0||catalog is null)return c;
        foreach(var (id,active) in c.Gameplay.Quests.Active)
        {
            if(catalog.Get(id) is not {Client110Verified:true,Kind:LocalQuestKind.ClientAction,ObjectiveType:"use stackable"} quest)continue;
            if(quest.Data.IsDefaultOrEmpty||!quest.Data.Any(id=>id>0&&(uint)id==templateId))continue;
            if(active.Remaining.IsDefaultOrEmpty||active.Remaining.Length!=1||active.Remaining[0]==0)continue;
            c=Set(c,id,active with
            {
                Remaining=[0],
                Receipts=(active.Receipts??ImmutableHashSet<string>.Empty).Add("stackable-use:"+templateId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            });
        }
        return c;
    }
    public static LocalCharacter MarkCompleted(LocalCharacter c,LocalQuestDefinition q)
    {
        if(q.HasUnsupportedEligibility)throw new InvalidDataException(UnsupportedEligibilityReason);
        if(LocalQuestCreatureRules.Eligibility(c,q) is {} creatureIssue)throw new InvalidDataException(creatureIssue);
        if(LocalExpertJobRules.AcceptanceIssue(c,q) is {} expertIssue)throw new InvalidDataException(expertIssue);
        byte grow=LocalQuestAdvancement.RewardGrowType(c,q);
        byte clearFlag=q.Kind==LocalQuestKind.Question?checked((byte)(LocalQuestQuestions.RequireAnswered(c,q)+1)):(byte)1;
        var cleared=c.Gameplay.Quests.Cleared.SetItem(q.Id,clearFlag);
        var active=c.Gameplay.Quests.Active.Remove(q.Id);
        int maxCascadeId=q.Client110Verified?40000:30000;
        foreach(ushort linked in q.CascadeClear)
        {
            if(linked==0||linked>=maxCascadeId||linked==q.Id)throw new InvalidDataException("Invalid cascade-clear quest identity");
            // A completed question stores answer + 1. Replacing it invalidates its permanent receipt.
            if(cleared.GetValueOrDefault(linked)==0)cleared=cleared.SetItem(linked,1);
            active=active.Remove(linked);
        }
        var profile=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=grow},
            Quests=c.Gameplay.Quests with {Active=active,Cleared=cleared}};
        if(q.ExpertJobAward!=0)
            profile=LocalExpertJobSkills.Restore(profile with {ExpertJob=q.ExpertJobInitialState});
        return c with {Gameplay=profile};
    }
    private static LocalCharacter Set(LocalCharacter c,ushort id,LocalActiveQuest active)=>c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(id,active)}}};
    // Progress, NPC dialogue and the eventual hand-in must agree on spendable stacks.
    // Drop caps still count physical ownership, so locking an item cannot create a second drop.
    private static IEnumerable<LocalItemAsset> HandInRows(LocalAssetsSnapshot assets,LocalQuestDefinition q)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return LocalItemRules.All(assets).Where(r=>r.Location==0
            &&(!q.Client110Verified||!r.Attributes.Locked&&!LocalFixedExpirationPolicy.IsExpired(r,now)
                &&(r.Template.Kind!=LocalItemKind.Stackable
                    ||(LocalItemQuickSlots.OpenInventory(r,assets)||LocalSharedMaterialRules.IsShared(r))
                        &&LocalItemRules.OrdinaryUsable(r))));
    }
    private static ImmutableDictionary<uint,ulong> Held(LocalAssetsSnapshot assets,LocalQuestDefinition q)
        =>HandInRows(assets,q).GroupBy(r=>r.Template.TemplateId).ToImmutableDictionary(g=>g.Key,g=>g.Aggregate(0UL,(n,r)=>checked(n+r.Count)));
    private static ImmutableDictionary<uint,ulong> Requirements(ImmutableArray<LocalQuestItemRequirement> rows)=>rows.GroupBy(r=>r.Template).ToImmutableDictionary(g=>g.Key,g=>g.Aggregate(0UL,(n,r)=>checked(n+r.Count)));
    private static bool SupportedCinematic(LocalQuestDefinition q)=>(q.Subtype==-1||q.Client110Verified)&&q.Data.Length==1
        &&q.TownCinematicTarget is {} target&&q.Data[0]>0&&target.Movie==q.Data[0]&&q.DestinationDungeons.IsEmpty;
    internal static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        int count=q.Kind==LocalQuestKind.RaidPhaseClear?(q.Id==8746?2:1):q.Kind==LocalQuestKind.DuelTraining?3:q.Kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster?q.Data.Length/HuntStride(q):1;
        if(q.UnsupportedReason is not null || active.ObjectiveHash!=q.Hash || active.Remaining.IsDefault || active.Remaining.Length!=count
            || active.Remaining.Any(n=>n>511) || active.Receipts is null)throw new InvalidDataException("Saved quest objective shape differs from its frozen PVF definition");
        if(q.Kind==LocalQuestKind.RaidPhaseClear&&!q.Client110Verified&&(q.Id!=8746||active.RaidAcceptedAt is null||active.Remaining.Any(n=>n>2))
            ||q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id==8746&&(active.RaidAcceptedAt is null||active.Remaining.Any(n=>n>2)))
            throw new InvalidDataException("Saved Siroco quest lacks its acceptance time or phase counts");
        if(q.Kind==LocalQuestKind.DuelTraining){LocalQuestDuelTraining.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.ExpertTutorial&&active.Remaining[0]>1)
            throw new InvalidDataException("Saved profession tutorial count exceeds its single successful action");
        if(q.Kind==LocalQuestKind.UseItemAndMeetNpc){LocalCommunicatorRules.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.Question){LocalQuestQuestions.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.UiClick&&(!q.Client110Verified||q.Id==12196)){LocalWatcherQuestRules.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.Cinematic&&q.DungeonCinematicTarget is not null)
        {LocalQuestCinematic.ValidateActive(q,active);return;}
        if(q.Kind==LocalQuestKind.Cinematic&&(!SupportedCinematic(q)
            ||active.Remaining[0]>1||(active.Remaining[0]==0)!=active.Receipts.Contains($"cinematic:{q.Data[0]}")))
            throw new InvalidDataException("Saved cinematic progress has no matching movie callback fact");
    }
}

public sealed class LocalQuestsExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,ILocalProgressionCatalog progression,
    Func<uint,LocalItemTemplate?> items,ICommandExecutor inner,ILocalTownRoutes? towns=null,ILocalSkillCatalog? skills=null,bool delegatedCombat=false,Func<DateTimeOffset>? clock=null,LocalContentPhase contentPhase=LocalContentPhase.Cap110Full) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalPastQuestsCommand past)return await LocalPastQuestsExecutor.ExecuteAsync(past,context,store,quests,token,items);
        if(command is LocalQuestSkipByButtonCommand skipBtn)return await LocalPastQuestsExecutor.ExecuteSkipByButtonAsync(skipBtn,context,store,quests,token,items);
        if(command is LocalGmQuestChapterCommand chapter)return await LocalPastQuestsExecutor.ExecuteChapterAsync(chapter,context,store,quests,token,items);
        if(command is LocalImageCommunicationCommand imageComm)
        {
            var commAccount=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
            var commOld=context.Snapshot.Get<LocalAssetsSnapshot>();
            CommandEffect CommResult(LocalGameplayStatus s,string? reason=null,ushort err=1)=>new("LocalQuests",new LocalGameplayOutcome(s,commAccount,commOld,Reason:reason,Error:err));
            if(!LocalEntryRules.Owns(commAccount,context.SessionId))return CommResult(LocalGameplayStatus.LeaseLost);
            var commRun=context.Snapshot.Get<LocalDungeonState>();
            var commRecovery=context.Snapshot.Get<LocalTownRecovery>();
            if(commAccount.Selected is not {Gameplay.Initialized:true} commChar||!LocalAssetsRules.CanMove(commAccount,commRun,commRecovery))
                return CommResult(LocalGameplayStatus.Rejected,"Image communication requires a ready town");
            try
            {
                var candidate=commOld?.BelongsTo(commAccount)==true?commOld:null;
                var before=await store.ReadAssetsAsync(commAccount,candidate,token);
                token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,commAccount);
                if(before.Gold<imageComm.FeeGold)
                    return CommResult(LocalGameplayStatus.Rejected,"Not enough gold for image communication",err:2);
                string commKey=$"image-comm:{commAccount.OwnerGuid:N}:{commAccount.Epoch}:{commChar.Id}:{before.Revision+1}:{imageComm.Sequence}";
                var nextAssets=LocalAssetsRules.PlanChange(commAccount,before,[],[],new(Gold:-(long)imageComm.FeeGold),
                    new(commKey,JsonSerializer.Serialize(new {imageComm.FeeGold,imageComm.Sequence}),"paid"),commChar);
                var write=await store.PrepareGameplayChangeAsync(commAccount,before,commChar,nextAssets,token);
                try
                {
                    LocalPreparedGameplayProof.Validate(write,commAccount,before,commChar,nextAssets);
                    return new("LocalQuests",Prepared:new LocalGameplayPrepared(write,commAccount,before,commChar,nextAssets,
                        (committedAccount,committedAssets)=>new LocalGameplayOutcome(LocalGameplayStatus.Accepted,committedAccount,committedAssets,Apply:true)));
                }
                catch{write.Dispose();throw;}
            }
            catch(LocalEntryLeaseException){return CommResult(LocalGameplayStatus.LeaseLost);}
            catch(LocalEntryPersistenceException ex){return CommResult(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
            catch(InvalidDataException ex){return CommResult(LocalGameplayStatus.Rejected,ex.Message);}
        }
        if(command is not (LocalQuestAcceptCommand or LocalQuestAbandonCommand or LocalQuestTriggerCommand or LocalQuestCompleteCommand or LocalDailyQuestRefreshCommand))return await inner.ExecuteAsync(command,context,token);
        ushort id=command switch {LocalQuestAcceptCommand c=>c.Id,LocalQuestAbandonCommand c=>c.Id,LocalQuestTriggerCommand c=>c.Id,LocalQuestCompleteCommand c=>c.Id,_=>0};
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGameplayStatus status,string? reason=null,ushort error=7)=>new("LocalQuests",new LocalGameplayOutcome(status,account,old,QuestId:id,Reason:reason,Error:error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(command is LocalDailyQuestRefreshCommand refresh)
        {
            if(account.Selected is not {Gameplay.Initialized:true} dailyCharacter||!LocalAssetsRules.CanMove(account,run,recovery))
                return Result(LocalGameplayStatus.Unchanged);
            try
            {
                var profile=LocalDailyQuestRules.Refresh(dailyCharacter.Gameplay,quests,clock?.Invoke()??DateTimeOffset.UtcNow);
                var character=ReferenceEquals(profile,dailyCharacter.Gameplay)?dailyCharacter:dailyCharacter with {Gameplay=profile};
                var accountCleared=LocalAccountQuestRules.CollectClearedIds(account,quests);
                bool needsAccountSync=!accountCleared.IsEmpty&&LocalAccountQuestRules.NeedsSync(account,accountCleared);
                if(!accountCleared.IsEmpty)
                    character=LocalAccountQuestRules.ApplyToCharacter(character,accountCleared);
                if(quests.TolerateCrossVersionActive)
                {
                    character=LocalQuestsRules.RebindCrossVersionActive(character,quests);
                    character=LocalQuestsRules.SyncGrowthGuideActive(character,quests);
                }
                if(refresh.CheckRaid&&character.Gameplay.Quests.Active.ContainsKey(8746)&&quests.Get(8746) is {Kind:LocalQuestKind.RaidPhaseClear} raidQuest)
                    character=await LocalSirocoQuestRules.Refresh(store,account,character,raidQuest,token);
                if(ReferenceEquals(character,dailyCharacter)&&!needsAccountSync)return Result(LocalGameplayStatus.Unchanged);
                var candidate=old?.BelongsTo(account)==true?old:null;
                var assets=await store.ReadAssetsAsync(account,candidate,token);
                token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
                if(needsAccountSync&&store is ILocalAccountQuestStore accountQuests)
                {
                    var syncPlan=new LocalAccountQuestSyncPlan(accountCleared,character,assets);
                    LocalAccountQuestRules.ValidateSyncPlan(account,assets,syncPlan);
                    var sharedWrite=await accountQuests.PrepareAccountQuestSyncAsync(account,assets,syncPlan,token);
                    try
                    {
                        var planned=LocalBattlePassGameplayProgress.Normalize(sharedWrite,account,assets,character,assets);
                        var expected=LocalAccountQuestRules.ProposedSync(account,assets,character,sharedWrite.ProposedAssets,accountCleared);
                        if(!LocalAssetsRules.SameAccountFacts(expected,sharedWrite.ProposedAccount)
                            ||!LocalAssetsRules.MatchesMaterialization(assets,planned,sharedWrite.ProposedAssets))
                            throw new InvalidDataException("Account quest sync writer changed unrelated account or asset facts");
                        var success=new CommandEffect("LocalQuests",new LocalGameplayOutcome(LocalGameplayStatus.Initialized,
                            sharedWrite.ProposedAccount,sharedWrite.ProposedAssets,Apply:true));
                        return new("LocalQuests",Prepared:new LocalDungeonPreparedEffect(sharedWrite,success,Result(LocalGameplayStatus.PersistenceFailure)));
                    }
                    catch{sharedWrite.Dispose();throw;}
                }
                if(ReferenceEquals(character,dailyCharacter))return Result(LocalGameplayStatus.Unchanged);
                var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,token);
                try{return new("LocalQuests",Prepared:new LocalGameplayPrepared(write,account,assets,character,assets,
                    (next,committed)=>new LocalGameplayOutcome(LocalGameplayStatus.Initialized,next,committed,Apply:true)));}
                catch{write.Dispose();throw;}
            }
            catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
            catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
            catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
        }
        if(run is {Phase:not LocalDungeonPhase.Idle}&&!run.Current(account))
            return Result(LocalGameplayStatus.Rejected,"Quest interaction belongs to an expired dungeon owner");
        bool inDungeon=run is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        var channel=context.Snapshot.Get<LocalChannelState>();var definition=quests.Get(id);
        if(definition is {Client110Verified:true,FateIntroduction:true} && command is not LocalQuestAbandonCommand
            &&(!quests.Client110FateReady||inDungeon||channel is {Kind:not LocalChannelKind.Town}
                ||account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} visitor
                ||visitor.Level<definition.MinimumLevel||id==8885&&visitor.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8884)==0))
            return Result(LocalGameplayStatus.Rejected,"Activity introductions require a qualified character in a ready town");
        var arcade=context.Snapshot.Get<LocalArcadeState>();
        bool duelTraining=delegatedCombat&&LocalQuestDuelTraining.Supported(definition)
            &&(command is LocalQuestAcceptCommand
                ?LocalQuestDuelTraining.ReadyToAccept(account,channel,run,recovery)
                :LocalQuestDuelTraining.Ready(account,channel,run,recovery))
            &&(command is LocalQuestTriggerCommand||arcade is not {Closed:false}||arcade.BelongsTo(account)&&arcade.Finished);
        if(LocalQuestDuelTraining.IsKnown(id)&&!duelTraining)
            return Result(LocalGameplayStatus.Rejected,"Training quest requires a ready acceptance scene or its ranked training scene");
        bool duelDialogue=LocalQuestDuelDialogue.Supported(definition)
            &&LocalQuestDuelDialogue.Ready(account,channel,run,recovery,context.Snapshot.Get<LocalArcadeState>());
        // Acceptance can precede travel to the target NPC. Confirmation and
        // claim must occur in its actual duel area, including receipt replays.
        if(LocalQuestDuelDialogue.IsKnown(id)&&command is LocalQuestTriggerCommand or LocalQuestCompleteCommand
            &&(!duelDialogue||!LocalQuestDuelDialogue.AtNpc(definition!,channel!)))
            return Result(LocalGameplayStatus.Rejected,"Duel dialogue requires its NPC area in the ready ranked lobby");
        bool raidAccept=command is LocalQuestAcceptCommand&&definition?.Kind==LocalQuestKind.RaidPhaseClear
            &&LocalSirocoQuestRules.Admitted(context.Snapshot,account,run);
        bool specialLobby=LocalSpecialChannelRules.CanProjectAssets(account,channel)
            &&run is not {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}
            &&recovery?.Current(account)!=true;
        if(inDungeon&&!raidAccept)
        {
            bool client110LoadingAccept=command is LocalQuestAcceptCommand
                &&quests.TolerateCrossVersionActive
                &&run!.Phase==LocalDungeonPhase.Loading;
            if(command is not (LocalQuestAcceptCommand or LocalQuestTriggerCommand or LocalQuestCompleteCommand)
                ||(!client110LoadingAccept&&(run!.Phase!=LocalDungeonPhase.Ready||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))))
                ||run!.RunId==Guid.Empty||run.Definition is null||run.Death is not null
                ||account.Selected is not {Gameplay.Initialized:true} selected||selected.Gameplay.Progression.Hp==0
                ||recovery?.Current(account)==true)
                return Result(LocalGameplayStatus.Rejected,"Dungeon quest completion requires a living player in a current loaded room");
        }
        else if(!raidAccept&&!specialLobby&&!LocalAssetsRules.CanMove(account,run,recovery)&&!duelTraining&&!(duelDialogue&&command is not LocalQuestAbandonCommand))
            return Result(LocalGameplayStatus.Rejected,"Quest interactions require a ready town or a supported duel dialogue");
        try
        {
            var candidate=old?.BelongsTo(account)==true?old:null;
            var before=await store.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var q=quests.Get(id)??throw new InvalidDataException("Unknown quest");if(q.UnsupportedReason is {} issue)throw new InvalidDataException(issue);
            bool hidden = LocalSeonHiddenQuestRules.Supported(q);
            if (hidden && (inDungeon || specialLobby))
                throw new InvalidDataException("Hidden quest requires its supported native town scene");
            if(q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id==8746&&store is not ILocalSirocoQuestStore)throw new InvalidDataException("Siroco phase settlement store is unavailable");
            if(command is not LocalQuestAbandonCommand&&LocalExpertJobTutorialRules.Eligibility(account.Selected!,q) is {} tutorialIssue)
                throw new InvalidDataException(tutorialIssue);
            if(q.AccountStory&&command is not LocalQuestAbandonCommand)
            {
                bool sharedClaim=account.Adventure.StoryClaims.TryGetValue(id,out var story);
                // A pre-upgrade personal receipt can still take the existing
                // fully validated read-only replay path. It cannot create a
                // second reward or fabricate a permanent historical account fact.
                bool originalReplay=command is LocalQuestCompleteCommand&&(sharedClaim
                    ?story!.Character==account.Selected!.Id:before.Receipts.ContainsKey("quest:"+id));
                if(!originalReplay&&(sharedClaim||account.Characters.Any(c=>c.Id!=account.Selected!.Id&&c.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)))
                    throw new InvalidDataException("Account story is already completed by this account");
            }
            if(q.AccountShared&&command is not LocalQuestAbandonCommand)
            {
                bool sharedCleared=account.Adventure.AccountClearedQuests.Contains(id)
                    ||account.Characters.Any(c=>c.Id!=account.Selected!.Id&&c.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);
                bool originalReplay=command is LocalQuestCompleteCommand
                    &&before.Receipts.ContainsKey(LocalDailyQuestRules.CompletionKey(account.Selected!.Gameplay,q));
                if(!originalReplay&&sharedCleared)
                    throw new InvalidDataException("Account quest is already completed by this account");
            }
            if(q.HasUnsupportedEligibility&&command is not LocalQuestAbandonCommand)
                throw new InvalidDataException(LocalQuestsRules.UnsupportedEligibilityReason);
            if(command is not LocalQuestAbandonCommand&&LocalQuestCreatureRules.Eligibility(account.Selected!,q) is {} creatureIssue)
                throw new InvalidDataException(creatureIssue);
            // A top-level mainline or episode step may target the next maze or a town.
            // Accepting it does not confirm that objective in the current dungeon.
            bool mainlineAcceptance=command is LocalQuestAcceptCommand&&(q.Parent==0&&q.Grade is "epic" or "episode"||q.Client110Verified&&quests.TolerateCrossVersionActive);
            if(inDungeon&&!mainlineAcceptance&&!raidAccept)LocalQuestsRules.RequireDungeonObjective(q,run!,quests);
            var originalSelected=account.Selected!;
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            bool daily=LocalDailyQuestRules.Supported(q);
            var refreshed=LocalDailyQuestRules.Refresh(originalSelected.Gameplay,quests,now,daily);
            var selected=ReferenceEquals(refreshed,originalSelected.Gameplay)?originalSelected:originalSelected with {Gameplay=refreshed};
            var character=selected;var next=before;uint experience=0;LocalGameplayStatus status;
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            if(command is LocalQuestAcceptCommand request)
            {
                if (!LocalContentPhaseRules.IsQuestAllowed(contentPhase, q, progression.EffectiveMaxLevel))
                    return Result(LocalGameplayStatus.Rejected, $"当前服务器处于【{LocalContentPhaseRules.DisplayName(contentPhase)}】，该任务暂未开放。", 0);
                if (request.OpenHidden != hidden)
                    throw new InvalidDataException("Hidden quest requires its supported native town opening");
                if (hidden && !LocalSeonHiddenQuestRules.CanOpen(selected,q))
                    throw new InvalidDataException("Hidden quest opening is outside its source NPC area");
                if (hidden && LocalQuestsRules.AcceptanceIssue(selected,q,quests) is {} hiddenIssue)
                    throw new InvalidDataException(hiddenIssue);
                if(q.Kind==LocalQuestKind.RaidPhaseClear&&selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)
                    return Result(LocalGameplayStatus.Rejected,"Daily Siroco quest is already cleared",0);
                if(daily&&selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)
                    throw new InvalidDataException("Daily quest is already cleared");
                // ACK31 success registers the quest on the client. A cleared quest
                // can receive a stale accept callback during town initialization.
                if(selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0&&!selected.Gameplay.Quests.Active.ContainsKey(id))
                    return Result(LocalGameplayStatus.Rejected,"Quest is already cleared",0);
                if(inDungeon&&!mainlineAcceptance&&!raidAccept&&(q.DungeonCinematicTarget is null||q.Parent!=0)&&!(q.Kind==LocalQuestKind.QuestClear&&selected.Gameplay.Quests.Active.ContainsKey(id)))
                    LocalQuestsRules.RequireDungeonChildAcceptance(selected,before,q,quests,run!,account);
                character=LocalQuestsRules.Accept(selected,before,q,quests,towns,advanceTownRange:!inDungeon,acceptedAt:now);
                if(!ReferenceEquals(character,selected))next=LocalQuestAcceptanceItems.Plan(account,before,character,q,items);
                if(inDungeon&&!mainlineAcceptance&&!raidAccept&&q.DungeonCinematicTarget is null&&!ReferenceEquals(character,selected))character=LocalQuestsRules.ApplyClearedRoomToNewChild(account,character,before,q,quests,run!);
                status=LocalGameplayStatus.Accepted;
            }
            else if(command is LocalQuestAbandonCommand){character=LocalQuestsRules.Abandon(selected,id,quests);status=LocalGameplayStatus.Abandoned;}
            else if(command is LocalQuestTriggerCommand trigger)
            {
                if (hidden && !LocalSeonHiddenQuestRules.CanTalk(selected,q))
                    throw new InvalidDataException("Hidden quest dialogue is outside its destination NPC area");
                character=q.Kind==LocalQuestKind.DuelTraining
                    ?LocalQuestDuelTraining.Trigger(account,before,q,trigger,arcade,delegatedCombat)
                    :LocalQuestsRules.Trigger(selected,before,q,trigger.Trigger,trigger.Increment,quests,inDungeon?run:null,account,trigger.HasExplicitTrigger,towns);
                if(q.DungeonCinematicTarget is not null&&!ReferenceEquals(character,selected))
                    next=LocalQuestCinematic.Record(account,before,character,q,run!);
                status=LocalGameplayStatus.Progressed;
            }
            else
            {
                var complete=(LocalQuestCompleteCommand)command;
                if(q.DungeonCinematicTarget is not null)
                    LocalQuestCinematic.RequireCompleted(selected,before,q,inDungeon?run:null,account,
                        claimed:selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);
                bool previousCommunicatorClaim=q.Kind==LocalQuestKind.UseItemAndMeetNpc&&LocalCommunicatorRules.HasPreviousClaim(selected,before,q);
                if(q.Kind==LocalQuestKind.UseItemAndMeetNpc&&!previousCommunicatorClaim)
                    LocalCommunicatorRules.RequireUsed(selected,before,q,selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);
                if(complete.Multiplier!=1||complete.Tail!=ushort.MaxValue
                    ||complete.Selection!=ushort.MaxValue&&q.SelectionRewardRows.IsEmpty)
                    throw new InvalidDataException("Selection or multiplied quest rewards are unsupported");
                string key=LocalDailyQuestRules.CompletionKey(selected.Gameplay,q);string input=JsonSerializer.Serialize(complete);
                long receiptDay=daily?selected.Gameplay.Quests.DailyDay:0;
                if(!before.Receipts.TryGetValue(key,out var prior)&&LocalDailyQuestRules.CanReplayUndatedClaim(selected.Gameplay.Quests,q))
                {
                    key="quest:"+id;
                    receiptDay=0;
                    before.Receipts.TryGetValue(key,out prior);
                }
                if(prior is not null)
                {
                    if(prior.Key!=key||prior.Revision<=0||prior.Revision>before.Revision||prior.Input!=input
                        ||selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0)throw new InvalidDataException("Quest completion receipt does not match this request and durable state");
                    LocalQuestCompletionReceipt frozen;
                    try{frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(prior.Result)??throw new InvalidDataException("Quest receipt result is missing");}
                    catch(JsonException ex){throw new InvalidDataException("Quest receipt result is invalid",ex);}
                    if(frozen.QuestId!=id||frozen.ObjectiveHash!=q.Hash&&!previousCommunicatorClaim||frozen.Rewards.IsDefault
                        ||frozen.DailyDay!=receiptDay
                        ||inDungeon&&frozen.DungeonRunId!=Guid.Empty&&frozen.DungeonRunId!=run!.RunId)
                        throw new InvalidDataException("Quest receipt result differs from its frozen objective or dungeon run");
                    LocalExpertJobRules.ValidateCompletion(selected,q,frozen);
                    LocalQuestQuestions.ValidateCompletion(selected,q,frozen);
                    if(frozen.TerminalQuestId!=0)
                    {
                        if(q.Kind!=LocalQuestKind.QuestClear||q.Subtype!=2||q.Children.IsEmpty||q.Children[^1]!=frozen.TerminalQuestId
                            ||quests.Get(frozen.TerminalQuestId) is not {} terminalDefinition||terminalDefinition.Parent!=q.Id
                            ||!before.Receipts.TryGetValue(LocalDailyQuestRules.CompletionKey(selected.Gameplay,terminalDefinition),out var terminalReceipt)
                            ||terminalReceipt.Revision!=prior.Revision)
                            throw new InvalidDataException("Joint parent completion has no matching terminal receipt");
                        var terminalResult=LocalQuestsRules.ChildCompletion(selected,before,terminalDefinition);
                        if(terminalResult is null||terminalResult.ParentQuestId!=id||terminalResult.DungeonRunId!=frozen.DungeonRunId)
                            throw new InvalidDataException("Joint parent completion differs from its terminal claim");
                    }
                    return new("LocalQuests",new LocalGameplayOutcome(LocalGameplayStatus.Completed,account,before,QuestId:id,ExperienceAward:frozen.ExperienceAward,Apply:true)
                        {QuestReplay=replay.Forget(id)});
                }
                LocalQuestDefinition? terminal=null;Guid completionRun=inDungeon?run!.RunId:Guid.Empty;
                if(inDungeon&&q.Kind==LocalQuestKind.QuestClear)terminal=LocalQuestsRules.RequireCompletedDungeonTerminal(selected,before,q,quests,run!,account);
                else if(inDungeon)LocalQuestsRules.RequireCompletedDungeonObjective(selected,before,q,quests,run,account);
                else if(q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id==8746)
                {
                    character=await LocalSirocoQuestRules.Refresh(store,account,character,q,token);
                    if(LocalQuestsRules.Remaining(character,before,q,quests)!=0)throw new InvalidDataException("Siroco raid phases are not complete");
                }
                else if(q.Kind==LocalQuestKind.UseItemAndMeetNpc)LocalCommunicatorRules.RequireCompleted(selected,before,q,towns);
                else if(q.Kind==LocalQuestKind.ExpertTutorial)LocalExpertJobTutorialRules.RequireCompleted(selected,before,q);
                else if(q.Kind==LocalQuestKind.Question)
                {
                    if(LocalQuestsRules.AcceptanceIssue(selected,q,quests) is {} questionIssue)throw new InvalidDataException(questionIssue);
                    LocalQuestQuestions.RequireScene(selected,q,towns);
                    LocalQuestQuestions.RequireAnswered(selected,q);
                }
                else if(LocalQuestTownHandInParent.Supported(q,quests))
                    terminal=LocalQuestTownHandInParent.RequireCompleted(selected,before,q,quests);
                else if(LocalQuestsRules.IsOrderedDungeonParent(q,quests))
                    (terminal,completionRun)=LocalQuestsRules.RequireCompletedTownTerminal(selected,before,q,quests,account);
                else if(q.Parent!=0&&quests.Get(q.Parent) is {} orderedParent&&LocalQuestsRules.IsOrderedDungeonParent(orderedParent,quests)
                    &&orderedParent.Children[^1]==q.Id)
                    (_,completionRun)=LocalQuestsRules.RequireCompletedTownTerminal(selected,before,orderedParent,quests,account);
                else if(LocalQuestsRules.IsOrderedPassiveFirstChild(q,quests)||LocalQuestsRules.IsStandalonePassiveObjective(q))
                {
                    if(LocalQuestsRules.Remaining(selected,before,q,quests)!=0)throw new InvalidDataException("Quest objective is not complete");
                    completionRun=LocalQuestsRules.RequireCompletedTownPassive(selected,before,q,quests,account);
                }
                else if(q.Id==3275&&!q.Client110Verified)
                    completionRun=LocalQuestsRules.RequireCompletedNoire(selected,before,q,quests,account);
                else if(q.Id is 12301 or 6413 or 6422 or 3213&&!q.Client110Verified)
                    completionRun=LocalQuestsRules.RequireCompletedScriptTerminal(selected,before,q,quests,account);
                else
                {
                    if(q.Kind==LocalQuestKind.QuestClear)
                        character=LocalQuestsRules.AutoCompleteSatisfiedTownChildren(character,before,q,quests);
                    // Slot-expansion collection quests (649/650/2636) charge gold as part of
                    // the hand-in; the item rows are validated by Remaining below.
                    if(q.GoldRequirement>0&&before.Gold<q.GoldRequirement)
                        throw new InvalidDataException("Quest gold requirement is not met");
                    if(!character.Gameplay.Quests.Active.TryGetValue(q.Id,out var activeForClaim))
                        throw new InvalidDataException("Quest is not active");
                    LocalQuestsRules.ValidateActive(q,activeForClaim);
                    bool clientAutonomousClaim=q.Client110Verified&&(q.Kind==LocalQuestKind.ClientAction
                        &&!LocalQuestsRules.ReadsGrowthGuideProgress(q)&&!LocalGrowthGuideEquipmentRules.Supports(q)
                        ||q.Kind==LocalQuestKind.RaidPhaseClear&&q.Id!=8746
                        ||q.Kind==LocalQuestKind.UiClick&&q.Id!=12196);
                    if(!clientAutonomousClaim)
                    {
                        uint pending=LocalQuestsRules.Remaining(character,before,q,quests);
                        if(q.Kind==LocalQuestKind.QuestClear)pending=(uint)q.Children.Count(child=>character.Gameplay.Quests.Cleared.GetValueOrDefault(child)==0);
                        if(pending!=0)throw new InvalidDataException("Quest objective is not complete");
                    }
                }
                var claims=new List<(LocalQuestDefinition Quest,ImmutableArray<LocalAssetGrant> Grants,
                    ImmutableArray<LocalSpecialAsset> Pets,uint Award,uint Gold,LocalAdventureExperienceCredit? Credit)>();
                ImmutableArray<LocalQuestDefinition> objectives=terminal is null?[q]:[terminal,q];
                foreach(var claimed in objectives)
                {
                    if((claimed.AdvancementChain!=0||claimed.AwakeningAward is not null||claimed.ExpertJobAward!=0)
                        &&LocalQuestsRules.AcceptanceIssue(character,claimed,quests) is {} advancementIssue)
                        throw new InvalidDataException(advancementIssue);
                    var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
                    var pets=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
                    foreach(var reward in LocalQuestsRules.Rewards(character,claimed,claimed.Id==complete.Id?complete.Selection:ushort.MaxValue))
                    {
                        if(claimed.Client110Verified&&quests.FindPetReward(claimed.Id,reward.Template) is {} pet)
                        {
                            if(pet.Template.Kind!=LocalSpecialItemKind.Pet||pet.Template.TemplateId!=reward.Template
                                ||reward.Count>255-pets.Count)
                                throw new InvalidDataException(LocalQuestsRules.UnsupportedRewardReason);
                            for(uint i=0;i<reward.Count;i++)
                                pets.Add(LocalGiftSpecialRewards.Create(pet,0,now));
                            continue;
                        }
                        var template=items(reward.Template);
                        if(template is null)
                        {
                            // 110CN PVF 部分历史支线/引导任务残留已从物品索引移除或不可入背包的旧奖励 ID（如 490011648 公会硬币等）：
                            // 跳过该失效条目，确保其余有效奖励正常发放且不阻断交任务。
                            if(claimed.Client110Verified)continue;
                            throw new InvalidDataException(LocalQuestsRules.UnsupportedRewardReason);
                        }
                        byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes("quest:"+claimed.Id+":"+claimed.Hash+":"+reward.Template));
                        uint quality=template.Kind==LocalItemKind.Stackable?0:1+(BitConverter.ToUInt32(hash)%999_999_997);
                        grants.Add(LocalGiftBoxRules.Grant(template,reward.Count,now,quality) with {Detail=[]});
                    }
                    var beforeQuest=character.Gameplay;
                    ulong previous=character.Gameplay.Progression.Experience;byte level=character.Level;
                    uint requestedGold=quests.GoldReward(claimed,level);
                    character=LocalQuestsRules.MarkCompleted(character,claimed);
                    if(claimed.TpAward!=0)character=character with {Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,
                        character.Gameplay.Progression with {Tp=checked((ushort)(character.Gameplay.Progression.Tp+claimed.TpAward))})};
                    uint requestedExperience=quests.ExperienceReward(claimed,level);
                    if(claimed.PercentExperienceAward>0&&level<progression.EffectiveMaxLevel)
                    {
                        // 110CN DNF.exe 0x145cc017c..0x145cc01b3 computes percent EXP from the current level span
                        // (exptable[level] - exptable[level - 1]), not cumulative lifetime experience.
                        long nextThreshold=Math.Max(0L,progression.ThresholdForNext(level));
                        long previousThreshold=level>1?Math.Max(0L,progression.ThresholdForNext((byte)(level-1))):0L;
                        ulong levelSpan=(ulong)Math.Max(0L,nextThreshold-previousThreshold);
                        uint percentAward=(uint)Math.Min(uint.MaxValue,levelSpan*claimed.PercentExperienceAward/100UL);
                        requestedExperience=Math.Max(requestedExperience,percentAward);
                    }
                    var growth=LocalProgressionRules.AddExperience(character.Job,level,character.Stats,character.Gameplay.Progression,
                        requestedExperience,progression);
                    character=character with {Level=growth.Level,Stats=growth.Stats,Gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,growth.Progression)};
                    if(claimed.AwakeningAward is not null||!claimed.SkillEffects.IsEmpty||!claimed.CascadeClear.IsEmpty
                        ||character.Level!=level&&(character.Gameplay.Progression.GrowType&15)!=0&&skills is not null)
                    {
                        if(skills is null)throw new InvalidDataException("Advancement skill catalog is not prepared");
                        character=character with
                        {
                            Stats=progression.Growth(character.Job,character.Level,character.Gameplay.Progression.GrowType,character.Stats),
                            Gameplay=LocalSkillsRules.Advance(character.Job,character.Level,character.Gameplay,character.Gameplay.Progression.GrowType,skills)
                        };
                        character=character with {Gameplay=LocalSkillsRules.ApplyQuestEffects(character.Job,character.Level,
                            beforeQuest,character.Gameplay,claimed.SkillEffects,skills,
                            !LocalSkillBuilds.IsDuel(channel)&&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,DateTimeOffset.UtcNow)>0)};
                    }
                    ImmutableArray<LocalSpecialAsset> pendingPets=default;
                    if(pets.Count!=0)
                    {
                        int previousCount=character.Gameplay.SpecialAssets.Items.Length;
                        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,pets.ToImmutable());
                        pendingPets=profile.SpecialAssets.Items.Skip(previousCount).ToImmutableArray();
                        character=character with {Gameplay=profile};
                    }
                    claims.Add((claimed,grants.ToImmutable(),pendingPets,checked((uint)(character.Gameplay.Progression.Experience-previous)),requestedGold,LocalAdventureExperienceCredit.For(account,level,requestedExperience)));
                }
                // A joint claim can grant two full UInt32 awards. Preserve both
                // durable additions; only the parent ACK's combined display is U32.
                experience=(uint)Math.Min(uint.MaxValue,character.Gameplay.Progression.Experience-selected.Gameplay.Progression.Experience);
                foreach(var claim in claims)
                {
                    // Use the final reward level and the preceding joint claim's balance.
                    // Overflow is discarded only for quest gold; other asset limits still reject atomically.
                    uint gold=LocalQuestsRules.GoldReward(character,next,claim.Gold);
                    string result=JsonSerializer.Serialize(new LocalQuestCompletionReceipt(claim.Quest.Id,claim.Quest.Hash,
                        claim.Quest.Id==id?experience:claim.Award,character.Level,character.Gameplay.Progression.Sp,character.Gameplay.Progression.GrowType,claim.Grants)
                        {AdventureCredit=claim.Credit,ExpertJob=claim.Quest.ExpertJobAward==0?null:character.Gameplay.ExpertJob,QuestionAnswer=claim.Quest.Kind==LocalQuestKind.Question?LocalQuestQuestions.RequireAnswered(selected,claim.Quest):null,
                            DungeonRunId=completionRun,ParentQuestId=claim.Quest.Id!=id?id:(ushort)0,
                            TerminalQuestId=claim.Quest.Id==id?terminal?.Id??0:(ushort)0,GoldAward=gold,DiscardedGoldAward=claim.Gold-gold,
                            DailyDay=LocalDailyQuestRules.Supported(claim.Quest)?character.Gameplay.Quests.DailyDay:0});
                    next=LocalAssetsRules.PlanChange(account,next,LocalQuestsRules.Materials(next,claim.Quest),claim.Grants,
                        new(Gold:(long)gold-(long)claim.Quest.GoldRequirement),
                        new(LocalDailyQuestRules.CompletionKey(character.Gameplay,claim.Quest),
                            claim.Quest.Id==id?input:JsonSerializer.Serialize(new LocalQuestCompleteCommand(claim.Quest.Id)),result)
                            {SpecialGrants=claim.Pets},character);
                }
                status=LocalGameplayStatus.Completed;
                if(terminal is not null)replay=replay.Forget(terminal.Id);
            }
            uint remaining=status is LocalGameplayStatus.Completed or LocalGameplayStatus.Abandoned
                ?0:LocalQuestsRules.Remaining(character,next,q,quests,inDungeon);
            if(ReferenceEquals(character,originalSelected))
            {
                // This client's already-active op31 replay consumes one ACK,
                // then no further replies. Full projections re-trigger its
                // accept callback and sound indefinitely. Validate first.
                LocalQuestReply reply;
                if(command is LocalQuestTriggerCommand confirmation)
                {
                    // Rules and the durable owner fence ran above on every
                    // callback. Equal confirmations require no task projection;
                    // replying again can itself re-trigger the native callback.
                    (replay,reply)=replay.Confirm(account,before,q,confirmation.Trigger,remaining,inDungeon?run:null);
                }
                else
                {
                    reply=status==LocalGameplayStatus.Accepted
                        ? replay.SuppressedIds.Contains(id)?LocalQuestReply.Suppressed:LocalQuestReply.AckOnly
                        : LocalQuestReply.FullProjection;
                    if(status==LocalGameplayStatus.Accepted)replay=replay with {SuppressedIds=replay.SuppressedIds.Add(id)};
                }
                return new("LocalQuests",new LocalGameplayOutcome(status,account,before,QuestId:id,Remaining:remaining,Apply:true)
                    {QuestReplay=replay,QuestReply=reply});
            }
            if(status is LocalGameplayStatus.Accepted or LocalGameplayStatus.Abandoned or LocalGameplayStatus.Completed)
                replay=replay.Forget(id);
            if(q.AccountStory&&status==LocalGameplayStatus.Completed)
            {
                if(store is not ILocalAccountStoryStore stories)throw new InvalidDataException("Account story storage is unavailable");
                var plan=new LocalAccountStoryPlan(q,character,next);LocalAccountStoryRules.ValidatePlan(account,before,plan);
                var sharedWrite=await stories.PrepareAccountStoryAsync(account,before,plan,token);
                try
                {
                    var planned=LocalBattlePassGameplayProgress.Normalize(sharedWrite,account,before,character,next);
                    var expected=LocalAccountStoryRules.Proposed(account,before,character,sharedWrite.ProposedAssets,q);
                    if(!LocalAssetsRules.SameAccountFacts(expected,sharedWrite.ProposedAccount)
                        ||!LocalAssetsRules.MatchesMaterialization(before,planned,sharedWrite.ProposedAssets))
                        throw new InvalidDataException("Account story writer changed unrelated account or reward facts");
                    var success=new CommandEffect("LocalQuests",new LocalGameplayOutcome(status,sharedWrite.ProposedAccount,sharedWrite.ProposedAssets,
                        QuestId:id,Remaining:0,ExperienceAward:experience,Apply:true){QuestReplay=replay,QuestReply=LocalQuestReply.FullProjection});
                    return new("LocalQuests",Prepared:new LocalDungeonPreparedEffect(sharedWrite,success,Result(LocalGameplayStatus.PersistenceFailure)));
                }
                catch{sharedWrite.Dispose();throw;}
            }
            LocalContractGrantProof? questContractGrant=null;
            if(status==LocalGameplayStatus.Completed)
                (next,questContractGrant)=LocalContractActivation.ActivateNewInventoryContracts(before,next,clock?.Invoke()??DateTimeOffset.UtcNow);
            if(q.AccountShared&&status==LocalGameplayStatus.Completed&&store is ILocalAccountQuestStore accountQuestStore)
            {
                var plan=new LocalAccountQuestCompletionPlan(q,character,next,questContractGrant);
                LocalAccountQuestRules.ValidateCompletionPlan(account,before,plan);
                var sharedWrite=await accountQuestStore.PrepareAccountQuestCompletionAsync(account,before,plan,token);
                try
                {
                    var planned=LocalBattlePassGameplayProgress.Normalize(sharedWrite,account,before,character,next);
                    var expected=LocalAccountQuestRules.ProposedCompletion(account,before,character,sharedWrite.ProposedAssets,q);
                    if(!LocalAssetsRules.SameAccountFacts(expected,sharedWrite.ProposedAccount)
                        ||!LocalAssetsRules.MatchesMaterialization(before,planned,sharedWrite.ProposedAssets))
                        throw new InvalidDataException("Account quest writer changed unrelated account or reward facts");
                    var success=new CommandEffect("LocalQuests",new LocalGameplayOutcome(status,sharedWrite.ProposedAccount,sharedWrite.ProposedAssets,
                        QuestId:id,Remaining:0,ExperienceAward:experience,Apply:true)
                    {
                        QuestReplay=replay,
                        QuestReply=LocalQuestReply.FullProjection,
                        PremiumChanged=sharedWrite.ProposedAccount.Premium!=account.Premium
                    });
                    return new("LocalQuests",Prepared:new LocalDungeonPreparedEffect(sharedWrite,success,Result(LocalGameplayStatus.PersistenceFailure)));
                }
                catch{sharedWrite.Dispose();throw;}
            }
            // Q8717 opens its [clear] illustration when the NPC objective reaches zero.
            // ACK33 updates that objective in place while the client handles the dialogue.
            bool illustratedHandIn = remaining == 0 && q is
                { Client110Verified: true, Id: 8717, Kind: LocalQuestKind.MeetNpc, Data: [2] };
            var questReply = command is LocalQuestTriggerCommand && (q.Kind == LocalQuestKind.ReachRange || illustratedHandIn)
                ? LocalQuestReply.AckOnly : LocalQuestReply.FullProjection;
            var write=questContractGrant is not null
                ?await store.PrepareContractGrantAsync(account,before,character,next,questContractGrant,token)
                :await store.PrepareGameplayChangeAsync(account,before,character,next,token);
            try{return new("LocalQuests",Prepared:new LocalGameplayPrepared(write,account,before,character,next,
                (a,b)=>new LocalGameplayOutcome(status,a,b,QuestId:id,Remaining:remaining,ExperienceAward:experience,Apply:true)
                {QuestReplay=command is LocalQuestTriggerCommand changed
                    ?replay.Confirm(a,b,q,changed.Trigger,remaining,inDungeon?run:null).Replay:replay,
                    QuestReply=questReply,
                    PremiumChanged=a.Premium!=account.Premium}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        // Native ACK34 error4 selects dstr791: insufficient inventory space for rewards.
        // Keep other validation failures distinct; error codes are opcode-specific.
        catch(InvalidDataException ex) when(command is LocalQuestCompleteCommand
            &&ex.Message is LocalAssetMutations.DestinationFullReason or LocalSpecialAssetsRules.DestinationFullReason)
        {return Result(LocalGameplayStatus.Rejected,ex.Message,4);}
        catch(InvalidDataException ex) when(command is LocalQuestCompleteCommand && ex.Message==LocalQuestsRules.UnsupportedRewardReason)
        {return Result(LocalGameplayStatus.Rejected,ex.Message,LocalQuestsRules.UnsupportedRewardError);}
        catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGameplayStatus.Rejected,"Quest value exceeds native limits");}
    }
}
