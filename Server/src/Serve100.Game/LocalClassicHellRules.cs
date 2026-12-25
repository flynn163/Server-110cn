using System.Collections.Immutable;

namespace Serve100.Game;

// The resource-selected final wave binds the concentrated reward once. The
// historical A/B rarity-profile mapping is a compatibility policy, not an
// assertion that the proprietary 110 server's original formula is known.
public sealed record LocalClassicHellFinalReward(ushort Phase,int GroupId,char Difficulty,byte Rolls,string PolicyHash)
{
    public const string Policy="ClassicHellConcentrated/v1";
    public int Profile=>Difficulty switch {'A'=>0,'B'=>1,_=>-1};
}
public sealed record LocalClassicHellPlan(LocalMaterialEntryCost Cost,byte X,byte Y,LocalDungeonRoom Room,byte HellType)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalClassicHellFinalReward? FinalReward {get;init;}
}

public static class LocalClassicHellRules
{
    public static LocalDungeonDefinition PrepareForEntry(ILocalDungeonCatalog catalog,int gate,LocalDungeonDefinition definition,
        uint seed,bool requested,bool durableAssets)
    {
        if(!requested||!definition.HellDungeon||definition.MaterialEntryCost is not null||definition.WisdomReward is not null
            ||definition.Watcher is not null||definition.Id is LocalWisdomRules.Dungeon or LocalDungeonCombatRules.ArbitratorDungeonId)
            return definition;
        // A native selector byte is shared by native, independent dungeons.
        // Only a positive, resource-backed replacement plan owns this request.
        if(catalog.PrepareClassicHell(gate,definition,seed) is not {} plan)return definition;
        if(!durableAssets)throw new InvalidDataException("旧深渊暂不可用，未扣除邀请函。");
        return Activate(definition,plan);
    }

    public static LocalDungeonDefinition Activate(LocalDungeonDefinition definition,LocalClassicHellPlan plan)
    {
        if(!definition.HellDungeon||definition.ClassicHellActive||definition.MaterialEntryCost is not null
            ||plan.Cost.MaterialItemId==0||plan.Cost.MaterialCount==0
            ||!definition.Rooms.Any(room=>room.X==plan.X&&room.Y==plan.Y)
            ||plan.Room.X!=plan.X||plan.Room.Y!=plan.Y||plan.Room.MapId==0
            ||!plan.Room.Monsters.Any(monster=>monster.HellPhase>0))
            throw new InvalidDataException("该路线的深渊入场材料或房间配置不完整。");
        if(plan.FinalReward is {} reward&&(reward.GroupId<=0||reward.Phase==0||reward.Phase!=plan.Room.Monsters.Max(monster=>monster.HellPhase)
            ||reward.Difficulty is not ('A' or 'B' or 'C' or 'D')||reward.Rolls>LocalDungeonDropRules.MaximumDropsPerDeath
            ||reward.PolicyHash.Length!=64||!reward.PolicyHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Classic hell final reward source is malformed");
        if(plan.HellType==0)throw new InvalidDataException("旧深渊房尚未通过客户端兼容验证，未扣除邀请函。");
        var rooms=definition.Rooms.Select(room=>room.X==plan.X&&room.Y==plan.Y?plan.Room:room).ToImmutableArray();
        var result=definition with {ClassicHell=plan,ClassicHellActive=true,Rooms=rooms,
            Start=definition.Start.X==plan.X&&definition.Start.Y==plan.Y?plan.Room:definition.Start};
        LocalDungeonNavigation.OrderedRooms(result);
        return result;
    }

    // Both the single-death and optimized batch path must obey the same
    // immutable wave order. The server does not pre-roll or mark a live actor.
    public static bool HasLivingEarlierPhase(LocalDungeonState run,LocalDungeonRoom room,ushort actor)
    {
        if(run.Definition is not {ClassicHellActive:true,ClassicHell:{} plan}
            ||(room.X,room.Y,room.MapId)!=(plan.X,plan.Y,plan.Room.MapId))return false;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int index=actor-first;
        if(index<0||index>=room.Monsters.Length||room.Monsters[index].HellPhase<=1)return false;
        ushort phase=room.Monsters[index].HellPhase;
        return room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.HellPhase>0&&row.m.HellPhase<phase
            &&!run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }

    public static bool OwnsFinalReward(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster)
    {
        if(run.Definition is not {ClassicHellActive:true,ClassicHell:{FinalReward:{} reward} plan}
            ||(room.X,room.Y,room.MapId)!=(plan.X,plan.Y,plan.Room.MapId)
            ||monster.HellPhase!=reward.Phase||reward.Profile<0||reward.Rolls==0
            ||run.DeadActors.Contains(actor))return false;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int index=actor-first;
        return index>=0&&index<room.Monsters.Length&&room.Monsters[index]==monster
            &&room.Monsters.Select((m,i)=>(m,i)).All(row=>row.i==index||row.m.HellPhase==0
                ||run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }

    internal static bool RoomsMatch(ImmutableArray<LocalDungeonRoom> prepared,ImmutableArray<LocalDungeonRoom> active,LocalClassicHellPlan plan)
        =>prepared.Length==active.Length&&prepared.Zip(active).All(pair=>
            (pair.First.X==plan.X&&pair.First.Y==plan.Y?plan.Room:pair.First)==pair.Second);
}
