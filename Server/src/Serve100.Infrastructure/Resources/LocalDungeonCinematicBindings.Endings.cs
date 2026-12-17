using Serve100.Game;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class LocalDungeonCinematicBindings
{
    // Frozen reviewed source slices, not a generic movie interpreter. An edited
    // resource gets no new clear/entry authority until its ending is reviewed.
    private sealed record EndingSource(string Path,string Hash,bool Map=false);
    private sealed record EndingSpec(ushort Quest,uint Dungeon,byte Maze,uint Base,uint Layer,byte X,byte Y,byte BossX,byte BossY,
        uint Movie,bool Entry,string BaseShape,string LayerShape,EndingSource[] Sources);
    private static readonly EndingSpec[] Endings=
    [
        new(7996,291100317,9,292105261,292105275,0,0,0,0,3006,false,
            "89F82AD8DFC8082845E985E673190687E5CA0F5AFFF590977C9E04F7C1496F39","01966B8EC28EE3F357C00139B8CEF91D89E82FA8BC36438E1D31D88FC7EE04CA",
            [
                new("Map/CasinoRoyale/292105261.map","79B5CBA1355D682315A99AC2066CC0F0B7D2D77C344E8A2C0ACD4CD0ED4536BD",true),
                new("Map/CasinoRoyale/Action/292105261.act","34E4EA2C0DAE15F9D05B838B4290698BB40CFC093ABB6D602B04693766771943"),
                new("Cinematic/Dungeon/Harlem/Mission/3003_6109_mission_bnc.cmt","14C0401A15D9352126071F9AA28D60003B1CBCD9A8C4E096A587B0905B4189A2"),
                new("Map/CasinoRoyale/292105275.map","D8ADE97B046C7F011CFDB1CED4F472F64E7B9F3AAE6C663358D934D4AC49FDC3",true),
                new("Map/CasinoRoyale/Action/292105275.act","33E8CAA2D9485C8C1A159F2B5EFBCD531969E6F5672991EFB0FDC93D65ED6C3E"),
                new("Cinematic/Dungeon/Harlem/Mission/3006_6109_mission_bnc.cmt","7FF6B71D528D6AFFFBFD34E3672545247A1B9BC05F91D9858688FCD8540CC86B"),
                new("Monster/NewMonsters/Harlem/HarlemMission/Kashipa_Meatatarian/Kashipa_Meatatarian.mob","58A58B859C5FFDDBBDBD2CE3F86E61EF291817C9196DC451E2A0F376EA323E2E"),
            ]),
        new(6032,291100319,10,59913,59914,2,0,3,0,0,false,
            "A9D919EB55E917E8625431D6A3561F08994E1C1E0D065DBE1C44D52E1317F63A","D891775BF57A3B17F6F822F4E991F09EBE14B76C014B138A94D2A62F66E68251",
            [
                new("Map/FightClub/59913.map","094994D45DA629B0F8468A0B045C15E08DC4735A9CDC7CD46FE59926A0384953",true),
                new("Map/FightClub/59914.map","836BDDABCBAE0CB73A4284360E7EB5AF579E4BBEA84AD633DEE91A648FAE23C1",true),
            ]),
        new(6305,9610,0,655507,655508,1,0,1,0,4110,false,
            "225B3E7F4C8927969A6EFBEC6AF00AF300D5963C936F8E0F4AB39507796F2EEE","EBE5E6331BBDF3E0902CC771203F246075A4C916115A6F96D4B439C614D1159B",
            [
                new("Map/KContents3/TheEvildomgathering/655507_(1,0)_Q6304_Map1.map","72C5C00EA05821CA320CC1C252E253979F90228E2DE31C00E17F9A38A6193C2C",true),
                new("Map/KContents3/TheEvildomgathering/Action/655507.act","9665093A2D9DA31278D360D52B6ED60383B86B562A0FC3CF225067854F7AAF92"),
                new("Cinematic/Dungeon/TheEvildomgathering/dgn9610/655507.cmt","FA0365B2F72FC94E293BE076063334EC4039F62C81211BA6D3242B224BD56CDA"),
                new("Cinematic/Dungeon/TheEvildomgathering/dgn9610/655507_0.cmt","31B17B369908DC726E99755947001700BE20B9078CCF65C1727D7CBA30A21CF5"),
                new("Map/KContents3/TheEvildomgathering/655508_(2,0)_Q6304_Map2.map","17A9AA605B97FF355C2244EC7E9204ACBB99AD34253BD549E961926A8390DE38",true),
                new("Map/KContents3/TheEvildomgathering/Action/655508.act","A9954B8439520D01BE2ECC0B55C1FF7C1A71D717687FB6C55483A9542DD95E59"),
                new("Cinematic/Dungeon/TheEvildomgathering/dgn9610/655508.cmt","5E30DA18CDF5C98290F6FA125A30073FA8EA6D75FC0BF5A60AEC62307BA68C34"),
            ]),
        new(12109,291100422,2,292106643,100000445,1,0,1,0,4622,false,
            "2EDC23A691DD0AD886367997CBF48F3C8AF91B13A4EA9E9BAAA080C4CC9F0CBE","EA01A7E9A7E9BE57449DAA56E0D88D82DE21AFBC9ACF4E65A990A866D4FD9E75",
            [
                new("Map/KContents3/GentRevolt4/WestpieceHeadquarters/292106643.map","C83DA54609387D96882D2E7653BB8388F81F0B14CE4AAEC80E691E7EF76E2819",true),
                new("Map/KContents3/GentRevolt4/WestpieceHeadquarters/Action/12109_0.act","7936434F01CC3B04F8D722D9BD22ED65B983F7545277B16F314D67498249869B"),
                new("Cinematic/Dungeon/KContents3/ReArad/SkyWar/Q12109/4621.cmt","17FF957F03B385C39E5A34E94E9DF41C391DA9AC22395B10A958CA45B95E365E"),
                new("Map/KContents3/GentRevolt4/WestpieceHeadquarters/100000445.map","24CEADD51A4CC755DF1E8292E83FCE5FA390996DCE5A8FE96F141CC587061995",true),
                new("Map/KContents3/GentRevolt4/WestpieceHeadquarters/Action/12109_1.act","4E424C881495C0A02670B11DFEC0B7C3DFEBDFBD6E546A48EBFB77A5263ED584"),
                new("Cinematic/Dungeon/KContents3/ReArad/SkyWar/Q12109/4622.cmt","49F075184ED061824CF005387DCDEF1248DAAD397812BF7DCCD72AAC45A3D738"),
            ]),
        new(12307,100000326,4,100001167,100001168,0,0,0,0,13454,false,
            "C74ECC4394B3ACEAE16B1590E691A0E941C2D23FAE569285CA065EA52F07B1F6","92AF9393EC0523C048CE1EBF3B7B839E475184467BE4D08F0D756F83C16DDEFD",
            [
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/100001167.map","2E2E851AED69AACE43C7E996DD5432E95B0C1241DC50B7507D77F96C17FED350",true),
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/Action/Q12307_100001167.act","903628AD57CD38F6E1D7063C7002A81185808756A0F32A37224751754C9FAE2B"),
                new("Cinematic/Dungeon/KContents3/Siroco/Q_12307_100001167_1.cmt","F59F98E30F8FD9C4764C87B521E4C237926E0D3D67669C5DF4A07290DDF76DA0"),
                new("Cinematic/Dungeon/KContents3/Siroco/Q_12307_100001167_2.cmt","20B2631F0B94AD0C7A674B6848ABCCA27933E50F161A4B7E93E3B1B81A5CF517"),
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/100001168.map","0ECB6BF0EAFAC944234CFEB5D00B3B922DAC330418DF1762FA88E62E80C7A44F",true),
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/Action/Q12307_100001168.act","AA4079FA4E886C0148221335F207B6DD5DE363CF2D28E504791F430FF16D1120"),
                new("Cinematic/Dungeon/KContents3/Siroco/Q_12307_100001168.cmt","8714C90947BE94264F1A0FDE9B2017900DE94E7E70F834888F2F17892DCB01B4"),
            ]),
        new(12319,100000336,4,100001302,100001303,0,0,0,0,13952,false,
            "A7BCC21BF39B7A837BE8044BC2287FE2AE51D825A9FF0751B42BEAE415D11890","83261AFDC6CEDC3B6C6AFB502B4A3BFE70447D16A85CC939151BB2FA432768A9",
            [
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/100001302_DL.map","67438417DE9C2DFE9DFCE7BC6293D622FEBDEED591D09B4E1E9CF206A411A4DA",true),
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/Action/Q12319_100001302_DL.act","B833BFAD3006C9B986BCF38EF56E586C6CC12BEAEDBF71D445EF59E7015A35CD"),
                new("Cinematic/Dungeon/KContents3/Siroco/Siroco_DL/Q_12319_4.cmt","4403B39D6386B4D487E0D6D17DED1973EFDC235A4625A5B67E40208857F8BCB9"),
                new("Cinematic/Dungeon/KContents3/Siroco/Siroco_DL/Q_12319_5.cmt","B2DB9E6A8EF571B3EE1B3BF0FAF61DC5BB3504681032F440D428E8FF61A4E75E"),
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/100001303_DL.map","ED46D5B0420B983F3D706FD52118616DB25472ADFB59A10D4E0072BC1E00E5C7",true),
                new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/Action/Q12319_100001303_DL.act","35EA1DA0C3DC84603D4271D15B10FB0547EC4A64984F086BA8E2324FC9A9E80B"),
                new("Cinematic/Dungeon/KContents3/Siroco/Siroco_DL/Q_12319_6.cmt","69CEA54E489D95D498F4ACC01E1D7073A9FB76DA7E41745D7805AF4A802FD58C"),
            ]),
        new(12391,100000623,0,100002318,100002319,2,4,2,4,12940,false,
            "8BBE2620D7D446FB5E037A85ADDFE8D4A0F640107A5AE17531B87BDF7342E266","E297278579238FD079DB02A3B164CB2F589F829E21B94453B5CE19BBBD814164",
            [
                new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/100002318.map","59E283F3D24D654A65F3D5F59A66C6CDABFDBADDAA8C845E2CADD40049137BD5",true),
                new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/Action/Q12391_100002318.act","7BC32FB3164FA728FF2EF58BFE43891FD00A4C0F452A681E156FB1A3F972F138"),
                new("Cinematic/Dungeon/Scenario/Black_Purgatory/Q_12391_3.cmt","582E819F26FD3B1C3278DD352D8B0F4165A04345D529A9E2593E08BFBD699681"),
                new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/100002319.map","0B05DB42F2E6DFE6EDAFF9F42BEAA60A54A1CF5AD76516B9D4406B2A53DA361C",true),
                new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/Action/Q12391_100002319.act","81F89F17C000606654BA453C33CE2FFC9287A7D44742431A51CFA14C62455137"),
                new("Cinematic/Dungeon/Scenario/Black_Purgatory/Q_12391_5.cmt","0E6B0445357E7F62614AEA8137EFA7FE3CB67199A8C80CD3C8EE386D443FEE64"),
            ]),
        new(12401,100000629,0,100002508,100002509,2,4,2,4,12941,false,
            "FF337F92889EAF200988175EF3E8E1AE0DEDB2EE3963EFA01139EC1EDBBD8DFD","E63352359EEA97062E86C1D0ABDD74F74EF6154D12B3F340862FF9063F4890E2",
            [
                new("Map/Scenario/BlackPurgatory_Quest/Normal_AM/ChaosGate/100002508.map","EDB8ABA652D84FE05CC20F95C41DCEAB6674F5B128FA512C5175471F8387D653",true),
                new("Map/Scenario/BlackPurgatory_Quest/Normal_AM/ChaosGate/Action/Q12401_100002508.act","247950D34CF68C5E2310C9601752B5B67D25B514C555AAEC63F6CB8D5F6EF35A"),
                new("Cinematic/Dungeon/Scenario/Black_Purgatory/AM/Q_12401_3.cmt","789A68AA3A3805D8A880CBD0FEE13931DDC84A5409DFB067A54C3FB7BC750D27"),
                new("Map/Scenario/BlackPurgatory_Quest/Normal_AM/ChaosGate/100002509.map","A3DC9FDF39DD53E1696BCD94174445FCC2874399D5F72A0757D1C84BA2055A07",true),
                new("Map/Scenario/BlackPurgatory_Quest/Normal_AM/ChaosGate/Action/Q12401_100002509.act","D9015923C59F7BBCC443FB9C3147213AAB9D75DBBEDEC81B9400B98E655F5EEE"),
                new("Cinematic/Dungeon/Scenario/Black_Purgatory/AM/Q_12401_5.cmt","BC426A38DE2ECCDF3F4443B34ED7D2CA0D453CFCD3ADB8346ABD3167D8776C77"),
            ]),
        new(12421,100002482,0,100003309,100003347,0,0,0,0,12969,true,
            "E67EEF340ADF9A064AF172DD6F1BA342841CB953AC933C3A81FD12C8172748A1","6BC2367E166B51828995336018BB7C1742C14F252AEF630AA93BE4E0D66030B2",
            [
                new("Contents/2021/Ozma_Raid/Dungeon/Quest/100002482_InsideDoorOfChaos/Map/100003309.map","39B9B18FC3411CFB089E0E6CAA79C6AA5AC8203B5D3121D817753764DB3893BB",true),
                new("Contents/2021/Ozma_Raid/Dungeon/Quest/100002482_InsideDoorOfChaos/Map/Action/100003309.act","0FE1472EFA243D290D0476DED41C082F25D0EE0836FE7B3BA06F23B8D34F6E2E"),
                new("Contents/2021/Ozma_Raid/Cinematic/Quest/Q_12421_1.cmt","6C792F1824DBB2C4AD1DB35DC920CD5710A8F6ABB6D5FAC9B071CF72281EDD30"),
                new("Contents/2021/Ozma_Raid/Dungeon/Quest/100002482_InsideDoorOfChaos/Map/100003347.map","EB38DAE98077653FF2ACFC3D7B53F4CAD235BE4380718B1248097D8EB603371C",true),
                new("Contents/2021/Ozma_Raid/Dungeon/Quest/100002482_InsideDoorOfChaos/Map/Action/100003347.act","3406C223E52534F7D4892CF5A18598DB7069A28171A561EE5160E256C50217AE"),
                new("Contents/2021/Ozma_Raid/Cinematic/Quest/Q_12421_2.cmt","9ADC4170F4D419D24ABDDB1E97C96144E549C03EB486AFD2D23A858AF68D7074"),
            ]),
    ];

    private static readonly EndingSpec Client110SirocoEnding=new(12307,100000326,4,100001167,100001168,0,0,0,0,13454,false,
        "AF8D4C515A7A5723017934D7AFE675A58D1C092FEDD5FB7F7830F140F700C527","92AF9393EC0523C048CE1EBF3B7B839E475184467BE4D08F0D756F83C16DDEFD",
        [
            new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/100001167.map","7CE2F5B9A58926D22B971884EB957AB23B1231B259268436E2C0019098277E1E",true),
            new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/Action/Q12307_100001167.act","2667F9B9C1BA6D19B04CDE5AC569FD6F79ECB92DB17DCD3FA711E6AC37E62689"),
            new("Cinematic/Dungeon/KContents3/Siroco/Q_12307_100001167_1.cmt","17A9ED5B0B021DA87413717C49B25A32D6BCE46BEFCF7FF327AA476B9C9D85C4"),
            new("Cinematic/Dungeon/KContents3/Siroco/Q_12307_100001167_2.cmt","04FC65C45412ADB6D579D296E127738E7DFC61021F8CB512A69EB31331F1A845"),
            new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/100001168.map","566E6044BF74B5A9EE8B0AA64122EC6AC1F0A757E837DE86F1F9D6ADB6B31E0F",true),
            new("Map/KContents3/Siroco_Quest/Pieces_of_Memories/Action/Q12307_100001168.act","220AA161B296B91E5EE15C5317190ADAA6EA7AA2EB6DD54A670EA7A5DC0E2FBD"),
            new("Cinematic/Dungeon/KContents3/Siroco/Q_12307_100001168.cmt","BF37EF8E70FAF6299FE215FF5F3C855F8007ADFF5E5B39960C948450AFE7612A"),
        ]);

    private static readonly EndingSource[] Client110OculusFinaleSources=
    [
        new("Map/KContents3/Oculus/PilgrimSanctuary/100008567.map","8ABC1DE09C62FF348742BD8813976739620A299B83989138E8A525F2201CF0F5",true),
        new("Map/KContents3/Oculus/PilgrimSanctuary/Action/Q21087_14891.act","E270A5FB2E8EF7D1DCC7D331E942A2EACA364F00A549B1BB5AB4685324001AA5"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21087_14891.cmt","1B0CD3BE412FB9DC3D53F8B77D83804C2AF37EC475E01D0267BAD1F741036080"),
        new("Map/KContents3/Oculus/PilgrimSanctuary/100008568.map","A10135ABD776FDA616B048EAFDD3B83F5B3E3F14BAA9ED7D8A11B66AE2EBCCD4",true),
        new("Map/KContents3/Oculus/PilgrimSanctuary/Action/Q21087_14892.act","7EECF5F2597B2424F4B1EE4772D51E869A0EECB9DA42D4DC2AFB73A0FB4632E6"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21087_14892.cmt","465FB8C72EE156A4A343A66C46A595DC11C613AA5009B388D737E32F1F24A2F0"),
    ];

    private static readonly EndingSource[] Client110OculusSequenceSources=
    [
        new("Map/KContents3/Oculus/PilgrimSanctuary/100008522.map","719882BA8D3C4F1336696FBE4AD7EA165D3CCE17CCD6C2615DB95AB7BD013A8E",true),
        new("Map/KContents3/Oculus/PilgrimSanctuary/Action/Q21084_14881.act","E314B8354334532ABCE94DF1BBCCB2409763B62F29F1883A50B38EB17FB3CCCD"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21084_14881.cmt","14872B9984EEA3ECD0499791D58B919740B63087879F291827F544ADD4FFE2B5"),
        new("Map/KContents3/TowerofDespair/TowerUp/100008528.map","2CA54A312C18C60AA822CE4FE83D9E4FFBFEB3C9875E221FE2B4FA9078C780E2",true),
        new("Map/KContents3/TowerofDespair/TowerUp/Action/Q21084_14882.act","23EB15A5CB701DE912061F26B421E7B080463FFA45BC5C0C7631F64A9B80BCAB"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21084_14882.cmt","B492E7183329339A5EE572FD587CB43025EE5E33503E0642135171EEF2F2EC7D"),
        new("Map/KContents3/Oculus/PilgrimSanctuary/100008529.map","D18485E54972014119331309AF950304274E49794DD5A634E6F03B8E21B71E5F",true),
        new("Map/KContents3/Oculus/PilgrimSanctuary/Action/Q21084_14883.act","91D0400CB84E480950BF68C7B70BE8EA380ADC8C34AA96F4667D09B0BA07F6AF"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21084_14883.cmt","742BB1564E5FF0D266429D2D3C15C1EB3DB44CC4E15ECF3C452D725936FC1230"),
    ];

    private static readonly EndingSource[] Client110OculusVisionSources=
    [
        new("Map/KContents3/Siroco_Quest/Coffin/TrueCoffin_3/100008537.map","F639667AB5CFD954E40FB5794F4C747D77D73D08ECC4F980C809EDA81BF7BEB3",true),
        new("Map/KContents3/Siroco_Quest/Coffin/TrueCoffin_3/Action/Q21086_14889.act","45F3B9522099516B44A0B690CBEF6DF2C283012F9DF17F1AD75EAF4F06A8A56D"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21086_14889.cmt","A6CAED9DC9A1F54F9BEC8F09CA479E0655C1FF975BF780ED5975E6A0AFDFAE5A"),
        new("Map/KContents3/Oculus/PilgrimSanctuary/100008538.map","11F1BC26085AC86EE3DBB72A12959340CCC7C75C599A0C7B5BBA02D40B437320",true),
        new("Map/KContents3/Oculus/PilgrimSanctuary/Action/Q21086_14890.act","C56E2AC23C62EBDEF92BC41E194243D8DA37508776A26C5F8BF2CA970772D137"),
        new("Contents/2022/New_Scenario_Renewal/Season_10/TheOculus/Cinematic/Q21086_14890.cmt","9B487E1F00A412634F98424115BC77364C36D1C9D180C5B10EA909AE81E27C81"),
    ];

    private static LocalDungeonRoom BindClient110OculusCinematics(LocalDungeonDefinition definition,LocalDungeonRoom room,Func<string,bool,string> read)
    {
        var sources=room.MapId switch
        {
            100008522=>Client110OculusSequenceSources,
            100008537=>Client110OculusVisionSources,
            _=>Client110OculusFinaleSources
        };
        foreach(var source in sources)
        {
            string text;
            try{text=read(source.Path,source.Map);}catch(FileNotFoundException){return room;}
            if(Hash(text)!=source.Hash)return room;
        }
        var hash=Hash(definition.ResourceHash+"\n"+string.Join('\n',sources.Select(source=>source.Hash)));
        if(room.MapId==100008522)
            return room with {CinematicEntry=new(100008528,14881,hash),
                CinematicLayer=room.CinematicLayer! with {CinematicDestroys=[new(1,14883,null,hash)]}};
        if(room.MapId==100008537)
            return room with {CinematicEntry=new(100008538,14889,hash),
                CinematicLayer=room.CinematicLayer! with {CinematicDestroys=[new(0,14890,null,hash)]}};
        return room with {CinematicLayer=room.CinematicLayer! with {CinematicDestroys=[new(2,14892,null,hash)]}};
    }

    private static string EndingShape(LocalDungeonRoom room)=>Hash(JsonSerializer.Serialize(new
        {room.Gates,room.Monsters,room.Companions,room.MapAliases,room.PassiveObjectCodes,room.NpcTemplates}));

    // 110CN moved Chaos Gate's boss to the first layer of the last cell.
    // Its ACT advances to the final movie when 109012412 dies, not when the
    // two other scripted actors produce death reports. Those actors still spawn.
    private static LocalDungeonDefinition BindClient110ChaosGateEnding(LocalDungeonDefinition definition,Func<string,bool,string> read)
    {
        var room=definition.Rooms.SingleOrDefault(r=>r is {MapId:100002318,X:3,Y:4});
        if(room?.CinematicLayer is not {MapId:100008494,X:3,Y:4} battle
            ||room.ExtraCinematicLayers.Length!=1
            ||room.ExtraCinematicLayers[0] is not {MapId:100002319,X:3,Y:4,Monsters.Length:0} ending
            ||EndingShape(room)!="EE55A632B2B29F7A8956BEBB58B139EF23DCA1089DDC6331430A3930BFB2C04C"
            ||EndingShape(battle)!="2C765FAEDFB56DFB7D941BB255F15272F0F1491D805E4D4A36318CE6E1F11BA4"
            ||EndingShape(ending)!="D86BA0915E0FB5639E225310D7C8C55A6918EE3130C8D2BD3AAEB261AE5412B6"
            ||battle.Monsters[4] is not {Code:109012412,Type:3,Dummy:false,BlocksRoom:true})
            return definition;
        EndingSource[] sources=
        [
            new("Dungeon/Scenario/Black_Purgatory_Quest/Normal/ChaosGate.dgn","2CA0D328BA17D405A6E5B121F0726877699900014CD36BCDD0A7B247B8407AFD"),
            new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/100002318.map","7245D4A047D5DF8062A01CE4D51D0DCA3A561F15C8C262639832629DA57A2803",true),
            new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/Action/Q12391_100002318.act","8611D4998AD6668A15FA9F1D97366F970CB8351F709347DD83F6269DC3FC45ED"),
            new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/100008494.map","98C9B96F85AAE77B80BA0142F172AD25551E8A7684741A3BC99A5CF9940CDE79",true),
            new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/Action/Q12391_100008494.act","2CDC80C7A340D11A36F32374B3F2E0F0AB22A13AEB9E7BB010FCC87EAA621766"),
            new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/100002319.map","FD4F9AB6D320D6C0A9C89976C652F3EDDB00EFD8C38717CFF113F484844CD2D8",true),
            new("Map/Scenario/BlackPurgatory_Quest/Normal/ChaosGate/Action/Q12391_100002319.act","8E4B492C2438FA9303A54E48BBDE1F9B33A5B84BBB9FCC372E08F5E9145B97BC"),
        ];
        foreach(var source in sources)
        {
            try { if(Hash(read(source.Path,source.Map))!=source.Hash)return definition; }
            catch(FileNotFoundException){return definition;}
        }
        // The real boss receipt owns the ending's clear-map objective. Merely
        // loading the empty ending still cannot substitute for that receipt.
        var actors=battle.Monsters.SetItem(3,battle.Monsters[3] with {BlocksRoom=false})
            .SetItem(5,battle.Monsters[5] with {BlocksRoom=false});
        var updated=room with {CinematicLayer=battle with {Monsters=actors,MapAliases=battle.MapAliases.Add(ending.MapId)}};
        var rooms=definition.Rooms.Select(r=>r==room?updated:r).ToImmutableArray();
        string proof=Hash(string.Join('\n',sources.Select(source=>source.Path+":"+source.Hash)));
        return definition with {Rooms=rooms,Start=rooms.Single(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y),
            ResourceHash=Hash(definition.ResourceHash+"\nchaos-gate-12391:"+proof)};
    }

    internal static LocalDungeonDefinition BindEndingSource(LocalDungeonDefinition definition,Func<string,bool,string> read)
    {
        bool Matches(EndingSpec s)=>s.Dungeon==definition.Id&&s.Maze==definition.MazeIndex
            &&definition.QuestConnections.SetEquals([s.Quest]);
        if(definition is {Client110RelaxedStory:true,Id:100000623,MazeIndex:0,BossX:3,BossY:4}
            &&definition.QuestConnections.SetEquals([12391]))
            return BindClient110ChaosGateEnding(definition,read);
        var spec=definition.Client110RelaxedStory&&Matches(Client110SirocoEnding)
            ?Client110SirocoEnding:Endings.SingleOrDefault(Matches);
        if(spec is null||definition.BossX!=spec.BossX||definition.BossY!=spec.BossY)return definition;
        var room=definition.Rooms.SingleOrDefault(r=>r.MapId==spec.Base&&r.X==spec.X&&r.Y==spec.Y);
        if(room?.CinematicLayer is not {} layer||layer.MapId!=spec.Layer||layer.X!=spec.X||layer.Y!=spec.Y
            ||layer.CinematicLayer is not null||EndingShape(room)!=spec.BaseShape||EndingShape(layer)!=spec.LayerShape)return definition;
        var evidence=new List<string>{definition.ResourceHash,$"ending:{spec.Quest}:{spec.Dungeon}:{spec.Maze}:{spec.Base}:{spec.Layer}:{spec.Movie}:{spec.Entry}"};
        foreach(var source in spec.Sources)
        {
            string text;
            try{text=read(source.Path,source.Map);}catch(FileNotFoundException){return definition;}
            string hash=Hash(text);
            if(hash!=source.Hash)return definition;
            evidence.Add(source.Path);evidence.Add(hash);
        }
        string proofHash=Hash(string.Join('\n',evidence));
        var proof=new LocalDungeonCinematicClearProof(spec.Layer,spec.Movie,proofHash);
        if(spec.Entry)
        {
            // Quest12421's base movie12969 changes map; it does NOT kill its
            // base dummy. Only the loaded layer's movie12998 GROUP DESTROY may
            // yield the two real zero-reward C39 receipts. Never synthesize one.
            var terminal=new byte[]{0,1}.Select(index=>new LocalDungeonCinematicDestroyRule(index,12998,null,proofHash)).ToImmutableArray();
            room=room with {CinematicEntry=proof,CinematicLayer=layer with {CinematicDestroys=terminal}};
        }
        else
        {
            // 7996 has a malformed POS destroy selector in the ending movie.
            // This exact movie is permitted as a clear-map alias after the real
            // base clear, never as proof of a generated layer actor's death.
            // Movie0 (6032) proves two exact nonblocking scenes, not a movie.
            room=room with {CinematicClear=proof};
            // 7996's exact map hides actor10; its ACT starts movie3003 after
            // only codes107001877/8/9 (the first nine guards) are gone, then
            // changes map. Preserve the hidden actor, but never require or
            // fabricate its death before this authored transition.
            if(spec.Quest==7996)
                room=room with {Monsters=room.Monsters.SetItem(10,room.Monsters[10] with {BlocksRoom=false})};
        }
        var rooms=definition.Rooms.Select(r=>r.X==room.X&&r.Y==room.Y?room:r).ToImmutableArray();
        return definition with {Rooms=rooms,Start=rooms.Single(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y),
            ResourceHash=Hash(definition.ResourceHash+"\n"+proofHash)};
    }
}
