using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGuildDungeonReward(byte MaximumGaugePercent,uint Item,uint Count,uint Contribution);
public sealed record LocalGuildDungeonRule(uint Id,uint GaugeLimit,uint GaugeOnClear,byte ConquestPercent,
    ImmutableArray<uint> Requires,ImmutableArray<LocalGuildDungeonReward> Rewards);
public sealed record LocalGuildDungeonResources(string Hash,uint FinalDungeon,ImmutableArray<LocalGuildDungeonRule> Dungeons,
    uint RepeatRewardItem,uint RepeatRewardCount,uint ResetIntervalDays,byte ResetHour,byte LevelDifference,uint DeleteItem,
    ImmutableDictionary<byte,ushort> PartyBuffs);
public interface ILocalGuildDungeonCatalog
{
    bool SupportsConquest=>true;
    bool SupportsFreeEntry=>SupportsConquest;
    bool PrepareConquestAvailability()=>SupportsConquest;
    LocalGuildDungeonResources Resources {get;}
    ImmutableArray<LocalDungeonDefinition> Definitions {get;}
    ImmutableArray<uint> Available(LocalCharacter character);
    LocalDungeonDefinition? Get(uint id,LocalCharacter character,byte difficulty,uint seed);
    byte? MinimumEntryLevel(uint id,LocalCharacter character);
}

public static class LocalGuildDungeonRules
{
    public const int Gate=37;
    public const string Policy="PVF100-guild-dungeon/v1";
    public const string UnavailableConquest="Guild dungeon conquest is unavailable: the 110CN style does not provide repeat rewards, conquest rewards or a dungeon reset schedule";
    public static bool Supported(uint id)=>id is 8500 or 8503 or 8504 or 8505 or 8507 or 8508;
    // Only the monster level and basis level may change from the prepared
    // resource. All room identities, spawn order, template ids, ranks, flags,
    // native spawn indexes and remaining definition fields are retained.
    public static bool MatchesPrepared(LocalDungeonDefinition source,LocalDungeonDefinition candidate)
    {
        if(!Supported(source.Id)||candidate.Id!=source.Id||candidate.BasisLevel is <50 or >110
            ||candidate.ResourceHash!=source.ResourceHash||source.Rooms.Length!=candidate.Rooms.Length
            ||source.Rooms.IsDefaultOrEmpty||candidate.Start is null)return false;
        var starts=candidate.Rooms.Where(r=>r.X==candidate.Start.X&&r.Y==candidate.Start.Y).ToArray();
        if(starts.Length!=1||starts[0]!=candidate.Start)return false;
        LocalDungeonRoom? Normalize(LocalDungeonRoom before,LocalDungeonRoom after)
        {
            if(before.Monsters.Length!=after.Monsters.Length)return null;
            for(int i=0;i<before.Monsters.Length;i++)
                if(after.Monsters[i].Level!=candidate.BasisLevel||after.Monsters[i] with {Level=before.Monsters[i].Level}!=before.Monsters[i])return null;
            var normalized=after with{Monsters=before.Monsters};
            return JsonSerializer.Serialize(normalized)==JsonSerializer.Serialize(before)?before:null;
        }
        for(int i=0;i<source.Rooms.Length;i++)if(Normalize(source.Rooms[i],candidate.Rooms[i]) is null)return false;
        if(Normalize(source.Start,candidate.Start) is null)return false;
        return JsonSerializer.Serialize(candidate with{BasisLevel=source.BasisLevel,Rooms=source.Rooms,Start=source.Start})==JsonSerializer.Serialize(source);
    }
    public static void Validate(LocalGuildDungeonResources rules)
    {
        if(rules.Hash is not {Length:64}||rules.Hash.Any(c=>!Uri.IsHexDigit(c))||rules.Dungeons.IsDefaultOrEmpty||rules.Dungeons.Length>32
            ||rules.Dungeons.Select(d=>d.Id).Distinct().Count()!=rules.Dungeons.Length||!rules.Dungeons.Any(d=>d.Id==rules.FinalDungeon)
            ||rules.RepeatRewardItem==0||rules.RepeatRewardCount==0||rules.ResetIntervalDays==0||rules.ResetHour>23
            ||rules.DeleteItem==0||rules.PartyBuffs is null||rules.PartyBuffs.Any(row=>row.Key is <2 or >4||row.Value==0))
            throw new InvalidDataException("Guild dungeon resources lack a complete style identity");
        var ids=rules.Dungeons.Select(d=>d.Id).ToHashSet();
        foreach(var row in rules.Dungeons)
            if(row.Id is 0 or >int.MaxValue||row.GaugeLimit==0||row.GaugeOnClear==0||row.GaugeOnClear>row.GaugeLimit
                ||row.ConquestPercent is 0 or >100||row.Requires.IsDefault||row.Requires.Length>32
                ||row.Requires.Distinct().Count()!=row.Requires.Length||row.Requires.Any(id=>id==row.Id||!ids.Contains(id))
                ||row.Rewards.IsDefaultOrEmpty||row.Rewards.Length>101||row.Rewards[^1].MaximumGaugePercent!=100
                ||!row.Rewards.Select(r=>r.MaximumGaugePercent).SequenceEqual(row.Rewards.Select(r=>r.MaximumGaugePercent).Distinct().Order())
                ||row.Rewards.Any(r=>r.MaximumGaugePercent>100||r.Item==0||r.Count==0))
                throw new InvalidDataException("Guild dungeon graph, gauge or reward declaration is invalid");
        var complete=new HashSet<uint>();
        bool changed;
        do
        {
            changed=false;
            foreach(var row in rules.Dungeons)
                if(row.Requires.All(complete.Contains)&&complete.Add(row.Id))changed=true;
        }while(changed);
        if(complete.Count!=rules.Dungeons.Length)throw new InvalidDataException("Guild dungeon conquest graph contains a cycle");
    }
    public static void ValidateGauges(LocalGuildDungeonResources rules,ImmutableDictionary<uint,uint> gauges)
    {
        Validate(rules);
        if(gauges is null||gauges.Any(row=>rules.Dungeons.SingleOrDefault(d=>d.Id==row.Key) is not {} rule||row.Value>rule.GaugeLimit))
            throw new InvalidDataException("Guild dungeon progress differs from the complete style");
    }
    public static bool Open(LocalGuildDungeonResources rules,ImmutableDictionary<uint,uint> gauges,uint id)
    {
        ValidateGauges(rules,gauges);var dungeon=rules.Dungeons.SingleOrDefault(d=>d.Id==id);
        return dungeon is not null&&dungeon.Requires.All(required=>
        {
            var previous=rules.Dungeons.Single(d=>d.Id==required);
            return (ulong)gauges.GetValueOrDefault(required)*100>=(ulong)previous.GaugeLimit*previous.ConquestPercent;
        });
    }
    public static ImmutableDictionary<uint,uint> AddClear(LocalGuildDungeonResources rules,ImmutableDictionary<uint,uint> gauges,uint id)
    {
        ValidateGauges(rules,gauges);
        var row=rules.Dungeons.SingleOrDefault(d=>d.Id==id)??throw new InvalidDataException("Guild dungeon clear has no resource rule");
        return gauges.SetItem(id,checked((uint)Math.Min(row.GaugeLimit,(ulong)gauges.GetValueOrDefault(id)+row.GaugeOnClear)));
    }
    // The native UI receives a clear count and multiplies it by the resource
    // gauge-per-clear. Preserve the server conquest boundary when the capped
    // gauge is not divisible by that multiplier.
    public static uint ClientClearCount(LocalGuildDungeonRule rule,uint gauge)
    {
        if(rule.GaugeLimit==0||rule.GaugeOnClear==0||rule.GaugeOnClear>rule.GaugeLimit||rule.ConquestPercent is 0 or >100||gauge>rule.GaugeLimit)
            throw new InvalidDataException("Guild native count has an invalid gauge source");
        uint count=gauge/rule.GaugeOnClear;
        if(gauge==rule.GaugeLimit&&gauge%rule.GaugeOnClear!=0)count++;
        if((ulong)gauge*100>=(ulong)rule.GaugeLimit*rule.ConquestPercent
            &&(ulong)count*rule.GaugeOnClear*100<(ulong)rule.GaugeLimit*rule.ConquestPercent)count++;
        return count;
    }
}
