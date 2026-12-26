using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>The original client 110 piece identity and complete recipe. No synthetic entries.</summary>
public sealed class LocalEpicPieceCatalog(PvfResourceProvider provider,LocalPvfItemTemplates? existing=null):ILocalEpicPieceCatalog
{
    private sealed record Snapshot(ImmutableDictionary<uint,LocalEpicPieceEntry> Equipment,ImmutableDictionary<uint,LocalEpicPieceEntry> Pieces,(int Minimum,int Maximum) Range);
    private readonly object _gate=new();
    private readonly LocalPvfItemTemplates _templates=existing??new(provider);
    private Snapshot? _snapshot;
    public int Count=>Prepared.Equipment.Count;
    public int EquipmentReadyCount=>Prepared.Equipment.Keys.Count(id=>_templates.Get(id) is not null);
    public (int Minimum,int Maximum) DisassemblyRange=>Prepared.Range;
    private Snapshot Prepared { get { Prepare();return _snapshot!; } }
    public LocalEpicPieceEntry? ByEquipment(uint equipment)=>Prepared.Equipment.GetValueOrDefault(equipment);
    public LocalEpicPieceEntry? ByPiece(uint piece)=>Prepared.Pieces.GetValueOrDefault(piece);
    public LocalItemTemplate? EquipmentTemplate(uint equipment)=>ByEquipment(equipment) is not null?_templates.Get(equipment):null;
    public void Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is not null)return;
            if(!provider.BudgetPolicy.IsClient110){_snapshot=new(ImmutableDictionary<uint,LocalEpicPieceEntry>.Empty,ImmutableDictionary<uint,LocalEpicPieceEntry>.Empty,(0,0));return;}
            string text=provider.ReadText("etc/epicpieceinfo.etc",provider.BudgetPolicy.MaxScriptBytes);
            var eq=provider.ReadCommerceIndex("equipment").Entries;var st=provider.ReadCommerceIndex("stackable").Entries;
            string Read(string path)=>provider.ReadText(path,provider.BudgetPolicy.MaxScriptBytes);
            string disjoint=Read("etc/disjoint.etc");var range=Regex.Match(disjoint,@"(?im)^\[epicpiece disjoint result\]\s*(\d+)\s+(\d+)\s*(?=\[|\z)");
            if(!range.Success)throw new InvalidDataException("Native epic piece disassembly range is absent");
            int minimum=int.Parse(range.Groups[1].Value,CultureInfo.InvariantCulture),maximum=int.Parse(range.Groups[2].Value,CultureInfo.InvariantCulture);
            if(minimum<=0||maximum<minimum||maximum>10000)throw new InvalidDataException("Native epic piece disassembly range is invalid");
            var parsed=Parse(text,id=>eq.TryGetValue(id,out var path)?Read(path):null,id=>st.TryGetValue(id,out var path)?Read(path):null,(minimum,maximum));
            // Equipment Get is cache-only; prepare before exposing the native
            // mapping so the craft owner can create complete instances.
            _templates.Prepare(parsed.Equipment.Keys.Concat(parsed.Equipment.Values.SelectMany(entry=>entry.Recipe.Keys).Where(id=>!parsed.Pieces.ContainsKey(id))));
            _snapshot=parsed;
        }
    }
    private static Snapshot Parse(string text,Func<uint,string?> equipment,Func<uint,string?> stackable,(int Minimum,int Maximum) range)
    {
        string Block(string source,string tag)=>Regex.Match(source,$@"(?s)\[{Regex.Escape(tag)}\](.*?)\[/{Regex.Escape(tag)}\]").Groups[1].Value;
        uint[] Numbers(string source)=>source.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(value=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var id)&&id>0?id:throw new InvalidDataException("Invalid epic piece numeric field")).ToArray();
        var pairs=Numbers(Block(text,"piece list"));if(pairs.Length is 0 or >8192||pairs.Length%2!=0)throw new InvalidDataException("Invalid epic piece list");
        var recipes=new Dictionary<uint,ImmutableDictionary<uint,uint>>();
        foreach(Match match in Regex.Matches(Block(text,"equipment recipe info"),@"(?s)\[info\]\s*\[output\]\s*(\d+)\s*\[recipe\](.*?)\[/recipe\]\s*\[/info\]"))
        {
            uint target=uint.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);var row=Numbers(match.Groups[2].Value);
            if(row.Length is 0 or >64||row.Length%2!=0)throw new InvalidDataException("Incomplete epic piece recipe");
            var recipe=ImmutableDictionary.CreateBuilder<uint,uint>();
            foreach(var pair in row.Chunk(2))recipe[pair[0]]=checked(recipe.GetValueOrDefault(pair[0])+pair[1]);
            if(!recipes.TryAdd(target,recipe.ToImmutable()))throw new InvalidDataException("Duplicate epic piece recipe");
        }
        var byEq=ImmutableDictionary.CreateBuilder<uint,LocalEpicPieceEntry>();var byPiece=ImmutableDictionary.CreateBuilder<uint,LocalEpicPieceEntry>();
        foreach(var pair in pairs.Chunk(2))
        {
            if(!recipes.TryGetValue(pair[0],out var recipe)||!recipe.TryGetValue(pair[1],out uint count)||count==0||recipe.Keys.Any(id=>stackable(id) is null))throw new InvalidDataException("Unregistered epic piece recipe");
            string output=equipment(pair[0])??throw new InvalidDataException("Missing epic equipment mapping");
            string piece=stackable(pair[1])??throw new InvalidDataException("Missing epic piece mapping");
            int Field(string source,string tag,int fallback=0)=>Regex.Match(source,$@"(?im)^\[{Regex.Escape(tag)}\]\s*(\d+)\b") is {Success:true} m?int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):fallback;
            int level=Field(output,"minimum level");if(level is <1 or >100||Field(output,"rarity")!=4||Field(piece,"rarity")!=4)throw new InvalidDataException("Epic piece source is not registered legacy epic");
            var entry=new LocalEpicPieceEntry(pair[0],pair[1],level,checked((uint)Field(output,"creation rate")),recipe);
            if(!byEq.TryAdd(entry.EquipmentId,entry)||!byPiece.TryAdd(entry.PieceId,entry))throw new InvalidDataException("Duplicate epic piece mapping");
        }
        if(recipes.Count!=byEq.Count)throw new InvalidDataException("Epic piece recipes and mapping differ");
        foreach(var entry in byEq.Values)if(entry.Recipe.Keys.Any(id=>id!=entry.PieceId&&byPiece.ContainsKey(id)))throw new InvalidDataException("Epic recipe contains another equipment's piece");
        return new(byEq.ToImmutable(),byPiece.ToImmutable(),range);
    }
}
