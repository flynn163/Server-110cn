using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only explicit, unconditional five-token MapScript NPC placements.</summary>
internal static class TownNpcPlacements
{
    internal const string Quest3162NpcPath = "npc/rothon.npc";
    internal const string HiddenNpcPath = "etc/hiddenNpc.etc";
    // This narrow quest support does not claim to interpret arbitrary NPC
    // upgrade/visibility policies. Changed NPC scripts require new evidence.
    internal const string Quest3162NpcHash = "029A698EA133C1A2328B894A9D7053383EAF72966FAD42730DE73970B4E2E933";
    internal sealed record Placement(uint Id, ushort X, ushort Y);
    internal const string SeriaRoomMap="map/cataclysm/town/elvengard/new_seria_room.map";
    // Exact matching-PVF Seria entry scenes; qualification remains owned by CommerceScenes.
    private static readonly ImmutableHashSet<string> SeriaCommerceMaps=ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        SeriaRoomMap,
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
        "map/GContents/190523_teaching_Fiendwar/Town/chn_Gate_xian.map");
    private const string ForestGate="Contents/2023/UnknownForest/Town/UnknownForest_Seria.map";
    private static readonly ImmutableHashSet<string> Client110ContentGates=ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        "Contents/2023/RoadOfDomination/Map/town/Road_of_Domination_Town/Gate_Room.map",
        "Contents/2023/RoadOfDomination/Map/town/Road_of_Domination_Town/Gate_Room_Control.map",
        "Contents/2022/NoblesseCode/Map/Town/SeriaGate/Gate.map",
        "Contents/2022/StolenLandIspins/Map/Town/StolenLandIspins_0.map",
        "Contents/2022/StolenLandIspins/Map/Town/StolenLandIspins_3.map",
        "Contents/2022/BakalRaid/Map/Town/SeriaGate/Gate.map",
        "Contents/2022/DimensionCloister/Town/DimensionCloister_0.map",
        "Contents/2022/MachineRevolution/Town/MachineRevolution_Seria.map",
        "Contents/2023/CodeNameGaeBolg/Town/BastionControlStation_Seria.map",
        "Contents/2023/DuskyIsland/Town/WatcherVillage_0.map",
        ForestGate);
    internal static bool IsSeriaCommerceMap(string path,bool isClient110=false)=>
        SeriaCommerceMaps.Contains(path)||isClient110&&Client110ContentGates.Contains(path);
    private const string SeriaImport="map/common/gate_seria.map";
    private const string SeriaResourceImport="map/common/(r)gate_seria.map";
    private const string SeriaFemaleImport="map/common/(f)gate_seria.map";
    private const string SeriaGateZeroImport="map/common/gate_seria_0.map";
    internal const string SeriaResourceHash="75B9C318A530F039632B7549A867FB37B7ACAAC110EF1C6D03ABA594FD8B0C0F";
    internal sealed record CommercePlacement(ImmutableArray<Placement> Npcs,string ResourceHash);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    internal static ImmutableArray<Placement> Read(string text, bool isClient110 = false)
        => Read(text, isClient110, out _);

    internal static ImmutableArray<Placement> Read(string text, bool isClient110, out bool hasQuestVisibleRows)
    {
        hasQuestVisibleRows = false;
        if (text.Length > 1024 * 1024) throw new InvalidDataException("Town NPC text exceeds its parser budget");
        var tokens = Regex.Matches(text, @"`[^`]*`|\[[^\]\r\n]+\]|[^\s]+", RegexOptions.CultureInvariant, Timeout)
            .Select(row => row.Value).ToArray();
        bool Tag(string token) => token.StartsWith('[') && token.EndsWith(']');
        var closing = tokens.Where(token => token.StartsWith("[/", StringComparison.Ordinal) && Tag(token))
            .Select(token => token[2..^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enclosing = new List<string>();
        var result = ImmutableArray.CreateBuilder<Placement>();
        bool invalidScope = false;
        for (int at = 0; at < tokens.Length; at++)
        {
            string token = tokens[at];
            if (token.Equals("[NPC]", StringComparison.OrdinalIgnoreCase))
            {
                int end = Array.FindIndex(tokens, at + 1, value => value.Equals("[/NPC]", StringComparison.OrdinalIgnoreCase));
                // 110CN 部分城镇地图（如西海岸中央驻地 WestCoastAllianceCamp/WestCoast.map）文件末尾 [NPC] 块缺少 [/NPC] 闭合标签，
                // 仅当其后直到文件尾不含任何其他标签时按 EOF 闭合。
                if (end < 0)
                {
                    if (!isClient110 || Array.FindIndex(tokens, at + 1, Tag) >= 0) return [];
                    end = tokens.Length;
                }
                if (enclosing.Count == 0 && !invalidScope)
                {
                    // 110CN Jelva and Meister maps append six-token conditional rows to
                    // ordinary placements. Validate the entire suffix, never publish it.
                    var rows = ImmutableArray.CreateBuilder<Placement>();
                    HashSet<uint>? explicitIds = null;
                    bool valid = true;
                    for (int row = at + 1; row < end;)
                    {
                        bool conditional = isClient110 && end < tokens.Length && row + 1 < end
                            && tokens[row + 1] == "`[visible on dungeon if quest clear]`";
                        int facing = row + (conditional ? 2 : 1);
                        if (facing + 3 >= end
                            || !uint.TryParse(tokens[row], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0
                            || tokens[facing] is not ("`[left]`" or "`[right]`")
                            || !short.TryParse(tokens[facing + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out short x)
                            || !short.TryParse(tokens[facing + 2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out short y)
                            || !int.TryParse(tokens[facing + 3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                        { valid = false; break; }
                        row = facing + 4;
                        if (conditional)
                        {
                            explicitIds ??= rows.Select(placement => placement.Id).ToHashSet();
                            if (explicitIds.Contains(id)) { valid = false; break; }
                            continue;
                        }
                        // An unmarked row after a condition has no verified scope.
                        if (explicitIds is not null) { valid = false; break; }
                        // Off-screen actors must neither erase valid neighbours
                        // nor acquire eligibility at an unrepresentable position.
                        if (x >= 0 && y >= 0) rows.Add(new(id, (ushort)x, (ushort)y));
                    }
                    if (valid)
                    {
                        hasQuestVisibleRows |= explicitIds is not null;
                        result.AddRange(rows);
                    }
                }
                at = end;
                continue;
            }
            if (!Tag(token)) continue;
            string name = token[1..^1];
            if (name.StartsWith('/'))
            {
                if (name.Equals("/NPC", StringComparison.OrdinalIgnoreCase)) return [];
                if (enclosing.Count == 0 || !enclosing[^1].Equals(name[1..], StringComparison.OrdinalIgnoreCase)) invalidScope = true;
                else enclosing.RemoveAt(enclosing.Count - 1);
            }
            else if (closing.Contains(name)) enclosing.Add(name);
        }
        return result.ToImmutable();
    }

    internal static IReadOnlyList<string> SeriaImportCandidates(ResourceBudgetPolicy? budgetPolicy)
    {
        if(budgetPolicy is not null && budgetPolicy.MaxLevel>LocalProgressionRules.MaximumLevel)
        {
            var candidates=new List<string>(4)
            {
                SeriaImport,
                SeriaResourceImport,
                SeriaFemaleImport,
                SeriaGateZeroImport
            };
            if(!string.IsNullOrWhiteSpace(budgetPolicy.SeriaGateMapFallbackPath)
                && !candidates.Contains(budgetPolicy.SeriaGateMapFallbackPath,StringComparer.OrdinalIgnoreCase))
                candidates.Add(budgetPolicy.SeriaGateMapFallbackPath);
            return candidates;
        }
        return [SeriaImport,SeriaResourceImport];
    }

    // Only the confirmed Seria commerce scenes borrow this one frozen resource import.
    // Roads, gates and general NPC range objectives retain their existing owner.
    internal static CommercePlacement ReadSeriaCommerce(string path,string text,string hash,
        Func<string,(string Text,string Hash)?> readImport)
        => ReadSeriaCommerce(path,text,hash,readImport,ResourceBudgetPolicy.Default100);

    internal static CommercePlacement ReadSeriaCommerce(PvfResourceProvider resources,string path,string text,string hash)
    {
        ArgumentNullException.ThrowIfNull(resources);
        int scriptBudget=resources.BudgetPolicy.MaxScriptBytes;
        return ReadSeriaCommerce(path,text,hash,dependency=>
        {
            try
            {
                string importedText=resources.ReadText(dependency,scriptBudget);
                string importedHash=resources.Probe(dependency).Sha256;
                return (importedText,importedHash);
            }
            catch(FileNotFoundException)
            {
                return null;
            }
        },resources.BudgetPolicy);
    }

    internal static CommercePlacement ReadSeriaCommerce(string path,string text,string hash,
        Func<string,(string Text,string Hash)?> readImport,ResourceBudgetPolicy? budgetPolicy)
    {
        bool allowClient110Fallback=budgetPolicy is not null && budgetPolicy.MaxLevel>LocalProgressionRules.MaximumLevel;
        int scriptBudget=allowClient110Fallback ? Math.Max(1024*1024,budgetPolicy!.MaxScriptBytes) : 1024*1024;
        if(!IsSeriaCommerceMap(path,allowClient110Fallback && budgetPolicy is { IsClient110: true })||text.Length>scriptBudget)
            throw new InvalidDataException("Seria commerce import source is outside its confirmed scope");
        bool contentGate=Client110ContentGates.Contains(path);
        bool directRegional=path.Equals(ForestGate,StringComparison.OrdinalIgnoreCase);
        var script=new GiftResourceScript(text);RequireUnconditional(script);
        var imports=script.Fields.Where(f=>f.Name.Equals("import script",StringComparison.OrdinalIgnoreCase)).ToArray();
        string expected=directRegional?"`Common/(R)Gate_Seria.map`":"`Common/Gate_Seria.map`";
        if(imports.Length!=1||!imports[0].Value.Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Seria commerce requires its single confirmed import");
        if(contentGate)
        {
            int localCount=script.Fields.Count(f=>f.Name.Equals("NPC",StringComparison.OrdinalIgnoreCase));
            if(localCount>1||directRegional&&localCount!=1
                ||script.Fields.Count(f=>f.Name.Equals("/NPC",StringComparison.OrdinalIgnoreCase))!=localCount)
                throw new InvalidDataException("Content gate has a missing or ambiguous NPC override");
        }
        // Native 100-cap resolver evidence: literal first, then its (r) resource member.
        // A missing or changed resource on 100-cap never falls through to the different (f) scene.
        // Under 110CN policy (MaxLevel > 100), gate_seria.map was split into (r)/(f)/gate_seria_0 variants.
        string dependency=SeriaImport;
        (string Text,string Hash)? imported=null;
        // Contents gates only follow the town resolver's literal -> same-directory (r) rule.
        // Unknown Forest names (R) directly and must never inherit a different variant.
        IReadOnlyList<string> candidates=directRegional ? [SeriaResourceImport]
            : contentGate ? [SeriaImport,SeriaResourceImport] : SeriaImportCandidates(budgetPolicy);
        foreach(string candidate in candidates)
        {
            dependency=candidate;
            imported=readImport(candidate);
            if(imported is not null)break;
        }
        if(imported is not {} resource)throw new FileNotFoundException("Seria commerce import is unavailable",dependency);
        bool validHash=hash.Length==64&&hash.All(Uri.IsHexDigit);
        bool validResourceHash=allowClient110Fallback
            ? resource.Hash.Length==64&&resource.Hash.All(Uri.IsHexDigit)
            : resource.Hash==SeriaResourceHash;
        if(!validHash||!validResourceHash
            ||Encoding.UTF8.GetByteCount(text)+Encoding.UTF8.GetByteCount(resource.Text)>scriptBudget)
            throw new InvalidDataException("Seria commerce dependency hash or combined byte budget is invalid");
        var importedScript=new GiftResourceScript(resource.Text);RequireUnconditional(importedScript);
        if(importedScript.Fields.Any(f=>f.Name.Equals("import script",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Seria commerce import is cyclic or exceeds its one-dependency depth");
        var blocks=importedScript.Fields.Where(f=>f.Name.Equals("NPC",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(contentGate&&(blocks.Length!=1||blocks[0].Value.Length==0
            ||importedScript.Fields.Count(f=>f.Name.Equals("/NPC",StringComparison.OrdinalIgnoreCase))!=1))
            throw new InvalidDataException("Content gate dependency requires one complete NPC block");
        if(allowClient110Fallback)
        {
            var resolved=ImmutableArray.CreateBuilder<Placement>();
            foreach(var block in blocks)
            {
                var blockTokens=Regex.Matches(block.Value,@"`[^`]*`|[^\s]+",RegexOptions.CultureInvariant,Timeout).Select(m=>m.Value).ToArray();
                if(blockTokens.Length%5!=0)throw new InvalidDataException("Seria imported NPC rows have an unsupported shape");
                for(int at=0;at<blockTokens.Length;at+=5)
                {
                    if(!uint.TryParse(blockTokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0
                        ||blockTokens[at+1] is not ("`[left]`" or "`[right]`")
                        ||!short.TryParse(blockTokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short x)
                        ||!short.TryParse(blockTokens[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short y)
                        ||!int.TryParse(blockTokens[at+4],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                        throw new InvalidDataException("Seria imported NPC row has an unsupported condition or coordinate");
                    if(x>=0&&y>=0)resolved.Add(new(id,(ushort)x,(ushort)y));
                }
            }
            ImmutableArray<Placement> resolvedNpcs=resolved.ToImmutable();
            foreach(var local in script.Fields.Where(f=>f.Name.Equals("NPC",StringComparison.OrdinalIgnoreCase)))
                resolvedNpcs=Read("[NPC]\n"+local.Value+"\n[/NPC]\n");
            string resolvedCombined=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                path.ToLowerInvariant()+"\n"+hash+"\n"+dependency+"\n"+resource.Hash)));
            return new(resolvedNpcs,resolvedCombined);
        }
        if(blocks.Length!=1)throw new InvalidDataException("Seria resource requires one frozen NPC block");
        var tokens=Regex.Matches(blocks[0].Value,@"`[^`]*`|[^\s]+",RegexOptions.CultureInvariant,Timeout).Select(m=>m.Value).ToArray();
        if(tokens.Length%5!=0)throw new InvalidDataException("Seria imported NPC rows have an unsupported shape");
        var seria=new List<Placement>();
        for(int at=0;at<tokens.Length;at+=5)
        {
            if(!uint.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0
                ||tokens[at+1] is not ("`[left]`" or "`[right]`")
                ||!short.TryParse(tokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short x)
                ||!short.TryParse(tokens[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short y)
                ||!int.TryParse(tokens[at+4],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Seria imported NPC row has an unsupported condition or coordinate");
            // Other signed/off-screen placements do not authorize another merchant.
            if(id==2)
            {
                if(x!=455||y!=125)throw new InvalidDataException("Seria resource NPC2 differs from its frozen placement");
                seria.Add(new(2,(ushort)x,(ushort)y));
            }
        }
        if(seria.Count!=1)throw new InvalidDataException("Seria resource NPC2 is absent or ambiguous");
        ImmutableArray<Placement> npcs=seria.ToImmutableArray();
        // Imports are visited first. A later main-map NPC block replaces the
        // imported set, including an explicit empty block; never union them.
        foreach(var local in script.Fields.Where(f=>f.Name.Equals("NPC",StringComparison.OrdinalIgnoreCase)))
            npcs=Read("[NPC]\n"+local.Value+"\n[/NPC]\n");
        string combined=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            path.ToLowerInvariant()+"\n"+hash+"\n"+dependency+"\n"+resource.Hash)));
        return new(npcs,combined);
    }

    private static void RequireUnconditional(GiftResourceScript script)
    {
        var paired=script.Fields.Where(f=>f.Name.StartsWith('/')).Select(f=>f.Name[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope=new Stack<string>();
        foreach(var field in script.Fields)
        {
            string name=field.Name;
            if(name.StartsWith('/'))
            {
                if(scope.Count==0||!scope.Pop().Equals(name[1..],StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Seria map has an unmatched block scope");
                continue;
            }
            if(scope.Any(s=>s.Equals("NPC",StringComparison.OrdinalIgnoreCase))
                ||(name.Equals("NPC",StringComparison.OrdinalIgnoreCase)||name.Equals("import script",StringComparison.OrdinalIgnoreCase))&&scope.Count!=0
                ||name.Equals("condition",StringComparison.OrdinalIgnoreCase)&&!paired.Contains(name))
                throw new InvalidDataException("Seria map contains conditional NPCs, nested imports or unknown scope");
            if(paired.Contains(name))scope.Push(name);
        }
        if(scope.Count!=0)throw new InvalidDataException("Seria map has an incomplete block scope");
    }

    internal static void ValidateQuest3162Visibility(string hiddenText, string npcText, string npcHash)
        => ValidateVisibility(hiddenText, npcText, npcHash, 13, Quest3162NpcHash);

    internal static void ValidateVisibility(string hiddenText, string npcText, string npcHash, uint npcId, string expectedHash)
    {
        if (hiddenText.Length > 1024 * 1024 || npcText.Length > 1024 * 1024)
            throw new InvalidDataException("NPC range visibility text exceeds its parser budget");
        var hidden = Regex.Match(hiddenText,
            @"\A\s*\[hidden npc\]\s*(?<ids>.*?)\s*\[/hidden npc\]\s*\[npc visibility quest sequence\]\s*(?<sequence>.*?)\s*\[/npc visibility quest sequence\]\s*\z",
            RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!hidden.Success) throw new InvalidDataException("NPC range hidden-NPC declarations have unsupported boundaries or fields");
        var ids = LocalGameplayResourceText.Integers(hidden.Groups["ids"].Value);
        var sequence = LocalGameplayResourceText.Integers(hidden.Groups["sequence"].Value);
        if (ids.Any(id => id <= 0) || sequence.Length % 3 != 0
            || sequence.Chunk(3).Any(row => row[0] is <= 0 or >= 30000 || row[1] is <= 0 or >= 30000 || row[2] is <= 0 or > 255))
            throw new InvalidDataException("NPC range hidden-NPC list or visibility sequence is malformed");
        if (ids.Contains(checked((int)npcId))) throw new InvalidDataException($"NPC range target {npcId} is hidden by the resource default");
        if (sequence.Contains(checked((int)npcId))) throw new InvalidDataException($"NPC range target {npcId} participates in an unsupported visibility sequence");
        if (!npcHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(npcText)
            || Regex.IsMatch(npcText, @"^[ \t]*\[/?upgrade\]", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout))
            throw new InvalidDataException($"NPC range target {npcId} upgrade/visibility script differs from the confirmed resource");
    }

    internal static LocalQuestNpcRangeTarget FreezeQuest3162Target(string townText, string townHash,
        Func<string, (string Text, string Hash)> readMap)
        => FreezeTarget(townText, townHash, readMap, 13, 40, 3);

    internal static LocalQuestNpcRangeTarget FreezeTarget(string townText, string townHash,
        Func<string, (string Text, string Hash)> readMap, uint npcId, ushort town, ushort area)
    {
        if (townText.Length > 1024 * 1024) throw new InvalidDataException("NPC range town text exceeds its parser budget");
        var areas = Regex.Matches(townText, @"^[ \t]*\[area\]\s*(.*?)^[ \t]*\[/area\]",
            RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        var selected = areas.Select(match => match.Groups[1].Value).Where(body =>
            Regex.IsMatch(body, @"\A\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s", RegexOptions.CultureInvariant, Timeout)).ToArray();
        if (selected.Length != 1 || Regex.IsMatch(selected[0], @"^[ \t]*\[/?area\]", RegexOptions.Multiline | RegexOptions.IgnoreCase, Timeout))
            throw new InvalidDataException($"NPC range requires one complete town{town} area{area} declaration");
        var header = Regex.Match(selected[0], @"\A\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s+`([^`]+\.map)`(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!header.Success) throw new InvalidDataException($"NPC range town{town} area{area} has no valid base-map reference");
        string path = LocalGameplayResourceText.Path(header.Groups[1].Value, "map");
        var map = readMap(path);
        var placements = Read(map.Text).Where(npc => npc.Id == npcId).ToArray();
        if (placements.Length != 1) throw new InvalidDataException($"NPC range town{town} area{area} requires one unconditional NPC{npcId} placement");
        var target = placements[0];
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{town}/{area}\n{townHash}\n{path.ToLowerInvariant()}\n{map.Hash}")));
        return new(npcId, town, area, target.X, target.Y, hash);
    }
}
