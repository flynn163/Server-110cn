using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SeriaCommerceImportTests
{
    // Independent frozen scene inventory from the matching-PVF import gaps.
    private static readonly string[] ImportedScenePaths=
    [
        "map/Town/SilverCrown/Gate_SilverCrown.map",
        "map/Town/Underfoot/Gate_Underfoot.map",
        "map/Town/Sewer/Gate_Sewer.map",
        "map/Town/Behemoth/Gate_Behemoth.map",
        "map/Town/ShelterOfNorth/Gate_ShelterOfNorth.map",
        "map/Town/Slough/Gate_Slough.map",
        "map/Town/Sainthorn/Gate_Sainthorn.map",
        "map/Town/kor_Dragon_shonan_holyland/Gate_shonan_holy01.map",
        "map/Town/BattleShip/Gate_BattleShip.map",
        "map/Town/BattleShip2/Gate_BattleShip.map",
        "map/Town/MirrorArad/Gate_West.map",
        "map/Town/Jelva/Gate_Jelva.map",
        "map/Town/MetroCenter/Gate_MetroCenter.map",
        "map/Town/CentralPark/Gate_CentralPark.map",
        "map/Town/Jelva_raid/Gate_Jelva.map",
        "map/Fiendwar_KR/Town/Gate_Fiend.map",
        "map/GContents/190307_Preyraid/Town/Gate_Prey.map",
        "map/Town/Ashy_Graveyard/(F)Gate_Ashy_Graveyard.map",
        "map/KContents2/TheEvildomWar/Town/Pharming/Gate_TheEvildomWar.map",
        "map/Town/Sainthorn_Heaven/Gate_Sainthorn_Heaven.map",
        "map/KContents2/TheOculus/Town/Gate_TheOculus.map",
        "map/KContents2/Siroco_raid_hard/Town/Siroco_raid_seria_room.map",
        "map/KContents2/Black_Purgatory/Town/Black_Purgatory_Gate.map",
        "map/Cataclysm/Town/Chantri_Raid/Gate_Chantri.map",
        "map/Cataclysm/Town/Chantri_Revelation/Gate_Chantri.map",
        "CommonMap/Town/210527_OzmaRaid/ChestTown_OzmaRaid_seria.map",
        "map/GContents/190523_teaching_Fiendwar/Town/chn_Gate_xian.map"
    ];
    private static IEnumerable<(string,Func<Task>)> SceneCases()
    {
        yield return("Seria commerce exact twenty-seven regional entry scenes admit only the frozen NPC2",RegionalScenes);
        yield return("Seria commerce regional imports preserve overrides and reject unknown conditional or changed dependencies",RegionalBoundaries);
        yield return("110CN Seria commerce resolves ten content gates by literal then regional member and retains area permissions",ContentGates);
        yield return("110CN Seria commerce Unknown Forest uses its explicit regional member and only the local NPC override",ForestOverride);
        yield return("110CN Seria commerce content gates reject unconfirmed paths and malformed or missing dependencies",ContentBoundaries);
    }

    // Independent inventory of the ten ordinary imports. Unknown Forest is a distinct resource form.
    private static readonly (ushort Town,ushort Area,string Path)[] ContentScenes=
    [
        (65,0,"Contents/2023/RoadOfDomination/Map/town/Road_of_Domination_Town/Gate_Room.map"),
        (129,0,"Contents/2023/RoadOfDomination/Map/town/Road_of_Domination_Town/Gate_Room_Control.map"),
        (141,0,"Contents/2022/NoblesseCode/Map/Town/SeriaGate/Gate.map"),
        (146,0,"Contents/2022/StolenLandIspins/Map/Town/StolenLandIspins_0.map"),
        (146,3,"Contents/2022/StolenLandIspins/Map/Town/StolenLandIspins_3.map"),
        (152,0,"Contents/2022/BakalRaid/Map/Town/SeriaGate/Gate.map"),
        (160,0,"Contents/2022/DimensionCloister/Town/DimensionCloister_0.map"),
        (161,0,"Contents/2022/MachineRevolution/Town/MachineRevolution_Seria.map"),
        (170,0,"Contents/2023/CodeNameGaeBolg/Town/BastionControlStation_Seria.map"),
        (178,0,"Contents/2023/DuskyIsland/Town/WatcherVillage_0.map")
    ];
    private const string ForestScene="Contents/2023/UnknownForest/Town/UnknownForest_Seria.map";
    private const string ForestImport="[import script]\n`Common/(R)Gate_Seria.map`\n";
    private const string Regional="map/common/(r)gate_seria.map";
    private const string Literal="map/common/gate_seria.map";
    private const string CommonActors="[NPC]\n2 `[right]` 559 111 0 32 `[right]` 882 190 0 7 `[left]` -2 10 0\n[/NPC]\n";
    private static Task ContentGates()
    {
        var texts=new Dictionary<string,string>{{Regional,CommonActors}};
        var towns=new Dictionary<long,string>();
        foreach(var (town,area,path) in ContentScenes)
        {
            string file=towns[town]=$"town/{town}.twn";
            texts[file]=texts.GetValueOrDefault(file,"")+$"[area]\n{area} `{path}`\n[permission]\n[need level]\n100\n[/permission]\n[/area]\n";
            texts[path]=Main;
        }
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"town",towns}};
        var scenes=TownRouteCatalog.CommerceScenes.Read(new CommerceResourceTexts(texts,indices,ResourceBudgetPolicy.Client110));
        Check.True(scenes.Gaps.IsEmpty);
        foreach(var (town,area,path) in ContentScenes)
        {
            var actor=TownRouteCatalogTests.Character(110) with {Town=town,Area=area};
            Check.True(scenes.HasNpc(actor,2)&&scenes.HasNpc(actor,32)&&!scenes.HasNpc(actor,7));
            Check.True(!scenes.HasNpc(actor with {Level=99},2));
            Check.True(scenes.ImportedResourceHash(path) is {Length:64});
            Check.Throws<InvalidDataException>(()=>ReadScene(path));
        }
        // A real literal overrides the regional member, including its identity.
        texts[Literal]="[NPC]\n6 `[right]` 20 40 0\n[/NPC]\n";
        var literal=TownRouteCatalog.CommerceScenes.Read(new CommerceResourceTexts(texts,indices,ResourceBudgetPolicy.Client110));
        var visitor=TownRouteCatalogTests.Character(110) with {Town=146,Area=3};
        Check.True(literal.HasNpc(visitor,6)&&!literal.HasNpc(visitor,2));
        Check.True(literal.ImportedResourceHash(ContentScenes[4].Path)!=scenes.ImportedResourceHash(ContentScenes[4].Path));
        return Task.CompletedTask;
    }
    private static Task ForestOverride()
    {
        const string local="[NPC]\n2 `[right]` 555 112 0 22 `[right]` 367 200 0\n[/NPC]\n";
        var probes=new List<string>();
        var result=TownNpcPlacements.ReadSeriaCommerce(ForestScene,ForestImport+local,RootHash,
            path=>{probes.Add(path);return (CommonActors,RootHash);},ResourceBudgetPolicy.Client110);
        Check.Equal(Regional,probes.Single());
        Check.Equal(2,result.Npcs.Length);
        Check.Equal(new TownNpcPlacements.Placement(2,555,112),result.Npcs[0]);
        Check.Equal(22u,result.Npcs[1].Id);
        Check.Throws<FileNotFoundException>(()=>TownNpcPlacements.ReadSeriaCommerce(ForestScene,ForestImport+local,RootHash,
            path=>path==Literal?(CommonActors,RootHash):null,ResourceBudgetPolicy.Client110));
        foreach(string bad in new[]{ForestImport,Main+local,ForestImport+local+local})
            Check.Throws<InvalidDataException>(()=>TownNpcPlacements.ReadSeriaCommerce(ForestScene,bad,RootHash,
                _=>(CommonActors,RootHash),ResourceBudgetPolicy.Client110));
        return Task.CompletedTask;
    }
    private static Task ContentBoundaries()
    {
        string path=ContentScenes[0].Path;
        void Reject(string scene,string source,string dependency)=>Check.Throws<InvalidDataException>(()=>
            TownNpcPlacements.ReadSeriaCommerce(scene,source,RootHash,_=>(dependency,RootHash),ResourceBudgetPolicy.Client110));
        Reject(path+".bak",Main,CommonActors);
        Reject(path,ForestImport,CommonActors);
        Reject(path,Main+Main,CommonActors);
        Reject(path,"[condition]\n1\n"+Main+"[/condition]",CommonActors);
        foreach(string invalid in new[]{"",CommonActors+Main,CommonActors+CommonActors,CommonActors.Replace("[/NPC]",""),
            CommonActors.Replace("559","32768"),CommonActors.Replace("`[left]`","`[unknown]`")})
            Reject(path,Main,invalid);
        var probes=new List<string>();
        Check.Throws<FileNotFoundException>(()=>TownNpcPlacements.ReadSeriaCommerce(path,Main,RootHash,
            candidate=>{probes.Add(candidate);return candidate==Literal||candidate==Regional?null:(CommonActors,RootHash);},
            ResourceBudgetPolicy.Client110));
        Check.True(probes.SequenceEqual(new[]{Literal,Regional}));
        return Task.CompletedTask;
    }
    private static TownNpcPlacements.CommercePlacement ReadScene(string path,string main=Main,string imported=Imported,string? hash=null)
        =>TownNpcPlacements.ReadSeriaCommerce(path,main,hash??RootHash,dependency=>
            dependency.Contains("(r)",StringComparison.Ordinal)?(imported,TownNpcPlacements.SeriaResourceHash):null);
    private static Task RegionalScenes()
    {
        Check.Equal(27,ImportedScenePaths.Length);
        var identities=new HashSet<string>();
        foreach(string path in ImportedScenePaths)
        {
            var result=ReadScene(path);
            Check.Equal(1,result.Npcs.Length);Check.Equal(new TownNpcPlacements.Placement(2,455,125),result.Npcs[0]);
            Check.True(identities.Add(result.ResourceHash));
            Check.Equal(result.ResourceHash,ReadScene(path.ToUpperInvariant()).ResourceHash);
        }
        return Task.CompletedTask;
    }
    private static Task RegionalBoundaries()
    {
        string path=ImportedScenePaths[0];
        var replacement=ReadScene(path,Main+"[NPC]\n7 `[left]` 100 101 0\n[/NPC]\n");
        Check.Equal(1,replacement.Npcs.Length);Check.Equal(7u,replacement.Npcs[0].Id);
        Check.True(ReadScene(path,Main+"[NPC]\n[/NPC]\n").Npcs.IsEmpty);
        foreach(string unknown in new[]{"map/Town/Unknown/Gate_Unknown.map",path+".bak","map/common/(r)gate_seria.map"})
            Check.Throws<InvalidDataException>(()=>ReadScene(unknown));
        foreach(string bad in new[]{Main.Replace("Common/Gate_Seria.map","Common/Other.map",StringComparison.Ordinal),Main+Main,
            "[condition]\n1\n"+Main+"[/condition]\n","[unknown scope]\n"+Main+"[/unknown scope]\n"})
            Check.Throws<InvalidDataException>(()=>ReadScene(path,bad));
        Check.Throws<InvalidDataException>(()=>TownNpcPlacements.ReadSeriaCommerce(path,Main,RootHash,_=>(Imported,new string('B',64))));
        Check.Throws<FileNotFoundException>(()=>TownNpcPlacements.ReadSeriaCommerce(path,Main,RootHash,_=>null));
        Check.Throws<InvalidDataException>(()=>ReadScene(path,imported:Main+Imported));
        Check.Throws<InvalidDataException>(()=>ReadScene(path,imported:Imported+new string(' ',1024*1024)));
        return Task.CompletedTask;
    }
}
