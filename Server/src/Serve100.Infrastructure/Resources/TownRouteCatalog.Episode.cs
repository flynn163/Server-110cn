using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    public bool AllowsMovement(LocalCharacter character,LocalTownPoint point)
    {
        if(!LocalTownRules.SameArea(LocalTownRules.Point(character),point))return false;
        var snapshot=Current();var key=new AreaKey(point.Town,point.Area);
        if(Position(snapshot,key,character.Level,point.X,point.Y,character,RelaxedClient110QuestGates))return true;
        if(PositionInOccupiedOffQuestArea(snapshot,key,character.Level,point.X,point.Y,character,RelaxedClient110QuestGates))return true;
        if(EricaClosedSource(snapshot,character,point,RelaxedClient110QuestGates))return true;
        // Completing 6423 closes admission, not movement in the saved episode.
        // Retain every other resource condition and signed coordinate bound.
        return key==new AreaKey(82,0) && character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6423)>0
            && point.X<=short.MaxValue && point.Y<=short.MaxValue && snapshot.Areas.TryGetValue(key,out var area)
            && area.Permission.Except.SequenceEqual(new ushort[]{6423})
            && (area.Permission with {Except=[]}).Allows(character.Level,character,RelaxedClient110QuestGates)
            && EffectiveMaps(snapshot,area,character).All(path=>snapshot.Maps.ContainsKey(path));
    }
    private sealed record NpcWarp(AreaKey Source,AreaKey Target,uint SourceNpc,uint TargetNpc,
        ushort SourceX,ushort SourceY,LocalTownPoint Destination,bool Entering);
    private static ImmutableArray<NpcWarp> ReadNpcWarps(IReadOnlyDictionary<AreaKey,Area> areas,
        IReadOnlyDictionary<string,Map> maps,IReadOnlyDictionary<uint,string>? definitions,Gaps gaps)
    {
        var outside=new AreaKey(22,4);var episode=new AreaKey(82,0);
        if(!areas.ContainsKey(episode))return [];
        try
        {
            if(!areas.ContainsKey(outside) || definitions is null || !definitions.TryGetValue(352,out string? source)
                || !definitions.TryGetValue(100000338,out string? target))throw new InvalidDataException("Episode NPC scripts are unavailable");
            Role(source,100000338);Role(target,352);
            string data=LocalGameplayResourceText.Section(source,"npc role data");
            var prefix=Regex.Match(data,@"\A\s*`\[move town\]`",RegexOptions.CultureInvariant);
            if(!prefix.Success)throw new InvalidDataException("Episode NPC role is not move-town");
            data=data[prefix.Length..];
            foreach(var (tag,expected) in new (string,int[])[]{("in progress quest",[6420]),("open quest",[6420,6421,6422]),("close quest",[6423])})
                if(!LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(data,tag)).SequenceEqual(expected))
                    throw new InvalidDataException("Episode NPC quest conditions differ from supported resource");
            string remaining=Regex.Replace(data,@"\[(in progress quest|open quest|close quest)\].*?\[/\1\]","",RegexOptions.Singleline|RegexOptions.CultureInvariant);
            if(!string.IsNullOrWhiteSpace(remaining) || LocalGameplayResourceText.Section(target,"npc role data").Length!=0)
                throw new InvalidDataException("Episode NPC has an unsupported additional role condition");
            var a=Placement(outside,352);var b=Placement(episode,100000338);
            if(a.Y>short.MaxValue-30 || b.Y>short.MaxValue-30)throw new InvalidDataException("Episode NPC arrival exceeds coordinate capacity");
            return [new(outside,episode,a.Id,b.Id,a.X,a.Y,new(82,0,b.X,(ushort)(b.Y+30),5),true),
                new(episode,outside,b.Id,a.Id,b.X,b.Y,new(22,4,a.X,(ushort)(a.Y+30),5),false)];
            void Role(string text,uint destination)
            {
                string body=LocalGameplayResourceText.Section(text,"role");
                if(!Regex.IsMatch(body,@"\A\s*`\[move town\]`\s+"+destination+@"\s*\z",RegexOptions.CultureInvariant))
                    throw new InvalidDataException("Episode NPC move-town target differs from the supported pair");
            }
            TownNpcPlacements.Placement Placement(AreaKey key,uint id)
            {
                if(!maps.TryGetValue(areas[key].Path,out var map))throw new InvalidDataException("Episode NPC base map is unavailable");
                var rows=map.Npcs.Where(n=>n.Id==id).ToArray();
                return rows.Length==1?rows[0]:throw new InvalidDataException("Episode NPC requires one unconditional base-map placement");
            }
        }
        catch(InvalidDataException ex)
        {gaps.Add(episode,"npc/352+100000338",ex.Message+"; NPC transfer stays closed");return [];}
    }
    private sealed record DumplingHouse(LocalTownPoint HostessArrival, ImmutableArray<RoomDoor> HomeFloor);
    private static DumplingHouse? ReadDumplingHouse(IReadOnlyDictionary<AreaKey,Area> areas,
        IReadOnlyDictionary<string,Map> maps,IReadOnlyDictionary<uint,string>? npcs,Func<string,string> readMap)
    {
        if(!areas.TryGetValue(new(127,0),out var venue) || !areas.TryGetValue(Home,out var home)
            || !home.Path.Equals(TownNpcPlacements.SeriaRoomMap,StringComparison.OrdinalIgnoreCase)
            || !venue.Path.Equals("map/dfo/2020/5th_viking_pubtycoon/pubtycoon.map",StringComparison.OrdinalIgnoreCase)
            || !maps[venue.Path].Npcs.Any(n=>n.Id==500000036)
            || !Links(500000035,500000036) || !Links(500000036,500000035))return null;
        try
        {
            var roomDefinition=readMap(home.Path);
            // The PVF uses an unclosed [import script] followed by the next top-level field.
            if(!Regex.IsMatch(roomDefinition,@"(?im)^\s*\[import script\]\s*`Common/Gate_Seria\.map`"))return null;
            var room=readMap("map/common/gate_seria.map");
            var hostess=TownNpcPlacements.Read(room).FirstOrDefault(n=>n.Id==500000035);
            if(hostess is null || hostess.Y>short.MaxValue-30)return null;
            return new(new(38,1,hostess.X,(ushort)(hostess.Y+30),5),ReadWalkRegions(room,_=>{}));
        }
        catch(FileNotFoundException){return null;}
        bool Links(uint npc,uint target)=>npcs is not null && npcs.TryGetValue(npc,out var script)
            && Regex.IsMatch(LocalGameplayResourceText.Section(script,"role"),
                @"`\[enter town\]`\s+"+target+@"(?=\s|$)",RegexOptions.CultureInvariant);
    }
    public bool AllowsNpcWarp(LocalCharacter character,LocalTownPoint from,LocalTownPoint to,uint targetNpcId)
    {
        var snapshot=Current();
        if(targetNpcId is 500000035 or 500000036 && snapshot.DumplingHouse is {} venue)
        {
            bool entering=targetNpcId==500000036;
            var source=entering ? Home : new AreaKey(127,0);
            var destination=entering ? new AreaKey(127,0) : Home;
            if(new AreaKey(from.Town,from.Area)!=source || new AreaKey(to.Town,to.Area)!=destination
                || LocalTownRules.Point(character)!=from || to.Direction>7
                || !AllowsPosition(character,from) || !AllowsPosition(character,to))return false;
            // The venue minimap places its arrival at 467/227 plus the native 30-pixel NPC offset.
            return entering ? to==new LocalTownPoint(127,0,467,257,5)
                : to==snapshot.RoomPoint || to==venue.HostessArrival
                    || venue.HomeFloor.Any(r=>r.Contains(to.X,to.Y) && r.Allows(character.Level,character));
        }
        var warp=snapshot.NpcWarps.SingleOrDefault(w=>w.TargetNpc==targetNpcId && w.Source==new AreaKey(from.Town,from.Area));
        if(warp is null)return AllowsResourceNpcMove(snapshot,character,from,to,targetNpcId,RelaxedClient110QuestGates);
        // Observed native NPC352 return uses657/254, whereas this resource's
        // map placement657/212 yields the independently supported657/242.
        // Admit only this exact route and resource geometry, never a Y range.
        bool nativeReturn=warp is {Entering:false,SourceX:383,SourceY:210}
            && warp.TargetNpc==352 && warp.Destination==new LocalTownPoint(22,4,657,242,5)
            && warp.Source==new AreaKey(82,0) && to==new LocalTownPoint(22,4,657,254,5);
        if(warp is null || to!=warp.Destination && !nativeReturn || from.Direction>7 || from.X>short.MaxValue || from.Y>short.MaxValue
            || character.Town!=from.Town || character.Area!=from.Area
            || !Position(snapshot,warp.Target,character.Level,to.X,to.Y,character,RelaxedClient110QuestGates))return false;
        bool Cleared(ushort id)=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)>0;
        bool Started(ushort id)=>Cleared(id) || character.Gameplay.Quests.Active.ContainsKey(id);
        if(warp.Entering)
        {
            if(!Position(snapshot,warp.Source,character.Level,from.X,from.Y,character,RelaxedClient110QuestGates)
                || !Started(6420) || Cleared(6423))return false;
        }
        else if(character.Level<95 || !Started(6420) && !Cleared(6423))return false;
        // After 6423 the episode area no longer admits entry. Its explicitly
        // declared return NPC remains usable to leave the persisted scene.
        return Present(warp.Source,warp.SourceNpc,warp.SourceX,warp.SourceY)
            && Present(warp.Target,warp.TargetNpc,warp.Destination.X,(ushort)(warp.Destination.Y-30));
        bool Present(AreaKey key,uint npc,ushort x,ushort y)=>snapshot.Areas.TryGetValue(key,out var area)
            && EffectiveMaps(snapshot,area,character).All(path=>snapshot.Maps.TryGetValue(path,out var map)
                && map.Npcs.Any(n=>n.Id==npc && n.X==x && n.Y==y));
    }
    private LocalTownPoint? CompletedEpisodeReturn(Snapshot snapshot,LocalCharacter character)
    {
        if(character is not {Town:82,Area:0}||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6423)==0)return null;
        var exit=snapshot.NpcWarps.SingleOrDefault(warp=>!warp.Entering&&warp.Source==new AreaKey(82,0)&&warp.TargetNpc==352);
        return exit is not null&&AllowsNpcWarp(character,LocalTownRules.Point(character),exit.Destination,exit.TargetNpc)?exit.Destination:null;
    }
}
