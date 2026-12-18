using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    // Commerce and roads share the permission parser, phase order and phase-exempt
    // scenes. This directory owns immutable resource facts, never online state.
    internal sealed class CommerceScenes
    {
        private readonly bool _isClient110;
        private readonly Dictionary<AreaKey,Area> _areas=[];
        private readonly Dictionary<ushort,ImmutableArray<PhaseRule>> _phases=[];
        private readonly Dictionary<string,ImmutableHashSet<uint>> _maps=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<uint,List<(ushort Town,ushort Area,string MapPath)>> _npcReferences=[];
        private readonly Dictionary<string,string> _importHashes=new(StringComparer.OrdinalIgnoreCase);
        internal CommerceScenes(bool isClient110=false)=>_isClient110=isClient110;
        internal string? ImportedResourceHash(string path)=>_importHashes.GetValueOrDefault(path);
        private readonly Gaps _gaps=new();
        public int TownCount=>_phases.Count;
        public int AreaCount=>_areas.Count;
        public ImmutableArray<TownRoutingGap> Gaps=>_gaps.Freeze();
        public IEnumerable<uint> Npcs=>_maps.Values.SelectMany(ids=>ids).Distinct();
        internal string FormatReferences(uint npc)=>!_npcReferences.TryGetValue(npc,out var rows)||rows.Count==0
            ?"unplaced"
            :string.Join(", ",rows
                .OrderBy(row=>row.Town)
                .ThenBy(row=>row.Area)
                .ThenBy(row=>row.MapPath,StringComparer.OrdinalIgnoreCase)
                .Select(row=>$"{row.Town}/{row.Area} ({row.MapPath})")
                .Distinct(StringComparer.OrdinalIgnoreCase));
        public bool HasAccessibleArea(LocalCharacter character)
            =>_areas.TryGetValue(new(character.Town,character.Area),out var area)&&area.Permission.Allows(character.Level,character,_isClient110);
        public bool HasNpc(LocalCharacter character,uint npc)
        {
            var key=new AreaKey(character.Town,character.Area);
            if(npc==0 || !_areas.TryGetValue(key,out var area) || !area.Permission.Allows(character.Level,character,_isClient110))return false;
            var rules=_phases[key.Town];
            if(!PhaseExempt(key) && rules.Any(rule=>rule.Kind is not ("completed quest" or "by event" or "depend townarea event")))return false;
            string Variant(int index)=>index<0 || area.Phases.IsEmpty?area.Path:index<area.Phases.Length?area.Phases[index]:"";
            IEnumerable<string> maps;
            bool matchAny=false;
            if(PhaseExempt(key))maps=[area.Path];
            else if(CompletedPhase(rules,character) is {} phase)maps=[Variant(phase)];
            // Mode4 first requires a town/area event entry (04F4C737..75B).
            // This host has no NOTI589 publisher. Mode3 is different: a missing
            // town event can match zero, so retain its conservative intersection.
            // 110CN raid/event towns (e.g. Town 152 Bakal_Raid) place mutually exclusive
            // pre-/post-clear NPCs across [by event] variants, so allow any declared variant.
            else
            {
                maps=rules.Where(rule=>rule.Kind=="by event").Select(rule=>Variant(rule.Index)).Prepend(area.Path);
                matchAny=_isClient110;
            }
            var distinctMaps=maps.Distinct(StringComparer.OrdinalIgnoreCase);
            return matchAny
                ?distinctMaps.Any(path=>_maps.TryGetValue(path,out var ids)&&ids.Contains(npc))
                :distinctMaps.All(path=>_maps.TryGetValue(path,out var ids)&&ids.Contains(npc));
        }
        public static CommerceScenes Read(CommerceResourceTexts resources)
        {
            bool isClient110=resources.BudgetPolicy.IsClient110;
            int textBudget=isClient110?Math.Max(MaximumBytes,resources.BudgetPolicy.MaxScriptBytes):MaximumBytes;
            var result=new CommerceScenes(isClient110);var towns=resources.Index("town");
            if(towns.Count>MaximumTowns)throw new InvalidDataException("Commerce town index exceeds its capacity");
            foreach(var (id,path) in towns.OrderBy(row=>row.Key))
            {
                if(id is <0 or >byte.MaxValue)
                {
                    if(isClient110)
                    {
                        result._gaps.Add(new(0,0),path,$"Commerce town ID {id} exceeds native range; town skipped");
                        continue;
                    }
                    throw new InvalidDataException("Commerce town ID exceeds native range");
                }
                ushort town=(ushort)id;
                string? text=isClient110?resources.OptionalText(path):resources.Text(path);
                if(text is null)
                {
                    result._gaps.Add(new(town,0),path,"Declared town resource is unavailable; commerce scenes stay closed");
                    continue;
                }
                Bounded(text,textBudget);
                result._phases.Add(town,ReadPhases(text,new(town,0),path,result._gaps));
                var blocks=Blocks(text,"area");
                if(blocks.Count>256 || BareTagCount(text,"area")!=blocks.Count || BareTagCount(text,"/area")!=blocks.Count)
                    throw new InvalidDataException("Commerce town areas have invalid boundaries or capacity");
                foreach(System.Text.RegularExpressions.Match block in blocks)
                {
                    string body=block.Groups[1].Value;var header=Match(body,@"\A\s*(\d+)\s+`([^`]+\.map)`");
                    if(!header.Success || Number(header.Groups[1].Value)>byte.MaxValue)throw new InvalidDataException("Commerce area header is invalid");
                    var key=new AreaKey(town,(ushort)Number(header.Groups[1].Value));string map=Path(header.Groups[2].Value,"map",".map");
                    var permissions=Blocks(body,"permission");
                    var permission=ReadAreaPermission(key,permissions.Count==1?permissions[0].Groups[1].Value:"",
                        reason=>result._gaps.Add(key,path,reason),isClient110);
                    if(permissions.Count>1 || BareTagCount(body,"permission")!=permissions.Count || BareTagCount(body,"/permission")!=permissions.Count)
                        permission=permission with {Blocked=true};
                    var variants=Blocks(body,"phase");
                    if(variants.Count>1 || BareTagCount(body,"phase")!=variants.Count || BareTagCount(body,"/phase")!=variants.Count)
                        permission=permission with {Blocked=true};
                    var phases=variants.Count==1?Matches(variants[0].Groups[1].Value,@"`([^`]+\.map)`").Select(m=>Path(m.Groups[1].Value,"map",".map")).ToImmutableArray():[];
                    if(phases.Length>256 || !result._areas.TryAdd(key,new(key,map,permission,phases,null,null)))
                        throw new InvalidDataException("Commerce area is duplicated or exceeds phase capacity");
                    // Align scanned merchant maps with HasNpc runtime reachability: this host sends
                    // no NOTI589 activation, so depend-townarea-event-only variants stay inactive.
                    IEnumerable<string> activeMaps=PhaseExempt(key)
                        ?[map]
                        :result._phases[town]
                            .Where(rule=>rule.Kind is "completed quest" or "by event" && rule.Index>=0 && rule.Index<phases.Length)
                            .Select(rule=>phases[rule.Index])
                            .Prepend(map);
                    foreach(string mapPath in activeMaps.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if(!result._maps.TryGetValue(mapPath,out var placedIds))
                        {
                            if(result._maps.Count>=MaximumMaps)throw new InvalidDataException("Commerce map directory exceeds capacity");
                            string? script=TownResourcePathResolver.ResolveText(mapPath,resources.OptionalText,out string resolvedMapPath);
                            if(script is null){result._gaps.Add(key,mapPath,TownStartupDiagnostics.MissingCommerceMapReason);continue;}
                            var placements=TownNpcPlacements.Read(script,isClient110,out bool hasQuestVisibleRows);
                            bool seriaImport=TownNpcPlacements.IsSeriaCommerceMap(mapPath,isClient110);
                            if(seriaImport)
                            {
                                try
                                {
                                    var imported=TownNpcPlacements.ReadSeriaCommerce(mapPath,script,resources.Hash(resolvedMapPath),dependency=>
                                    {
                                        string? importedText=resources.OptionalText(dependency);
                                        return importedText is null?null:(importedText,resources.Hash(dependency));
                                    },resources.BudgetPolicy);
                                    placements=imported.Npcs;result._importHashes[mapPath]=imported.ResourceHash;
                                }
                                catch(InvalidDataException ex){placements=[];result._gaps.Add(key,mapPath,ex.Message);}
                                catch(FileNotFoundException ex){placements=[];result._gaps.Add(key,mapPath,ex.Message);}
                            }
                            placedIds=placements.Select(row=>row.Id).ToImmutableHashSet();
                            result._maps.Add(mapPath,placedIds);
                            if(placements.IsEmpty && BareTagCount(script,"NPC")>0)
                                result._gaps.Add(key,mapPath,"No supported unconditional NPC placement");
                            else if(hasQuestVisibleRows)
                                result._gaps.Add(key,mapPath,"NPCs marked [visible on dungeon if quest clear] remain unavailable; only explicit unconditional placements are admitted");
                            if(!seriaImport&&BareTagCount(script,"import script")>0)
                                result._gaps.Add(key,mapPath,"Imported NPC placements require their own resolved resource; only explicit local placements are admitted");
                        }
                        foreach(uint npcId in placedIds)
                        {
                            if(!result._npcReferences.TryGetValue(npcId,out var list))
                                result._npcReferences[npcId]=list=[];
                            list.Add((key.Town,key.Area,mapPath));
                        }
                    }
                }
            }
            return result;
        }
    }
}
