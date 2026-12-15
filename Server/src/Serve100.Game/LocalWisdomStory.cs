namespace Serve100.Game;

// Quest12176 has a battle actor and a separate cinematic terminal, not the
// repeatable Wisdom pillar. Both keep distinct spawn identities and receipts.
public static class LocalWisdomStory
{
    /// <summary>
    /// 110CN 重制主线「消灭长脚罗特斯」(Quest 3215, Dungeon 26 Maze 3, Boss 房 53543)：
    /// 53543 (打一阶段 107004987 -> Movie 14946) -> 中间层 100008786 (Movie 14947)
    /// -> 镜像幻影层 100008697 (Movie 14948 -> 打 70160 -> Movie 14949) -> 回到基础房 53543 击杀 109015886 通关。
    /// </summary>
    public static bool LotusMirrorSequence(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:26,MazeIndex:3,BossX:3,BossY:0,Client110RelaxedStory:true}
            &&definition.QuestConnections.SetEquals([3215])
            &&room is {X:3,Y:0,MapId:53543,
                CinematicInterlude:{X:3,Y:0,MapId:100008786,CinematicLayer:null,CinematicInterlude:null},
                CinematicLayer:{X:3,Y:0,MapId:100008697,Monsters.Length:>0}};

    /// <summary>
    /// 110CN 神界主线「击垮钢铁意志的伤口」(Quest 21234, Dungeon 100003401 Maze 0, Boss 房 100009837)：
    /// 100009837 (开场过场) -> 中间层 100009843 (甲板一阶段 109016098) -> 最终飞天层 100009841 (真 Boss 109016098 Type=3)。
    /// </summary>
    public static bool SolidarisBirdieSequence(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100003401,MazeIndex:0,BossX:0,BossY:0,Client110RelaxedStory:true}
            &&definition.QuestConnections.SetEquals([21234])
            &&room is {X:0,Y:0,MapId:100009837,
                CinematicInterlude:{X:0,Y:0,MapId:100009843,Monsters.Length:>0,CinematicLayer:null,CinematicInterlude:null},
                CinematicLayer:{X:0,Y:0,MapId:100009841,Monsters.Length:>0}};

    public static bool OculusSequence(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000006,MazeIndex:5,BossX:0,BossY:0,Client110RelaxedStory:true}
            &&definition.QuestConnections.SetEquals([21084])
            &&room is {X:0,Y:0,MapId:100008522,Monsters.Length:1,
                CinematicInterlude:{X:0,Y:0,MapId:100008528,Monsters.Length:3,CinematicLayer:null,CinematicInterlude:null},
                CinematicLayer:{X:0,Y:0,MapId:100008529,Monsters.Length:2} terminal}
            &&terminal.Monsters[1] is {Code:75099,Type:3,BlocksRoom:true,Dummy:true};

    public static bool OculusFinale(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000006,MazeIndex:7,BossX:2,BossY:2,Client110RelaxedStory:true}
            &&definition.QuestConnections.SetEquals([21087])
            &&room is {X:2,Y:2,MapId:100008567,Monsters.Length:2,
                CinematicLayer:{X:2,Y:2,MapId:100008568,Monsters.Length:3} layer}
            &&room.Monsters[0] is {Code:109015498,Type:3,BlocksRoom:true,Dummy:false}
            &&layer.Monsters[2] is {Code:75099,Type:3,BlocksRoom:true,Dummy:true}
        ||definition is {Id:291100434,MazeIndex:3,BossX:6,BossY:1,Client110RelaxedStory:true}
            &&definition.QuestConnections.SetEquals([21086])
            &&room is {X:6,Y:1,MapId:100008537,Monsters.Length:1,
                CinematicLayer:{X:6,Y:1,MapId:100008538,Monsters.Length:1} vision}
            &&room.Monsters[0] is {Code:109010976,Type:0,BlocksRoom:true,Dummy:false}
            &&vision.Monsters[0] is {Code:75099,Type:3,BlocksRoom:true,Dummy:true};

    public static bool OculusTerminalBound(LocalDungeonRoom room)
    {
        var (index,movie)=room.MapId switch
        {
            100008522=>(1,14883U),
            100008537=>(0,14890U),
            100008567=>(2,14892U),
            _=>(-1,0U)
        };
        return room.CinematicLayer is {CinematicDestroys.Length:1} layer
            &&layer.CinematicDestroys[0] is {TriggerIndex:null,Hash.Length:64} rule
            &&rule.Index==index&&rule.Movie==movie&&rule.Hash.All(Uri.IsHexDigit);
    }

    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>OculusSequence(definition,room)||OculusFinale(definition,room)
        ||definition is {Id:100000197,MazeIndex:0}&&definition.QuestConnections.SetEquals([12176])
            &&room is {MapId:100000485,X:2,Y:0,Monsters.Length:1,MapAliases.Count:0}
            &&room.Monsters[0] is {Code:109011083,Level:135,Type:0,Dummy:false,BlocksRoom:true}
            &&room.CinematicLayer is {MapId:100000656,X:2,Y:0,Monsters.Length:1,Companions.Length:0} scene
            &&scene.Monsters[0] is {Code:107002770,Level:135,Type:3,Dummy:true,BlocksRoom:true}
        ||(definition is {Id:>=100000326}&&definition.Id!=100000326||definition is {Client110RelaxedStory:true}&&definition.Id!=100000326)
            &&definition.Id!=LocalAventusStory.Dungeon&&room.CinematicLayer is {Monsters.Length:>0}
            &&!LotusMirrorSequence(definition,room)
            &&!LocalDungeonScriptTerminal.SharedAwakeningLayer(definition,room)&&!LocalNoireCinematic.SharedLayer(definition,room)
            &&!LocalWeiyangStory.Layer(definition,room)
            &&!LocalSkyTowerFinaleStory.Layer(definition,room);
    // 蓝调甲板是独立战斗层。中间层加载只切到 Ready，InitializedLayers 留给同坐标的最终层。
    public static bool Loaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&(run.InCinematicInterlude
            ?run.Phase==LocalDungeonPhase.Ready&&run.InitializedRooms.Contains((room.X,room.Y))
                &&SolidarisBirdieSequence(run.Definition,room)
            :Layer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y)));
    private static bool LayerHasBlockingDeath(LocalDungeonState run,LocalDungeonRoom room)
    {
        var layer=room.CinematicLayer!;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=layer});
        for(int i=0;i<layer.Monsters.Length;i++)
            if(layer.Monsters[i].BlocksRoom&&run.DeadActors.Contains(checked((ushort)(first+i))))return true;
        return false;
    }
    public static LocalDungeonRoom Room(LocalDungeonState run)
    {
        if(run.Room is {} room&&SolidarisBirdieSequence(run.Definition,room)&&run.InCinematicLayer&&run.InCinematicInterlude)
            return room.CinematicInterlude!;
        return run.Room is {} active&&Layer(run.Definition,active)
            &&run.InitializedLayers.Contains((active.X,active.Y))&&(run.InCinematicLayer||run.DungeonCleared&&LayerHasBlockingDeath(run,active))
                ?active.CinematicLayer!:run.Room??run.Definition!.Start;
    }
    public static IEnumerable<LocalDungeonRoom> CombatRooms(LocalDungeonDefinition definition)
        =>LocalDungeonNavigation.OrderedRooms(definition).SelectMany(room=>
            SolidarisBirdieSequence(definition,room)?new[]{room,room.CinematicInterlude!,room.CinematicLayer!}
            :Layer(definition,room)?new[]{room,room.CinematicLayer!}
            :new[]{room});
}
