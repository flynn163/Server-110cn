using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private bool OperationHopeUnlocked(LocalCharacter character)=>character.Gameplay.Initialized
        &&(IsClient110||character.Gameplay.Quests.Cleared.GetValueOrDefault(LocalOperationHopeLayout.UnlockQuest)!=0);

    internal static bool IsOperationHopeSelector(string text,bool isClient110)
    {
        const uint id=LocalOperationHopeLayout.Dungeon;
        var selectors=ParseSkySelector(text,isClient110);
        return selectors is [{Dungeon:id,Quest:LocalOperationHopeLayout.UnlockQuest,InProgress:false}]
            ||(isClient110&&selectors is
            [
                {Dungeon:id,Quest:LocalOperationHopeLayout.UnlockQuest,InProgress:false},
                {Dungeon:100003243,Quest:6300,InProgress:true},
                {Dungeon:100003243,Quest:6301,InProgress:true}
            ]);
    }

    private ImmutableArray<LocalDungeonDefinition> PrepareOperationHope(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters,LocalMonsterObjectTypes objectTypes)
    {
        const uint id=LocalOperationHopeLayout.Dungeon;
        if(!worlds.Entries.TryGetValue(LocalOperationHopeLayout.Gate,out string? worldPath)||!dungeons.Entries.TryGetValue(id,out string? dungeonPath))return [];
        bool isClient110=resources.BudgetPolicy.IsClient110;
        if(!IsOperationHopeSelector(resources.ReadText(worldPath,Budget),isClient110))
            throw new InvalidDataException("Operation Hope world selector has an unexpected quest or dungeon");
        var fame=isClient110
            ?ReadClient110DungeonFame(resources.ReadText(Client110DungeonFamePath,resources.BudgetPolicy.MaxScriptBytes),new HashSet<uint>{id})
                .GetValueOrDefault(id)
            :default;
        string dungeon=resources.ReadText(dungeonPath,Budget);
        if(Scalar(dungeon,"operation hope dungeon",0)!=1||Scalar(dungeon,"continuous dungeon",0)!=1)
            throw new InvalidDataException("Operation Hope source lacks its native dungeon markers");
        string info=resources.ReadText("etc/dungeonetc/operationhopedungeoninfo.etc",Budget);
        var missions=LocalGameplayResourceText.Integers(Block(info,"mission info list")).Select(value=>checked((ushort)value)).ToImmutableArray();
        var missionRows=LocalOperationHopeRewardCatalog.ReadMissions(resources,missions);
        var (markers,markerIdentity)=ReadHopeMarkers(monsters,missionRows);
        var quota=LocalOperationHopeQuotaReader.Read(resources);
        var areas=ReadHopeMaps(info,missions);
        var warps=LocalEvildomWarCatalog.ReadMazeWarps(dungeon);
        var chance=LocalGameplayResourceText.Integers(Section(info,"hidden boss appear rate"));
        if(chance is not [>=0,>0]||chance[0]>chance[1])throw new InvalidDataException("Operation Hope hidden boss rate is invalid");
        ushort fatigue=checked((ushort)Scalar(info,"fatigue value",-1)),minimumFatigue=checked((ushort)Scalar(info,"need fatigue",-1));
        string[] variants=Regex.Split(dungeon,@"(?m)^\[maze info\]\s*$").Skip(1).ToArray();
        if(variants.Length is <2 or >255)throw new InvalidDataException("Operation Hope has no ordinary/hidden layout selection");
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
        for(int i=0;i<variants.Length;i++)
        {
            if(Regex.IsMatch(variants[i],@"(?m)^\[hidden boss maze\]")!=(i!=0))
                throw new InvalidDataException("Operation Hope hidden maze marker is ambiguous");
            var definition=ParseDefinition(id,dungeon,map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),
                code=>monsters.Entries.ContainsKey(code),i,mainline:true,objectTypes:objectTypes.Lookup)!;
            string clear=Section(Block(variants[i],"clear condition"),"clear map");
            var conditions=Regex.Match(clear,@"^\s*\x60list\x60\s+(\d+)\s+([\d\s]+)\s*$");
            var ids=conditions.Success?LocalGameplayResourceText.Integers(conditions.Groups[2].Value):[];
            if(ids.Length<2||ids[^1]!=1||ids.Length-1!=Number(conditions.Groups[1].Value))
                throw new InvalidDataException("Operation Hope maze does not clear on one of its listed maps");
            var terminals=ids.Take(ids.Length-1).Select(value=>checked((uint)value)).ToImmutableHashSet();
            var layout=new LocalOperationHopeLayout(missions,missionRows,areas,terminals,fatigue,minimumFatigue,
                (uint)chance[0],(uint)chance[1]){Markers=markers};
            if(definition.Rooms.Any(room=>room.Monsters.Any(m=>m.Code==LocalOperationHopeMarker.HiddenBossTracker)
                &&!room.Monsters.Any(m=>m.Code==LocalOperationHopeMission.HiddenMonster)))
                throw new InvalidDataException("Operation Hope hidden tracker has no boss in its room");
            var rooms=definition.Rooms.Select(room=>room.Monsters.Any(m=>markers.ContainsKey(m.Code))
                ?room with {Monsters=room.Monsters.Select(m=>markers.ContainsKey(m.Code)?m with {BlocksRoom=false}:m).ToImmutableArray()}:room).ToImmutableArray();
            definition=definition with {Rooms=rooms,Start=rooms.Single(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y)};
            var physical=definition.Rooms.Where(layout.IsTerminal).ToArray();
            if(physical.Length!=3||physical.Any(room=>!room.Monsters.Any(m=>m.Type==3&&m.BlocksRoom))
                ||!areas.ContainsKey(definition.Start.MapId)||definition.Rooms.Any(room=>
                    (room.X!=definition.BossX||room.Y!=definition.BossY)&&!areas.ContainsKey(room.MapId)))
                throw new InvalidDataException("Operation Hope region or final boss placement is invalid");
            foreach(var warp in warps)
            {
                var source=definition.Rooms.SingleOrDefault(r=>r.X==warp.SourceX&&r.Y==warp.SourceY);
                var target=definition.Rooms.SingleOrDefault(r=>r.X==warp.DestinationX&&r.Y==warp.DestinationY);
                if(source is null||target is null||!layout.IsMapMove(source,target,true))
                    throw new InvalidDataException("Operation Hope warp leaves its declared next area");
            }
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                definition.ResourceHash+"\n"+info+"\n"+markerIdentity+"\n"+string.Join("\n",missionRows.Select(row=>row.SourceHash)))));
            result.Add(definition with {OperationHope=layout,OperationHopeQuota=quota,Warps=warps,EntryFatigueCost=fatigue,RoomFatigueCost=0,
                Client110FameByDifficulty=fame,
                UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,ResourceHash=hash});
        }
        return result.ToImmutable();
    }

    private (ImmutableDictionary<uint,LocalOperationHopeMarkerRule>,string) ReadHopeMarkers(ResourceIndex monsters,ImmutableArray<LocalOperationHopeMissionRow> missions)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        string self=isClient110?"`ME`":@"\[ME\]";
        string enableNext=isClient110?@"^\[BEHAVIOR\]\s*\[SET TRIGGER ENABLE\]\s*1\s*`ON`\s*\[/BEHAVIOR\]"
            :@"^\[BEHAVIOR\]\s*\[TRIGGER\]\s*1\s*\[ON\]\s*\[/BEHAVIOR\]";
        var markers=ImmutableDictionary.CreateBuilder<uint,LocalOperationHopeMarkerRule>();
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var mission in missions.Where(q=>q.Monster is >=109006519 and <=109006522))
        {
            string path=monsters.Entries[mission.Monster],mob=resources.ReadText(path,Budget);
            string script=Section(mob,"proc action").Trim().Trim('\x60');
            if(!Regex.IsMatch(script,@"^Action/Proc_[A-Za-z]+\.act$"))
                throw new InvalidDataException("Operation Hope marker does not declare its native process ACT");
            string act=resources.ReadText(path[..(path.LastIndexOf('/')+1)]+script,Budget);
            var triggers=Matches(act,@"^\[IS INDEX\]\s*(.*?)^\[/IS INDEX\]").Select(row=>
                LocalGameplayResourceText.Integers(row.Groups[1].Value).Select(code=>checked((uint)code)).ToImmutableHashSet()).ToArray();
            if(triggers.Length!=2||triggers.Any(t=>t.IsEmpty||t.Any(code=>!monsters.Entries.ContainsKey(code)))
                ||!Match(act,$@"^\[CHECKED NO\]\s*\[>=\]\s*1\s*\[DO BEHAVIOR\]\s*{self}\s*0\s*\[/TRIGGER\]").Success
                ||!Match(act,enableNext).Success
                ||!Match(act,$@"^\[CHECKED NO\]\s*\[<=\]\s*0\s*\[DO BEHAVIOR\]\s*{self}\s*1\s*\[/TRIGGER\]").Success
                ||!Match(act,@"^\[GET OUT\]\s*\[NO DROP\]\s*\[NO EXP\]\s*\[NO GOLD\]\s*\[/GET OUT\]").Success)
                throw new InvalidDataException("Operation Hope marker ACT no longer exits when its watched monsters are gone");
            markers.Add(mission.Monster,new(triggers[0],triggers[1]));
            hash.AppendData(Encoding.UTF8.GetBytes(path+"\n"+mob+"\n"+act));
        }
        uint tracker=LocalOperationHopeMarker.HiddenBossTracker;
        string trackerPath=monsters.Entries[tracker],trackerMob=resources.ReadText(trackerPath,Budget);
        string actionRoot=trackerPath[..(trackerPath.LastIndexOf('/')+1)];
        string ActionText(string tag,string expected)
        {
            if(Section(trackerMob,tag).Trim().Trim('\x60')!=expected)
                throw new InvalidDataException("Operation Hope hidden tracker action has changed: "+tag);
            return resources.ReadText(actionRoot+expected,Budget);
        }
        var wait=ActionText("waiting action","Action/Stay_0.act");
        var process=ActionText("proc action","Action/Proc_0.act");
        var attack=ActionText("attack action","Action/Attack_0_0.act");
        string Tokens(string act,string tag)=>Regex.Replace(Block(act,tag).Trim(),@"\s+"," ");
        var boss=LocalOperationHopeMission.HiddenMonster;
        string trigger=isClient110
            ?$"[LIMIT] 1 [WHICH MONSTER] [CHECKUP] [IS INDEX] {boss} [/IS INDEX] [/CHECKUP] [CHECKED NO] [<=] 0 [DO BEHAVIOR] `ME` 0"
            :$"[LIMIT] 1 [WHICH] [MONSTER] [CHECKUP] [IS INDEX] {boss} [/IS INDEX] [/CHECKUP] [CHECKED NO] [=<] 0 [DO BEHAVIOR] [ME] 0";
        string attackAction=isClient110?"[SET ATTACK ACTION] 0":"[SET ACTION] [ATTACK] 0 [NOW]";
        string exitTrigger=isClient110?"[FRAME] 10 10 [DO BEHAVIOR] `ME` 0":"[FRAME] 10 10 [DO BEHAVIOR] [ME] 0";
        if(!Block(trackerMob,"category").Contains("`[fixture]`",StringComparison.Ordinal)
            ||new[]{wait,process}.Any(act=>Tokens(act,"TRIGGER")!=trigger||Tokens(act,"BEHAVIOR")!=attackAction)
            ||Tokens(attack,"TRIGGER")!=exitTrigger
            ||Tokens(attack,"BEHAVIOR")!="[GET OUT] [NO DROP] [NO EXP] [NO GOLD] [/GET OUT]")
            throw new InvalidDataException("Operation Hope hidden tracker no longer exits after its boss without rewards");
        markers.Add(tracker,new([boss],[boss]));
        hash.AppendData(Encoding.UTF8.GetBytes(string.Join("\n",trackerPath,trackerMob,wait,process,attack)));
        return (markers.ToImmutable(),Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static ImmutableDictionary<uint,LocalOperationHopeMap> ReadHopeMaps(string info,ImmutableArray<ushort> missions)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,LocalOperationHopeMap>();
        var areas=new HashSet<byte>();
        foreach(string area in LocalGameplayResourceText.Blocks(info,"area"))
        {
            byte index=byte.Parse(area.Split('\n')[0].Trim(),CultureInfo.InvariantCulture);
            var mission=LocalGameplayResourceText.Integers(Block(area,"mission"));
            if(!areas.Add(index)||index>=missions.Length||mission.Length!=2||mission[0]!=missions[index]||mission[1]!=0)
                throw new InvalidDataException("Operation Hope area mission differs from the mission directory");
            foreach(string map in LocalGameplayResourceText.Blocks(area,"map"))
            {
                uint mapId=uint.Parse(map.Split('\n')[0].Trim(),CultureInfo.InvariantCulture);
                var next=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(map,"next area"))
                    .Select(value=>checked((byte)value)).ToImmutableArray();
                if(next.Any(value=>value<=index||value>=missions.Length)||next.Distinct().Count()!=next.Length
                    ||!result.TryAdd(mapId,new(index,next)))throw new InvalidDataException("Operation Hope region map has invalid branches");
            }
        }
        if(areas.Count!=missions.Length||result.Count==0)
            throw new InvalidDataException("Operation Hope mission area is absent");
        return result.ToImmutable();
    }
}
