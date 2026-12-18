using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalTownResourceTests
{
    // Synthetic texts and NKPI bytes. The grammar comes from fixed fae508c
    // TownCatalog and independently read town38/map resources; these are not captures.
    private const string Town = """
        [area]
        0 `synthetic/outdoor.map`
        [permission]
        [need level]
        1
        [/permission]
        `[normal]`
        [/area]
        [area]
        1 `synthetic/seria_room.map`
        [permission]
        [need level]
        1
        [/permission]
        `[gate]` 450 234
        [/area]
        """;
    private const string Outdoor = """
        [town movable area]
        10 196 90 142 38 2
        622 196 0 0 38 1
        1363 351 88 19 38 3
        [quest condition]
        3155
        [/quest condition]
        [/town movable area]
        [virtual movable area]
        10 196 2670 142
        [/virtual movable area]
        """;
    private const string Room = """
        [import script]
        `Common/Gate_Seria.map`
        [town movable area]
        858 103 30 300 38 0 433 311 0 0 39 0 433 311 0 0 -1 -1
        [/town movable area]
        """;
    private const string BridgeArea = """

        [area]
        3 `synthetic/bridge.map`
        [permission]
        [need level]
        1
        [need quest]
        3155
        [/need quest]
        [/permission]
        `[normal]`
        [/area]
        """;
    private const string HendonTown = """
        [area]
        0 `synthetic/hendon.map`
        [permission]
        [need level]
        17
        [need quest]
        3156
        [/need quest]
        [/permission]
        `[dungeon gate]` 102
        [/area]
        """;
    private const string Bridge = """
        [town movable area]
        116 134 120 40 38 0
        730 322 100 80 39 0
        [quest condition]
        3156
        [/quest condition]
        [/town movable area]
        """;
    private const string Hendon = """
        [town movable area]
        210 100 240 60 38 3
        [/town movable area]
        """;
    private const string HendonLocalAreas = """

        [area]
        1 `synthetic/hendon_city.map`
        [permission]
        [need level]
        17
        [need quest]
        3156
        [/need quest]
        [/permission]
        `[normal]`
        [/area]
        [area]
        2 `synthetic/backstreet_1.map`
        [permission]
        [need level]
        17
        [need quest]
        3156
        [/need quest]
        [/permission]
        `[normal]`
        [/area]
        [area]
        3 `synthetic/backstreet_2.map`
        [permission]
        [need level]
        17
        [need quest]
        3156
        [/need quest]
        [/permission]
        `[normal]`
        [/area]
        [area]
        4 `synthetic/moonlight_bar.map`
        [permission]
        [need level]
        17
        [need quest]
        3156
        [/need quest]
        [/permission]
        `[normal]`
        [/area]
        """;
    private const string HendonLocalMap = """
        [town movable area]
        1259 134 130 30 39 1
        [quest condition]
        3186
        [/quest condition]
        1223 483 100 19 41 3
        [quest condition]
        3223
        [/quest condition]
        10 50 90 440 39 3 210 100 240 60 38 3 3502 50 90 440 40 0 2355 131 130 30 89 0
        [/town movable area]
        [town movable area with animation]
        [movable area]
        [area]
        546 129 100 30
        [move town]
        38 1
        [basic animation]
        `synthetic/seria_basic.ani`
        [draw layer]
        `[bottom]`
        [/movable area]
        [/town movable area with animation]
        [virtual movable area]
        1732 147 145 60
        [quest condition]
        10100
        [/quest condition]
        [/virtual movable area]
        [popup window areas]
        [window area]
        [area]
        1758 125 100 30
        [popup window]
        `enter training room`
        [/window area]
        [/popup window areas]
        """;
    private static readonly IReadOnlyDictionary<ushort, string> HendonMaps = new Dictionary<ushort, string>
    {
        [1] = "[town movable area]\n380 336 157 31 39 0\n[/town movable area]",
        [2] = "[town movable area]\n170 338 157 31 39 3 589 180 100 31 39 4 157 163 80 30 46 0\n[quest condition]\n3428\n[/quest condition]\n[/town movable area]",
        [3] = "[town movable area]\n10 180 90 150 39 5 542 146 130 60 39 2 1263 180 90 150 39 0\n[/town movable area]",
        [4] = "[town movable area]\n383 352 110 40 39 2\n[/town movable area]"
    };
    internal static LocalTownRoutes ConnectionRoutes()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,
        bridgeMap:Bridge,hendonTownDefinition:HendonTown,hendonMap:Hendon);
    internal static LocalTownRoutes HendonRoutes()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,
        bridgeMap:Bridge,hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:HendonLocalMap,hendonAreaMaps:HendonMaps);
    private const string WestRoom = "[town movable area]\n858 103 30 300 38 0 433 311 0 0 39 0 433 311 0 0 40 0 433 311 0 0 -1 -1\n[/town movable area]";
    private static string WestTownDefinition => string.Join("\n", new (int Area,int Level,int Quest,string Map)[]
    {
        (0,17,3156,"west"),(1,17,3156,"west_post"),(2,17,3156,"magicguild"),
        (3,17,3159,"west_d"),(4,24,3194,"west_post_d")
    }.Select(row=>$"[area]\n{row.Area} `synthetic/{row.Map}.map`\n[permission]\n[need level]\n{row.Level}\n[need quest]\n{row.Quest}\n[/need quest]\n[/permission]\n`[normal]`\n[/area]"));
    // Independent synthetic texts use the actual directed PVF destinations and
    // permission IDs. They are not captured client frames or embedded PVF assets.
    private static readonly IReadOnlyDictionary<ushort,string> WestMaps = new Dictionary<ushort,string>
    {
        [0]="[town movable area]\n1013 139 99 50 40 2 1469 464 100 50 40 3 10 50 90 440 39 0 507 464 100 50 40 1\n[/town movable area]\n[town movable area with animation]\n[movable area]\n[area]\n473 127 100 30\n[move town]\n38 1\n[/movable area]\n[/town movable area with animation]\n[virtual movable area]\n183 388 99 50\n[quest condition]\n3161\n[/quest condition]\n[/virtual movable area]",
        [1]="[town movable area]\n1613 109 99 30 40 3 1936 167 90 200 40 4 1066 97 99 30 40 0\n[/town movable area]",
        [2]="[town movable area]\n435 339 99 30 40 0\n[/town movable area]",
        [3]="[town movable area]\n58 67 90 50 40 0 1090 155 23 170 40 7 231 318 90 50 40 1\n[/town movable area]",
        [4]="[town movable area]\n2 205 90 220 40 1 1094 237 30 220 -1 -1\n[/town movable area]"
    };
    internal static LocalTownRoutes WestRoutes()=>ParseWest();
    private const string WarpSource = "\n[town movable area with animation]\n[movable area]\n[area]\n363 327 150 40\n[is seria room warp]\n1\n[/movable area]\n[/town movable area with animation]";
    private const string TeachingTownDefinition = """
        [area]
        0 `synthetic/teaching_gate.map` `[gate]` 474 234
        [/area]
        [area]
        1 `synthetic/teaching.map`
        [permission]
        [need level]
        17
        [/permission]
        `[normal]`
        [/area]
        [area]
        2 `synthetic/teaching_inner.map`
        [permission]
        [need level]
        17
        [/permission]
        `[normal]`
        [/area]
        [area]
        3 `synthetic/teaching_dungeon.map`
        [permission]
        [need level]
        95
        [/permission]
        `[dungeon gate]` 202
        [/area]
        [disable save point]
        """;
    private const string TeachingMap = "[town movable area]\n340 341 100 50 117 2 1045 163 50 100 38 1\n[/town movable area]";
    private const string WarpXui = """
        <ROOT><CONTROL>
        <CNButton ID="STR:TeleportBtn0" townIndex="NUM:38" areaIndex="NUM:5" requireLevel="NUM:60" clearQuest="NUM:0" townXPos="NUM:530" townYPos="NUM:237" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn1" townIndex="NUM:40" areaIndex="NUM:4" requireLevel="NUM:50" clearQuest="NUM:0" townXPos="NUM:506" townYPos="NUM:268" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn5" townIndex="NUM:76" areaIndex="NUM:0" requireLevel="NUM:95" clearQuest="NUM:12121" townXPos="NUM:1040" townYPos="NUM:320" townAreaWidth="NUM:20" townAreaHeight="NUM:20" />
        <CNButton ID="STR:TeleportBtn7" townIndex="NUM:125" areaIndex="NUM:0" requireLevel="NUM:100" clearQuest="NUM:8717" townXPos="NUM:500" townYPos="NUM:330" townAreaWidth="NUM:200" townAreaHeight="NUM:80" localizeType="STR:chn" />
        <CNButton ID="STR:TeleportBtn3" townIndex="NUM:39" areaIndex="NUM:2" requireLevel="NUM:40" clearQuest="NUM:0" townXPos="NUM:355" townYPos="NUM:204" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn2" townIndex="NUM:39" areaIndex="NUM:0" requireLevel="NUM:0" clearQuest="NUM:10100" townXPos="NUM:1737" townYPos="NUM:245" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn4" townIndex="NUM:38" areaIndex="NUM:0" requireLevel="NUM:0" clearQuest="NUM:0" townXPos="NUM:570" townYPos="NUM:172" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn6" townIndex="NUM:117" areaIndex="NUM:1" requireLevel="NUM:0" clearQuest="NUM:8927" townXPos="NUM:758" townYPos="NUM:228" townAreaWidth="NUM:200" townAreaHeight="NUM:80" localizeType="STR:chn" />
        </CONTROL></ROOT>
        """;
    internal static LocalTownRoutes SeriaWarpRoutes()=>ParseSeriaWarp();
    private static LocalTownRoutes ParseSeriaWarp(string xui=WarpXui,string? room=null,
        string teaching=TeachingTownDefinition,string map=TeachingMap)=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,room??Room+WarpSource,
        bridgeMap:Bridge,hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:HendonLocalMap,hendonAreaMaps:HendonMaps,
        xui:xui,teachingTownDefinition:teaching,teachingMap:map);
    private static LocalTownRoutes ParseWest(string? definition=null,IReadOnlyDictionary<ushort,string>? maps=null,
        string room=WestRoom,string hendon=HendonLocalMap)=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,room,
        bridgeMap:Bridge,hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:hendon,hendonAreaMaps:HendonMaps,
        westTownDefinition:definition??WestTownDefinition,westAreaMaps:maps??WestMaps);
    internal static LocalCharacter ConnectionCharacter(byte level,params ushort[] cleared)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        return new(1,0,"TOWNGATE",0,level,1,0,template.Stats,38,0,1605,337,5,0,template.SourceHash)
        {Gameplay=LocalGameplayProfile.Empty with {Quests=LocalQuestState.Empty with {Cleared=cleared.ToImmutableDictionary(id=>id,_=>(byte)1)}}};
    }

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is {Length:>0} pvf && Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is {Length:>0} profile)
            yield return ("110CN Saint Land Q12412 actual routes preserve opening and closing conditions",()=>SaintLandStoryRoute(pvf,profile));
        yield return ("NPC area move prepares role targets and native minimap arrivals without granting ordinary roads", NpcAreaMoves);
        yield return ("NPC area move isolates missing ambiguous conditional and unqualified destinations", NpcAreaMoveRefusals);
        yield return ("110CN NPC area move never substitutes Seria for missing or ambiguous ordinary navigation", OrdinaryNpcMoveWithoutNavigation);
        yield return ("NPC area move honors quest visibility for both the source and the return destination", NpcAreaMoveVisibility);
        yield return ("110CN B11 town travel rejects a missing event destination NPC",()=>EventNpcMove(false,false));
        yield return ("110CN B11 town travel rejects a missing event departure NPC",()=>EventNpcMove(true,false));
        yield return ("110CN B11 town travel does not infer an event NPC from a different phase",()=>EventNpcMove(false,true));
        yield return ("110CN B11 town travel preserves common and quest-selected NPC placements",SharedEventNpcMoves);
        yield return ("110CN B11 town travel keeps ambiguous NPC placements closed in relaxed mode",DuplicateNpcMove);
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))
            &&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")))
            yield return ("110CN Dr Li NPC area move accepts both native destinations with their own area permissions", DrLiAreaMoves);
        foreach(var test in TownRouteCatalogTests.Cases()) yield return test;
        yield return ("Synthetic town resources: known edges native limits and room fallback without inferred collision", Boundaries);
        yield return ("Synthetic town resource parser rejects missing ambiguous conditional and truncated definitions", InvalidDefinitions);
        yield return ("Synthetic town PVF startup bounded reads immutable cache hashes and no missing-resource fallback", ProviderStartup);
        yield return ("Town bridge and Hendon routes require completed PVF area and gate quests without inferred collision", ConnectionQualifications);
        yield return ("Town connection resources reject missing ambiguous and alternative quest gates", InvalidConnectionDefinitions);
        yield return ("Town Hendon local directed routes and animated shared room preserve level and completed quest permissions", HendonQualifications);
        yield return ("Town Hendon resource preparation rejects missing maps ambiguous routes and malformed animated room entries", InvalidHendonDefinitions);
        yield return ("Town Hendon PVF startup probes every used map and retains immutable routes after provider disposal", HendonProviderStartup);
        yield return ("Town West Coast directed routes preserve per-area completed quests without virtual gate permissions", WestQualifications);
        yield return ("Town West Coast preparation rejects missing maps links room returns and conflicting permissions", InvalidWestDefinitions);
        yield return ("Town West Coast PVF startup probes all supported maps once and remains immutable", WestProviderStartup);
        yield return ("Seria warp XUI qualification rectangles and Wuling return stay separate from ordinary roads", SeriaWarpQualifications);
        yield return ("Seria warp resource parser rejects missing duplicate malformed and unsupported controls", InvalidSeriaWarpDefinitions);
    }
    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("Actual readonly NPC area move support soldier honors unlock and native roundtrip arrivals", ActualNpcAreaMoves);
        yield return ("Actual readonly town PVF index maps and ordinary room route preparation", ActualResources);
    }
    private static LocalTownPoint Point(ushort area, ushort x, ushort y, byte direction = 5) => new(38, area, x, y, direction);

    private static Task SeriaWarpQualifications()
    {
        AssertSeriaWarps(SeriaWarpRoutes());
        var levelGate=ParseSeriaWarp(WarpXui.Replace("requireLevel=\"NUM:0\"","requireLevel=\"NUM:23\"",StringComparison.Ordinal));
        var actor=ConnectionCharacter(22,3156,10100,8927);
        Check.True(!levelGate.AllowsSeriaWarp(actor,Point(1,866,228),new(117,1,898,255,5),5));
        Check.True(levelGate.AllowsSeriaWarp(actor with {Level=23},Point(1,866,228),new(117,1,898,255,5),5));
        Check.True(!HendonRoutes().AllowsSeriaWarp(actor,Point(1,866,228),new(39,0,1769,269,5),5),"No XUI never grants a menu warp");
        AssertSeriaWarps(ParseSeriaWarp(WarpXui+'\0'));
        return Task.CompletedTask;
    }
    private static void AssertSeriaWarps(LocalTownRoutes routes)
    {
        AssertSeriaWarpMenuRules(routes);
        // Only the historical focused parser deliberately selects117/1.
        foreach(ushort area in new ushort[]{0,2,3,4})
        {Check.True(!routes.AllowsPosition(117,area,100,100,100));Check.True(routes.DungeonGate(117,area) is null);Check.True(routes.RoomEntry(117,area,100) is null);}
    }
    private static void AssertCatalogSeriaWarps(LocalTownRoutes routes)
    {
        AssertSeriaWarpMenuRules(routes,catalog:true);
        Check.True(routes.TownCount>0,"Provider preparation uses the complete catalog");
        // These fixture maps were not supplied. Their refusal is tied to each
        // missing resource, rather than a whitelist of teaching areas.
        foreach(var (area,path) in new (ushort,string)[]{(0,"teaching_gate"),(2,"teaching_inner"),(3,"teaching_dungeon")})
        {
            Check.True(routes.CatalogGaps.Any(gap=>gap.Town==117 && gap.Area==area
                && gap.Path.Equals("map/synthetic/"+path+".map",StringComparison.OrdinalIgnoreCase)));
            Check.True(!routes.AllowsPosition(ConnectionCharacter(100),new(117,area,100,100,5)));
        }
    }
    private static void AssertSeriaWarpMenuRules(LocalTownRoutes routes,bool catalog=false)
    {
        var actor=ConnectionCharacter(22,3156,10100,8927);
        var source=Point(1,866,228);
        foreach(var (town,area,x,y,kind,quest) in new (ushort,ushort,ushort,ushort,byte,ushort)[]
            {(39,0,1737,245,5,10100),(38,0,570,172,6,0),(117,1,758,228,5,8927)})
        {
            var first=new LocalTownPoint(town,area,x,y,5);
            var last=first with {X=(ushort)(x+199),Y=(ushort)(y+79)};
            Check.True(routes.AllowsSeriaWarp(actor,source,first,kind));Check.True(routes.AllowsSeriaWarp(actor,source,last,kind));
            foreach(var outside in new[]{first with {X=(ushort)(x-1)},first with {Y=(ushort)(y-1)},first with {X=(ushort)(x+200)},first with {Y=(ushort)(y+80)}})
                Check.True(!routes.AllowsSeriaWarp(actor,source,outside,kind),"Warp destination uses the XUI rectangle, including exclusive upper edges");
            foreach(byte wrong in new byte[]{0,1,4,kind==5?(byte)6:(byte)5,7,255})
                Check.True(!routes.AllowsSeriaWarp(actor,source,first,wrong));
            Check.True(!routes.AllowsSeriaWarp(actor,Point(0,866,228),first,kind));
            Check.True(!routes.AllowsSeriaWarp(actor,source with {Direction=8},first,kind));
            Check.True(!routes.AllowsSeriaWarp(actor,source,first with {Direction=8},kind));
            if(quest==0)continue;
            var denied=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                {Cleared=actor.Gameplay.Quests.Cleared.SetItem(quest,0),Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest,new("synthetic",[0],ImmutableHashSet<string>.Empty))}}};
            Check.True(!routes.AllowsSeriaWarp(denied,source,first,kind),"Zero clearflag and an unclaimed completed objective never grant warp");
            var nonzero=denied with {Gameplay=denied.Gameplay with {Quests=denied.Gameplay.Quests with {Cleared=denied.Gameplay.Quests.Cleared.SetItem(quest,2)}}};
            Check.True(routes.AllowsSeriaWarp(nonzero,source,first,kind));
        }
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(16,3156,10100,8927),source,new(117,1,898,255,5),5));
        Check.True(routes.AllowsSeriaWarp(ConnectionCharacter(17,3156,10100,8927),source,new(117,1,898,255,5),5));
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(22,10100,8927),source,new(39,0,1769,269,5),5),"Menu quest does not replace target-area quest3156");
        var ordinary=ConnectionCharacter(22,3156);
        if(catalog)ordinary=ordinary with{Town=38,Area=1,RoomReturnPoint=new(39,0,596,144,5)};
        Check.True(routes.AllowsTransition(ordinary,source,new(39,0,1769,269,5)),"The remembered ordinary room exit does not inherit menu quest10100");
        Check.True(!routes.AllowsSeriaWarp(actor,source with {X=32768},new(117,1,898,255,5),5));
        foreach(var unsupported in new[]{new LocalTownPoint(39,3,355,204,5),new LocalTownPoint(117,2,758,228,5),new LocalTownPoint(38,5,530,237,5)})
            Check.True(!routes.AllowsSeriaWarp(actor with {Level=100},source,unsupported,5));
        Check.True(!routes.AllowsTransition(actor,source,new(117,1,898,255,5)),"Menu does not add an ordinary road");
        Check.True(routes.AllowsTransition(actor,new(117,1,1045,163,5),Point(1,450,234)));
        Check.True(!routes.AllowsTransition(actor,new(117,1,1045,163,5),Point(0,570,172)));
        Check.Equal(Point(1,450,234),routes.RoomEntry(117,1,17));Check.True(routes.RoomEntry(117,1,16) is null);
        Check.True(!routes.IsRoom(117,1) && !routes.RecordsRoomReturnFrom(117,1));
        Check.True(routes.RecordsRoomReturnFrom(38,0) && routes.RecordsRoomReturnFrom(39,0));
    }
    private static void AssertAdditionalSeriaWarps(LocalTownRoutes routes)
    {
        var source=Point(1,866,228);
        foreach(var row in new (ushort Town,ushort Area,ushort X,ushort Y,ushort Width,ushort Height,byte Level,ushort Quest,byte Kind)[]
            {(38,5,530,237,200,80,60,3280,5),(40,4,506,268,200,80,50,3194,5),
             (76,0,1040,320,20,20,95,12121,6),(125,0,500,330,200,80,100,8717,5)})
        {
            var qualified=ConnectionCharacter(row.Level,row.Quest);
            var first=new LocalTownPoint(row.Town,row.Area,row.X,row.Y,5);
            Check.True(routes.AllowsSeriaWarp(qualified,source,first,row.Kind));
            Check.True(routes.AllowsSeriaWarp(qualified,source,first with {X=(ushort)(row.X+row.Width-1),Y=(ushort)(row.Y+row.Height-1)},row.Kind));
            Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter((byte)(row.Level-1),row.Quest),source,first,row.Kind));
            Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(row.Level),source,first,row.Kind));
            Check.True(!routes.AllowsSeriaWarp(qualified,source,first with {X=(ushort)(row.X+row.Width)},row.Kind));
            Check.True(!routes.AllowsSeriaWarp(qualified,source,first,row.Kind==5?(byte)6:(byte)5));
            Check.True(!routes.AllowsTransition(qualified,source,first),"Menu visibility does not create an ordinary exit without remembered regional authority");
        }
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(100),source,new(133,0,500,330,5),5),
            "Event368 target133 has no current town resource and is not an ordinary menu grant");
    }
    private static void AssertActualSeriaWarps(LocalTownRoutes routes)
    {
        // Full catalog uses all declared areas; focused synthetic exclusions
        // in AssertSeriaWarps are not a production whitelist.
        AssertSeriaWarpMenuRules(routes,catalog:true);
        AssertAdditionalSeriaWarps(routes);
        var airshipActor=ConnectionCharacter(100,12121);
        var airship=new LocalTownPoint(76,0,2258,295,5);var airshipRoom=Point(1,450,210);
        Check.True(routes.AllowsTransition(airshipActor,airship,airshipRoom));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(94,12121),airship,airshipRoom));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(100),airship,airshipRoom));
        Check.True(!routes.AllowsTransition(airshipActor,airship,airshipRoom with {X=451}));
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(airshipActor with {Town=76,Area=0}));
        var transportActor=ConnectionCharacter(100,12121,3427,3194,3515,3616,12102,12122,12126,12185,12143,12177,12172,12196,6071,3280);
        foreach(var destination in new[]{new LocalTownPoint(40,4,460,250,5),new(6,0,2782,230,5),new(11,1,315,215,5),
            new(6,5,271,247,5),new(80,1,379,258,5),new(80,1,221,188,5),new(38,5,226,323,5),new(78,0,1048,334,5)})
        {
            Check.True(routes.AllowsTransition(transportActor,airship,destination),$"Actual transport {destination}");
            var adjacent=destination with {X=(ushort)(destination.X+1)};
            Check.Equal(destination.Town==78,routes.AllowsTransition(transportActor,airship,adjacent));
        }
        Check.True(!routes.AllowsTransition(transportActor,airship,new(6,3,1668,213,5)),"Dock phase3 no longer selects pre-recovery Gent");
        Check.True(!routes.AllowsTransition(ConnectionCharacter(95,12121,12102,12122),airship,new(6,5,271,247,5)));
        var actor=ConnectionCharacter(22,3156,10100,8927);
        var source=Point(1,866,228);var wuling=new LocalTownPoint(117,1,898,255,5);
        Check.True(routes.AllowsSeriaWarp(ConnectionCharacter(40,3156),source,new(39,2,499,209,5),5));
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(39,3156),source,new(39,2,499,209,5),5));
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(40),source,new(39,2,499,209,5),5));
        Check.True(routes.AllowsSeriaWarp(actor,source,new(39,0,1769,269,5),5));
        Check.True(routes.AllowsSeriaWarp(actor,source,new(38,0,598,241,5),6));
        Check.True(routes.AllowsSeriaWarp(actor,source,wuling,5));
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(22,10100,8927),source,new(39,0,1769,269,5),5));
        Check.True(!routes.AllowsSeriaWarp(ConnectionCharacter(16,3156,10100,8927),source,wuling,5));
        Check.True(!routes.AllowsSeriaWarp(actor,source,wuling,0) && !routes.AllowsSeriaWarp(actor,source,new(38,0,598,241,5),5));
        Check.True(!routes.AllowsTransition(actor,source,wuling),"Menu availability does not create an ordinary room exit");
        var wulingActor=actor with {Town=117,Area=1,X=898,Y=255};
        Check.True(routes.AllowsTransition(wulingActor,wuling,Point(1,450,234)));
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(wulingActor));
        Check.True(!routes.IsRoom(117,1) && !routes.RecordsRoomReturnFrom(117,1));
    }
    private static Task InvalidSeriaWarpDefinitions()
    {
        foreach(string bad in new[]{WarpXui.Replace("TeleportBtn2","MissingBtn2",StringComparison.Ordinal),
            WarpXui.Replace("TeleportBtn3","MissingBtn3",StringComparison.Ordinal),
            WarpXui.Replace("</CONTROL>","<CNButton ID=\"STR:TeleportBtn2\" /></CONTROL>",StringComparison.Ordinal),
            WarpXui.Replace("<CNButton","<IControl",StringComparison.Ordinal),WarpXui.Replace("TeleportBtn2","TeleportBtn2x",StringComparison.Ordinal),
            WarpXui.Replace("NUM:39","NUM:40",StringComparison.Ordinal),WarpXui.Replace("STR:chn","STR:kor",StringComparison.Ordinal),
            WarpXui.Replace(" townAreaHeight=\"NUM:80\"","",StringComparison.Ordinal),
            WarpXui.Replace("<ROOT>","<WRONG>",StringComparison.Ordinal).Replace("</ROOT>","</WRONG>",StringComparison.Ordinal),
            WarpXui.Replace("NUM:1737","NUM:17\0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(bad));
        foreach(string value in new[]{"STR:0","NUM:-1","NUM:+1","NUM: 0","NUM:0x10","NUM:","NUM:4294967295"})
            Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(WarpXui.Replace("requireLevel=\"NUM:0\"",$"requireLevel=\"{value}\"",StringComparison.Ordinal)));
        foreach(var (field,value) in new[]{("requireLevel","256"),("clearQuest","30000"),("townAreaWidth","0"),("townAreaHeight","0"),("townXPos","32767"),("townYPos","32767")})
        {
            string changed=System.Text.RegularExpressions.Regex.Replace(WarpXui,field+"=\"NUM:\\d+\"",field+"=\"NUM:"+value+"\"");
            Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(changed));
        }
        Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(room:Room));
        Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(room:(Room+WarpSource).Replace("[is seria room warp]\n1","[is seria room warp]\n0",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(room:(Room+WarpSource).Replace("[is seria room warp]\n1","[is seria room warp]\n1\n[is seria room warp]\n1",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(map:TeachingMap.Replace("38 1","38 0",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>ParseSeriaWarp(teaching:TeachingTownDefinition.Replace("1 `synthetic/teaching.map`","5 `synthetic/teaching.map`",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,xui:WarpXui));
        return Task.CompletedTask;
    }

    private static void AddSeriaResources(Dictionary<string,string> rows)
    {
        rows["list/town.lst"]+=" 117 `Town/teaching.twn`";
        rows["Town/teaching.twn"]=TeachingTownDefinition;rows["map/synthetic/teaching.map"]=TeachingMap;
        rows["UI/WarpGate/WarpGate.xui"]=WarpXui;
        rows["map/synthetic/seria_room.map"]+=WarpSource;
    }

    private static Task Boundaries()
    {
        var routes = LocalTownRoutes.Parse(Town, Outdoor, Room);
        Check.Equal(2, routes.Prepare()); Check.Equal(0, routes.ResourceProbes.Length);
        Check.True(routes.IsRoom(38, 1)); Check.True(!routes.IsRoom(38, 0) && !routes.IsRoom(39, 1) && !routes.IsRoom(38, 2));
        Check.Equal(Point(1, 450, 234), routes.RoomEntryPoint);
        Check.Equal(Point(1,450,234),routes.RoomEntry(38,1));
        Check.True(routes.RoomEntry(38,0) is null && routes.RoomEntry(39,1) is null);
        Check.Equal(Point(0, 433, 311), routes.RoomExit(38, 1, 1));
        Check.True(routes.RoomExit(38, 0, 1) is null && routes.RoomExit(39, 1, 1) is null && routes.RoomExit(38, 1, 0) is null);
        foreach (ushort area in new ushort[] { 0, 1 })
        {
            Check.True(routes.AllowsPosition(38, area, 1, 0, 0));
            Check.True(routes.AllowsPosition(38, area, 1, 32767, 32767));
            Check.True(!routes.AllowsPosition(38, area, 1, 32768, 0));
            Check.True(!routes.AllowsPosition(38, area, 1, 0, 65535));
            Check.True(!routes.AllowsPosition(38, area, 0, 433, 311));
        }
        // Independently observed body-only C2S36 used room873/253, not the login gate450/234.
        Check.True(routes.AllowsTransition(Point(0, 519, 247), Point(1, 873, 253), 1));
        Check.True(routes.AllowsTransition(Point(1, 873, 253), Point(0, 433, 311), 1));
        Check.True(routes.AllowsTransition(Point(1, 0, 0), Point(0, 32767, 32767, 7), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), Point(0, 519, 247), 1));
        Check.True(!routes.AllowsTransition(Point(1, 450, 234), Point(2, 433, 311), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), new(39, 1, 450, 234, 5), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311, 8), Point(1, 450, 234), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), Point(1, 450, 234, 8), 1));
        Check.True(!routes.AllowsTransition(Point(0, 65535, 311), Point(1, 450, 234), 1));
        Check.True(!routes.AllowsTransition(Point(0, 433, 311), Point(1, 65535, 234), 1));
        var changed = LocalTownRoutes.Parse(Town.Replace("[need level]\n1", "[need level]\n2", StringComparison.Ordinal),
            Outdoor, Room.Replace("433 311", "401 299", StringComparison.Ordinal));
        Check.True(!changed.AllowsPosition(38, 1, 1, 450, 234)); Check.True(changed.AllowsPosition(38, 1, 2, 450, 234));
        Check.Equal(Point(0, 401, 299), changed.RoomExit(38, 1, 2));
        return Task.CompletedTask;
    }

    private static Task InvalidDefinitions()
    {
        foreach (string definition in new[] { "", Town + Town, Town.Replace("[need level]", "[unknown level]", StringComparison.Ordinal),
                     Town.Replace("[need level]\n1", "[need level]\n256", StringComparison.Ordinal),
                     Town.Replace("[permission]", "[permission]\n[need quest]\n42", StringComparison.Ordinal),
                     Town.Replace("[permission]", "[permission]\n  [need quest]\n42", StringComparison.Ordinal),
                     Town.Replace("synthetic/seria_room.map", "../seria_room.map", StringComparison.Ordinal),
                     Town.Replace("`[gate]` 450 234", "`[gate]` 65535 234", StringComparison.Ordinal),
                     Town.Replace("`[gate]` 450 234", "`[normal]`", StringComparison.Ordinal) })
            Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(definition, Outdoor, Room));
        foreach (string outdoor in new[] { "", Outdoor.Replace("38 1", "38 2", StringComparison.Ordinal),
                     Outdoor.Replace("38 1", "38 1\n[quest condition]\n42\n[/quest condition]", StringComparison.Ordinal),
                     Outdoor.Replace("622 196 0 0 38 1", "622 196 0 0 38", StringComparison.Ordinal), Outdoor + Outdoor })
            Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, outdoor, Room));
        foreach (string room in new[] { "", Room.Replace("-1 -1", "", StringComparison.Ordinal),
                     Room.Replace("38 0 433 311 0 0", "38 0 433 311 1 0", StringComparison.Ordinal),
                     Room.Replace("38 0 433 311 0 0", "38 0 65535 311 0 0", StringComparison.Ordinal),
                     Room.Replace("39 0 433 311 0 0", "38 0 401 299 0 0", StringComparison.Ordinal),
                     Room.Replace("-1 -1", "1 2 -1 -1", StringComparison.Ordinal), Room + Room })
            Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, Outdoor, room));
        Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(new string('x', 1024 * 1024 + 1), Outdoor, Room));
        Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, new string('x', 1024 * 1024 + 1), Room));
        Check.Throws<InvalidDataException>(() => LocalTownRoutes.Parse(Town, Outdoor, new string('x', 1024 * 1024 + 1)));
        return Task.CompletedTask;
    }

    private static void AssertConnection(LocalTownRoutes routes, bool sharedRoom = false,int? expectedHendonGate=null)
    {
        var character=ConnectionCharacter(20,3155,3156);
        var outdoor=Point(0,1605,337);var bridge=Point(3,176,154);var hendon=new LocalTownPoint(39,0,300,130,5);
        foreach(var (from,to) in new[]{(outdoor,bridge),(bridge,outdoor),(bridge,hendon),(hendon,bridge)})
        {
            Check.True(routes.AllowsTransition(character,from,to));
            Check.True(!routes.AllowsTransition(from,to,20),"Level alone cannot establish quest qualification");
        }
        Check.True(!routes.IsRoom(39,0) && !routes.IsRoom(39,1));
        Check.Equal(sharedRoom ? Point(1,450,234) : null,routes.RoomEntry(39,20));
        Check.Equal(expectedHendonGate,routes.DungeonGate(39,0));Check.True(!routes.AllowsPosition(39,0,20,300,130));
        Check.True(!routes.AllowsTransition(character,outdoor,hendon));
        Check.True(!routes.AllowsTransition(character,hendon,new(39,1,300,130,5)));
        Check.True(!routes.AllowsTransition(character,bridge,new(39,0,32768,130,5)));
        Check.True(!routes.AllowsTransition(character,bridge,new(39,0,300,130,8)));
        Check.True(routes.AllowsTransition(ConnectionCharacter(1,3155),outdoor,bridge));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(20),outdoor,bridge));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(20,3155),bridge,hendon));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(16,3155,3156),bridge,hendon));
        Check.True(routes.AllowsTransition(ConnectionCharacter(17,3155,3156),bridge,hendon));
        var active=new LocalActiveQuest("synthetic",[0],ImmutableHashSet<string>.Empty);
        var unclaimed=ConnectionCharacter(20,3155);
        unclaimed=unclaimed with {Gameplay=unclaimed.Gameplay with {Quests=unclaimed.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3156,active)}}};
        Check.True(!routes.AllowsTransition(unclaimed,bridge,hendon),"Active Remaining=0 is not cleared");
        var nonzero=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.SetItem(3156,2)}}};
        Check.True(routes.AllowsTransition(nonzero,bridge,hendon));
        var zero=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.SetItem(3155,0)}}};
        Check.True(!routes.AllowsTransition(zero,outdoor,bridge));
    }
    private static Task ConnectionQualifications()
    {
        var routes=ConnectionRoutes();Check.Equal(4,routes.Prepare());AssertConnection(routes);
        return Task.CompletedTask;
    }
    private static Task InvalidConnectionDefinitions()
    {
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,bridgeMap:Bridge,hendonTownDefinition:HendonTown));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,hendonTownDefinition:HendonTown,hendonMap:Hendon));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,bridgeMap:Bridge,hendonTownDefinition:HendonTown,hendonMap:Hendon));
        foreach(string bridge in new[]{Bridge.Replace("39 0","39 1",StringComparison.Ordinal),
            Bridge.Replace("3156","3156 3155",StringComparison.Ordinal),Bridge.Replace("[/quest condition]","",StringComparison.Ordinal),
            Bridge.Replace("[/town movable area]","730 322 100 80 39 0\n[/town movable area]",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,bridgeMap:bridge,hendonTownDefinition:HendonTown,hendonMap:Hendon));
        foreach(string area in new[]{BridgeArea.Replace("3155","0",StringComparison.Ordinal),BridgeArea.Replace("3155","30000",StringComparison.Ordinal),
            BridgeArea.Replace("3155","3155 3156",StringComparison.Ordinal),BridgeArea.Replace("need quest","need quest or",StringComparison.Ordinal),
            BridgeArea.Replace("[/need quest]","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town+area,Outdoor,Room,bridgeMap:Bridge,hendonTownDefinition:HendonTown,hendonMap:Hendon));
        return Task.CompletedTask;
    }

    private static void AssertHendon(LocalTownRoutes routes,bool west=false,int? expectedGate=null,bool catalog=false)
    {
        var qualified = ConnectionCharacter(22,3156,3186);
        LocalTownPoint HendonPoint(ushort area) => new(39,area,300,250,5);
        foreach (ushort area in new ushort[] { 0,1,2,3,4 })
        {
            var point = HendonPoint(area);
            Check.True(!routes.IsRoom(39,area));
            Check.True(routes.AllowsPosition(qualified,point));
            Check.True(routes.AllowsPosition(ConnectionCharacter(17,3156),point));
            Check.True(!routes.AllowsPosition(ConnectionCharacter(16,3156),point));
            Check.True(!routes.AllowsPosition(ConnectionCharacter(22),point));
            Check.True(!routes.AllowsPosition(39,area,22,point.X,point.Y));
            var uncleared = qualified with { Gameplay=qualified.Gameplay with { Quests=qualified.Gameplay.Quests with
                {Cleared=qualified.Gameplay.Quests.Cleared.SetItem(3156,0),
                    Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3156,new("synthetic",[0],ImmutableHashSet<string>.Empty))} } };
            Check.True(!routes.AllowsPosition(uncleared,point),"Active Remaining=0 and a zero clear flag do not grant area entry");
        }
        foreach (var (from,to) in new (ushort,ushort)[] { (0,1),(1,0),(0,3),(3,0),(3,2),(2,3),(2,4),(4,2) })
            Check.True(routes.AllowsTransition(qualified,HendonPoint(from),HendonPoint(to)));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(22,3156),HendonPoint(0),HendonPoint(1)));
        Check.True(routes.AllowsTransition(ConnectionCharacter(22,3156),HendonPoint(1),HendonPoint(0)),"City exit does not inherit the incoming3186 condition");
        var nonzero = qualified with { Gameplay=qualified.Gameplay with { Quests=qualified.Gameplay.Quests with
            {Cleared=qualified.Gameplay.Quests.Cleared.SetItem(3156,2).SetItem(3186,2)} } };
        Check.True(routes.AllowsTransition(nonzero,HendonPoint(0),HendonPoint(1)));
        var invitationOnly=ConnectionCharacter(22,3156,10100);
        Check.True(!routes.AllowsTransition(invitationOnly,HendonPoint(0),HendonPoint(1)),"Training-room invitation is not a city permission");
        var activeCity=ConnectionCharacter(22,3156);
        activeCity=activeCity with {Gameplay=activeCity.Gameplay with {Quests=activeCity.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3186,new("synthetic",[0],ImmutableHashSet<string>.Empty))}}};
        Check.True(!routes.AllowsTransition(activeCity,HendonPoint(0),HendonPoint(1)));
        foreach (var (from,to) in new (ushort,ushort)[] { (0,0),(0,2),(0,4),(1,2),(2,0),(4,0) })
            Check.True(!routes.AllowsTransition(qualified,HendonPoint(from),HendonPoint(to)),"Only a declared directed route can pass");
        foreach (ushort town in west ? new ushort[] {41,89,5000} : new ushort[] {40,41,89,5000})
            Check.True(!routes.AllowsTransition(qualified,HendonPoint(0),new(town,0,450,234,5)));
        Check.True(!routes.AllowsPosition(ConnectionCharacter(100,3156,3332),new(39,5,300,250,5)));
        Check.Equal(expectedGate,routes.DungeonGate(39,0));
        Check.Equal(Point(1,450,234),routes.RoomEntry(39,17));
        Check.Equal(Point(1,450,234),routes.RoomEntry(39,0,17));
        foreach (ushort area in new ushort[] {1,2,3,4,5}) Check.True(routes.RoomEntry(39,area,22) is null);
        Check.True(routes.RoomEntry(39,16) is null);
        var room=Point(1,873,253);
        Check.True(routes.AllowsTransition(qualified,HendonPoint(0),room));
        Check.True(routes.AllowsTransition(catalog?qualified with{RoomReturnPoint=HendonPoint(0)}:qualified,room,HendonPoint(0)));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(22),HendonPoint(0),room));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(16,3156),room,HendonPoint(0)));
        Check.True(!routes.AllowsTransition(qualified,HendonPoint(1),room));
        Check.True(!routes.AllowsTransition(qualified,room,HendonPoint(1)));
    }

    private static Task HendonQualifications()
    {
        var routes=HendonRoutes();Check.Equal(8,routes.Prepare());AssertHendon(routes);
        var directed=new Dictionary<ushort,string>(HendonMaps) {[3]=HendonMaps[3].Replace("542 146 130 60 39 2","542 146 130 60 40 0",StringComparison.Ordinal)};
        var oneWay=LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,bridgeMap:Bridge,
            hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:HendonLocalMap,hendonAreaMaps:directed);
        var character=ConnectionCharacter(22,3156);
        Check.True(!oneWay.AllowsTransition(character,new(39,3,300,250,5),new(39,2,300,250,5)));
        Check.True(oneWay.AllowsTransition(character,new(39,2,300,250,5),new(39,3,300,250,5)));
        string conditional=HendonLocalMap.Replace("38 1\n[basic animation]","38 1\n[quest condition]\n3186\n[/quest condition]\n[basic animation]",StringComparison.Ordinal);
        var conditionalRoom=LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,bridgeMap:Bridge,
            hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:conditional,hendonAreaMaps:HendonMaps);
        Check.True(!conditionalRoom.AllowsTransition(character,new(39,0,578,166,7),Point(1,873,253)));
        Check.True(conditionalRoom.AllowsTransition(ConnectionCharacter(22,3156,3186),new(39,0,578,166,7),Point(1,873,253)));
        Check.True(conditionalRoom.RoomEntry(39,22) is null,"A level-only login gate cannot establish an extra completed quest");
        return Task.CompletedTask;
    }

    private static Task InvalidHendonDefinitions()
    {
        LocalTownRoutes Parse(string map, string room=Room, IReadOnlyDictionary<ushort,string>? maps=null) =>
            LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,room,bridgeMap:Bridge,
                hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:map,hendonAreaMaps:maps??HendonMaps);
        foreach (string map in new[]
        {
            HendonLocalMap.Replace("38 1\n[basic animation]","38 1 9\n[basic animation]",StringComparison.Ordinal),
            HendonLocalMap.Replace("546 129 100 30","546 129 100",StringComparison.Ordinal),
            HendonLocalMap.Replace("546 129 100 30","546 129 100 65535",StringComparison.Ordinal),
            HendonLocalMap.Replace("[move town]","[move town]\n38 1\n[move town]",StringComparison.Ordinal),
            HendonLocalMap.Replace("[/movable area]","",StringComparison.Ordinal),
            HendonLocalMap.Replace("[/town movable area with animation]","",StringComparison.Ordinal),
            HendonLocalMap.Replace("[/town movable area]","1259 134 130 30 39 1\n[/town movable area]",StringComparison.Ordinal)
        }) Check.Throws<InvalidDataException>(()=>Parse(map));
        Check.Throws<InvalidDataException>(()=>Parse(HendonLocalMap,Room.Replace("39 0 433 311 0 0","40 0 433 311 0 0",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Parse(HendonLocalMap,Room.Replace("39 0 433 311 0 0","39 0 433 311 0 0 39 0 401 299 0 0",StringComparison.Ordinal)));
        var missing=new Dictionary<ushort,string>(HendonMaps);missing.Remove(1);
        Check.Throws<InvalidDataException>(()=>Parse(HendonLocalMap,maps:missing));
        var extra=new Dictionary<ushort,string>(HendonMaps) {[5]="[town movable area]\n10 20 30 40 39 0\n[/town movable area]"};
        Check.Throws<InvalidDataException>(()=>Parse(HendonLocalMap,maps:extra));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town+BridgeArea,Outdoor,Room,bridgeMap:Bridge,
            hendonTownDefinition:HendonTown+HendonLocalAreas,hendonMap:HendonLocalMap));
        return Task.CompletedTask;
    }

    private static void AssertWest(LocalTownRoutes routes,bool catalog=false)
    {
        LocalTownPoint PointAt(ushort area)=>new(40,area,55,270,5);
        var qualified=ConnectionCharacter(24,3156,3159,3194);
        foreach(var (area,minimum,quest) in new (ushort,byte,ushort)[] {(0,17,3156),(1,17,3156),(2,17,3156),(3,17,3159),(4,24,3194)})
        {
            var point=PointAt(area);Check.True(routes.AllowsPosition(ConnectionCharacter(minimum,quest),point));
            Check.True(!routes.AllowsPosition(ConnectionCharacter((byte)(minimum-1),quest),point));
            Check.True(!routes.AllowsPosition(ConnectionCharacter(100),point));
            var zero=qualified with {Gameplay=qualified.Gameplay with {Quests=qualified.Gameplay.Quests with
                {Cleared=qualified.Gameplay.Quests.Cleared.SetItem(quest,0),Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest,new("synthetic",[0],ImmutableHashSet<string>.Empty))}}};
            Check.True(!routes.AllowsPosition(zero,point));Check.True(!routes.IsRoom(40,area));
            Check.True(routes.DungeonGate(40,area) is null);
        }
        var edges=new HashSet<(ushort,ushort)> {(0,1),(1,0),(0,2),(2,0),(0,3),(3,0),(1,3),(3,1),(1,4),(4,1)};
        for(ushort from=0;from<=4;from++)for(ushort to=0;to<=4;to++)
            Check.Equal(edges.Contains((from,to)),routes.AllowsTransition(qualified,PointAt(from),PointAt(to)));
        var hendon=new LocalTownPoint(39,0,3362,226,5);var basic=ConnectionCharacter(17,3156);
        Check.True(routes.AllowsTransition(basic,hendon,PointAt(0)));
        Check.True(routes.AllowsTransition(basic,PointAt(0),hendon));
        Check.True(!routes.AllowsTransition(basic,PointAt(0),PointAt(3)));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(23,3156,3194),PointAt(1),PointAt(4)));
        Check.True(!routes.AllowsTransition(ConnectionCharacter(24,3156),PointAt(1),PointAt(4)));
        var room=Point(1,873,253);
        Check.True(routes.AllowsTransition(basic,PointAt(0),room));
        Check.True(routes.AllowsTransition(catalog?basic with{RoomReturnPoint=PointAt(0)}:basic,room,PointAt(0)));
        Check.Equal(Point(1,450,234),routes.RoomEntry(40,0,17));
        Check.True(routes.RoomEntry(40,0,16) is null);
        foreach(ushort area in new ushort[]{1,2,3,4,5,6,7,8})Check.True(routes.RoomEntry(40,area,100) is null);
        foreach(ushort area in new ushort[]{1,2,3,4})
        {Check.True(!routes.AllowsTransition(qualified,PointAt(area),room));Check.True(!routes.AllowsTransition(qualified,room,PointAt(area)));}
        foreach(ushort area in new ushort[]{5,6,7,8})Check.True(!routes.AllowsPosition(ConnectionCharacter(100,3156,3159,3194,3161),PointAt(area)));
        Check.True(!routes.AllowsTransition(qualified,PointAt(0),new(41,0,55,270,5)));
    }
    private static Task WestQualifications()
    {
        var routes=WestRoutes();Check.Equal(13,routes.Prepare());AssertWest(routes);AssertHendon(routes,west:true);
        var changed=new Dictionary<ushort,string>(WestMaps){[2]="[town movable area]\n435 339 99 30 40 1\n[/town movable area]"};
        var directed=ParseWest(maps:changed);var character=ConnectionCharacter(24,3156);
        Check.True(!directed.AllowsTransition(character,new(40,2,55,270,5),new(40,0,55,270,5)));
        Check.True(directed.AllowsTransition(character,new(40,0,55,270,5),new(40,2,55,270,5)));
        var conditional=new Dictionary<ushort,string>(WestMaps){[0]=WestMaps[0].Replace("40 1\n[/town movable area]","40 1\n[quest condition]\n3194\n[/quest condition]\n[/town movable area]",StringComparison.Ordinal)};
        var gated=ParseWest(maps:conditional);
        Check.True(!gated.AllowsTransition(character,new(40,0,55,270,5),new(40,1,55,270,5)));
        Check.True(gated.AllowsTransition(character,new(40,1,55,270,5),new(40,0,55,270,5)));
        return Task.CompletedTask;
    }
    private static Task InvalidWestDefinitions()
    {
        var missing=new Dictionary<ushort,string>(WestMaps);missing.Remove(2);
        Check.Throws<InvalidDataException>(()=>ParseWest(maps:missing));
        var extra=new Dictionary<ushort,string>(WestMaps){[7]=WestMaps[3]};Check.Throws<InvalidDataException>(()=>ParseWest(maps:extra));
        Check.Throws<InvalidDataException>(()=>ParseWest(room:Room));
        Check.Throws<InvalidDataException>(()=>ParseWest(hendon:HendonLocalMap.Replace("40 0","41 0",StringComparison.Ordinal)));
        foreach(string target in new[]{"39 0","38 1"})
        {
            var maps=new Dictionary<ushort,string>(WestMaps){[0]=WestMaps[0].Replace(target,"41 0",StringComparison.Ordinal)};
            Check.Throws<InvalidDataException>(()=>ParseWest(maps:maps));
        }
        var ambiguous=new Dictionary<ushort,string>(WestMaps){[0]=WestMaps[0].Replace("[/town movable area]","1 2 3 4 40 1\n[quest condition]\n3194\n[/quest condition]\n[/town movable area]",StringComparison.Ordinal)};
        Check.Throws<InvalidDataException>(()=>ParseWest(maps:ambiguous));
        Check.Throws<InvalidDataException>(()=>ParseWest(definition:WestTownDefinition.Replace("[need quest]","[need quest or]",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static Task WestProviderStartup()
    {
        string directory=Path.Combine(Program.Work,"synthetic West Coast resources");Directory.CreateDirectory(directory);
        var rows=new Dictionary<string,string>
        {
            ["list/town.lst"]="38 `Town/synthetic.twn` 39 `Town/hendon.twn` 40 `Town/west.twn`",
            ["Town/synthetic.twn"]=Town+BridgeArea,["Town/hendon.twn"]=HendonTown+HendonLocalAreas,["Town/west.twn"]=WestTownDefinition,
            ["map/synthetic/outdoor.map"]=Outdoor,["map/synthetic/seria_room.map"]=WestRoom,
            ["map/synthetic/bridge.map"]=Bridge,["map/synthetic/hendon.map"]=HendonLocalMap,
            ["map/synthetic/hendon_city.map"]=HendonMaps[1],["map/synthetic/backstreet_1.map"]=HendonMaps[2],
            ["map/synthetic/backstreet_2.map"]=HendonMaps[3],["map/synthetic/moonlight_bar.map"]=HendonMaps[4],
            ["map/synthetic/west.map"]=WestMaps[0],["map/synthetic/west_post.map"]=WestMaps[1],
            ["map/synthetic/magicguild.map"]=WestMaps[2],["map/synthetic/west_d.map"]=WestMaps[3],["map/synthetic/west_post_d.map"]=WestMaps[4]
        };
        AddSeriaResources(rows);
        string path=Path.Combine(directory,"west.pvf");byte[] bytes=Archive(rows);File.WriteAllBytes(path,bytes);
        using(var provider=new PvfResourceProvider(path))
        {
            var routes=new LocalTownRoutes(provider);Check.Equal(14,routes.Prepare());Check.Equal(20,routes.ResourceProbes.Length);
            Check.True(rows.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(routes.ResourceProbes.Select(probe=>probe.Path)));
            foreach(var probe in routes.ResourceProbes)Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rows[probe.Path]))),probe.Sha256);
            provider.Dispose();AssertWest(routes,catalog:true);AssertCatalogSeriaWarps(routes);Check.Equal(14,routes.Prepare());
        }
        Check.Bytes(bytes,File.ReadAllBytes(path));rows.Remove("map/synthetic/magicguild.map");
        string missing=Path.Combine(directory,"missing-guild.pvf");File.WriteAllBytes(missing,Archive(rows));
        using(var provider=new PvfResourceProvider(missing))
        {
            var partial=new LocalTownRoutes(provider);Check.Equal(13,partial.Prepare());
            Check.True(partial.CatalogGaps.Any(gap=>gap.Path.Equals("map/synthetic/magicguild.map",StringComparison.OrdinalIgnoreCase)));
            Check.True(!partial.AllowsPosition(ConnectionCharacter(22,3156),new(40,2,55,270,5)));
        }
        return Task.CompletedTask;
    }

    private static Task ProviderStartup()
    {
        string directory = Path.Combine(Program.Work, "synthetic town resources with spaces"); Directory.CreateDirectory(directory);
        var rows = new Dictionary<string, string>
        {
            ["list/town.lst"] = "38 `Town/synthetic.twn`", ["Town/synthetic.twn"] = Town,
            ["map/synthetic/outdoor.map"] = Outdoor, ["map/synthetic/seria_room.map"] = Room
        };
        AddSeriaResources(rows);
        string file = Path.Combine(directory, "town.pvf"); byte[] bytes = Archive(rows); File.WriteAllBytes(file, bytes);
        using (var provider = new PvfResourceProvider(file))
        {
            var routes = new LocalTownRoutes(provider); Check.Equal(3, routes.Prepare()); Check.Equal(3, routes.Prepare());
            var probes = routes.ResourceProbes; Check.Equal(7, probes.Length);
            foreach (var probe in probes)
            {
                Check.Equal(rows.Count, probe.FileCount); Check.Equal("client100_nkpi", probe.Format);
                byte[] expected = Encoding.UTF8.GetBytes(rows[probe.Path]); Check.Equal(expected.Length, probe.Bytes);
                Check.Equal(Convert.ToHexString(SHA256.HashData(expected)), probe.Sha256);
                Check.Bytes(expected, provider.Read(probe.Path, expected.Length));
            }
            provider.Dispose(); Check.True(routes.AllowsTransition(Point(0, 519, 247), Point(1, 873, 253), 1));
            Check.True(routes.AllowsSeriaWarp(ConnectionCharacter(22,8927),Point(1,866,228),new(117,1,898,255,5),5));
            Check.Equal(probes, routes.ResourceProbes); // One immutable startup snapshot, no per-command PVF reads.
        }
        Check.Bytes(bytes, File.ReadAllBytes(file)); using (var handle = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Check.Equal((long)bytes.Length, handle.Length);
        foreach(string required in new[]{"UI/WarpGate/WarpGate.xui","Town/teaching.twn"})
        {
            var incomplete=new Dictionary<string,string>(rows);incomplete.Remove(required);
            string absentResource=Path.Combine(directory,"missing-"+Path.GetFileName(required)+".pvf");
            File.WriteAllBytes(absentResource,Archive(incomplete));
            using var missingProvider=new PvfResourceProvider(absentResource);
            Check.Throws<FileNotFoundException>(()=>new LocalTownRoutes(missingProvider).Prepare());
        }
        var missingTeachingRows=new Dictionary<string,string>(rows);missingTeachingRows.Remove("map/synthetic/teaching.map");
        string missingTeaching=Path.Combine(directory,"missing-teaching.map.pvf");File.WriteAllBytes(missingTeaching,Archive(missingTeachingRows));
        using(var missingProvider=new PvfResourceProvider(missingTeaching))
        {
            var partial=new LocalTownRoutes(missingProvider);Check.Equal(2,partial.Prepare());
            Check.True(partial.CatalogGaps.Any(gap=>gap.Town==117 && gap.Area==1 && gap.Path.Equals("map/synthetic/teaching.map",StringComparison.OrdinalIgnoreCase)));
            Check.True(!partial.AllowsSeriaWarp(ConnectionCharacter(22,8927),Point(1,866,228),new(117,1,898,255,5),5));
        }
        rows.Remove("map/synthetic/seria_room.map"); string missing = Path.Combine(directory, "missing map.pvf"); File.WriteAllBytes(missing, Archive(rows));
        using (var provider = new PvfResourceProvider(missing)) Check.Throws<FileNotFoundException>(() => new LocalTownRoutes(provider).Prepare());
        using (var provider = new PvfResourceProvider(Path.Combine(directory, "absent.pvf"))) Check.Throws<FileNotFoundException>(() => new LocalTownRoutes(provider).Prepare());
        using (var provider = new PvfResourceProvider(file))
        {
            provider.Probe("list/town.lst"); File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(5));
            Check.Throws<IOException>(() => new LocalTownRoutes(provider).Prepare());
        }
        return Task.CompletedTask;
    }

    private static Task HendonProviderStartup()
    {
        string directory=Path.Combine(Program.Work,"synthetic Hendon resources");Directory.CreateDirectory(directory);
        var rows=new Dictionary<string,string>
        {
            ["list/town.lst"]="38 `Town/synthetic.twn` 39 `Town/hendon.twn`",
            ["Town/synthetic.twn"]=Town+BridgeArea,["Town/hendon.twn"]=HendonTown+HendonLocalAreas,
            ["map/synthetic/outdoor.map"]=Outdoor,["map/synthetic/seria_room.map"]=Room,
            ["map/synthetic/bridge.map"]=Bridge,["map/synthetic/hendon.map"]=HendonLocalMap,
            ["map/synthetic/hendon_city.map"]=HendonMaps[1],["map/synthetic/backstreet_1.map"]=HendonMaps[2],
            ["map/synthetic/backstreet_2.map"]=HendonMaps[3],["map/synthetic/moonlight_bar.map"]=HendonMaps[4]
        };
        AddSeriaResources(rows);
        string path=Path.Combine(directory,"hendon.pvf");byte[] bytes=Archive(rows);File.WriteAllBytes(path,bytes);
        using(var provider=new PvfResourceProvider(path))
        {
            var routes=new LocalTownRoutes(provider);Check.Equal(9,routes.Prepare());
            Check.Equal(14,routes.ResourceProbes.Length);
            Check.True(rows.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(routes.ResourceProbes.Select(probe=>probe.Path)));
            foreach(var probe in routes.ResourceProbes)
            {
                byte[] expected=Encoding.UTF8.GetBytes(rows[probe.Path]);Check.Equal(expected.Length,probe.Bytes);
                Check.Equal(Convert.ToHexString(SHA256.HashData(expected)),probe.Sha256);
            }
            provider.Dispose();AssertHendon(routes,expectedGate:102,catalog:true);AssertCatalogSeriaWarps(routes);Check.Equal(9,routes.Prepare());
        }
        Check.Bytes(bytes,File.ReadAllBytes(path));
        rows.Remove("map/synthetic/hendon_city.map");string missing=Path.Combine(directory,"missing-city.pvf");File.WriteAllBytes(missing,Archive(rows));
        using(var provider=new PvfResourceProvider(missing))
        {
            var partial=new LocalTownRoutes(provider);Check.Equal(8,partial.Prepare());
            Check.True(partial.CatalogGaps.Any(gap=>gap.Path.Equals("map/synthetic/hendon_city.map",StringComparison.OrdinalIgnoreCase)));
            Check.True(!partial.AllowsPosition(ConnectionCharacter(22,3156,3186),new(39,1,300,250,5)));
        }
        return Task.CompletedTask;
    }

    internal static (int Towns, int Declared, int Prepared, int Maps, int Probes) ReviewedTownCounts(string pvfPath, out string sha256)
    {
        using var input = File.OpenRead(pvfPath);
        sha256 = Convert.ToHexString(SHA256.HashData(input));
        return sha256 switch
        {
            "5480B0C2985738A3923169B24B946D98F738D881C62F254B9D9124068A209542" => (93, 465, 465, 516, 1275),
            "A6550DA9395230567228341F711104BE1300A46AD76B177B1B2BCA0F9E7C1200" => (93, 465, 465, 516, 1270),
            "6D3791116A6242C4BDDB39726650BE77AC95EE19EA7679FE7FBE28B1240CC60F" => (92, 462, 462, 513, 1262),
            _ => throw new InvalidDataException("Actual town resource fixture has no reviewed counts for PVF " + sha256)
        };
    }

    private static Task ActualResources()
    {
        using var effective = EffectiveConfiguration.Load(Program.Root);
        using var provider = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var (expectedTowns, expectedDeclared, expectedPrepared, expectedMaps, expectedProbeCount) = ReviewedTownCounts(effective.PvfPath, out string pvfSha256);
        var routes = new LocalTownRoutes(provider); Check.Equal(expectedPrepared, routes.Prepare());AssertConnection(routes,sharedRoom:true,expectedHendonGate:102);
        TownRouteCatalogTests.ValidateActualResources(routes, expectedProbeCount, expectedTowns, expectedDeclared, expectedPrepared, expectedMaps).GetAwaiter().GetResult();
        AssertActualSeriaWarps(routes);
        var quests=new LocalQuestCatalog(provider);Check.Equal(2,quests.Prepare([3155,3156]));
        var quest=quests.Get(3156)!;Check.Equal(LocalQuestKind.ReachRange,quest.Kind);Check.Equal(1,quest.Subtype);
        Check.True(quest.Data.SequenceEqual(new[]{38,3,445,115,400,300}));Check.True(quest.Materials.IsEmpty && quest.Rewards.IsEmpty);
        var arriving=ConnectionCharacter(20,3155) with {Town=38,Area=3,X=176,Y=154};
        arriving=arriving with {Gameplay=arriving.Gameplay with {Initialized=true}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,arriving.Id,arriving.Revision,[]);
        var accepted=LocalQuestsRules.Accept(arriving,assets,quest,quests);
        Check.Equal(1u,LocalQuestsRules.Remaining(accepted,assets,quest,quests));
        var npc=accepted with {X=692,Y=163};Check.Equal(0u,LocalQuestsRules.Remaining(npc,assets,quest,quests));
        var callback=LocalQuestsRules.Trigger(npc,assets,quest,0,0,quests);
        var destination=new LocalTownPoint(39,0,300,130,5);
        Check.True(!routes.AllowsTransition(callback,LocalTownRules.Point(callback),destination));
        var completed=LocalQuestsRules.MarkCompleted(callback,quest);
        Check.True(!completed.Gameplay.Quests.Active.ContainsKey(3156));Check.Equal((byte)1,completed.Gameplay.Quests.Cleared[3156]);
        Check.True(routes.AllowsTransition(completed,LocalTownRules.Point(completed),destination));
        Check.Equal(new LocalTownPoint(38, 1, 450, 234, 5), routes.RoomEntryPoint);
        Check.Equal(new LocalTownPoint(38,1,450,234,5),routes.RoomEntry(38,1));
        Check.Equal(new LocalTownPoint(38, 0, 622, 196, 5), routes.RoomExit(38, 1, 1));
        var roomProbe=routes.ResourceProbes.Single(probe=>probe.Path.EndsWith("/new_seria_room.map",StringComparison.OrdinalIgnoreCase));
        string roomSource=provider.ReadText(roomProbe.Path,1024*1024);
        Check.True(System.Text.RegularExpressions.Regex.IsMatch(roomSource,@"433\s+311\s+0\s+0\s+54\s+1\s+49\s+224\s+34\s+52\s+101\s+0"),
            "Actual Black Market and wedding destinations remain adjacent six-field rectangle rows");
        Check.True(System.Text.RegularExpressions.Regex.IsMatch(roomSource,@"858\s+103\s+30\s+300\s+38\s+0"));
        Check.True(System.Text.RegularExpressions.Regex.IsMatch(roomSource,@"433\s+311\s+0\s+0\s+-1\s+-1"));
        Check.True(routes.AllowsTransition(Point(0, 519, 247), Point(1, 873, 253), 1));
        Check.Equal(expectedProbeCount, routes.ResourceProbes.Length);
        TownEpisodeTests.Actual(routes);
        Check.True(routes.AllowsTransition(Point(0, 104, 227), Point(2, 1085, 249), 1));
        Check.True(routes.AllowsTransition(Point(2, 1085, 249), Point(0, 104, 227), 1));
        Check.Equal((int?)2, routes.DungeonGate(38, 2));
        foreach (var probe in routes.ResourceProbes)
            Check.Equal(probe.Sha256, Convert.ToHexString(SHA256.HashData(provider.Read(probe.Path, 1024 * 1024))));
        File.WriteAllText(Path.Combine(Program.Work, "actual-town-resource.json"), JsonSerializer.Serialize(new
        {
            Mode = "ActualReadonlyTownResources", Build = Program.Build, PvfSha256 = pvfSha256, PreparedAreas = routes.Prepare(),
            routes.ResourceProbes, routes.RoomEntryPoint, SharedHendonRoomEntry = routes.RoomEntry(39,17),
            WulingRoomEntry = routes.RoomEntry(117,1,17), WulingRecordsRoomReturn = routes.RecordsRoomReturnFrom(117,1),
            Fallback = routes.RoomExit(38, 1, 1), ClientUI = "NOT_OBSERVED", Collision = "PENDING", ImportResolution = "PENDING"
        }, new JsonSerializerOptions { WriteIndented = true }));
        return Task.CompletedTask;
    }

    private static byte[] Archive(IReadOnlyDictionary<string, string> rows)
    {
        // Asset-free NKPI envelope, independently constructed from the existing
        // synthetic generator. No production PVF writer or private decoding profile.
        byte[] Compress(byte[] bytes)
        { using var output = new MemoryStream(); using (var stream = new ZLibStream(output, CompressionLevel.SmallestSize, true)) stream.Write(bytes); return output.ToArray(); }
        byte[] Pool(string key, uint mask, byte[] bytes)
        { byte[] encoded = Crypt(key, Compress(bytes), 0x269EC9); byte[] prefix = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)encoded.Length ^ mask); return prefix.Concat(encoded).ToArray(); }
        string strings = string.Join('\0', rows.Keys.SelectMany(path => new[] { Path.GetFileName(path), path[..path.LastIndexOf('/')] }).Distinct(StringComparer.Ordinal)) + '\0';
        using var data = new MemoryStream(); byte[] table = new byte[rows.Count * 24]; int index = 0;
        foreach (var row in rows)
        {
            int at = index++ * 24; byte[] body = Encoding.UTF8.GetBytes(row.Value);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at), strings.IndexOf(Path.GetFileName(row.Key) + '\0', StringComparison.Ordinal) * 2);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 4), strings.IndexOf(row.Key[..row.Key.LastIndexOf('/')] + '\0', StringComparison.Ordinal) * 2);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 12), (int)data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 16), body.Length); data.Write(body);
        }
        byte[] chunk = Crypt("mAIn", Compress(data.ToArray()), 0x269EC3);
        byte[] names = new byte[8].Concat(Pool("stAs", 0xE7ADF7EA, Encoding.ASCII.GetBytes(strings))).Concat(Pool("stWs", 0xB8DEA7AC, [0, 0])).ToArray();
        byte[] header = new byte[48]; BinaryPrimitives.WriteUInt32LittleEndian(header, 0x69706B6E);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), rows.Count); BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), chunk.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), 1); BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44), names.Length);
        byte[] group = new byte[8]; BinaryPrimitives.WriteInt32LittleEndian(group, chunk.Length);
        return Crypt("iNfO", header, 0x269EC3).Concat(table).Concat(names).Concat(Crypt("Gidx", group, 0x269EC3)).Concat(chunk).ToArray();
    }
    private static byte[] Crypt(string key, byte[] raw, uint magic)
    {
        uint seed = unchecked(0x339E9711U * key[0] + 0x393U * (key[3] + 0x393U * (key[2] + 0x393U * key[1]))); byte[] result = (byte[])raw.Clone();
        for (int at = 0; at < result.Length; at += 4)
        {
            uint first = unchecked(0x343FDU * seed + magic); seed = unchecked(0x343FDU * first + magic); uint mask = (first & 0xFFFF0000U) + (seed >> 16);
            for (int offset = 0; offset < 4 && at + offset < result.Length; offset++) result[at + offset] ^= (byte)(mask >> (offset * 8));
        }
        return result;
    }
}
