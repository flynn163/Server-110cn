using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAradRegion(int Id,int Prerequisite,int NormalFirst,int NormalLast,int HardFirst,int HardLast,int LimitedFirst,int LimitedLast)
{
    public int KingFirst {get;init;}
    public int KingLast {get;init;}
    public ImmutableArray<int> LimitedMaps {get;init;}=[];
    public int LimitedCount=>LimitedMaps.IsEmpty?LimitedLast-LimitedFirst+1:LimitedMaps.Length;
    public int LimitedIndex(int dungeon)=>LimitedMaps.IsEmpty?dungeon-LimitedFirst:LimitedMaps.IndexOf(dungeon);

    public (int First,int Last) Range(int difficulty)=>difficulty switch
    {
        0=>(NormalFirst,NormalLast),1=>(HardFirst,HardLast),2=>(LimitedFirst,LimitedLast),3=>(KingFirst,KingLast),
        _=>throw new InvalidDataException("Unknown Arad region difficulty")
    };

    public int SanitizeProgress(int difficulty,int value)
    {
        var (first,last)=Range(difficulty);
        return first>0&&value>=first&&value<=last?value:0;
    }

    public int ClearedStage(int difficulty,int value)
    {
        var (first,last)=Range(difficulty);
        return first>0&&value>=first&&value<=last?value-first+1:0;
    }
}
public sealed record LocalAradRegionProgress(int Normal,int Hard)
{
    public int King {get;init;}
}

public sealed record LocalAradRuntimeCatalog(ImmutableDictionary<int,LocalAradRegion> Regions,int InitialRegion,
    ImmutableArray<byte> Attributes,ImmutableDictionary<(byte Job,byte Grow),ImmutableArray<byte>> CharacterAttributes,
    ImmutableDictionary<int,int> DungeonExperience,ImmutableDictionary<int,(decimal Normal,decimal Hard)> RegionWeights,
    decimal StageWeight,ImmutableArray<decimal> AttributeWeights,ImmutableDictionary<int,int> StageBonus,
    ImmutableArray<int> LimitedTokens,ImmutableArray<int> LimitedItems,uint LimitedRewardItem,int DailyLimitedClears,
    ImmutableArray<int> GradePower,int LevelPower,int AvatarPower)
{
    public ImmutableDictionary<int,decimal> KingWeights {get;init;}=ImmutableDictionary<int,decimal>.Empty;

    public bool Unlocked(LocalAradAccountState state,LocalAradRegion region,int difficulty)
    {
        if(difficulty is <0 or >3||difficulty==3&&region.KingFirst==0)return false;
        var own=state.Regions.Progress.GetValueOrDefault(region.Id);
        if(difficulty==1&&(own?.Normal??0)<region.NormalLast||difficulty==3&&(own?.Hard??0)<region.HardLast)return false;
        if(region.Prerequisite<0)return true;
        if(!state.Regions.Progress.TryGetValue(region.Prerequisite,out var progress))return false;
        var previous=Regions[region.Prerequisite];
        return difficulty switch
        {
            1=>progress.Hard>=previous.HardLast,
            3=>progress.King>=previous.KingLast,
            _=>progress.Normal>=previous.NormalLast
        };
    }

    public LocalAradAccountState Refresh(LocalAradAccountState state,DateTimeOffset now,int entropy)
    {
        long day=LocalProgressionRules.DayKey(now);
        var previous=state.Regions;
        if(previous.Day>day)throw new InvalidDataException("Arad region day moved backwards");
        if(previous.Day==day&&previous.Attributes.Count==Regions.Count)return state;
        var random=new Random(entropy);
        var attributes=ImmutableDictionary.CreateBuilder<int,ImmutableArray<byte>>();
        foreach(int region in Regions.Keys.Order())
        {
            var choices=Attributes.ToArray();
            for(int i=0;i<3;i++)
            {
                int next=random.Next(i,choices.Length);
                (choices[next],choices[i])=(choices[i],choices[next]);
            }
            attributes.Add(region,choices.Take(3).ToImmutableArray());
        }
        return state with {Regions=previous with {Day=day,Attributes=attributes.ToImmutable(),
            LimitedRegion=Regions.ContainsKey(previous.LimitedRegion)?previous.LimitedRegion:InitialRegion,
            LimitedClears=previous.Day==day?previous.LimitedClears:0}};
    }

    public (int Total,int Bonus,decimal Remainder,decimal BonusRemainder) Reward(LocalAradBattle battle)
    {
        int stage=battle.Dungeon-Regions[battle.Region].Range(battle.Difficulty).First+1;
        var weights=RegionWeights[battle.Region];
        decimal basis=Math.Max(1,(battle.Difficulty switch {0=>weights.Normal,3=>KingWeights[battle.Region],_=>weights.Hard})*(1+stage*StageWeight));
        decimal baseSum=basis+battle.TokenRemainder;
        decimal multiplier=battle.Matching==0?1:AttributeWeights[Math.Min(4,battle.Matching)-1];
        decimal bonusSum=basis*Math.Max(0,multiplier-1)+battle.BonusRemainder;
        int whole=checked((int)decimal.Floor(baseSum)),bonus=checked((int)decimal.Floor(bonusSum));
        return (checked(whole+bonus+StageBonus.GetValueOrDefault(stage)),bonus,baseSum-whole,bonusSum-bonus);
    }
}

public sealed record LocalAradRegions
{
    public long Day {get;init;}
    public int LimitedRegion {get;init;}
    public uint LimitedClears {get;init;}
    public ImmutableDictionary<int,LocalAradRegionProgress> Progress {get;init;}=ImmutableDictionary<int,LocalAradRegionProgress>.Empty;
    public ImmutableDictionary<int,ImmutableArray<byte>> Attributes {get;init;}=ImmutableDictionary<int,ImmutableArray<byte>>.Empty;
}
public sealed partial record LocalAradAccountState
{
    public LocalAradRegions Regions {get;init;}=new();
    public LocalAradBattle? Battle {get;init;}
    public LocalAradBattleEnd? LastBattle {get;init;}
}
public sealed record LocalAradBattle(Guid Session,ushort Owner,int Region,int Dungeon,int Difficulty,int LimitedGrade,
    DateTimeOffset Started,DateTimeOffset TourStarted,ImmutableArray<LocalAradMember> Members,int Matching,
    uint TourTokens,uint TourBonus,decimal TokenRemainder,decimal BonusRemainder);
public sealed record LocalAradBattleEnd(LocalAradBattle Battle,uint Reason,uint Seconds,uint Balance,bool NewRecord);
