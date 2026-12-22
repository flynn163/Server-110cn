using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalPotionRecovery(bool Percent,decimal Amount,uint DurationMilliseconds)
{
    // Native built-in item8 multiplies signed maximum HP/MP by single-precision 0.3.
    // Ordinary PVF recovery keeps its existing decimal resource calculation.
    public bool NativeFloatPercent {get;init;}
    public bool NativeWideMaximum {get;init;}
    // Built-in1085/6500/6501 first multiply maximum by the integer percent,
    // then multiply by the native float0.01; this has different rounding from item8.
    public bool NativeMultiplyThenScale {get;init;}
}
// Raw PVF values executed by the delegated native client, never permanent Stats.
public sealed record LocalPotionNativeSelfStats(int JumpPower,int AttackSpeed,int MoveSpeed,uint DurationMilliseconds);
// Native0522C1D0 values. Only the nine single-status self-cure branches
// verified against ordinary waste0 resources are admitted here.
public enum LocalPotionNativeAbnormalStatus : byte
{Freeze=1,Poison=2,Stun=3,Blind=5,Stone=7,Sleep=8,Burn=9,Bleeding=11,Confuse=15}
public sealed record LocalPotionSpecificStatusRecovery(LocalPotionNativeAbnormalStatus Status,uint MaximumLevel);
// The two native level values coincide for the prepared fixed-level dolls.
// Keep the four stored properties compatible with existing summon receipts.
public sealed record LocalPotionNativeApcSummon(uint ActorCode,byte Level,uint DurationMilliseconds,int NativeFlag)
{
    public const uint EventNo28=8008, SharedCooldownGroup=100, ActiveMilliseconds=900000;
    public static bool IsCraftedDoll(uint id)=>id is >=2600029 and <=2600053 or >=2600258 and <=2600265
        or >=2600578 and <=2600582 or 10015717 or 10015719 or 10015720 or 10015721;

    public bool Supported=>ActorCode is >0 and <=int.MaxValue&&Level is >=1 and <=100
        &&DurationMilliseconds==ActiveMilliseconds&&NativeFlag==1;

    public bool SupportsItem(uint template)=>Supported&&(template==EventNo28
        ? ActorCode==5409&&Level==60
        : IsCraftedDoll(template));
}
// These names identify verified PVF properties, not protocol enum values or
// server stat units. The native effect63 keeps the raw signed amount itself.
public enum LocalPotionNativeStat : byte
{AllActiveStatusResistance=1,PhysicalAttack,MagicalAttack,HpMaximum,MpMaximum,MoveSpeed,CastSpeed,AttackSpeed,
    PhysicalDefense,MagicalDefense,PhysicalCriticalHit,MagicalCriticalHit}
public readonly record struct LocalPotionNativeStatChange(LocalPotionNativeStat Stat,int Amount,bool Percent=false);
public sealed record LocalPotionNativeSelfStatChanges(uint DurationMilliseconds,ImmutableArray<LocalPotionNativeStatChange> Changes)
{
    // Catalog preparation can encounter an identical resource through several
    // acquisition paths. Array storage identity must not make it look changed.
    public bool Equals(LocalPotionNativeSelfStatChanges? other)=>other is not null
        &&DurationMilliseconds==other.DurationMilliseconds&&Changes.AsSpan().SequenceEqual(other.Changes.AsSpan());
    public override int GetHashCode()
    {
        var hash=new HashCode();hash.Add(DurationMilliseconds);
        if(!Changes.IsDefault)foreach(var change in Changes)hash.Add(change);
        return hash.ToHashCode();
    }
}
public sealed record LocalPotionDefinition(uint TemplateId,string ResourceHash,byte MinimumLevel,byte MaximumLevel,
    ushort UsableJobs,LocalPotionRecovery? Hp,LocalPotionRecovery? Mp,uint CooldownMilliseconds,uint? CooldownGroup)
{
    public LocalItemTemplate? AcquisitionTemplate {get;init;}
    // The matching client's ordinary use callback owns transient abnormal states
    // in local delegated combat. This is a qualified native effect, not a saved
    // server status list or a promise that every abnormal state can be removed.
    public uint? NativeAnyStatusRecoveryLevel {get;init;}
    public LocalPotionSpecificStatusRecovery? NativeSelfStatusRecovery {get;init;}
    // Transient self attributes and their native timer remain client-owned in
    // delegated combat. Never convert these raw values into saved base Stats.
    public LocalPotionNativeSelfStatChanges? NativeSelfStatChanges {get;init;}
    public LocalPotionNativeApcSummon? NativeApcSummon {get;init;}
    public bool NativeDelilahSummon {get;init;}
    public LocalAlchemistPotionEffect? AlchemistEffect {get;init;}
    public ImmutableHashSet<uint> Dungeons { get; init; }=ImmutableHashSet<uint>.Empty;
    public ImmutableHashSet<uint> ExcludedDungeons { get; init; }=ImmutableHashSet<uint>.Empty;
    public byte? WeeklyDeletionDay { get; init; }
    public LocalPotionNativeSelfStats? NativeSelfStats { get; init; }
    public int WatcherGaugeAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int ArbitratorGaugeAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool StormWrathWeeklyReset {get;init;}
    public byte PrionEntries {get;init;}
    public byte WisdomEntries {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110ClientEffect {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110QuickSlotRoar {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110TownOnly {get;init;}
    // Waste-5 element flasks. The client applies the weapon element after ACK44.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110DungeonOnly {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool NativeOwlSummon {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreserveStack {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepCooldownOnRevival {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepCooldownOnDungeonReturn {get;init;}
}
/// <summary>会话级地下城猫头鹰召唤状态：独立 IModuleState，绑定当前角色、RunId 与房间坐标，不污染 LocalDungeonState/检查点。</summary>
public sealed record LocalDungeonOwlSummonState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,byte X,byte Y,uint MapId,long UsedAt) : IModuleState
{
    public bool Matches(LocalAccountSnapshot account,LocalDungeonState? run,LocalDungeonRoom room)
        =>account.Selected is {} character
            &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&CharacterId==character.Id
            &&run is not null&&RunId==run.RunId&&RunId!=Guid.Empty
            &&X==room.X&&Y==room.Y&&MapId==room.MapId;
}
public static class LocalDungeonOwlSummons
{
    public const uint UnlimitedOwlItem=51,UnlimitedOwlAltItem=2660234,CooldownGroup=70,DefaultCooldownMilliseconds=3000;
    public static bool IsUnlimitedOwlItem(uint templateId)=>templateId is UnlimitedOwlItem or UnlimitedOwlAltItem;

    internal static void Validate(LocalPotionDefinition definition)
    {
        if(!definition.NativeOwlSummon)return;
        if(definition.CooldownGroup!=CooldownGroup||definition.CooldownMilliseconds>int.MaxValue
            ||definition.Hp is not null||definition.Mp is not null
            ||definition.NativeApcSummon is not null||definition.NativeDelilahSummon
            ||definition.AlchemistEffect is not null||definition.NativeSelfStats is not null
            ||definition.NativeSelfStatChanges is not null
            ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
            ||definition.WatcherGaugeAward!=0||definition.PrionEntries!=0||definition.WisdomEntries!=0
            ||!definition.Dungeons.IsEmpty
            ||IsUnlimitedOwlItem(definition.TemplateId)&&!definition.PreserveStack)
            throw new InvalidDataException("Owl potion requires its complete native cooldown-group-70 resource");
    }

    // The 110CN result screen retains a loaded room until C72. Only bag <-> personal
    // cargo C19 may use an existing owl there. C44, sorting and gold transfers stay closed.
    internal static bool IsResultCargoMove(LocalAccountSnapshot account,LocalDungeonState run,
        LocalDungeonSettlementState? settlement,LocalAssetMove? move)
        =>move is {Client110WearMove:true}
            && (move.SourceList==0 && move.DestinationList is 2 or LocalItemRules.ExtendedPersonalCargoLocation
                || move.DestinationList==0 && move.SourceList is 2 or LocalItemRules.ExtendedPersonalCargoLocation)
            && run.DungeonCleared && settlement is {ResultSent:true,ExitOption:null} && settlement.Current(account,run);

    internal static LocalDungeonRoom? EligibleRoom(LocalAccountSnapshot account,LocalDungeonState? run,
        LocalTownRecovery? recovery,LocalDungeonSettlementState? settlement,LocalAssetMove? move=null)
    {
        if(account.Selected is not {Gameplay.Initialized:true} character
            ||!LocalEntryRules.Owns(account,account.OwnerGuid)
            ||character.Gameplay.Progression.Hp==0
            ||recovery?.Current(account)==true
            ||run is null||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
            ||run.RunId==Guid.Empty||run.InCinematicLayer||run.Death is not null
            ||(run.DungeonCleared||settlement?.Current(account,run)==true)&&!IsResultCargoMove(account,run,settlement,move)
            ||run.Definition is not {} definition||string.IsNullOrWhiteSpace(definition.ResourceHash)
            ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y)))
            return null;
        return LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X&&r.Y==room.Y)==room
            ?room:null;
    }

    internal static LocalDungeonOwlSummonState Authorize(LocalAccountSnapshot account,LocalDungeonState run,
        LocalTownRecovery? recovery,LocalDungeonSettlementState? settlement,long now)
    {
        var room=EligibleRoom(account,run,recovery,settlement)
            ??throw new InvalidDataException("Owl requires a living loaded dungeon room");
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,room.X,room.Y,room.MapId,now);
    }

    internal static bool IsClient110Session(SessionSnapshot snapshot,LocalDungeonState run)
        =>run.Client110SpecialLobbyEntry
            ||snapshot.Get<LocalChannelState>() is {RelaxedClient110Admission:true}
            ||snapshot.Get<LocalChannelState>() is {SpecialChannelId:>0} ch&&LocalSpecialChannelRules.IsClient110(ch.SpecialChannelId);

    internal static bool HasValidUnlimitedOwl(LocalAssetsSnapshot? assets,long nowUnixSeconds)
    {
        if(assets is null)return false;
        foreach(var row in assets.Items)
        {
            if(row.Location is not (0 or 2 or LocalItemRules.ExtendedPersonalCargoLocation))continue;
            if(!IsUnlimitedOwlItem(row.Template.TemplateId)||row.Count==0)continue;
            if(row.Location==0&&!LocalItemQuickSlots.OpenInventory(row,assets))continue;
            if(LocalFixedExpirationPolicy.IsExpired(row,nowUnixSeconds))continue;
            return true;
        }
        return false;
    }

    internal static LocalDungeonRoom? AuthorizedRoom(SessionSnapshot snapshot,LocalAccountSnapshot account,
        LocalDungeonState? run,LocalAssetsSnapshot? assets,long nowUnixSeconds,LocalAssetMove? move=null)
        =>CheckRoom(snapshot,account,run,assets,nowUnixSeconds,move,allowPendingRead:false);

    internal static LocalDungeonRoom? PreAuthorizedRoom(SessionSnapshot snapshot,LocalAccountSnapshot account,
        LocalDungeonState? run,LocalAssetsSnapshot? cachedAssets,long nowUnixSeconds,LocalAssetMove? move=null)
        =>CheckRoom(snapshot,account,run,cachedAssets,nowUnixSeconds,move,allowPendingRead:true);

    private static LocalDungeonRoom? CheckRoom(SessionSnapshot snapshot,LocalAccountSnapshot account,
        LocalDungeonState? run,LocalAssetsSnapshot? assets,long nowUnixSeconds,LocalAssetMove? move,bool allowPendingRead)
    {
        var room=EligibleRoom(account,run,snapshot.Get<LocalTownRecovery>(),snapshot.Get<LocalDungeonSettlementState>(),move);
        if(room is null)return null;
        if(run!.SharedPartyGeneration!=Guid.Empty&&!run.CurrentSharedRoom(account,snapshot))
            return null;
        if(snapshot.Get<LocalDungeonOwlSummonState>() is {} summon&&summon.Matches(account,run,room))
            return room;
        if((IsClient110Session(snapshot,run)||run.DungeonCleared&&move?.Client110WearMove==true)
            &&(allowPendingRead&&assets is null||HasValidUnlimitedOwl(assets,nowUnixSeconds)))
            return room;
        return null;
    }
}
public interface ILocalPotionCatalog { LocalPotionDefinition? GetPotion(uint template); }
public sealed partial record LocalGameplayProfile
{
    // A missing PVF group is item-specific. Group 0 is a real shared group.
    public ImmutableDictionary<string,long> PotionCooldowns { get; init; }=ImmutableDictionary<string,long>.Empty;
    // Tracks active potion cooldown keys whose PVF [cooltime maintenance] event-2 bit is 0
    // (cleared by client sub_3d0aa80(2) on dungeon return) or whose event-1 bit is 1 (retained on revival).
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableHashSet<string>? DungeonReturnResetCooldowns { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableHashSet<string>? RevivalRetainedCooldowns { get; init; }
}
public sealed record LocalPotionAction507(uint Action,uint Argument0,uint Argument1);
public sealed record LocalPotionUseCommand(ushort Sequence,ushort Slot,byte List,uint NativeReference,uint TemplateId,uint Reserved=0) : SessionCommand
{
    // Non-null preserves the actual C507 action envelope. It never fabricates
    // the separate C44 native-reference token, which remains zero for C507.
    public LocalPotionAction507? Action507 {get;init;}
    [JsonIgnore] public long? NativeRequestPosition {get;init;}
    [JsonIgnore] public bool? NativeRequestIsNew {get;init;}
}
public enum LocalPotionStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalPotionReplay(string Scene,LocalPotionUseCommand Request,long Revision,long AccountRevision) : IModuleState;
public sealed record LocalPotionOutcome(LocalPotionStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,bool Apply=false,LocalPotionReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool PetFed {get;init;}
    public bool PreservedQuickSlotRoar {get;init;}
    public LocalDungeonState? SummonRun {get;init;}
    public LocalDungeonOwlSummonState? OwlSummon {get;init;}
    public bool WatcherGaugeChanged {get;init;}
    public bool QuestProgressChanged {get;init;}
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply||Assets is null||Replay is null)return [];
            var builder=ImmutableArray.CreateBuilder<IModuleState>(3+(SummonRun is not null?1:0)+(OwlSummon is not null?1:0));
            builder.Add(Account);builder.Add(Assets);builder.Add(Replay);
            if(SummonRun is not null)builder.Add(SummonRun);
            if(OwlSummon is not null)builder.Add(OwlSummon);
            return builder.ToImmutable();
        }
    }
}
public sealed record LocalPotionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

public static class LocalPotionRules
{
    public const string ReturningToTown="正在返回城镇，请等回城完成后再使用药水。";
    public const string DungeonSettling="副本已进入结算，当前无法使用药水。";
    public const string SharedDungeonSummonsUnavailable="Shared dungeon summons require the common scene owner";
    public const uint WatcherGaugeBox=490022949;
    public const uint ArbitratorGaugePotion=490714019;
    public const uint ArbitratorGaugeAction=359;
    public const string ArbitratorGaugeFull="Arbitrator gauge is already at or above 100%";
    public const uint StormWrathWeeklyResetAction=LocalStormWrathWeeklyRules.ExtraEntryTicketAction507;
    public static LocalPotionNativeSelfStats? OculusStats(uint id)=>id switch
    {
        10313330 or 490015881=>new(20,0,0,30000),
        10313331 or 490015882=>new(0,150,150,60000),
        10313949 or 490015883=>new(0,0,180,60000),
        _=>null
    };
    // Existing character/native HP and MP use tenths of a displayed point.
    public const uint HealthUnitsPerPoint=10;
    public static bool CanUse(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,
        LocalDungeonSettlementState? settlement,LocalChannelTownScene? townScene=null)
    {
        if(!CanFeedPet(account,run,recovery,townScene))return false;
        if(run is null||run.Phase==LocalDungeonPhase.Idle)return true;
        return settlement?.Current(account,run)!=true;
    }
    public static bool CanFeedPet(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,
        LocalChannelTownScene? townScene=null)
    {
        if((!LocalChannelTownScene.ReadyTown(account,townScene)&&run?.Current(account)!=true)||account.Selected is not {Gameplay.Initialized:true} character
            ||recovery?.Current(account)==true||character.Gameplay.Progression.Hp==0)return false;
        if(run is null||run.Phase==LocalDungeonPhase.Idle)return true;
        return LocalRevivalRules.Active(account,run)&&run.Death is null;
    }
    public static string Scene(LocalAccountSnapshot account,LocalDungeonState? run)
        =>$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{run?.RunId:N}:{run?.Room?.X}:{run?.Room?.Y}:{run?.Definition?.Id}:{run?.Definition?.ResourceHash}";
    public static LocalPotionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPotionUseCommand use,
        LocalPotionDefinition definition,long now,LocalDungeonState? run=null,LocalChannelTownScene? townScene=null,ILocalTownRoutes? towns=null)
    {
        var character=account.Selected??throw new InvalidDataException("Potion requires a selected character");
        if(!definition.ExcludedDungeons.IsEmpty&&run is {Phase:not LocalDungeonPhase.Idle}
            &&(run.Definition is null||definition.ExcludedDungeons.Contains(run.Definition.Id)))
            throw new InvalidDataException("Potion is excluded from this dungeon");
        LocalAlchemistPotionRules.Validate(definition);
        LocalDungeonMerchantSummons.Validate(definition);
        LocalDungeonOwlSummons.Validate(definition);
        if(definition.NativeOwlSummon)
        {
            if(run is {Phase:not LocalDungeonPhase.Idle})
            {
                if(LocalDungeonOwlSummons.EligibleRoom(account,run,null,null) is null)
                    throw new InvalidDataException("Owl requires a living loaded dungeon room");
            }
            else if(!LocalChannelTownScene.ReadyTown(account,townScene))
                throw new InvalidDataException("Owl requires a ready town or living loaded dungeon room");
        }
        bool watcher=definition.TemplateId==WatcherGaugeBox||definition.WatcherGaugeAward!=0;
        bool arbitrator=definition.TemplateId==ArbitratorGaugePotion||definition.ArbitratorGaugeAward!=0;
        bool stormWrathReset=definition.StormWrathWeeklyReset;
        bool prion=LocalPrionPotionRules.IsItem(definition.TemplateId)||definition.PrionEntries!=0;
        bool wisdom=LocalWisdomBuffPotionRules.IsItem(definition.TemplateId)||definition.WisdomEntries!=0;
        if(prion&&(!LocalPrionPotionRules.IsItem(definition.TemplateId)||definition.PrionEntries!=LocalPrionPotionRules.Entries
            ||definition.MinimumLevel!=100||definition.MaximumLevel!=255||definition.UsableJobs!=ushort.MaxValue
            ||definition.CooldownMilliseconds!=60000||definition.CooldownGroup!=LocalPrionPotionRules.CooldownGroup
            ||definition.AcquisitionTemplate is null||definition.Hp is not null||definition.Mp is not null
            ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStatChanges is not null||definition.NativeSelfStats is not null||definition.NativeApcSummon is not null
            ||definition.WatcherGaugeAward!=0||definition.Dungeons is null||!definition.Dungeons.IsEmpty))
            throw new InvalidDataException("Prion potion requires its complete five-entry town resource");
        if(prion&&(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||run is {Phase:not LocalDungeonPhase.Idle}))
            throw new InvalidDataException("Prion potion requires a ready town");
        if(prion&&character.Level<definition.MinimumLevel)throw new InvalidDataException("Prion potion level is too low");
        if(wisdom)
        {
            LocalWisdomBuffPotionRules.ValidateDefinition(definition);
            if(run is {Phase:not LocalDungeonPhase.Idle}||definition.TemplateId==LocalWisdomBuffPotionRules.Item&&!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene))
                throw new InvalidDataException("Wisdom buff potion requires a ready town");
            if(definition.TemplateId==LocalWisdomBuffPotionRules.TrackingItem)
                LocalWisdomBuffPotionRules.RequireTrackingPlace(account,towns,townScene);
        }
        bool action507=use.Action507 is not null;
        if(action507&&!arbitrator&&!stormWrathReset&&(use.Action507 is not {Action:294,Argument0:0,Argument1:0}||use.NativeReference!=0||!watcher
            ||character.Gameplay.Quests.Cleared.GetValueOrDefault(LocalWatcherRules.Quest)==0))
            throw new InvalidDataException("Native Watcher gauge use requires its exact action and completed prerequisite");
        if(watcher&&(definition.TemplateId!=WatcherGaugeBox||definition.WatcherGaugeAward!=30000
            ||definition.MinimumLevel!=1||definition.MaximumLevel!=255||definition.UsableJobs!=ushort.MaxValue
            ||definition.CooldownMilliseconds!=1000||definition.CooldownGroup is not null||definition.WeeklyDeletionDay is not null
            ||definition.AcquisitionTemplate is null||definition.Hp is not null||definition.Mp is not null
            ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStatChanges is not null||definition.NativeSelfStats is not null||definition.NativeApcSummon is not null
            ||definition.Dungeons is null||!definition.Dungeons.IsEmpty
            ||!LocalChannelTownScene.ReadyTown(account,townScene)||run is {Phase:not LocalDungeonPhase.Idle}))
            throw new InvalidDataException("Watcher gauge box requires its complete resource effect and a ready town");
        // Explicit local anti-waste policy: an already full gauge cannot consume a box.
        if(watcher&&LocalWatcherGaugeRules.Read(character.Gameplay)==LocalWatcherGaugeRules.Maximum)
            throw new InvalidDataException("Watcher gauge is already full");
        if(arbitrator)
        {
            if(definition.TemplateId!=ArbitratorGaugePotion||definition.ArbitratorGaugeAward!=LocalArbitratorGaugeRules.GuideLine
                ||use.Action507 is not {Action:ArbitratorGaugeAction,Argument0:0,Argument1:0}||use.NativeReference!=0
                ||definition.CooldownMilliseconds!=0||definition.CooldownGroup is not null||definition.AcquisitionTemplate is null
                ||definition.PreserveStack||definition.Hp is not null||definition.Mp is not null||definition.WatcherGaugeAward!=0
                ||definition.PrionEntries!=0||definition.WisdomEntries!=0||definition.AlchemistEffect is not null
                ||definition.NativeSelfStats is not null||definition.NativeSelfStatChanges is not null
                ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
                ||definition.NativeApcSummon is not null||definition.NativeDelilahSummon||definition.NativeOwlSummon
                ||townScene is not null||!LocalChannelTownScene.ReadyTown(account)||run is {Phase:not LocalDungeonPhase.Idle})
                throw new InvalidDataException("Arbitrator gauge potion requires its native action and a ready ordinary town");
            if(LocalArbitratorGaugeRules.IsFull(character.Gameplay))
                throw new InvalidDataException(ArbitratorGaugeFull);
        }
        if(stormWrathReset)
        {
            if(use.Action507 is not {Action:StormWrathWeeklyResetAction,Argument0:0,Argument1:0}||use.NativeReference!=0
                ||definition.CooldownMilliseconds!=0||definition.CooldownGroup is not null||definition.AcquisitionTemplate is null
                ||definition.PreserveStack||definition.Hp is not null||definition.Mp is not null||definition.WatcherGaugeAward!=0
                ||definition.ArbitratorGaugeAward!=0||definition.PrionEntries!=0||definition.WisdomEntries!=0
                ||definition.AlchemistEffect is not null||definition.NativeSelfStats is not null||definition.NativeSelfStatChanges is not null
                ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
                ||definition.NativeApcSummon is not null||definition.NativeDelilahSummon||definition.NativeOwlSummon
                ||!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||run is {Phase:not LocalDungeonPhase.Idle})
                throw new InvalidDataException("Storm's Wrath extra entry ticket requires its native action in a ready town");
            if(!LocalStormWrathWeeklyRules.CanResetWeeklyReward(account,DateTimeOffset.FromUnixTimeMilliseconds(now)))
                throw new InvalidDataException("仅限本周已获得风暴逆鳞 (每周) 奖励的角色使用。");
        }
        var expectedStats=OculusStats(definition.TemplateId);
        if((expectedStats is not null||definition.NativeSelfStats is not null)&&(definition.NativeSelfStats is not {} stats||stats!=expectedStats
            ||definition.Hp is not null||definition.Mp is not null||definition.WeeklyDeletionDay!=4
            ||definition.CooldownGroup!=10||definition.CooldownMilliseconds!=stats.DurationMilliseconds
            ||definition.MinimumLevel!=(stats.JumpPower!=0?45:1)||definition.MaximumLevel!=255||definition.UsableJobs!=ushort.MaxValue
            ||definition.Dungeons is null||!definition.Dungeons.SetEquals(definition.TemplateId is 10313330 or 10313331 or 10313949
                ?new uint[]{100000007,100002669}:new uint[]{400000389})))
            throw new InvalidDataException("Native Oculus stat potion differs from its complete matched resource effect");
        if(definition.Dungeons is null||definition.Dungeons.Count>2&&!definition.NativeDelilahSummon||definition.Dungeons.Any(id=>id is 0 or uint.MaxValue)
            ||!definition.Dungeons.IsEmpty&&(run is null||!LocalRevivalRules.Active(account,run)||run.Death is not null
                ||run.DungeonCleared||run.Definition is null||!definition.Dungeons.Contains(run.Definition.Id)
                ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))
                ||!LocalDungeonNavigation.OrderedRooms(run.Definition).Contains(room)))
            throw new InvalidDataException("Potion requires its resource-authorized live dungeon");
        if(definition.Client110TownOnly&&(!LocalChannelTownScene.ReadyTown(account,townScene)||run is {Phase:not LocalDungeonPhase.Idle}))
            throw new InvalidDataException("Potion requires a ready town");
        if(definition.Client110DungeonOnly&&(run is null||!LocalRevivalRules.Active(account,run)||run.Death is not null
            ||run.DungeonCleared||run.Room is not {} elementRoom||!run.InitializedRooms.Contains((elementRoom.X,elementRoom.Y))))
            throw new InvalidDataException("Element potion requires a loaded dungeon");
        if(!definition.NativeOwlSummon
            &&run is {Phase:not LocalDungeonPhase.Idle,WeiyangEntry.Compass.Attributes.WeiyangCompass:{} weiyangCompass}
            &&weiyangCompass.BuffIds().Contains((byte)145))
            throw new InvalidDataException("Weiyang UsableStackable affix disables consumables in this dungeon");
        if(now<=0||use.List!=0||use.Reserved!=0||!action507&&use.NativeReference==0||use.TemplateId!=definition.TemplateId
            ||definition.Hp is null&&definition.Mp is null&&definition.NativeSelfStats is null&&definition.NativeAnyStatusRecoveryLevel is null
                &&definition.NativeSelfStatusRecovery is null&&definition.NativeSelfStatChanges is null&&definition.NativeApcSummon is null&&!definition.NativeDelilahSummon&&!definition.NativeOwlSummon&&definition.AlchemistEffect is null&&!watcher&&!arbitrator&&!stormWrathReset&&!prion&&!wisdom&&!definition.Client110ClientEffect
            ||definition.NativeApcSummon is {} summon&&(!summon.SupportsItem(definition.TemplateId)
                ||definition.CooldownGroup!=LocalPotionNativeApcSummon.SharedCooldownGroup
                ||definition.CooldownMilliseconds!=summon.DurationMilliseconds||definition.Hp is not null||definition.Mp is not null
                ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null||definition.NativeSelfStatChanges is not null||definition.NativeSelfStats is not null)
            ||definition.NativeSelfStatChanges is {} ordinaryStats&&!ValidNativeSelfStats(ordinaryStats)
            ||definition.NativeAnyStatusRecoveryLevel is >int.MaxValue
            ||definition.NativeAnyStatusRecoveryLevel is not null&&definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStatusRecovery is {} cure&&(cure.MaximumLevel>int.MaxValue||cure.Status is not
                (LocalPotionNativeAbnormalStatus.Freeze or LocalPotionNativeAbnormalStatus.Poison or LocalPotionNativeAbnormalStatus.Stun
                    or LocalPotionNativeAbnormalStatus.Blind or LocalPotionNativeAbnormalStatus.Stone or LocalPotionNativeAbnormalStatus.Sleep
                    or LocalPotionNativeAbnormalStatus.Burn or LocalPotionNativeAbnormalStatus.Bleeding or LocalPotionNativeAbnormalStatus.Confuse))
            ||definition.MinimumLevel==0||definition.MaximumLevel<definition.MinimumLevel
            ||definition.ResourceHash is not {Length:64}||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.CooldownMilliseconds>int.MaxValue
            ||character.Level<definition.MinimumLevel||character.Level>definition.MaximumLevel
            ||!LocalItemRules.PermitsJob(definition.UsableJobs,character.Job)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Potion identity, level, job or life state is not qualified");
        var source=LocalConsumableUse.Source(before,0,use.Slot,"Potion source slot is empty");
        if(definition.WeeklyDeletionDay is {} day&&(day>6||!source.Template.PvfGiftItem
            ||source.Template.WeeklyDeletionDay!=day||source.Attributes.ExpiresAt is null))
            throw new InvalidDataException("Potion source has no frozen resource deletion deadline");
        if(definition.NativeSelfStats is not null&&(source.Template.StackLimit!=5||source.Template.DailyDeletion
            ||source.Template.MinimumLevel!=definition.MinimumLevel||source.Template.UsableJobs!=definition.UsableJobs
            ||source.Template.RelativeLifetimeSeconds!=0||source.Template.ResourceExpiration is not null
            ||source.Template.AccountAfterFirstTrade||source.Template.InitialSealed))
            throw new InvalidDataException("Native Oculus stat potion source has a different acquisition policy");
        long? sourceExpiry=LocalFixedExpirationPolicy.EffectiveExpiry(source);
        long? resourceExpiry=LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template);
        if(source.Template.TemplateId!=use.TemplateId||!LocalConsumableUse.UsableOrdinaryStack(source)
            ||source.Template.ResourceHash!=definition.ResourceHash
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Template.FirstBagSlot!=65
            ||sourceExpiry is {} expiry&&expiry<=now/1000
            ||resourceExpiry is {} end&&end<=now/1000
            ||!source.Detail.IsEmpty)
            throw new InvalidDataException("Potion source, resource identity, expiry, lock or core is not qualified");
        if(watcher&&(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.AcquisitionTemplate!)
            ||source.Template.StackLimit!=1000||source.Template.LastBagSlot!=120||source.Template.MinimumLevel!=1
            ||source.Template.UsableJobs!=ushort.MaxValue||source.Template.ResourceExpiration is not null
            ||source.Template.RelativeLifetimeSeconds!=0||source.Template.DailyDeletion||source.Template.WeeklyDeletionDay is not null
            ||source.Attributes.ExpiresAt is not null))
            throw new InvalidDataException("Watcher gauge box source differs from its complete acquisition resource");
        if(definition.AcquisitionTemplate is {} acquired
            &&(LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template)!=LocalFixedExpirationPolicy.EffectiveResourceExpiration(acquired)
                ||source.Template.RelativeLifetimeSeconds!=acquired.RelativeLifetimeSeconds
                ||source.Template.DailyDeletion!=acquired.DailyDeletion||!LocalItemRules.SameAcquisitionWeekday(source.Template,acquired)
                ||(LocalFixedExpirationPolicy.EffectiveResourceExpiration(acquired) is not null||acquired.RelativeLifetimeSeconds!=0||acquired.DailyDeletion||acquired.WeeklyDeletionDay is not null)
                    &&source.Attributes.ExpiresAt is null))
            throw new InvalidDataException("Potion source lacks its frozen acquisition lifetime");
        if(prion&&!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.AcquisitionTemplate!))
            throw new InvalidDataException("Prion potion source differs from its complete acquisition resource");
        if(wisdom&&!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.AcquisitionTemplate!))
            throw new InvalidDataException("Wisdom buff source differs from its complete acquisition resource");
        if(stormWrathReset)
        {
            var acquiredTicket=definition.AcquisitionTemplate!;
            if(!LocalItemRules.SameBoxSourceTemplate(source.Template,acquiredTicket))
                throw new InvalidDataException("Storm's Wrath extra entry ticket differs from its frozen acquisition resource");
            var nowOffset=DateTimeOffset.FromUnixTimeMilliseconds(now);
            long week=LocalOculusEntryRules.Periods(nowOffset).Week;
            var inventory=LocalConsumableUse.Plan(account,before,source,character,debitTime:nowOffset);
            inventory=LocalStormWrathWeeklyRules.AttachReset(inventory,week,source.Template.TemplateId,source.InstanceId);
            return new(character,inventory);
        }
        if(arbitrator)
        {
            var acquiredGaugePotion=definition.AcquisitionTemplate!;
            if(!LocalItemRules.SameBoxSourceTemplate(source.Template,acquiredGaugePotion)
                ||LocalFixedExpirationPolicy.EffectiveMonthlyDeletion(acquiredGaugePotion)&&source.Attributes.ExpiresAt is null)
                throw new InvalidDataException("Arbitrator gauge potion differs from its frozen acquisition resource");
            int gauge=Math.Min(LocalArbitratorGaugeRules.Maximum,
                LocalArbitratorGaugeRules.Read(character.Gameplay)+definition.ArbitratorGaugeAward);
            var charged=character with {Gameplay=character.Gameplay with {ArbitratorGauge=gauge}};
            var inventory=LocalConsumableUse.Plan(account,before,source,charged,debitTime:DateTimeOffset.FromUnixTimeMilliseconds(now));
            return new(charged,inventory);
        }
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{definition.TemplateId}";
        var cooldowns=ApplyCooldown(character,key,now,definition.CooldownMilliseconds);
        bool keepOnDungeonReturn=definition.KeepCooldownOnDungeonReturn||definition.Client110TownOnly
            ||watcher||prion||wisdom||LocalAlchemistPotionRules.KeepsCooldownOnRevival(key);
        bool keepOnRevival=definition.KeepCooldownOnRevival||prion||wisdom
            ||LocalAlchemistPotionRules.KeepsCooldownOnRevival(key);
        var resetOnReturn=UpdateCooldownTagSet(character.Gameplay.DungeonReturnResetCooldowns,cooldowns,key,
            definition.CooldownMilliseconds>0&&!keepOnDungeonReturn);
        var retainOnRevival=UpdateCooldownTagSet(character.Gameplay.RevivalRetainedCooldowns,cooldowns,key,
            definition.CooldownMilliseconds>0&&keepOnRevival);
        var progression=character.Gameplay.Progression;
        uint hp=definition.Hp is null?progression.Hp:Recover(progression.Hp,character.Stats.Get("hp_max"),definition.Hp);
        uint mp=definition.Mp is null?progression.Mp:Recover(progression.Mp,character.Stats.Get("mp_max"),definition.Mp);
        var next=character with {Gameplay=character.Gameplay with
            {Progression=progression with {Hp=hp,Mp=mp},PotionCooldowns=cooldowns,
                DungeonReturnResetCooldowns=resetOnReturn,RevivalRetainedCooldowns=retainOnRevival}};
        if(watcher)next=LocalWatcherGaugeRules.Earn(next,definition.WatcherGaugeAward);
        if(prion)next=LocalPrionPotionRules.Activate(next,now/1000);
        if(wisdom)next=LocalWisdomBuffPotionRules.Activate(next,now/1000,definition.TemplateId);
        if(definition.AlchemistEffect is {Kind:LocalAlchemistPotionKind.SacredBlessing} blessing)
            next=LocalAlchemistPotionRules.ActivateBlessing(account,next,run,now,blessing.DurationMilliseconds,townScene);
        // This is an inventory decrement, not a one-time reward. Quantity and
        // cooldown are the durable facts; do not grow a permanent reward ledger
        // on every potion use or pretend the native reference is a business ID.
        var assets=LocalConsumableUse.Plan(account,before,source,next,preserveStack:definition.PreserveStack);
        return new(next,assets);
    }
    private static bool ValidNativeSelfStats(LocalPotionNativeSelfStatChanges effect)=>effect.DurationMilliseconds is >0 and <=int.MaxValue
        &&!effect.Changes.IsDefaultOrEmpty&&effect.Changes.Length<=12
        &&effect.Changes.Select(c=>c.Stat).Distinct().Count()==effect.Changes.Length
        &&effect.Changes.All(c=>c.Amount>0&&c.Stat is LocalPotionNativeStat.AllActiveStatusResistance
            or LocalPotionNativeStat.PhysicalAttack or LocalPotionNativeStat.MagicalAttack or LocalPotionNativeStat.HpMaximum
            or LocalPotionNativeStat.MpMaximum or LocalPotionNativeStat.MoveSpeed or LocalPotionNativeStat.CastSpeed or LocalPotionNativeStat.AttackSpeed
            or LocalPotionNativeStat.PhysicalDefense or LocalPotionNativeStat.MagicalDefense
            or LocalPotionNativeStat.PhysicalCriticalHit or LocalPotionNativeStat.MagicalCriticalHit);
    internal static ImmutableDictionary<string,long> ApplyCooldown(LocalCharacter character,string key,long now,uint milliseconds)
    {
        var cooldowns=character.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidKey(p.Key)))
            throw new InvalidDataException("Saved potion cooldown state is invalid");
        if(cooldowns.GetValueOrDefault(key)>now)throw new InvalidDataException("Potion cooldown has not elapsed");
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(milliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Potion cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+milliseconds));
        }
        return cooldowns;
    }
    private static ImmutableHashSet<string>? UpdateCooldownTagSet(ImmutableHashSet<string>? existing,
        ImmutableDictionary<string,long> activeCooldowns,string key,bool include)
    {
        var builder=ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        if(existing is not null)
        {
            foreach(string item in existing)
                if(activeCooldowns.ContainsKey(item))builder.Add(item);
        }
        if(include&&activeCooldowns.ContainsKey(key))builder.Add(key);
        else builder.Remove(key);
        return builder.Count==0?null:builder.ToImmutable();
    }
    internal static LocalGameplayProfile ClearCooldownsOnRevival(LocalGameplayProfile gameplay)
    {
        var retained=gameplay.RevivalRetainedCooldowns;
        var next=gameplay.PotionCooldowns.Where(p=>p.Key is "group:490709559" or "group:800"
            ||LocalAlchemistPotionRules.KeepsCooldownOnRevival(p.Key)
            ||retained?.Contains(p.Key)==true).ToImmutableDictionary();
        return gameplay with
        {
            PotionCooldowns=next,
            DungeonReturnResetCooldowns=PruneCooldownTagSet(gameplay.DungeonReturnResetCooldowns,next),
            RevivalRetainedCooldowns=PruneCooldownTagSet(retained,next)
        };
    }
    internal static LocalGameplayProfile ClearCooldownsOnDungeonReturn(LocalGameplayProfile gameplay)
    {
        var toReset=gameplay.DungeonReturnResetCooldowns;
        if(toReset is null||toReset.IsEmpty)return gameplay;
        var next=gameplay.PotionCooldowns.Where(p=>!toReset.Contains(p.Key)).ToImmutableDictionary();
        return gameplay with
        {
            PotionCooldowns=next,
            DungeonReturnResetCooldowns=null,
            RevivalRetainedCooldowns=PruneCooldownTagSet(gameplay.RevivalRetainedCooldowns,next)
        };
    }
    private static ImmutableHashSet<string>? PruneCooldownTagSet(ImmutableHashSet<string>? existing,
        ImmutableDictionary<string,long> activeCooldowns)
    {
        if(existing is null||existing.IsEmpty)return null;
        var kept=existing.Where(activeCooldowns.ContainsKey).ToImmutableHashSet(StringComparer.Ordinal);
        return kept.IsEmpty?null:kept;
    }
    private static bool ValidKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _);
    }
    private static uint Recover(uint current,long maximum,LocalPotionRecovery? effect)
    {
        if(maximum is <0 or >uint.MaxValue||current>maximum)throw new InvalidDataException("Potion health snapshot is outside its maximum");
        if(effect is null)return current;
        if(effect.Amount<=0||effect.Percent&&effect.Amount>100||effect.DurationMilliseconds>int.MaxValue
            ||effect.NativeMultiplyThenScale&&!effect.NativeFloatPercent)
            throw new InvalidDataException("Potion recovery definition is invalid");
        decimal amount=effect.Percent?maximum*effect.Amount/100:effect.Amount*HealthUnitsPerPoint;
        if(effect.NativeFloatPercent)
        {
            if(!effect.Percent||!effect.NativeWideMaximum&&maximum>int.MaxValue)
                throw new InvalidDataException("Native recovery requires a signed maximum and percentage effect");
            float nativeAmount=MathF.Truncate(effect.NativeMultiplyThenScale
                ?((float)maximum*(float)effect.Amount)*0.01f
                :(float)maximum*((float)effect.Amount/100f));
            if(nativeAmount>=2147483648f)throw new InvalidDataException("Native recovery amount exceeds signed I32");
            amount=checked((uint)nativeAmount);
        }
        return checked((uint)Math.Min(maximum,current+decimal.Floor(amount)));
    }
}

public sealed class LocalPotionExecutor(ILocalAssetsStore store,ILocalPotionCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null,bool clientDelegatedCombatEnabled=false,ILocalTownRoutes? towns=null,ILocalQuestCatalog? quests=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPotionUseCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPotionStatus status,string? reason=null)=>new("LocalPotion",new LocalPotionOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPotionStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        var recovery=context.Snapshot.Get<LocalTownRecovery>();
        var settlement=context.Snapshot.Get<LocalDungeonSettlementState>();
        bool unlimitedSettling=run is not null&&settlement?.Current(account,run)==true
            &&LocalPotionRules.CanFeedPet(account,run,recovery,townScene)
            &&catalog.GetPotion(use.TemplateId) is {Client110ClientEffect:true,PreserveStack:true};
        if((LocalChannelTownScene.RequiresScene(context)&&townScene is null
                &&(run?.Current(account)!=true||run.Phase!=LocalDungeonPhase.Ready)
            ||!LocalPotionRules.CanUse(account,run,recovery,settlement,townScene))
            &&!unlimitedSettling)
        {
            if(recovery?.Current(account)==true)return Reject(LocalPotionStatus.Rejected,LocalPotionRules.ReturningToTown);
            if(run is not null&&settlement?.Current(account,run)==true)return Reject(LocalPotionStatus.Rejected,LocalPotionRules.DungeonSettling);
            return Reject(LocalPotionStatus.Rejected,"Potion requires a living character in a ready town or loaded dungeon");
        }
        try
        {
            assets=await LocalConsumableUse.ReadAsync(store,account,assets,token);
            if(use.NativeRequestIsNew==false)
                return Reject(use.List==0&&(LocalItemQuickSlots.Slot(use.Slot)||use.Slot>=65&&use.Slot<=96+assets.BagExpansion)
                    ?LocalPotionStatus.Replay:LocalPotionStatus.Rejected,"Old native potion request");
            string scene=LocalPotionRules.Scene(account,run)+":"+townScene?.TownIdentity;
            if(context.Snapshot.Get<LocalPotionReplay>() is {} replay&&replay.Request==use
                &&LocalConsumableUse.MatchesReplay(assets,scene,replay.Scene,replay.Revision,replay.AccountRevision))
                return Reject(LocalPotionStatus.Replay,"Already applied; do not execute the native potion callback twice");
            var definition=catalog.GetPotion(use.TemplateId)??throw new InvalidDataException("Potion resource is unavailable or requires unsupported effects");
            if(definition.AlchemistEffect is {Kind:LocalAlchemistPotionKind.SacredBlessing}&&run is not null
                &&context.Snapshot.Get<LocalFateState>()?.Current(account,run)==true)
                return Reject(LocalPotionStatus.Rejected,"Fate uses its own player death rules");
            bool dungeonSummon=definition.NativeApcSummon is not null||definition.NativeDelilahSummon;
            if(dungeonSummon&&(run is {SharedPartyGeneration:var generation}&&generation!=Guid.Empty
                ||context.Snapshot.Get<LocalRaidSharedPlayerProjection>() is {Active:true} shared
                    &&shared.Current(account,context.Snapshot.Get<LocalChannelState>())))
                return Reject(LocalPotionStatus.Rejected,LocalPotionRules.SharedDungeonSummonsUnavailable);
            if(dungeonSummon&&(!clientDelegatedCombatEnabled||run is null
                ||!LocalRevivalRules.Active(account,run)||run.InCinematicLayer))
                return Reject(LocalPotionStatus.Rejected,"APC summon requires a loaded combat dungeon with local delegated combat enabled");
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();
            var plan=LocalPotionRules.Plan(account,assets,use,definition,now,run,townScene,towns);
            LocalDungeonState? summonRun=null;
            LocalDungeonOwlSummonState? owlSummon=null;
            if(definition.NativeApcSummon is not null)
                (plan,summonRun)=LocalDungeonSummonRules.Authorize(account,assets,plan,run!,use,definition,now);
            if(definition.NativeDelilahSummon)
                summonRun=LocalDungeonMerchantSummons.Authorize(account,run!,now);
            if(definition.NativeOwlSummon&&run is {Phase:LocalDungeonPhase.Ready} activeRun&&activeRun.Current(account))
                owlSummon=LocalDungeonOwlSummons.Authorize(account,activeRun,recovery,settlement,now);
            if(summonRun is not null)
                plan=plan with {Character=LocalDungeonCheckpoint.Capture(plan.Character,summonRun)};
            bool questProgress=false;
            if(quests is not null)
            {
                var progressed=LocalQuestsRules.RecordClient110StackableUse(plan.Character,quests,definition.TemplateId);
                if(!ReferenceEquals(progressed,plan.Character))
                {
                    questProgress=true;
                    plan=plan with {Character=progressed};
                }
            }
            return await LocalConsumableUse.PrepareAsync(store,account,assets,plan.Character,plan.Assets,townScene,
                (next,items)=>new LocalPotionOutcome(LocalPotionStatus.Used,next,items,
                    Apply:true,Replay:new(scene,use,items.Revision,items.AccountRevision))
                    {
                        SummonRun=summonRun,OwlSummon=owlSummon,WatcherGaugeChanged=definition.WatcherGaugeAward!=0,
                        QuestProgressChanged=questProgress,
                        PreservedQuickSlotRoar=definition is {Client110QuickSlotRoar:true,Client110ClientEffect:true,PreserveStack:true}
                            &&use is {List:0,Action507:null}&&LocalItemQuickSlots.Slot(use.Slot)
                            &&run is {Phase:LocalDungeonPhase.Ready}&&run.Current(account)&&!unlimitedSettling
                    },
                Reject(LocalPotionStatus.PersistenceFailure,"Commit rolled back"),token);
        }
        catch(LocalEntryLeaseException){return Reject(LocalPotionStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPotionStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPotionStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalPotionStatus.Rejected,"Potion values exceed supported bounds");}
    }
}
