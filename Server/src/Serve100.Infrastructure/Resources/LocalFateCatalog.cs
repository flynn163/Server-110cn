using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>One startup snapshot of the second Destiny event. Gameplay never reads PVF.</summary>
public sealed class LocalFateCatalog : ILocalFateCatalog
{
    internal const string Root="live/event/chn/2021/0914_decisionsuntodestiny2/";
    private const string EventPath=Root+"decisionsuntodestiny.evt";
    private const string Ability100="FECF68CFC317F8B55F60F17C45A539516D4A22B8BE1FF44FAC41D19577A39245";
    private const string Ability110="69B8A3F5C44C8E3419ABBF92E480A744B75241B08B555C674881CE10584823CA";
    private const string SkillCards110="A89EB469BC2159380ACC071760C57954CA7732CAAD717A3DF91EA95D9F41F815";
    private const string RestoredCards110="A6199967E9604ADD9CA48A9713103B63D54CAA8E024396E47C28C2950780AF2A";
    private const string Carrier110="5D6472D20D042B7166EFC5787FC0A83CCA3CD0C0B0B0E770B32670F333F39B32";
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _provider;
    private readonly IReadOnlyDictionary<string,string>? _synthetic;
    private readonly IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>>? _syntheticIndices;
    private readonly object _gate=new();
    private bool _prepared;
    private LocalFateDefinition? _definition;
    private ImmutableArray<ResourceProbe> _probes=[];
    private ImmutableDictionary<uint,LocalDungeonRoom> _maps=ImmutableDictionary<uint,LocalDungeonRoom>.Empty;

    public LocalFateCatalog(PvfResourceProvider resources)=>_provider=resources??throw new ArgumentNullException(nameof(resources));
    // Asset-free focused fixtures use exactly the same startup parser.
    internal LocalFateCatalog(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
    {_synthetic=texts;_syntheticIndices=indices;}
    public LocalFateDefinition? Definition { get { lock(_gate)return _definition; } }
    public ImmutableArray<ResourceProbe> ResourceProbes { get { lock(_gate)return _probes; } }
    public ImmutableDictionary<uint,LocalDungeonRoom> PreparedMaps { get { lock(_gate)return _maps; } }
    public int Prepare()
    {
        lock(_gate)
        {
            if(_prepared)return _definition is null?0:1;
            var source=new Source(_provider,_synthetic,_syntheticIndices);
            // Stock 110CN still ships both event files and the dungeon. Only a
            // completely unregistered entrance is optional in that archive.
            if(source.IsClient110)
            {
                if(!HasClient110Entrance(source.Index("town"),source.Index("npc"),source.Index("quest"),source.Index("event")))
                {_prepared=true;return 0;}
                Require(source.Resolve("event",4171)==EventPath,"110CN Destiny2 event points to an unexpected resource");
            }
            string first;
            try{first=source.Text(EventPath);}
            // A registered entrance must always have its primary event file.
            catch(FileNotFoundException ex) when(!source.IsClient110 && string.Equals(ex.FileName?.Replace('\\','/'),EventPath,StringComparison.OrdinalIgnoreCase))
            {
                string sibling=Root+"decisionsuntodestiny2.evt";
                try{source.Text(sibling);}
                catch(FileNotFoundException missing) when(string.Equals(missing.FileName?.Replace('\\','/'),sibling,StringComparison.OrdinalIgnoreCase))
                {_prepared=true;return 0;}
                throw new InvalidDataException("Present activity root lacks its primary event definition");
            }
            var snapshot=Read(source,first);
            var definition=snapshot.Definition;
            if(source.IsClient110)
            {
                // Read() has already sealed the original run identity. New attachment
                // resources must not invalidate runs started on the previous release.
                definition=definition with {Client110Rewards=ReadClient110Rewards(source,_provider!)};
                Client110FateDifficulty.ValidateLayouts(definition);
            }
            LocalFateRules.ValidateDefinition(definition);
            _definition=definition;_maps=snapshot.Maps;_probes=source.Probes;
            _prepared=true;return 1;
        }
    }

    private static Client110FateRewards ReadClient110Rewards(Source source,PvfResourceProvider provider)
    {
        // This catalog loads in parallel with commerce. Keep its parser local and
        // reconcile the six templates with the shared inventory after the join.
        var items=new LocalPvfItemTemplates(provider);
        LocalFatePhaseReward Reward(uint id,uint count)
        {
            string path=source.Resolve("stackable",id);
            string text=source.Text(path);
            var template=items.Get(id)??throw new InvalidDataException($"Missing 110CN Fate reward template {id}");
            Require(template.TemplateId==id && template.ResourceHash==source.Hash(path)
                && Quoted(Section(text,"attach type"))=="[trade]" && !template.InitialSealed
                && !template.FatigueTimeMonthlyDeletion,
                $"110CN Fate reward {id} must be an untradeable, permanent item");
            return new(template,count);
        }
        var core=Reward(LocalClient110EpicDropCatalog.MistCoreTemplateId,36);
        return new([
            Reward(LocalClient110EpicDropCatalog.BerylTemplateId,12),
            Reward(LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId,12),
            Reward(LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId,10),
            Reward(LocalClient110EpicDropCatalog.DimMistTemplateId,10),
            core
        ],core with {Count=18},Reward(LocalClient110EpicDropCatalog.WarpedDimensionCubeTemplateId,1));
    }

    internal static bool HasClient110Entrance(IReadOnlyDictionary<long,string> towns,IReadOnlyDictionary<long,string> npcs,
        IReadOnlyDictionary<long,string> quests,IReadOnlyDictionary<long,string> events)
    {
        bool[] entries=[events.ContainsKey(4171),towns.ContainsKey(135),npcs.ContainsKey(400001285),npcs.ContainsKey(400001286),
            npcs.ContainsKey(400001287),npcs.ContainsKey(400001293),quests.ContainsKey(8884),quests.ContainsKey(8885)];
        if(!entries.Any(present=>present))return false;
        Require(entries.All(present=>present),"Incomplete 110CN Destiny2 event, town, NPC or quest registration");
        return true;
    }

    private sealed record Snapshot(LocalFateDefinition Definition,ImmutableDictionary<uint,LocalDungeonRoom> Maps);
    private static Snapshot Read(Source source,string first)
    {
        string second=source.Text(Root+"decisionsuntodestiny2.evt");
        uint dungeon=Id(One(Block(first,"dungeon index")));
        Require(dungeon==400001963,"Unexpected Destiny2 dungeon identity");
        string dgn=source.ResolveText("dungeon",dungeon);
        int minimum=Scalar(dgn,"minimum required level");
        Require(minimum==100,"Destiny2 requires the source level100 gate");
        foreach(string table in new[]{"dungeon balance table","monsterapc diff table"})
            source.Text(PathValue(Section(dgn,table).Trim()));
        foreach(string flag in new[]{"no fatigue","disable exp","no experience monster and result","disable clear gold reward","disable clear reward"})
            Require(Has(dgn,flag),"Activity dungeon lacks its ordinary reward suppression");
        var monsterIndex=source.Index("monster");
        string ReadMap(uint id)=>source.ResolveText("map",id);
        var loading=LocalDungeonCatalog.ParseDefinition(dungeon,dgn,ReadMap,id=>monsterIndex.ContainsKey(id),0)
            ??throw new InvalidDataException("Activity loading maze is missing");
        Require(loading.Rooms.Length==1 && loading.Start.MapId==400005147,"Unsupported layered loading maze");
        string startText=ReadMap(loading.Start.MapId);
        var phases=Blocks(Block(startText,"phase shift map"),"phase");
        Require(phases.Length==19,"Activity layered map list must contain nineteen phases");
        uint[] layerMaps=phases.Select((text,index)=>
        {int id=Scalar(text,"map index");Require(index==0?id==-1:id>0,"Invalid layered map identity");return index==0?loading.Start.MapId:Id(id);}).ToArray();
        Require(layerMaps.Distinct().Count()==19,"Duplicate activity layered map");
        var maps=ImmutableDictionary.CreateBuilder<uint,LocalDungeonRoom>();
        foreach(uint map in layerMaps)
        {
            string mapText=ReadMap(map);
            // The ordinary typed parser is only used as a materializer. Preserve all
            // actor, passive-object and unconditional-NPC fields in each layered map.
            string slice=ReplaceLoadingMap(dgn,map);
            var parsed=LocalDungeonCatalog.ParseDefinition(dungeon,slice,_=>mapText,id=>monsterIndex.ContainsKey(id),0)!;
            maps.Add(map,parsed.Start);
            foreach(uint actor in parsed.Start.Monsters.Select(actor=>actor.Code).Distinct())source.ResolveText("monster",actor);
            foreach(uint npc in parsed.Start.NpcTemplates)source.ResolveText("npc",npc);
            foreach(uint obj in parsed.Start.PassiveObjectCodes)source.ResolveText("passiveobject",obj);
        }
        var initial=loading.Start with {MapAliases=layerMaps.Skip(1).ToImmutableHashSet()};
        loading=loading with {Start=initial,Rooms=[initial]};
        Require(initial.Monsters.Length==2 && initial.Monsters.Any(actor=>actor.Code==407003951)
            && initial.Monsters.Any(actor=>actor.Code==500000186) && initial.PassiveObjectCodes.Contains(490020148),
            "Activity loading actors or passive object are missing");

        var nodeMaps=ImmutableDictionary.CreateBuilder<(int Phase,int NodeType),uint>();
        var phaseRows=Blocks(second,"phase");Require(phaseRows.Length==5,"Activity requires five phase definitions");
        var bossPositions=ImmutableArray.CreateBuilder<LocalFateBossPosition>(5);
        for(int phase=0;phase<5;phase++)
        {
            int[] rows=Integers(Block(phaseRows[phase],"map phase list"));
            Require(rows.Length==12,"Invalid phase-to-layered-map table");
            foreach(int[] row in rows.Chunk(2))
            {
                Require(row[0] is >=2 and <=7 && row[1] is >0 and <19 && nodeMaps.TryAdd((phase,row[0]),layerMaps[row[1]]),
                    "Invalid or duplicate activity node map");
            }
            foreach(string waves in new[]{"normal","named","boss"})Require(Integers(Block(phaseRows[phase],waves)) is {Length:>0} values
                && values.All(value=>value is >0 and <=57),"Invalid source wave list");
            bossPositions.Add(StartPosition(ReadMap(nodeMaps[(phase,3)])));
        }
        uint shopMap=nodeMaps[(0,5)];Require(shopMap==400005357 && Enumerable.Range(0,5).All(phase=>nodeMaps[(phase,5)]==shopMap),
            "Shop node no longer identifies the confirmed layered shop map");

        var layouts=ImmutableDictionary.CreateBuilder<(int Grid,int Preset),LocalFateLayout>();
        var gridRows=Tokens(Block(second,"grid preset script list"));Require(gridRows.Length==10,"Activity grid directory must contain five entries");
        for(int at=0;at<gridRows.Length;at+=2)
        {
            int grid=Int(gridRows[at]);Require(grid is >=0 and <5,"Invalid activity grid identity");
            string path=PathValue(gridRows[at+1]);Require(path.StartsWith(Root+"grid/",StringComparison.OrdinalIgnoreCase),"Activity grid leaves its resource root");
            foreach(var layout in ParseLayouts(grid,source.Text(path)))
                Require(layouts.TryAdd((grid,layout.Preset),layout),"Duplicate activity grid/preset");
        }
        Require(Enumerable.Range(0,5).All(grid=>layouts.Keys.Any(key=>key.Grid==grid)),"Activity grid is missing");
        int defaultGrid=Scalar(second,"default map phase");Require(defaultGrid==0,"Unsupported source default grid");
        var points=ParsePoints(Block(second,"archangel point per node info"));
        int pointLimit=Scalar(second,"max archangel point"),sinLimit=Scalar(second,"max seven sin point");
        Require(pointLimit>0 && sinLimit>0,"Invalid activity point limits");
        var blessings=ParseRanks(Block(first,"archangels blessing"),false);
        var sins=ParseRanks(Block(first,"seven sins"),true);

        var expirations=ImmutableDictionary.CreateBuilder<uint,string>();
        int[] equips=Integers(Block(first,"equip index info"));Require(equips.Length==48,"Activity requires twenty-four collection/equipment pairs");
        var collection=ImmutableArray.CreateBuilder<LocalFateCollectionItem>(24);
        for(int at=0;at<equips.Length;at+=2)
        {
            uint item=Id(equips[at]);int effect=equips[at+1];Require(effect>0,"Invalid activity equipment effect");
            string equipment=source.ResolveText("equipment",Id(effect));
            Require(Section(equipment,"equipment type").Trim().StartsWith("`[wrist]`",StringComparison.OrdinalIgnoreCase)
                && Has(equipment,"disable random drop"),"Activity equipment effect is not a source wrist definition with ordinary drops disabled");
            var template=ActivityItem(source,item,true,expirations);
            collection.Add(new(effect,(ushort)(at/2),template));
        }
        Require(collection.Select(item=>item.EffectId).Distinct().Count()==24 && collection.Select(item=>item.Template.TemplateId).Distinct().Count()==24,
            "Duplicate activity collection mapping");
        var rewardRows=Sections(Block(first,"dungeon clear reward"),"reward phase info");Require(rewardRows.Length==5,"Activity phase reward list is incomplete");
        var rewards=ImmutableArray.CreateBuilder<LocalFatePhaseReward>(5);
        foreach(string row in rewardRows)
        {int[] values=Integers(row);Require(values.Length==2 && values[1]>0,"Invalid activity phase reward");rewards.Add(new(ActivityItem(source,Id(values[0]),false,expirations),(uint)values[1]));}
        var boxes=ImmutableDictionary.CreateBuilder<uint,LocalFateBoxRule>();
        var commonTemplates=new Dictionary<uint,LocalItemTemplate>();
        foreach(var reward in rewards)
        {
            string text=source.ResolveText("stackable",reward.Template.TemplateId);
            int[] grant=Integers(Block(Block(text,"booster info"),"etc"));
            Require(grant.Length==4 && grant[0]==1 && grant[2]==1000 && grant[3]>0,"Unsupported deterministic activity reward booster definition");
            uint target=Id(grant[1]);
            if(!commonTemplates.TryGetValue(target,out var material))
            {material=ActivityItem(source,target,false,expirations,common:true);commonTemplates.Add(target,material);}
            int hide=Scalar(text,"hide booster info");
            Require(hide==1 && boxes.TryAdd(reward.Template.TemplateId,new(reward.Template,material,(uint)grant[3],hide)),
                "Duplicate or changed activity stage box policy");
        }
        foreach(string tag in new[]{"bonus item"})
        {int[] bonus=Integers(Section(first,tag));Require(bonus.Length==2 && bonus[1]>0,"Invalid activity bonus reference");source.ResolveText("stackable",Id(bonus[0]));}
        int[] story=Integers(Section(second,"reward storybook"));Require(story.Length==2 && story[1]>0,"Invalid storybook reward");source.ResolveText("stackable",Id(story[0]));

        var town=ReadTown(source,minimum);
        uint entryNpc=town.EntryNpc,campNpc=town.CampNpc,shopNpc=400001293;
        string entry=source.ResolveText("npc",entryNpc),camp=source.ResolveText("npc",campNpc),shop=source.ResolveText("npc",shopNpc);
        int eventId=Scalar(entry,"event id");Require(eventId==4171 && Scalar(entry,"open visible event")==eventId
            && Scalar(camp,"open visible event")==eventId,"Activity NPC event identity mismatch");
        Require(Role(entry,"enter town")==campNpc && Role(camp,"exit town")==0,"Activity town NPC route mismatch");
        Require(Role(shop,"open link event popup")==0 && shop.Contains("`Decisions unto Destiny Shop`",StringComparison.Ordinal)
            && Integers(Section(shop,"int data")).Contains(eventId),"Activity shop NPC popup does not identify the source event");
        int[] buffLevels=Integers(Section(Block(dgn,"instance buff"),"apply level"));
        int buff=Scalar(Block(dgn,"instance buff"),"character variouse buff");
        Require(buff==1149 && buffLevels.Length==2 && buffLevels[0]==1 && buffLevels[1]==100,"Activity instance buff definition mismatch");

        string ability=source.Ability();
        foreach(string tag in new[]{"camp passive equipment","equipment limit table","type probability","equipment subtype probability","type price","equipment subtype price"})
            Require(Matches(ability,@"^\["+Regex.Escape(tag)+@"\][ \t]*$").Length>0,"Activity ability definition lacks a required source table");
        // The source owns the client-side effect machinery; this snapshot owns its
        // exact identity and the typed equipment references, not an invented buff table.
        const string carrierPath=Root+"monster/itemdropmonster/action/proc.act";
        string carrier=source.Text(carrierPath);
        var behaviors=Blocks(carrier,"BEHAVIOR");Require(behaviors.Length==5 && Has(behaviors[1],"DESTROY"),"Carrier drop branch lacks its audited destruction behavior");
        var weights=ReadDropWeights(source.IsClient110,source.Hash(carrierPath),carrier);
        var reset=Matches(carrier,@"^\[POS\]\s*(\d+)\s+(\d+)\s+0\s*\[USE MAP POS\]").SingleOrDefault()
            ??throw new InvalidDataException("Carrier reset position is missing or ambiguous");
        ushort resetX=Coordinate(reset.Groups[1].Value),resetY=Coordinate(reset.Groups[2].Value);
        var goldenNodes=layouts.Values.SelectMany(layout=>layout.Nodes.Values).Where(node=>node.Type==7).ToArray();
        Require(goldenNodes.Length>0 && goldenNodes.All(node=>node.Hidden && node.FixedWaves.Length==5
            && node.FixedWaves.All(waves=>waves.Length==1)),"Hidden golden node wave definition is incomplete");
        int goldenWave=goldenNodes[0].FixedWaves[0][0];Require(goldenNodes.All(node=>node.FixedWaves.All(waves=>waves[0]==goldenWave)),"Golden node wave definitions disagree");
        string spawn=source.Text(Root+"etc/decisionsuntodestinyspawnsystem.etc");
        var waveRows=Blocks(spawn,"wave");
        var golden=waveRows.SingleOrDefault(row=>One(row[..row.IndexOf('[',StringComparison.Ordinal)])==goldenWave)
            ??throw new InvalidDataException("Golden fixed wave is absent from the activity spawn table");
        int[] goldenActor=Integers(Section(golden,"monster"));Require(goldenActor.Length==3 && goldenActor[1]>0 && goldenActor[2]>0,"Invalid golden wave actor");
        uint goldenMonster=Id(goldenActor[0]);source.ResolveText("monster",goldenMonster);
        Require(points[7].Distinct().Count()==1,"Golden point rewards disagree between phases");
        string hash=source.RuleHash();
        int[] effects=collection.Select(item=>item.EffectId).ToArray();
        var definition=new LocalFateDefinition((uint)eventId,dungeon,(byte)minimum,loading,hash)
        {
            Town=town,PointLimit=pointLimit,SinPointLimit=sinLimit,StoryCapacity=6,DefaultGrid=defaultGrid,
            Blessings=blessings,Sins=sins,Collection=collection.ToImmutable(),Rewards=rewards.ToImmutable(),
            Layouts=layouts.ToImmutable(),Points=points,BossPositions=bossPositions.MoveToImmutable(),
            InstanceBuff=buff,BuffMinimumLevel=(byte)buffLevels[0],BuffMaximumLevel=(byte)buffLevels[1],
            ShopMapId=shopMap,ShopNpc=shopNpc,ShopNodeTypes=[5],NodeMaps=nodeMaps.ToImmutable(),
            ShopProducts=collection.Select(item=>checked((int)item.Template.TemplateId)).ToImmutableHashSet(),
            ShopPrices=ReadShopPrices(ability),
            DropWeight=weights.Drop,NoDropWeight=weights.NoDrop,CarrierResetX=resetX,CarrierResetY=resetY,
            GoldenMonsterId=goldenMonster,GoldenWave=goldenWave,GoldenPoints=points[7][0],
            ArchivedEventReactivated=true,OpeningPolicy="ArchivedEventReactivated",SourceExpiration="2021-11-11 06:00:00",
            SourceExpirationDates=expirations.ToImmutable(),
            StageBoxes=boxes.ToImmutable(),
            SelectCollectionEffect=CreateSelector(sinLimit,weights.Drop,weights.NoDrop,effects)
        };
        return new(definition,maps.ToImmutable());
    }

    internal static string ValidateAbilityHash(bool isClient110,string hash)
    {
        Require(isClient110 ? hash is Ability110 or SkillCards110 or RestoredCards110 : hash==Ability100,
            "Activity random-attribute table is not the reviewed source definition");
        // Skill cards are native, run-local effects. Neither the chosen skill nor the shop
        // offer ID is persisted. Both reviewed tables have identical saved run semantics.
        // Keep the exact probe for diagnostics and parse prices from the loaded table.
        return isClient110 ? Ability110 : Ability100;
    }

    internal static void ValidateClient110IconMarks(string text)
    {
        string[] mark=Tokens(Block(text,"icon marks"));
        Require(Matches(text,@"^[ \t]*\[/?icon marks\][ \t]*$").Length==2 && mark.Length==2
            && PathValue(mark[0])=="item/iconmark.img" && mark[1]=="34","Unexpected 110CN Destiny2 item icon marks");
    }

    internal static (int Drop,int NoDrop) ReadDropWeights(bool isClient110,string hash,string carrier)
    {
        if(isClient110)
        {
            // The reviewed 110CN carrier destroys itself without a RANDOM GACHA
            // section. Retain the existing 110CN 7:3 policy for that member.
            Require(hash==Carrier110 && !carrier.Contains("[RANDOM GACHA]",StringComparison.OrdinalIgnoreCase),
                "Activity carrier is not the reviewed 110CN source definition");
            return (7,3);
        }
        int[] weights=Integers(Block(carrier,"RANDOM GACHA"));
        Require(weights.Length==4 && weights[0]==1 && weights[2]==2 && weights[1]>0 && weights[3]>0,
            "Unsupported carrier drop policy");
        return (weights[1],weights[3]);
    }

    // A separate closure scope is essential: retaining Read's shared closure would
    // also retain the startup Source, its index/text caches and the borrowed provider.
    private static Func<int,Func<int,int>,int> CreateSelector(int maximum,int drop,int noDrop,int[] effects)
    {
        int[] frozen=(int[])effects.Clone();
        return (sin,random)=>SelectEffect(sin,maximum,drop,noDrop,frozen,random);
    }

    internal static int SelectEffect(int sin,int maximum,int drop,int noDrop,int[] effects,Func<int,int> random)
    {
        Require(maximum>0 && drop>0 && noDrop>0 && effects.Length==24,"Invalid prepared collection selection policy");
        int total=checked((drop+noDrop)*maximum),threshold=checked(drop*maximum+noDrop*Math.Clamp(sin,0,maximum));
        int roll=random(total);Require(roll>=0 && roll<total,"Activity random source left its bound");
        if(roll>=threshold)return 0;
        int selected=random(effects.Length);Require(selected>=0 && selected<effects.Length,"Activity random candidate left its bound");
        return effects[selected];
    }
    private static string ReplaceLoadingMap(string dungeon,uint map)
    {
        var matches=Matches(dungeon,@"(`boss`\s+0\s+0\s+)\d+");Require(matches.Length==1,"Ambiguous initial loading map specification");
        var match=matches[0];return dungeon[..match.Index]+match.Groups[1].Value+map.ToString(CultureInfo.InvariantCulture)+dungeon[(match.Index+match.Length)..];
    }
    private static LocalFateTownRoute ReadTown(Source source,int minimum)
    {
        string town=source.ResolveText("town",135);var areas=Blocks(town,"area");Require(areas.Length==1,"Activity town must have one area");
        string[] header=Tokens(areas[0].Split("[permission]",StringSplitOptions.None)[0]);Require(header.Length==2 && Int(header[0])==0,"Invalid camp town area");
        string map=source.Text(PathValue(header[1]));Require(Scalar(areas[0],"need level")==minimum,"Camp town level gate mismatch");
        int gate=Role(areas[0],"dungeon gate");Require(gate==261,"Activity town dungeon gate mismatch");
        string world=source.ResolveText("worldmap",gate);
        // The camp's source gate resolves to the ordinary Epic Road worldmap in this
        // target archive. Event4171 supplies its own dungeon identity in the evt.
        // Preserve that source directory; activity entry uses only its prepared evt.
        Require(Integers(Block(world,"dungeon")).Length%2==0,"Invalid activity worldmap directory rows");
        Require(Block(map,"NPC").Contains("400001286",StringComparison.Ordinal) && Block(map,"NPC").Contains("400001287",StringComparison.Ordinal),"Camp NPC placements are missing");
        string guide=source.ResolveText("npc",400001287);
        int entryQuest=One(Block(areas[0],"need quest"));Require(entryQuest==8884,"Unsupported activity camp entry quest");
        string introduction=source.ResolveText("quest",entryQuest);
        string seria=source.ResolveText("town",38);
        if(source.IsClient110)
        {
            Require(Role(guide,"open link event popup")==0 && Scalar(guide,"open visible event")==4171
                && guide.Contains("`Decisions unto Destiny Info`",StringComparison.Ordinal)
                && Integers(Section(guide,"int data")).SequenceEqual(new[]{4171,44}),
                "110CN Destiny2 camp guide does not open the activity");
            Require(LocalQuestCatalog.Parse(8884,introduction,retainUnsupportedEligibility:false,isClient110:true).FateIntroduction
                && LocalQuestCatalog.Parse(8885,source.ResolveText("quest",8885),retainUnsupportedEligibility:false,isClient110:true).FateIntroduction,
                "110CN Destiny2 introductions do not match the activity");
            LocalFateExchangeCatalog.RequirePlacement(seria,1,400001285,source.Text,source.TryText);
            LocalFateExchangeCatalog.RequirePlacement(town,0,400001286,source.Text,source.TryText);
            LocalFateExchangeCatalog.RequirePlacement(town,0,400001287,source.Text,source.TryText);
        }
        var room=Blocks(seria,"area").SingleOrDefault(area=>Tokens(area.Split("[permission]",StringSplitOptions.None)[0]).FirstOrDefault()=="1")
            ??throw new InvalidDataException("Seria return area is missing");
        string roomMap=PathValue(Tokens(room.Split("[permission]",StringSplitOptions.None)[0])[1]);
        if(!roomMap.StartsWith("map/",StringComparison.OrdinalIgnoreCase))roomMap="map/"+roomMap;
        source.Text(roomMap);
        var returnPosition=Matches(room,@"`\[gate\]`\s+(\d+)\s+(\d+)").SingleOrDefault()
            ??throw new InvalidDataException("Seria return position is missing");
        // Native entry body supplies454/207. This reviewed local reopening route is
        // constrained to the resource-defined camp and Seria gate, not a general NPC teleport.
        return new(new(135,0,454,207,5),new(38,1,Coordinate(returnPosition.Groups[1].Value),Coordinate(returnPosition.Groups[2].Value),5),400001285,400001286,gate){EntryQuest=(ushort)entryQuest};
    }
    private static LocalItemTemplate ActivityItem(Source source,uint id,bool collection,
        ImmutableDictionary<uint,string>.Builder expirations,bool common=false)
    {
        string text=source.ResolveText("stackable",id);string path=source.Resolve("stackable",id);
        string type=Section(text,"stackable type").Trim();Require(type==(common?"`[material]` 0":collection?"`[material]` 1":"`[booster]` 0"),"Unsupported activity item type");
        Require(Section(text,"attach type").Trim()=="`[account]`" && Block(text,"usable job").Trim()=="`[all]`","Unsupported activity item ownership or job policy");
        if(collection)Require(Scalar(text,"stack in account inventory")==1,"Collection item lacks the account collection marker");
        if(common)Require(Has(text,"stack in account common item inventory") && Section(text,"stack in account common item inventory").Trim().Length==0,
            "Activity material lacks the native presence-only common inventory marker");
        string rawExpiry=Section(text,"expiration date",optional:true);
        string expiry=rawExpiry.Length==0&&LocalFixedExpirationPolicy.DisableFixedExpirations&&!Has(text,"expiration date")
            ?"":ParseActivityExpiration(Quoted(rawExpiry));
        Require(expirations.TryAdd(id,expiry),"Duplicate activity item reference");
        int minimum=Scalar(text,"minimum level");Require(minimum is >0 and <=255,"Invalid activity item minimum level");
        string stack=Section(text,"stack limit",optional:true);uint limit=collection?1:stack.Length==0?uint.MaxValue:Id(One(stack));
        var template=new LocalItemTemplate(id,LocalItemKind.Stackable,collection || common?(ushort)121:(ushort)65,
            collection || common?(ushort)176:(ushort)120,ushort.MaxValue,common?Math.Min(limit,LocalItemRules.CommonInventoryMaximumCount):limit,
            0,(byte)minimum,ushort.MaxValue,source.Hash(path)){FateCollection=collection,AccountCommonInventory=common};
        Require(LocalItemRules.ValidTemplate(template),"Invalid prepared activity item");return template;
    }
    internal static string ParseActivityExpiration(string value)
    {
        Require(DateTime.TryParseExact(value,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out _),
            "Invalid source activity expiration date");
        return value;
    }
    internal static ImmutableArray<LocalFateRankRule> ParseRanks(string body,bool sin)
    {
        string[] tokens=Tokens(body);int width=sin?10:9;Require(tokens.Length==7*width,"Activity rank row is incomplete");
        var result=ImmutableArray.CreateBuilder<LocalFateRankRule>(7);
        for(int at=0;at<tokens.Length;at+=width)
        {
            Require(tokens[at].StartsWith('`') && Int(tokens[at+1])==at/width && tokens.Skip(at+2).Take(3).All(token=>token.StartsWith('`')),
                "Invalid activity rank identity");
            int maximum=Int(tokens[at+5]),cost=Int(tokens[at+6]);Require(maximum is >0 and <=5 && cost>0,"Invalid activity rank capacity or cost");
            foreach(string number in tokens.Skip(at+7).Take(width-7))Int(number);
            result.Add(new(maximum,cost));
        }
        return result.MoveToImmutable();
    }
    internal static ImmutableArray<LocalFateLayout> ParseLayouts(int grid,string text)
    {
        Require(grid is >=0 and <5,"Activity grid exceeds native range");
        var edges=ImmutableDictionary.CreateBuilder<int,ImmutableArray<int>>();int[] values=Integers(Block(text,"grid preset info"));
        for(int at=0;at<values.Length;)
        {
            Require(values.Length-at>=2,"Truncated activity grid edge header");int id=values[at++],count=values[at++];
            Require(id is >=0 and <=255 && count is >=0 and <=255 && values.Length-at>=count,"Invalid activity grid edge");
            var next=values.Skip(at).Take(count).ToImmutableArray();at+=count;
            Require(next.Distinct().Count()==next.Length && next.All(node=>node is >=0 and <=255) && edges.TryAdd(id,next),"Duplicate activity grid edge");
        }
        Require(edges.Count is >0 and <=256 && edges.ContainsKey(0) && edges.Values.SelectMany(next=>next).All(edges.ContainsKey),"Activity grid refers to an unknown node");
        string[] presets=Blocks(text,"node preset");Require(presets.Length is >0 and <=256,"Invalid activity preset count");
        var result=ImmutableArray.CreateBuilder<LocalFateLayout>(presets.Length);
        for(int preset=0;preset<presets.Length;preset++)
        {
            var nodes=ImmutableDictionary.CreateBuilder<int,LocalFateNode>();
            foreach(string body in Blocks(presets[preset],"node"))
            {
                int id=Scalar(body,"id"),type=Scalar(body,"type");Require(edges.ContainsKey(id) && type is >=1 and <=7,"Unsupported activity node identity or type");
                string fixedText=SectionOrBlock(body,"fixed phase spawn",optional:true);
                var fixedWaves=ImmutableArray<ImmutableArray<int>>.Empty;
                if(fixedText.Length!=0)
                {
                    int[] rows=Integers(fixedText);var waves=new ImmutableArray<int>[5];int at=0;
                    for(int phase=0;phase<5;phase++)
                    {
                        Require(rows.Length-at>=2 && rows[at++]==phase,"Fixed activity waves have an invalid phase");int count=rows[at++];
                        Require(count is >0 and <=57 && rows.Length-at>=count,"Truncated fixed activity waves");
                        waves[phase]=rows.Skip(at).Take(count).ToImmutableArray();at+=count;
                        Require(waves[phase].All(wave=>wave is >0 and <=57),"Invalid activity wave identity");
                    }
                    Require(at==rows.Length,"Unexpected trailing fixed activity waves");fixedWaves=waves.ToImmutableArray();
                }
                Require(nodes.TryAdd(id,new(id,type,edges[id]){Hidden=Has(body,"hide"),FixedWaves=fixedWaves}),"Duplicate activity node");
            }
            Require(nodes.Count==edges.Count,"Activity node preset is incomplete");
            result.Add(new(grid,preset,nodes.ToImmutable()));
        }
        return result.MoveToImmutable();
    }
    private static ImmutableDictionary<int,ImmutableArray<int>> ParsePoints(string body)
    {
        int[] values=Integers(body);Require(values.Length==42,"Invalid seven-node five-phase point table");
        var result=ImmutableDictionary.CreateBuilder<int,ImmutableArray<int>>();
        foreach(int[] row in values.Chunk(6))Require(row[0] is >=1 and <=7 && row.Skip(1).All(point=>point>=0)
            && result.TryAdd(row[0],row.Skip(1).ToImmutableArray()),"Invalid or duplicate activity point row");
        return result.ToImmutable();
    }
    private static LocalFateBossPosition StartPosition(string map)
    {int[] row=Integers(Section(map,"dungeon start area"));Require(row.Length==4 && row.All(value=>value>=0),"Invalid activity boss spawn rectangle");
        return new(Coordinate(checked(row[0]+row[2]/2).ToString(CultureInfo.InvariantCulture)),Coordinate(checked(row[1]+row[3]/2).ToString(CultureInfo.InvariantCulture)));}
    private static int Role(string text,string tag)
    {var row=Matches(text,@"`\["+Regex.Escape(tag)+@"\]`\s+(\d+)");Require(row.Length==1,"Missing or ambiguous activity NPC role");return Int(row[0].Groups[1].Value);}
    private static ImmutableDictionary<(byte Job,int Kind,int Product),int> ReadShopPrices(string ability)
    {
        var tables=Matches(ability,@"^\[table\][ \t]*\n3[ \t]*\n(.*?)^\[/table\]");
        Require(tables.Length==2,"Activity shop must have one table 3 per camp");
        ImmutableDictionary<(byte,int,int),int>? offers=null;
        foreach(var table in tables)
        {
            var campOffers=ImmutableDictionary.CreateBuilder<(byte,int,int),int>();
            string body=table.Groups[1].Value;
            string[] kinds=Tokens(Block(body,"type price")),equipment=Tokens(Block(body,"equipment subtype price"));
            Require(kinds.Length==6 && kinds[2]=="`skill`" && equipment.Length==4 && equipment[0]=="`talisman`" && equipment[2]=="`normal`",
                "Activity shop price fields are incomplete");
            int skillPrice=Int(kinds[3]),talismanPrice=Int(equipment[1]),normalPrice=Int(equipment[3]);
            foreach(string jobBlock in Blocks(body,"job"))
            {
                string jobTag=Quoted(jobBlock.Split('\n',2)[0]);
                int job=LocalPvfItemTemplates.JobOrdinal(jobTag.Trim('[',']'));
                Require(job>=0,"Activity shop offer has an unknown job");
                foreach(string entry in Blocks(jobBlock,"type"))
                {
                    string type=Quoted(entry.Split('\n',2)[0]);
                    Require(type is "skill" or "equipment","Unexpected activity shop offer type");
                    if(Scalar(entry,"probability")==0)continue;
                    bool skill=type=="skill";
                    int product=Scalar(entry,skill?"skill index":"equipment index");
                    int price=skill?skillPrice:Has(entry,"talisman")?talismanPrice:normalPrice;
                    Require(campOffers.TryAdd(((byte)job,skill?1:2,product),price),"Duplicate activity shop offer for a job");
                }
            }
            if(offers is null)offers=campOffers.ToImmutable();
            else Require(campOffers.Count==offers.Count && campOffers.All(row=>offers.TryGetValue(row.Key,out int price) && price==row.Value),
                "Activity shop offers differ between camps");
        }
        return offers!;
    }
    private static ushort Coordinate(string value)=>ushort.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort number) && number<=short.MaxValue
        ?number:throw new InvalidDataException("Activity coordinate exceeds native range");
    private static uint Id(int value)=>value>0?(uint)value:throw new InvalidDataException("Activity resource identity must be positive");
    private static int Int(string value)=>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int number)
        ?number:throw new InvalidDataException("Invalid activity integer");
    private static int One(string text){int[] values=Integers(text);Require(values.Length==1,"Activity scalar has an invalid width");return values[0];}
    private static int Scalar(string text,string tag)=>One(Section(text,tag));
    private static int[] Integers(string text)=>Tokens(text).Select(Int).ToArray();
    private static string[] Tokens(string text)
    {
        var tokens=Matches(text,@"`[^`]*`|[^\s]+");return tokens.Select(token=>token.Value).ToArray();
    }
    private static string Quoted(string value)
    {string[] tokens=Tokens(value);Require(tokens.Length==1 && tokens[0].StartsWith('`') && tokens[0].EndsWith('`'),"Activity string is invalid");return tokens[0][1..^1];}
    private static string PathValue(string value)
    {string path=Quoted(value).Replace('\\','/').ToLowerInvariant();Require(path.Length is >0 and <=512 && !path.StartsWith('/')
        && !path.Contains(':') && path.Split('/').All(part=>part.Length>0 && part is not "." and not ".."),"Activity path is invalid");return path;}
    private static bool Has(string text,string tag)=>Matches(text,@"^\["+Regex.Escape(tag)+@"\][ \t]*$").Length==1;
    private static string SectionOrBlock(string text,string tag,bool optional=false)=>Has(text,"/"+tag)?Block(text,tag):Section(text,tag,optional);
    private static string Section(string text,string tag,bool optional=false)
    {string[] values=Sections(text,tag);Require(values.Length==(optional && values.Length==0?0:1),"Missing or ambiguous activity field: "+tag);return values.FirstOrDefault()??"";}
    private static string[] Sections(string text,string tag)=>Matches(text,@"^\["+Regex.Escape(tag)+@"\][ \t]*\n(.*?)(?=^\[|\z)")
        .Select(match=>match.Groups[1].Value.Trim()).ToArray();
    private static string Block(string text,string tag)
    {string[] blocks=Blocks(text,tag);Require(blocks.Length==1,"Missing or ambiguous activity block: "+tag);return blocks[0];}
    private static string[] Blocks(string text,string tag)=>Matches(text,@"^\["+Regex.Escape(tag)+@"\][ \t]*\n(.*?)^\[/"+Regex.Escape(tag)+@"\][ \t]*(?=\n|\z)")
        .Select(match=>match.Groups[1].Value).ToArray();
    private static Match[] Matches(string text,string expression)=>Regex.Matches(text.Replace("\r",""),expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2)).Cast<Match>().ToArray();
    private static void Require(bool valid,string message){if(!valid)throw new InvalidDataException(message);}

    private sealed class Source(PvfResourceProvider? provider,IReadOnlyDictionary<string,string>? synthetic,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>>? syntheticIndices)
    {
        private readonly Dictionary<string,string> _texts=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,IReadOnlyDictionary<long,string>> _indices=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,string> _identity=new(StringComparer.Ordinal);
        private readonly Dictionary<string,ResourceProbe> _probes=new(StringComparer.OrdinalIgnoreCase);
        private int _characters;
        public bool IsClient110=>provider?.BudgetPolicy.IsClient110==true;
        public ImmutableArray<ResourceProbe> Probes=>_probes.Values.OrderBy(probe=>probe.Path,StringComparer.Ordinal).ToImmutableArray();
        public string Text(string path)
        {
            path=path.Replace('\\','/').ToLowerInvariant();if(_texts.TryGetValue(path,out string? text))return text;
            text=provider is null?synthetic!.TryGetValue(path,out var value)?value:throw new FileNotFoundException("Synthetic activity resource is absent",path):provider.ReadText(path,Budget);
            text=text.Replace("\r","");Require(text.Length<=2*Budget && _texts.Count<256 && checked(_characters+text.Length)<=8*Budget,"Activity startup text budget exceeded");
            _texts.Add(path,text);_characters+=text.Length;Hash(path);return text;
        }
        public IReadOnlyDictionary<long,string> Index(string category)
        {
            if(_indices.TryGetValue(category,out var index))return index;
            Require(_indices.Count<(IsClient110?11:10),"Activity startup index budget exceeded");
            if(provider is null)index=syntheticIndices!.TryGetValue(category,out var rows)?rows:throw new InvalidDataException("Synthetic activity index is absent: "+category);
            else if(category.Equals("passiveobject",StringComparison.OrdinalIgnoreCase))
            {var portal=provider.ReadFatePortalIndex();index=portal.Entries;Hash(portal.SourcePath);}
            else index=provider.ReadCommerceIndex(category).Entries;
            _indices.Add(category,index);return index;
        }
        public string? TryText(string path)
        {
            try{return Text(path);}
            catch(FileNotFoundException error) when(string.Equals(error.FileName?.Replace('\\','/'),path,StringComparison.OrdinalIgnoreCase))
            {return null;}
        }
        public string Resolve(string category,long id)
        {
            Require(Index(category).TryGetValue(id,out string? path),"Activity referenced resource is absent: "+category+"/"+id);
            path=path!.Replace('\\','/').ToLowerInvariant();_identity[category+":"+id.ToString(CultureInfo.InvariantCulture)]=path;return path;
        }
        public string ResolveText(string category,long id)=>Text(Resolve(category,id));
        public string Hash(string path)
        {
            if(_probes.TryGetValue(path,out var found))return found.Sha256;
            var probe=provider is null?new ResourceProbe("synthetic",synthetic!.Count,path,Encoding.UTF8.GetByteCount(_texts[path]),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_texts[path])))):provider.Probe(path);
            _probes.Add(path,probe);_identity[path]=probe.Sha256;return probe.Sha256;
        }
        public string Ability()
        {
            string path=Root+"etc/decisionsuntodestinyability.co";
            string text=provider is null ? Text(path) : provider.ReadFateAbilityText();
            if(provider is not null)_probes.Add(path,provider.ProbeFateAbility());
            _identity[path]=ValidateAbilityHash(IsClient110,_probes[path].Sha256);
            return text;
        }
        public string RuleHash()
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach(var pair in _identity.OrderBy(pair=>pair.Key,StringComparer.Ordinal))hash.AppendData(Encoding.UTF8.GetBytes(pair.Key+"\0"+pair.Value+"\n"));
            return Convert.ToHexString(hash.GetHashAndReset());
        }
    }
}
