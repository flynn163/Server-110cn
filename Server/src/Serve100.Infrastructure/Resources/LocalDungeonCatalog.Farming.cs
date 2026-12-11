using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private sealed record FarmingBranch(int Gate,ushort RequiredQuest,LocalDungeonDefinition Dungeon,ushort GuideQuest=0);
    private static readonly ImmutableArray<uint> FarmingIds=LocalFarmingDungeonRules.OrdinaryIds.AddRange(LocalFarmingDungeonRules.ChallengeIds);
    private bool FarmingAllowed(FarmingBranch branch,LocalCharacter character)=>character.Gameplay.Initialized
        &&character.Level>=branch.Dungeon.MinimumLevel
        &&(IsClient110||(character.Gameplay.Quests.Cleared.GetValueOrDefault(branch.RequiredQuest)!=0
            &&(branch.GuideQuest==0||character.Gameplay.Quests.Cleared.GetValueOrDefault(branch.GuideQuest)!=0)));

    // The guide is a navigation/qualification source. It does not grant a remote
    // selector, teleport or quest completion. Only the independently prepared
    // Prepared ordinary farming entries retain both selector and guide qualifications.
    private static ImmutableArray<FarmingBranch> BuildFarming(string world,string guide,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null,
        uint id=100000002,int gate=183)
    {
        if(!FarmingIds.Contains(id)||gate!=LocalFarmingDungeonRules.Gate(id))
            throw new InvalidDataException("Farming dungeon does not own this selector");
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==id).ToArray();
        if(selector.Length!=1||selector[0].InProgress||selector[0].Quest is <=0 or >=30000)
            throw new InvalidDataException("Farming selector requires its completed quest");
        bool challenge=LocalFarmingDungeonRules.Challenge(id);
        uint guideId=challenge?id:LocalDungeonSpecialRewardRules.CounterDungeon(id);
        ushort guideQuest=challenge?FarmingLockQuest(world,id):id is >=100000178 and <=100000181?(ushort)12185:(ushort)selector[0].Quest;
        var rows=LocalGameplayResourceText.Blocks(guide,"dungeon info")
            .Where(row=>Scalar(row,"dungeon index",-1)==guideId).ToArray();
        if(!challenge&&rows.Length is 0 or >5)throw new InvalidDataException("Farming guide difficulty rows are missing or repeated");
        var enabled=Numbers(Section(dungeon,"difficulty level"));
        if(enabled.Length!=5||enabled.Any(value=>value is not (0 or 1)))
            throw new InvalidDataException("Farming difficulty flags require five native entries");
        var difficulties=ImmutableArray.CreateBuilder<byte>();
        var stages=ImmutableArray.CreateBuilder<ushort>();
        var definition=ParseDefinition(id,dungeon,readMap,knownMonster,mainline:true,knownAic:knownAic)
            ??throw new InvalidDataException("Farming ordinary maze is missing");
        LocalMainlineDungeonCatalog.RequireReachable(definition);
        if(!definition.QuestConnections.IsEmpty||definition.Difficulty!=0||definition.RoomFatigueCost!=0)
            throw new InvalidDataException("Farming maze must retain its ordinary entry-only fatigue policy");
        if(challenge)
        {
            // Challenge uses its own worldmap entry and two PVF stages. It has
            // no daily guide row and must not borrow the ordinary special card.
            if(!Match(dungeon,@"^\[challenge dungeon\]").Success
                ||Scalar(dungeon,"select dungeon normal disable",0)!=1
                ||!Match(dungeon,@"^\[enter limit anti evil\]").Success
                ||Numbers(Section(dungeon,"limit party count")) is not [1]
                ||definition.MinimumLevel!=100)
                throw new InvalidDataException("Farming challenge lacks its single-player resource qualification");
            string[] flexible=LocalGameplayResourceText.Blocks(dungeon,"flexible difficulty table").ToArray();
            if(flexible.Length!=1||Scalar(flexible[0],"difficulty",-1) is not 4)
                throw new InvalidDataException("Farming challenge requires its native flexible difficulty");
            var tables=Matches(Section(flexible[0],"monsterapc diff table list"),"`([^`]*)`").Select(m=>m.Groups[1].Value).ToArray();
            if(tables.Length!=5)throw new InvalidDataException("Farming challenge requires five difficulty table slots");
            for(ushort stage=0;stage<enabled.Length;stage++)
                if(enabled[stage]==1)
                {
                    if(string.IsNullOrWhiteSpace(tables[stage]))throw new InvalidDataException("An enabled challenge stage lacks its monster difficulty table");
                    stages.Add((ushort)(stage+1));
                }
            if(stages.Count==0)throw new InvalidDataException("Farming challenge has no enabled stage");
            difficulties.Add(4);
        }
        else foreach(string row in rows)
        {
            long difficulty=Scalar(row,"difficulty",-1);
            if(difficulty is <0 or >4||enabled[difficulty]!=1||difficulties.Contains((byte)difficulty)
                ||Scalar(row,"necessary questindex",-1)!=guideQuest||Scalar(row,"fatigue",-1)!=definition.EntryFatigueCost)
                throw new InvalidDataException("Farming guide and dungeon qualification difficulty or fatigue disagree");
            difficulties.Add((byte)difficulty);
        }
        byte firstDifficulty=id==100000002?(byte)0:id is >=100000178 and <=100000181?(byte)2:(byte)1;
        if(!challenge&&!difficulties.Contains(firstDifficulty))throw new InvalidDataException("Farming ordinary difficulty is absent from the guide");
        int count=Matches(dungeon,@"^\[maze info\]").Count();
        if(count is <1 or >16)throw new InvalidDataException("Farming maze count exceeds its bounded preparation");
        var branches=ImmutableArray.CreateBuilder<FarmingBranch>(count);
        for(int maze=0;maze<count;maze++)
        {
            var variant=maze==0?definition:ParseDefinition(id,dungeon,readMap,knownMonster,maze,true,knownAic)
                ??throw new InvalidDataException("Farming maze is missing");
            LocalMainlineDungeonCatalog.RequireReachable(variant);
            if(!variant.QuestConnections.IsEmpty||variant.Difficulty!=0||variant.RoomFatigueCost!=0)
                throw new InvalidDataException("Farming maze cannot replace a quest branch");
            string policy=challenge?"FarmingChallenge/v1":id switch {100000002=>"GhentFarming/v1",100000177=>"MemoryLandFarming/v1",
                100000176=>"MineOfAbyssFarming/v1",100000178=>"CryptOfPainFarming/v1",_=>"DarkTempleFarming/v1"};
            string identity=policy+"\n"+world+"\n"+guide+"\n"+variant.ResourceHash;
            variant=variant with {SelectableDifficulties=difficulties.Order().ToImmutableArray(),
                Difficulty=challenge?(byte)4:variant.Difficulty,ChallengeStages=stages.ToImmutable(),
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))};
            branches.Add(new(gate,(ushort)selector[0].Quest,variant,guideQuest));
        }
        return branches.MoveToImmutable();
    }
    private static ushort FarmingLockQuest(string world,uint id)
    {
        long[] values=Numbers(Section(world.Split("[extra map]",StringSplitOptions.None)[0],"lock dungeon",optional:true));
        if(values.Length%2!=0)throw new InvalidDataException("Farming worldmap locks require dungeon/quest pairs");
        var found=values.Chunk(2).Where(row=>row[0]==id).ToArray();
        if(found.Length>1||found.Any(row=>row[1] is <=0 or >=30000))
            throw new InvalidDataException("Farming challenge lock quest is ambiguous");
        return found.Length==0?(ushort)0:(ushort)found[0][1];
    }
    internal static LocalDungeonCatalog ParseFarmingResources(string world,string guide,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,uint id=100000002,int gate=183)
        =>new(null!){_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,
            ImmutableDictionary<ushort,SkyBranch>.Empty){Farming=BuildFarming(world,guide,dungeon,readMap,knownMonster,id:id,gate:gate)}};
}
