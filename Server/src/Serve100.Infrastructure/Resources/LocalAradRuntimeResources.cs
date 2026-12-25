using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalAradRuntimeResources
{
    public static LocalAradRuntimeCatalog Read(PvfResourceProvider pvf)
    {
        string Read(string path)=>pvf.ReadText(path,1024*1024);
        bool client110=pvf.BudgetPolicy.IsClient110;
        const string folder="aradadventure/region/";
        var regions=ImmutableDictionary.CreateBuilder<int,LocalAradRegion>();
        foreach(Match match in Regex.Matches(Read(folder+"region.lst"),@"(\d+)\s+`([^`]+)`"))
        {
            int id=int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
            string text=Read(folder+match.Groups[2].Value);
            var normal=Ints(text,"normal");var hard=Ints(text,"hard");var limited=Ints(text,"limit");
            var king=Ints(text,"king");
            if(!Range(normal)||!Range(hard)||(client110
                ?!Range(king)||limited.IsEmpty||limited.Any(id=>id<=0)||limited.Distinct().Count()!=limited.Length
                :!Range(limited)))
                throw new InvalidDataException("Invalid Arad region range");
            regions.Add(id,new(id,Ints(text,"need region").Single(),normal[0],normal[1],hard[0],hard[1],limited[0],limited[^1])
            {
                KingFirst=client110?king[0]:0,KingLast=client110?king[1]:0,
                LimitedMaps=client110?limited:[]
            });
        }
        var info=Read("aradadventure/aradadvinfo.evt");
        string rewards=Field(info,"adventure token reward"),limit=Field(info,"limit dungeon reward"),mercenary=Field(info,"mercenary");
        var (attributes,professions)=LocalAradConquestResources.ReadPartyAttributes(Read("etc/adventurersystem/adventurerexpeditionsystem.etc"),client110);
        var experience=Pairs(Ints(Read("aradadventure/etc/exp_table.etc"),"dungeon table"));
        var weights=Fields(rewards,"region weight");
        int stride=client110?4:3;
        if(weights.Length%stride!=0)throw new InvalidDataException("Incomplete Arad region weights");
        var byRegion=ImmutableDictionary.CreateBuilder<int,(decimal,decimal)>();
        var kingWeights=ImmutableDictionary.CreateBuilder<int,decimal>();
        for(int i=0;i<weights.Length;i+=stride)
        {
            int id=int.Parse(weights[i],CultureInfo.InvariantCulture);
            byRegion.Add(id,(Rate(weights[i+1]),Rate(weights[i+2])));
            if(client110)kingWeights.Add(id,Rate(weights[i+3]));
        }
        var initial=regions.Values.Single(region=>region.Prerequisite==-1).Id;
        var result=new LocalAradRuntimeCatalog(regions.ToImmutable(),initial,attributes,professions,experience,byRegion.ToImmutable(),
            Rate(Fields(rewards,"stage weight").Single()),Fields(rewards,"attribute weight").Select(Rate).ToImmutableArray(),
            Pairs(Ints(rewards,"stage bonus reward")),Ints(rewards,"limit dungeon"),Ints(limit,"difficulty"),
            checked((uint)Ints(limit,"reward item").Single()),Ints(limit,"daily max clear count").Single(),
            Ints(mercenary,"antievil"),Ints(info,"level antievil").Single(),Ints(info,"avatar antievil").Single()) {KingWeights=kingWeights.ToImmutable()};
        if(result.GradePower.Length!=(client110?5:4)||result.AttributeWeights.Length!=4||result.LevelPower<0||result.AvatarPower<0
            ||result.StageWeight<0||result.DailyLimitedClears<=0||result.LimitedTokens.Length!=result.LimitedItems.Length
            ||result.LimitedTokens.IsEmpty||result.LimitedRewardItem==0||result.Attributes.Length<3)
            throw new InvalidDataException("Invalid Arad progression or drop configuration");
        foreach(var region in regions.Values)
        {
            if(!byRegion.ContainsKey(region.Id)||region.Prerequisite!=-1&&!regions.ContainsKey(region.Prerequisite)
                ||region.LimitedCount!=result.LimitedTokens.Length)
                throw new InvalidDataException("Unknown Arad region prerequisite or reward range");
            // The later limited regions have map IDs but no EXP rows in this client revision.
            // Start validates the selected limited map against the actual EXP table.
            for(int mode=0;mode<(region.Id==initial?3:2);mode++)
            {
                var range=region.Range(mode);
                var ids=mode==2&&!region.LimitedMaps.IsEmpty?region.LimitedMaps.AsEnumerable():Enumerable.Range(range.First,checked(range.Last-range.First+1));
                if(!ids.All(experience.ContainsKey))
                    throw new InvalidDataException("Arad region is missing a dungeon EXP row");
            }
            if(client110&&!Enumerable.Range(region.KingFirst,region.KingLast-region.KingFirst+1).All(experience.ContainsKey))
                throw new InvalidDataException("Arad king region is missing a dungeon EXP row");
        }
        return result;
    }

    private static bool Range(ImmutableArray<int> values)=>values.Length==2&&values[0]>0&&values[1]>=values[0];
    private static string Field(string text,string tag)=>LocalGameplayResourceText.Section(text,tag);
    private static string[] Fields(string text,string tag)=>Field(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static ImmutableArray<int> Ints(string text,string tag)=>LocalGameplayResourceText.Integers(Field(text,tag));
    private static decimal Rate(string value)=>(decimal)float.Parse(value,CultureInfo.InvariantCulture);
    private static ImmutableDictionary<int,int> Pairs(ImmutableArray<int> rows)
    {
        if(rows.Length%2!=0||rows.IsEmpty)throw new InvalidDataException("Incomplete Arad reward rows");
        var pairs=ImmutableDictionary.CreateBuilder<int,int>();
        for(int i=0;i<rows.Length;i+=2)pairs.Add(rows[i],rows[i+1]);
        return pairs.ToImmutable();
    }
}

public sealed class LocalAradRosterProvider(PvfResourceProvider pvf,LocalAdventureDirectory directory,LocalAradRuntimeCatalog runtime,
    LocalAradEconomyCatalog economy,Client110FameCatalog? fameCatalog=null,ILocalCollectBoxes? collectBoxes=null):ILocalAradRosterProvider
{
    private readonly CommerceResourceTexts _resources=new(pvf);
    public LocalAradRosterSource Freeze(LocalAccountSnapshot account)
    {
        if(pvf.BudgetPolicy.IsClient110 && fameCatalog is not null)
        {
            var basePower=ImmutableDictionary.CreateBuilder<ushort,int>();
            foreach(var character in account.Characters.Where(character=>directory.Profession(character)!=null))
            {
                uint fame=fameCatalog.ComputeFame(account,character,assets:null,collectBoxes);
                basePower.Add(character.Id,checked((int)Math.Min(fame,int.MaxValue)));
            }
            return new(directory,runtime,economy,ImmutableDictionary<uint,int>.Empty,basePower.ToImmutable());
        }
        var power=ImmutableDictionary.CreateBuilder<uint,int>();
        foreach(uint id in account.Characters.Where(character=>directory.Profession(character)!=null)
            .SelectMany(LocalAradRosterSource.Equipment).Distinct())
        {
            string path=_resources.Resolve("equipment",id);
            int value=LocalGameplayResourceText.Scalar(_resources.Text(path),"anti evil",0);
            if(value<0)throw new InvalidDataException("Invalid Arad equipment power");
            power.Add(id,value);
        }
        return new(directory,runtime,economy,power.ToImmutable());
    }
}
