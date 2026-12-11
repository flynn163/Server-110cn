using System.Buffers.Binary;
using System.Collections.Immutable;
namespace Serve100.Game;

// Prepared mode-specific source identities. Runtime owners still require their
// exact frozen native binding before these structural qualifiers can be used.
public static class LocalRaidOzmaModeRules
{
    public const string RoomTerminalPolicy="SourceDeclaredOzmaGuideRoomTerminalV1";
    public static bool IsDeclaredGuideRoomTerminalDeath(StageProgram program,LocalRaidSharedRun run,ushort actor,LocalRaidSharedDeathReport? report)
        =>run.Prepared is {Dungeon:400001555,StageIndex:1}&&run.Room.MapId==400004369
            &&GuideReportActor(program,run,actor,report) is {Type:3,Dummy:true,Code:109012564}
            &&program.Stages.Any(stage=>stage.WireIndex==1&&stage.Dungeons.Any(dungeon=>dungeon.Id.Value==400001555)
                &&!stage.Rules.Any(rule=>rule.EventFilter is StageBossKilledEvent {Monster:109012564}));
    public const string GuideMapPolicy="SourceDeclaredGuideBossMapV1";
    private static bool IsHex64(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    public static bool AllowsOccupiedRoomNavigation(StageProgram program,LocalRaidSharedRun run)
        =>IsNormalAreaDummyRoom(program,run)
            ||program.RaidType==7&&program.Mode==LocalRaidMode.Guide
            &&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Guide,StageIndex:0,Dungeon:400001553,MoveMapEvenEnemy:true,LocalPlacementPolicy:GuideMapPolicy}
            &&IsHex64(run.Prepared.SourceHash)
            &&run.Prepared.Layout is {Id:400001553,UsesOrdinaryRewards:false,UsesOrdinaryMonsterDrops:false,EntryFatigueCost:0,RoomFatigueCost:0}
            &&IsHex64(run.Prepared.Layout.ResourceHash)
            &&run.Room.MapId is >=400004355 and <=400004363&&run.Prepared.Layout.Rooms.Contains(run.Room)
            &&run.Entered&&!run.Cleared&&run.Phase==LocalDungeonPhase.Ready&&run.GroupNumber==1
            &&run.Members is [{Life:LocalRaidSharedMemberLife.Ready}]
            &&program.Stages.Any(stage=>stage.WireIndex==0&&stage.Dungeons.Any(dungeon=>dungeon.Id.Value==400001553))
            ||program.RaidType==7&&program.Mode==LocalRaidMode.Normal
            &&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal,StageIndex:0,Dungeon:100000603,MoveMapEvenEnemy:true}
            &&IsHex64(run.Prepared.SourceHash)
            &&run.Prepared.Layout is {Id:100000603,UsesOrdinaryRewards:false,UsesOrdinaryMonsterDrops:false,EntryFatigueCost:0,RoomFatigueCost:0}
            &&IsHex64(run.Prepared.Layout.ResourceHash)
            &&run.Prepared.Layout.Rooms.Contains(run.Room)
            &&run.Entered&&!run.Cleared&&run.Phase==LocalDungeonPhase.Ready
            &&program.Stages.Any(stage=>stage.WireIndex==0&&stage.Dungeons.Any(dungeon=>dungeon.Id.Value==100000603));
    private static bool IsNormalAreaDummyRoom(StageProgram program,LocalRaidSharedRun run)
        =>IsNormalAreaDungeon(program,run)&&run.Entered&&!run.Cleared&&run.Phase==LocalDungeonPhase.Ready
            &&run.Room.Monsters.Length>0&&run.Room.Monsters.All(monster=>!monster.BlocksRoom||monster.Dummy);
    // Guide PathConnect objects check pattern HP or Astaroth's removal; Normal throne entry rooms gate on symbol 216 over keeper 109012566.
    internal static bool? GuideThronePassage(StageProgram program,IReadOnlyDictionary<int,int> symbols,LocalRaidSharedRun run,byte x,byte y)
    {
        if(y!=0||run.Room.Y!=0)return null;
        if(program is {RaidType:7,Mode:LocalRaidMode.Normal}
            &&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal,StageIndex:1}
            &&run.Room.X==0&&x==1)
        {
            uint bossMap=(run.Prepared.Dungeon,run.Room.MapId) switch
            {
                (100000610,100002923)=>100002924U,
                (100000611,100002925)=>100002926U,
                (100000612,100002927)=>100002928U,
                _=>0U
            };
            if(bossMap!=0)
                return run.Prepared.Layout.Rooms.Any(room=>room.X==1&&room.Y==0&&room.MapId==bossMap)
                    &&run.Room.Monsters.All(monster=>!monster.BlocksRoom||monster.Code==109012566)
                    &&symbols.GetValueOrDefault(216)==1;
        }
        if(program is not {RaidType:7,Mode:LocalRaidMode.Guide}
            ||run.Prepared is not {RaidType:7,Mode:LocalRaidMode.Guide,StageIndex:1,Dungeon:400001555})return null;
        if((run.Room.X,run.Room.MapId,x) is (2,400004368,3))
            return run.Room.PassiveObjectCodes.Contains(109080836U)
                &&run.Prepared.Layout.Rooms.Any(room=>room is {X:3,Y:0,MapId:400004369})
                &&symbols.TryGetValue(302,out int hp)&&hp is >=0 and <=5000;
        if((run.Room.X,run.Room.MapId,x) is (3,400004369,4))
            return run.Room.PassiveObjectCodes.Contains(109080837U)
                &&run.Prepared.Layout.Rooms.Any(room=>room is {X:4,Y:0,MapId:400004370})
                &&CurrentActors(run).Any(row=>row.Monster is {Code:109012564,Type:3,Dummy:true}
                    &&run.DeadActors.Contains(row.Actor));
        return null;
    }
    public const string DeclaredBossPolicy="SourceDeclaredOzmaGuideBossV1";
    // Actual requested map IDs, not the numeric names of their indexed files.
    // Native binding preparation separately freezes matching DGN/MAP/MOB inputs;
    // this structural qualifier never authenticates an arbitrary caller/resource.
    internal static readonly ImmutableArray<(byte Stage,uint Dungeon,uint Map,uint Monster)> GuideBossTargets=
    [
        (0,400001551,400004344,109012551),(0,400001551,400004346,109012552),(0,400001551,400004347,109012549),
        (0,400001552,400004350,109012546),(0,400001552,400004351,109012545),(0,400001552,400004352,109012543),
        (0,400001553,400004358,109012559),(0,400001553,400004360,109012560),(0,400001553,400004361,109012556),
        (1,400001555,400004367,109012570)
    ];
    public static bool IsNormalAreaDungeon(StageProgram program,LocalRaidSharedRun run)
        =>program.RaidType==7&&program.Mode==LocalRaidMode.Normal
            &&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal,StageIndex:0}
            &&program.Stages.Any(stage=>stage.WireIndex==0
                &&stage.Dungeons.Any(dungeon=>(uint)dungeon.Id.Value==run.Prepared.Dungeon&&dungeon.TypeRaw=="area"));
    // The 110CN Door exit warp targets its own Area 3 board. Bind this cleared edge to the
    // dedicated phase-one declaration and actual exit map, since an open target alone is insufficient.
    public static bool SupportsBoardDungeonTransition(StageProgram program,LocalRaidSharedRun run,uint? destination=null)
        =>run.Entered&&(!run.Cleared||IsNormalAreaDungeon(program,run)
            ||destination==100000602&&program is {RaidType:7,Mode:LocalRaidMode.Normal}
            &&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal,StageIndex:0,Dungeon:100000604}
            &&run.Room is {MapId:100002883,X:4,Y:0}&&run.Prepared.Layout.Rooms.Contains(run.Room)
            &&program.Stages.Any(stage=>stage.WireIndex==0
                &&stage.Dungeons.Any(row=>row.Id.Value==100000604)
                &&stage.Dungeons.Any(row=>row.Id.Value==100000602&&row.TypeRaw=="area")))
            &&(program.RaidType==7&&program.Mode is LocalRaidMode.Normal or LocalRaidMode.Guide
                &&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide}
                ||program.RaidType==6&&program.Mode is LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard
                &&run.Prepared is {RaidType:6,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard});
    public static bool IsBossDungeon(LocalRaidDungeonDefinition dungeon)=>dungeon.RaidType==7
        &&(dungeon.Mode==LocalRaidMode.Normal&&dungeon.StageIndex==1&&dungeon.Dungeon is 100000610 or 100000611 or 100000612
            ||dungeon.Mode==LocalRaidMode.Guide&&(dungeon.StageIndex==0&&dungeon.Dungeon is >=400001551 and <=400001554
                ||dungeon.StageIndex==1&&dungeon.Dungeon==400001555));
    public static bool IsBossRun(LocalRaidSharedRun run)=>IsBossDungeon(run.Prepared)&&(run.Prepared.Dungeon switch
    {100000610=>run.Room.MapId==100002924,100000611=>run.Room.MapId==100002926,100000612=>run.Room.MapId==100002928,
        400001555=>run.Room.MapId is 400004368 or 400004370,_=>false});
    public static bool IsDeclaredGuideBossDeath(StageProgram program,LocalRaidSharedRun run,ushort actor,LocalRaidSharedDeathReport? report)
    {
        var target=GuideReportActor(program,run,actor,report);
        if(target is not {Type:3,Dummy:true}||!GuideBossTargets.Contains((run.Prepared.StageIndex,run.Prepared.Dungeon,run.Room.MapId,target.Code)))return false;
        var phase=program.Stages.SingleOrDefault(stage=>stage.WireIndex==run.Prepared.StageIndex);
        return phase is not null&&phase.Dungeons.Any(dungeon=>(uint)dungeon.Id.Value==run.Prepared.Dungeon)
            &&phase.Rules.Any(rule=>rule.EventFilter is StageBossKilledEvent killed&&killed.Monster==target.Code
                &&killed.Source.ResourcePath==program.Source.RulePath&&killed.Source.StartLine>=phase.Source.StartLine&&killed.Source.EndLine<=phase.Source.EndLine);
    }
    private static LocalDungeonMonster? GuideReportActor(StageProgram program,LocalRaidSharedRun run,ushort actor,LocalRaidSharedDeathReport? report)
    {
        if(program.RaidType!=7||program.Mode!=LocalRaidMode.Guide||run.Prepared.Mode!=program.Mode||!IsBossDungeon(run.Prepared)
            ||!run.Entered||run.Cleared||run.Phase!=LocalDungeonPhase.Ready||run.GroupNumber!=1
            ||run.Members.Length!=1||run.Members[0].Life!=LocalRaidSharedMemberLife.Ready||run.DeadActors.Contains(actor)||report is null)return null;
        var bytes=report.CompleteBody;
        if(bytes.IsDefault||bytes.Length<74||bytes.Length!=74+14*bytes[30]
            ||BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan())!=actor
            ||BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan().Slice(4))!=report.Owner)return null;
        return CurrentActors(run).SingleOrDefault(row=>row.Actor==actor).Monster;
    }
    public static (ushort Actor,LocalDungeonMonster Monster)? TrySourceBoss(LocalRaidSharedRun run)
    {
        if(run.Prepared is not {RaidType:7,StageIndex:1,Mode:LocalRaidMode.Guide,Dungeon:400001555}||run.Room.MapId!=400004368)return null;
        var matches=CurrentActors(run).Where(row=>row.Monster is {Type:3,Dummy:true,Code:109010898}&&!run.DeadActors.Contains(row.Actor)).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    public static ImmutableArray<(ushort Actor,LocalDungeonMonster Monster)> CurrentActors(LocalRaidSharedRun run)
    {
        int offset=0;foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {
            if(room==run.Room)return room.Monsters.Select((monster,index)=>(checked((ushort)(run.ActorFirst+offset+index)),monster)).ToImmutableArray();
            offset=checked(offset+room.Monsters.Length+room.Companions.Length);
        }
        return [];
    }
    public static bool IsBossAlive(LocalRaidSharedRun run)
    {
        if(!IsBossRun(run))return false;int offset=0;
        if(run.Prepared.Mode==LocalRaidMode.Guide&&TrySourceBoss(run) is not null)return true;
        foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {
            if(room==run.Room)return room.Monsters.Select((monster,index)=>(Monster:monster,Actor:checked((ushort)(run.ActorFirst+offset+index))))
                .Any(row=>row.Monster.Type==3&&!row.Monster.Dummy&&row.Monster.Code==109010898&&!run.DeadActors.Contains(row.Actor));
            offset=checked(offset+room.Monsters.Length+room.Companions.Length);
        }
        throw new InvalidDataException("Shared source: Ozma pattern eligibility needs its exact current generated scene");
    }
}
