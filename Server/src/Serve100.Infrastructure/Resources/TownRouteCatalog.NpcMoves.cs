using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private sealed record NpcMove(AreaKey Source,uint SourceNpc,uint TargetNpc,LocalTownPoint Destination)
    {
        public bool NativeExitRole {get;init;}
        public bool EricaEpisode {get;init;}
        public bool FiendwarEpisode {get;init;}
    }

    private static (ImmutableArray<NpcMove> Moves,TownCommerceVisibility? Visibility,ImmutableArray<InactiveActivityNpcNote> InactiveActivities) ReadNpcMoves(IReadOnlyDictionary<AreaKey,Area> areas,
        IReadOnlyDictionary<string,Map> maps,IReadOnlyDictionary<uint,string>? episodeScripts,
        PvfResourceProvider? resources,List<ResourceProbe> probes,Gaps gaps)
    {
        if(resources is null)return ([],null,[]);
        var placements=areas.Values.SelectMany(area=>area.Phases.Prepend(area.Path)
            .Where(maps.ContainsKey).SelectMany(path=>maps[path].Npcs.Select(npc=>(Area:area.Key,Npc:npc.Id))))
            .Distinct().ToArray();
        if(placements.Length==0)return ([],null,[]);
        void AddProbe(string probePath)
        {
            if(!probes.Any(probe=>probe.Path.Equals(probePath,StringComparison.OrdinalIgnoreCase)))
                probes.Add(resources.Probe(probePath));
        }
        string? TryReadProviderText(string candidate)
        {
            try{return resources.ReadText(candidate,MaximumBytes);}
            catch(FileNotFoundException){return null;}
        }
        ResourceIndex index;
        try
        {
            index=resources.ReadIndex("npc",MaximumBytes);
            AddProbe(index.SourcePath);
        }
        catch(Exception ex) when(ex is FileNotFoundException or InvalidDataException)
        {gaps.Add(Outdoor,"npc index",ex.Message+"; NPC transfers stay closed");return ([],null,[]);}
        var roles=new Dictionary<uint,uint[]>();
        var roomTransferRoles=new HashSet<uint>();
        var nativeExitRoles=new HashSet<uint>();
        var scripts=new Dictionary<uint,string>();
        bool isClient110=resources.BudgetPolicy.IsClient110;
        foreach(uint id in placements.Select(row=>row.Npc).Distinct().Order())
        {
            // Keep the separately qualified third-awakening pair and its
            // postcompletion escape outside the generic role path.
            if(id is 352 or 100000338 || !index.Entries.TryGetValue(id,out string? path))continue;
            try
            {
                string text;
                if(episodeScripts?.TryGetValue(id,out text!)!=true)
                {
                    string normalizedNpc=TownResourcePathResolver.TryNormalize(path,"npc",".npc",out string cleanNpc)?cleanNpc:path;
                    string? resolvedText=TownResourcePathResolver.ResolveText(normalizedNpc,TryReadProviderText,out string resolvedNpcPath);
                    if(resolvedText is null)throw new FileNotFoundException("PVF resource not found",normalizedNpc);
                    text=resolvedText;
                    AddProbe(resolvedNpcPath);
                }
                scripts.Add(id,text);
                if(TownCommerceVisibility.EvaluateNpcActivity(text,isClient110).Status==TownCommerceVisibility.NpcActivityStatus.Inactive)
                    continue;
                var roleBlocks=Blocks(text,"role");
                if(roleBlocks.Count!=1||BareTagCount(text,"role")!=1||BareTagCount(text,"/role")!=1)continue;
                var tokens=Tokens(roleBlocks[0].Groups[1].Value);
                static bool IsTransferRole(string token,bool client110)
                    => token.Equals("`[move town]`",StringComparison.OrdinalIgnoreCase)
                    || (client110 && (token.Equals("`[enter town]`",StringComparison.OrdinalIgnoreCase)
                        || token.Equals("`[exit town]`",StringComparison.OrdinalIgnoreCase)));
                if(!tokens.Any(tok=>IsTransferRole(tok,isClient110)))continue;
                if(tokens.Length%2!=0)throw new InvalidDataException("NPC roles have an incomplete action/argument pair");
                var targets=new Dictionary<string,uint>(StringComparer.OrdinalIgnoreCase);
                for(int at=0;at<tokens.Length;at+=2)
                {
                    if(!Regex.IsMatch(tokens[at],@"\A`\[[^\[\]`]+\]`\z",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
                        || !uint.TryParse(tokens[at+1],out uint argument))throw new InvalidDataException("NPC role argument is malformed");
                    if(IsTransferRole(tokens[at],isClient110)&&!targets.TryAdd(tokens[at],argument))
                        throw new InvalidDataException("NPC declares the same transfer action more than once");
                }
                bool paired=targets.Count==2&&targets.TryGetValue("`[move town]`",out uint moveTarget)
                    &&targets.TryGetValue("`[enter town]`",out uint enterTarget)
                    &&moveTarget!=0&&enterTarget!=0&&moveTarget!=enterTarget;
                if(!paired&&(targets.Count!=1||targets.GetValueOrDefault("`[move town]`",1u)==0))
                    throw new InvalidDataException("NPC move-town target is missing or ambiguous");
                var fields=Fields(text);
                if(fields.TryGetValue("move town gold",out var gold)
                    &&(BareTagCount(text,"move town gold")!=1||gold.Count!=1||!uint.TryParse(gold[0],out uint fee)||fee!=0))
                    throw new InvalidDataException("Paid NPC transfer requires the wallet transaction policy");
                var data=Blocks(text,"npc role data");
                if(data.Count!=BareTagCount(text,"npc role data")||data.Count!=BareTagCount(text,"/npc role data")
                    ||paired&&data.Count!=0
                    ||data.Any(block=>Match(block.Groups[1].Value,@"\A\s*`\[move town\]`").Success)
                        &&!(isClient110&&(id==353&&EricaEntryRole(text)||id==618&&FiendwarEntryRole(text))))
                    throw new InvalidDataException("NPC move-town has additional role conditions requiring a dedicated policy");
                if(isClient110&&id==100000257&&!EricaReturnRole(text))
                    throw new InvalidDataException("Death Valley return NPC differs from the supported pair");
                if(isClient110&&id==619&&!FiendwarReturnRole(text))
                    throw new InvalidDataException("Fiendwar episode return NPC differs from the supported pair");
                roles.Add(id,targets.Values.ToArray());
                if(targets.Count==1&&(targets.ContainsKey("`[enter town]`")||targets.ContainsKey("`[exit town]`")))
                    roomTransferRoles.Add(id);
                if(targets.Count==1 && targets.TryGetValue("`[exit town]`",out uint exitTarget) && exitTarget==0)
                    nativeExitRoles.Add(id);
            }
            catch(Exception ex) when(ex is FileNotFoundException or InvalidDataException or RegexMatchTimeoutException)
            {
                foreach(var row in placements.Where(row=>row.Npc==id))gaps.Add(row.Area,path,ex.Message+"; NPC transfer stays closed");
            }
        }
        if(roles.Count==0)return ([],null,[]);
        var visibilityGaps=new List<TownCommerceGap>();
        TownCommerceVisibility visibility;
        try{visibility=TownCommerceVisibility.Read(new CommerceResourceTexts(resources),scripts,visibilityGaps,isClient110);}
        catch(Exception ex) when(ex is FileNotFoundException or InvalidDataException)
        {gaps.Add(Outdoor,"npc visibility",ex.Message+"; NPC transfers stay closed");return ([],null,[]);}
        catch(IOException ex) when(ex.InnerException is FileNotFoundException or InvalidDataException)
        {gaps.Add(Outdoor,"npc visibility",ex.Message+"; NPC transfers stay closed");return ([],null,[]);}
        foreach(var gap in visibilityGaps)
            foreach(var row in placements.Where(row=>row.Npc==gap.Npc))gaps.Add(row.Area,gap.Path,gap.Reason);
        var destinations=ReadNpcNavigation(resources,AddProbe,TryReadProviderText,gaps);
        var result=ImmutableArray.CreateBuilder<NpcMove>();
        foreach(var row in placements.Where(row=>roles.ContainsKey(row.Npc)))
        foreach(uint target in roles[row.Npc])
        {
            if(target==0&&isClient110)
            {
                // [exit town] 0 语义：离开活动/特殊城镇回到赛丽亚房间；
                // 若目标 NPC（如异次元遗迹巴斯泰托 400001081）存在唯一导航落点，同时补建赛丽亚房间动态入口路由（如神秘猫咪 400001083 -> 400001081）。
                if(areas.ContainsKey(Home))
                {
                    result.Add(new(row.Area,row.Npc,row.Npc,new LocalTownPoint(Home.Town,Home.Area,0,0,0))
                        {NativeExitRole=nativeExitRoles.Contains(row.Npc)});
                    if(row.Area!=Home&&destinations.TryGetValue(row.Npc,out var enterPoint)&&new AreaKey(enterPoint.Town,enterPoint.Area)==row.Area)
                        result.Add(new(Home,0,row.Npc,new LocalTownPoint(row.Area.Town,row.Area.Area,0,0,0)));
                }
                continue;
            }
            if(!destinations.TryGetValue(target,out var point)||!areas.TryGetValue(new(point.Town,point.Area),out var area)
                ||!StaticNpcPlacement(scripts,row.Npc,row.Area.Town)||!StaticNpcPlacement(scripts,target,point.Town)
                ||!area.Phases.Prepend(area.Path).Where(maps.ContainsKey).Any(path=>maps[path].Npcs.Any(npc=>npc.Id==target)))
            {
                // 110CN 活动城镇（如新春福气饺子馆 Town 127/0）在目标城镇放有静态 [enter town] NPC（如 500000036），
                // 其配对 NPC（如 500000035）动态投放在赛丽亚房 (38,1)，静态 new_seria_room.map 并不包含该活动 NPC。
                // 为该配对双向补建赛丽亚房 <-> 活动城镇的 NPC 路由，落点坐标仍由运行时 Position() 严格校验。
                // 普通 [move town] 缺失或冲突的导航不能证明赛丽亚房有配对入口。
                if(isClient110&&roomTransferRoles.Contains(row.Npc)&&row.Npc is not (400001092 or 400001093)
                    &&areas.ContainsKey(Home)&&areas.ContainsKey(row.Area)&&row.Area!=Home
                    &&maps.Values.Any(m=>m.Npcs.Any(n=>n.Id==row.Npc)))
                {
                    result.Add(new(Home,target,row.Npc,new LocalTownPoint(row.Area.Town,row.Area.Area,0,0,0)));
                    result.Add(new(row.Area,row.Npc,target,new LocalTownPoint(Home.Town,Home.Area,0,0,0)));
                    continue;
                }
                gaps.Add(row.Area,$"npc/{row.Npc}",$"NPC target {target} lacks a unique navigation destination or scene placement; transfer stays closed");continue;
            }
            bool erica=isClient110&&EricaRoute(row.Area,row.Npc,target,point);
            if(isClient110&&row.Npc is 353 or 100000257
                &&(!erica||roles.GetValueOrDefault(353u) is not [100000257]
                    ||roles.GetValueOrDefault(100000257u) is not [353]||!EricaEntryRole(scripts[353])))
            {gaps.Add(row.Area,$"npc/{row.Npc}","Death Valley NPC pair or role conditions changed; transfer stays closed");continue;}
            bool fiendwar=isClient110&&FiendwarRoute(row.Area,row.Npc,target,point);
            if(isClient110&&row.Npc is 618 or 619
                &&(!fiendwar||roles.GetValueOrDefault(618u) is not [619]
                    ||roles.GetValueOrDefault(619u) is not [618]||!FiendwarEntryRole(scripts[618])))
            {gaps.Add(row.Area,$"npc/{row.Npc}","Fiendwar episode NPC pair or role conditions changed; transfer stays closed");continue;}
            result.Add(new(row.Area,row.Npc,target,point){EricaEpisode=erica,FiendwarEpisode=fiendwar});
        }
        return (result.ToImmutable(),visibility,visibility.InactiveActivityNpcs);
    }

    // Bastet's return action is a normal C36 without a destination NPC.
    private static bool BastetReturn(Snapshot snapshot, AreaKey source, LocalTownPoint from, LocalTownPoint to,
        LocalCharacter? character, LocalSceneTransition? previous)
    {
        const uint bastet = 400001081;
        if(source!=new AreaKey(107,0) || new AreaKey(to.Town,to.Area)!=Home
            || character is null || LocalTownRules.Point(character)!=from
            || !snapshot.Areas.TryGetValue(source,out var area)
            || !snapshot.NpcMoves.Any(m=>m.Source==source && m.SourceNpc==bastet && m.NativeExitRole))
            return false;
        var active=EffectiveMaps(snapshot,area,character).ToArray();
        if(active.Length==0 || !active.All(path=>snapshot.Maps.TryGetValue(path,out var map)
                && map.Npcs.Count(npc=>npc.Id==bastet)==1))
            return false;
        return (to.X==snapshot.RoomPoint.X && to.Y==snapshot.RoomPoint.Y)
            || (previous is {RoomReturn:false,NativeNpc:false,TransitionKind:0,TargetNpcId:bastet,
                    From:{Town:38,Area:1},To:{Town:107,Area:0}}
                && previous.CharacterId==character.Id && previous.From.X==to.X && previous.From.Y==to.Y);
    }

    private static bool StaticNpcPlacement(IReadOnlyDictionary<uint,string> scripts,uint npc,ushort town)
    {
        if(!scripts.TryGetValue(npc,out string? text)||BareTagCount(text,"hide")!=0||BareTagCount(text,"event open")!=0)return false;
        var fields=Fields(text);
        if(!fields.TryGetValue("hide at town",out var hidden))return true;
        return BareTagCount(text,"hide at town")==1&&hidden.All(value=>ushort.TryParse(value,out ushort id)&&id!=town);
    }

    private static Dictionary<uint,LocalTownPoint> ReadNpcNavigation(PvfResourceProvider resources,
        Action<string> addProbe,Func<string,string?> tryReadText,Gaps gaps)
    {
        var result=new Dictionary<uint,LocalTownPoint>();var conflicts=new HashSet<uint>();
        var minimaps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ResourceIndex regions;
        try{regions=resources.ReadIndex("region",MaximumBytes);addProbe(regions.SourcePath);}
        catch(FileNotFoundException){return result;}
        if(regions.Entries.Count>MaximumTowns)
        {gaps.Add(new(0,0),regions.SourcePath,"NPC navigation region index exceeds capacity; NPC transfers stay closed");return result;}
        foreach(var (regionId,region) in regions.Entries.OrderBy(row=>row.Key))
        {
            try
            {
                string normalizedRegion=Path(region,"region",".rgn");
                string? regionText=TownResourcePathResolver.ResolveText(normalizedRegion,tryReadText,out string resolvedRegion);
                string mmPath;
                if(regionText is not null)
                {
                    addProbe(resolvedRegion);
                    var field=Match(regionText,@"^\s*\[minimap\]\s*`([^`]+\.mm)`(?=\s|$)");
                    if(BareTagCount(regionText,"minimap")!=1||!field.Success)throw new InvalidDataException("Region requires one minimap reference");
                    mmPath=Path(field.Groups[1].Value,"region",".mm");
                }
                else
                {
                    mmPath=TownResourcePathResolver.RegionMinimapFallback(normalizedRegion);
                }
                if(!minimaps.Add(mmPath))continue;
                string? text=TownResourcePathResolver.ResolveText(mmPath,tryReadText,out string resolvedMm);
                if(text is null)throw new FileNotFoundException(
                    regionText is null
                        ?$"Region '{normalizedRegion}' and fallback minimap '{mmPath}' were not found in PVF"
                        :$"Minimap '{mmPath}' referenced by '{resolvedRegion}' was not found in PVF",
                    mmPath);
                addProbe(resolvedMm);
                var towns=Blocks(text,"town");
                if(towns.Count!=BareTagCount(text,"town")||towns.Count!=BareTagCount(text,"/town"))
                    throw new InvalidDataException("NPC minimap town boundary is incomplete");
                // Validate the whole file before publishing any of its rows.
                var rows=new List<(uint Npc,LocalTownPoint Point)>();
                foreach(Match town in towns)
                {
                    // Native minimaps (e.g. Heaven2.mm, DarkSide.mm) contain an empty bare [area]
                    // line immediately preceding a valid [area] block; non-empty unclosed blocks still fail.
                    string body=Regex.Replace(town.Groups[1].Value,
                        @"(?im)^[ \t]*\[area\][ \t]*\r?\n(?:[ \t]*\r?\n)*(?=[ \t]*\[area\][ \t]*(?:\r?$))","");
                    ushort townId=NavigationIndex(body);
                    var areas=Blocks(body,"area");
                    if(areas.Count!=BareTagCount(body,"area")||areas.Count!=BareTagCount(body,"/area"))
                        throw new InvalidDataException("NPC minimap area boundary is incomplete");
                    foreach(Match area in areas)
                    {
                        body=area.Groups[1].Value;ushort areaId=NavigationIndex(body);
                        // Each declaration has ID/X/Y and may retain a fourth
                        // display-reference integer. Do not flatten rows with
                        // different widths into one triple stream.
                        foreach(Match fieldRow in Matches(body,@"^\s*\[(?:npc|npc without icon)\]\s*([^\[]*)"))
                        {
                            var values=Tokens(fieldRow.Groups[1].Value);
                            if(values.Length is not (3 or 4)||values.Length==4&&!uint.TryParse(values[3],out _)
                                ||!uint.TryParse(values[0],out uint id)||id==0||!short.TryParse(values[1],out short x)
                                ||!short.TryParse(values[2],out short y))
                                throw new InvalidDataException("NPC navigation row exceeds native coordinate capacity");
                            // Offscreen navigation actors do not invalidate a
                            // different NPC's legitimate arrival in this file.
                            if(x<0||y<0||y>short.MaxValue-30)continue;
                            rows.Add((id,new(townId,areaId,(ushort)x,(ushort)(y+30),5)));
                        }
                    }
                }
                foreach(var row in rows)
                {
                    if(conflicts.Contains(row.Npc))continue;
                    if(result.TryGetValue(row.Npc,out var prior)&&prior!=row.Point)
                    {
                        result.Remove(row.Npc);
                        conflicts.Add(row.Npc);
                        gaps.Add(new(prior.Town,prior.Area),resolvedMm,
                            $"NPC {row.Npc} has conflicting navigation destinations ({prior.Town}/{prior.Area} vs {row.Point.Town}/{row.Point.Area}); transfer stays closed");
                    }
                    else result[row.Npc]=row.Point;
                }
            }
            catch(Exception ex) when(ex is FileNotFoundException or InvalidDataException or RegexMatchTimeoutException)
            {gaps.Add(new(0,0),$"{regions.SourcePath}#{regionId} ({region})",ex.Message+"; affected NPC navigation stays closed");}
        }
        return result;
    }
    private static ushort NavigationIndex(string body)
    {
        var index=Match(body,@"\A\s*\[index\]\s*(\d+)(?=\s|$)");
        if(!index.Success||!ushort.TryParse(index.Groups[1].Value,out ushort id)||id>byte.MaxValue)
            throw new InvalidDataException("NPC navigation town/area index is invalid");
        return id;
    }
    private static bool AllowsResourceNpcMove(Snapshot snapshot,LocalCharacter character,LocalTownPoint origin,LocalTownPoint target,uint npc,bool relaxedQuestGates=false)
    {
        if(snapshot.NpcVisibility is not {} visibility)return false;
        var source=new AreaKey(origin.Town,origin.Area);
        if(character.Town!=origin.Town||character.Area!=origin.Area||origin.Direction>7
            ||!(Position(snapshot,source,character.Level,origin.X,origin.Y,character,relaxedQuestGates)
                ||npc==353&&EricaClosedSource(snapshot,character,origin,relaxedQuestGates))
            ||!Position(snapshot,new(target.Town,target.Area),character.Level,target.X,target.Y,character,relaxedQuestGates))return false;
        bool Present(AreaKey key,uint id)
        {
            if(!(PhaseExempt(key)||snapshot.Phases[key.Town]
                .All(rule=>rule.Kind is "completed quest" or "by event" or "depend townarea event")))
                return false;
            // Relaxing quest requirements cannot select an event phase or resolve duplicate placements.
            // EffectiveMaps already narrows a completed quest phase to its selected map.
            return EffectiveMaps(snapshot,snapshot.Areas[key],character).All(path=>
                snapshot.Maps.TryGetValue(path,out var map)&&map.Npcs.Count(row=>row.Id==id)==1);
        }
        var arriving=character with {Town=target.Town,Area=target.Area,X=target.X,Y=target.Y,Direction=target.Direction};
        var targetArea=new AreaKey(target.Town,target.Area);
        return snapshot.NpcMoves.Any(move=>move.Source==source&&move.TargetNpc==npc
            &&((move.Destination==target
                    &&(!move.EricaEpisode||EricaQuestStage(character,move))
                    &&(!move.FiendwarEpisode||FiendwarQuestStage(character,move))
                    &&((move.FiendwarEpisode&&move.Source==new AreaKey(55,0))
                        ||(visibility.Allows(character,move.SourceNpc)&&visibility.Allows(arriving,npc)))
                    &&Present(source,move.SourceNpc)&&Present(targetArea,npc))
                ||(relaxedQuestGates
                    &&move.Destination.Town==target.Town&&move.Destination.Area==target.Area
                    &&move.Destination.X==0&&move.Destination.Y==0
                    &&(source==Home||Present(source,move.SourceNpc))
                    &&(targetArea==Home||Present(targetArea,npc)))));
    }
}
