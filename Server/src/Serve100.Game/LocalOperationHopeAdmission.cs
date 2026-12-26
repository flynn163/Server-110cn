using System.Text.Json.Serialization;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalOperationHopeQuota(byte Daily,byte Weekly,DayOfWeek ResetDay);
public sealed record LocalOperationHopeUsage(long Day,long Week,byte DailyUsed,byte WeeklyUsed,Guid LastRun);
public readonly record struct LocalOperationHopeRemaining(byte Daily,byte Weekly);

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOperationHopeUsage? OperationHopeEntries {get;init;}
}

public static class LocalOperationHopeAdmission
{
    public const int Gate=LocalOperationHopeLayout.Gate;
    public const string CountExhaustedNotice="代号：希望的当日或本周入场次数已用完。";
    public const uint Dungeon=LocalOperationHopeLayout.Dungeon;
    public static bool IsPartyRun(LocalDungeonState? run)=>run is {Gate:Gate,Definition:{Id:Dungeon,OperationHope:not null,OperationHopeQuota:not null}}
        &&HasCombatRoster(run);

    public static bool IsWisdomPartyRun(LocalDungeonState? run)=>run is {
        Definition:{Id:LocalWisdomRules.Dungeon,Difficulty:0 or 1,WisdomReward:not null}}
        &&LocalWisdomRules.SupportedGate(run.Gate)&&HasCombatRoster(run);

    public static bool IsWeiyangPartyRun(LocalDungeonState? run)=>run is {Gate:246,WeiyangEntry:{} entry,Definition:{} definition}
        &&entry.RunPlan.RunId==run.RunId&&entry.RunPlan.Definition.Id==definition.Id&&HasCombatRoster(run)
        &&entry.Party is {} party&&LocalWeiyangPartyProof.Matches(party,party,run,run.CharacterId);

    public static bool IsOrdinaryPartyRun(LocalDungeonState? run)=>run is {Definition:{} definition,GuildParty:null,WeiyangEntry:null,
        ExileEntry:null,BlackPurgatoryEntry:null,EvildomWarProof:null,EvildomChallengeProof:null}
        &&run.Gate is not (Gate or LocalStormLaneRules.Gate or LocalWisdomRules.Gate or LocalGuildDungeonRules.Gate)
        &&OrdinaryPartyDefinition(definition,run.PartyMemberCount)&&HasCombatRoster(run,allowDepartures:true);

    internal static bool OrdinaryPartyDefinition(LocalDungeonDefinition definition,int members)
        =>members>=2&&members<=LocalPartyDungeonEntryRules.MaximumMembers(definition)&&definition.MaximumPartyMembers>=members
        &&(definition is {IsTrainingRoom:true,HellDungeon:false}
            ||OrdinaryDungeonDefinition(definition,allowHellCapable:OrdinaryRouteWithHellFlag(definition)));

    // [hell dungeon] also marks whole DGN files that have ordinary routes.
    // Only admit verified routes, never a new abyss mode based on its party size alone.
    private static bool OrdinaryRouteWithHellFlag(LocalDungeonDefinition definition)
        =>definition is {HellDungeon:true,ChallengeStage:0,IsTrainingRoom:false}
        &&(definition.Id is
            70 or 71 or 72 or >=74 and <=77                         // 时空之门
            or 85 or 86 or 87 or 92 or 93 or >=101 and <=104         // 天界、西部线、电站
            or >=190 and <=194 or >=310 and <=314                   // 寂静城、地轨中心
            or 291100268 or 291100293 or 291100308 or 291100309 or 291100317 or 291100319 // 哈林
            or >=100003295 and <=100003297                          // 风暴逆鳞（普通）三个难度
            or >=100003306 and <=100003311                          // 神界普通地下城
            ||LocalFarmingDungeonRules.OrdinaryIds.Contains(definition.Id)
            // 均衡仲裁者只接入完整的两阶段天平路线，剧情迷宫和缺少掉落柱的资源不走普通组队。
            ||definition is {Id:LocalDungeonCombatRules.ArbitratorDungeonId,MaterialEntryCost:not null}
                &&!definition.Rooms.IsDefaultOrEmpty&&definition.Rooms.Any(room=>
                    room.X==definition.BossX&&room.Y==definition.BossY
                    &&room.Monsters.Any(m=>m is {HellPhase:1,BlocksRoom:true,Dummy:false})
                    &&room.Monsters.Any(m=>m.BlocksRoom&&LocalDungeonCombatRules.IsArbitratorDropDummy(definition,m))));

    internal static bool OrdinaryDungeonDefinition(LocalDungeonDefinition definition,bool allowHellCapable=false)
        =>definition.UsesOrdinaryRewards
        &&definition.QuestConnections.IsEmpty&&definition.Tournament is null&&definition.RubyFloor is null&&definition.RubyResources is null
        &&!definition.Abaddon&&definition.Watcher is null&&definition.WatcherReward is null&&!definition.TowerOfGrief
        &&(allowHellCapable||!definition.HellDungeon)&&definition.WisdomReward is null&&definition.OperationHope is null&&definition.OperationHopeQuota is null
        &&definition.EvildomChallenge is null&&definition.EvildomClearCondition is null;

    internal static bool SameOrdinaryDefinition(LocalDungeonDefinition? left,LocalDungeonDefinition? right)
        =>left is not null&&right is not null&&(ReferenceEquals(left,right)||JsonSerializer.Serialize(left)==JsonSerializer.Serialize(right));

    public static bool IsSharedCombatRun(LocalDungeonState? run)=>IsPartyRun(run)||IsWisdomPartyRun(run)||IsWeiyangPartyRun(run)||IsOrdinaryPartyRun(run)
        ||run is {Gate:LocalStormLaneRules.Gate,Definition:{} dungeon}&&LocalStormLaneRules.Supported(dungeon.Id)&&HasCombatRoster(run);

    private static bool HasCombatRoster(LocalDungeonState run,bool allowDepartures=false)=>run.SharedPartyGeneration!=Guid.Empty&&run.RunId!=Guid.Empty&&run.PartyMemberCount>=2&&run.PartyMemberCount<=LocalPartyDungeonEntryRules.MaximumMembers(run.Definition)
        &&!run.PartyCombatMembers.IsDefaultOrEmpty&&run.PartyCombatMembers.Length<=run.PartyMemberCount
        &&(allowDepartures||run.PartyCombatMembers.Length==run.PartyMemberCount)
        &&!run.PartyCombatSlots.IsDefault&&run.PartyCombatSlots.Length==run.PartyCombatMembers.Length
        &&run.PartyCombatSlots.All(slot=>slot<LocalPartyDungeonEntryRules.MaximumMembers(run.Definition))&&run.PartyCombatSlots.Distinct().Count()==run.PartyCombatMembers.Length
        &&run.PartyCombatMembers.Contains(run.CharacterId)
        &&run.PartyCombatMembers.All(id=>id is >0 and <ushort.MaxValue)
        &&run.PartyCombatMembers.Distinct().Count()==run.PartyCombatMembers.Length;

    public static byte CardMember(LocalDungeonState run)=>IsSharedCombatRun(run)
        ?run.PartyCombatSlots[run.PartyCombatMembers.IndexOf(run.CharacterId)]:(byte)0;

    private static LocalOperationHopeUsage Current(LocalGameplayProfile profile,LocalOperationHopeQuota quota,DateTimeOffset now)
    {
        if(quota.Daily==0||quota.Weekly==0||!Enum.IsDefined(quota.ResetDay))
            throw new InvalidDataException("Invalid Operation Hope entry limits");
        long day=LocalCashPurchaseLimits.DayStart(now);
        var local=DateTimeOffset.FromUnixTimeSeconds(day).ToOffset(TimeSpan.FromHours(8));
        long week=local.AddDays(-((7+(int)local.DayOfWeek-(int)quota.ResetDay)%7)).ToUnixTimeSeconds();
        var previous=profile.OperationHopeEntries;
        if(previous is null)return new(day,week,0,0,Guid.Empty);
        if(previous.LastRun==Guid.Empty||previous.Week>previous.Day||previous.DailyUsed>previous.WeeklyUsed)
            throw new InvalidDataException("Invalid saved Operation Hope entry counts");
        // A wall-clock correction cannot reopen an earlier day or week.
        day=Math.Max(day,previous.Day);
        week=Math.Max(week,previous.Week);
        return new(day,week,previous.Day==day?previous.DailyUsed:(byte)0,
            previous.Week==week?previous.WeeklyUsed:(byte)0,previous.LastRun);
    }

    public static LocalOperationHopeRemaining Remaining(LocalGameplayProfile profile,LocalOperationHopeQuota quota,DateTimeOffset now)
    {
        var current=Current(profile,quota,now);
        return new((byte)Math.Max(0,quota.Daily-current.DailyUsed),(byte)Math.Max(0,quota.Weekly-current.WeeklyUsed));
    }

    public static LocalGameplayProfile Enter(LocalGameplayProfile profile,LocalOperationHopeQuota quota,Guid runId,DateTimeOffset now)
        =>TryEnter(profile,quota,runId,now)??throw new InvalidDataException(CountExhaustedNotice);

    internal static LocalGameplayProfile? TryEnter(LocalGameplayProfile profile,LocalOperationHopeQuota quota,Guid runId,DateTimeOffset now)
    {
        var current=Current(profile,quota,now);
        if(runId==Guid.Empty||current.LastRun==runId)throw new InvalidDataException("Operation Hope admission requires a new run");
        if(current.DailyUsed>=quota.Daily||current.WeeklyUsed>=quota.Weekly)return null;
        return profile with {OperationHopeEntries=current with {LastRun=runId,DailyUsed=checked((byte)(current.DailyUsed+1)),
            WeeklyUsed=checked((byte)(current.WeeklyUsed+1))}};
    }
}
