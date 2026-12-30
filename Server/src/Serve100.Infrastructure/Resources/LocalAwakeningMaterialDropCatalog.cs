using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalAwakeningMaterialResourceRow(byte IndexKey,uint Item,uint RawValue,ImmutableArray<uint> Columns);
public sealed record LocalAwakeningMaterialResource(string Hash,ImmutableArray<LocalAwakeningMaterialResourceRow> Rows)
{
    public ImmutableArray<LocalAwakeningMaterialResourceRow> AllRows {get;init;}=[];
}

// User-authorized A21 algorithm port over this version's unchanged PVF.
// Each actor has a replayable local stream, not A21's entire random stream.
public sealed partial class LocalAwakeningMaterialDropCatalog : ILocalAwakeningMaterialDropCatalog
{
    private sealed record Snapshot(string Hash,ImmutableDictionary<uint,LocalItemTemplate> Templates,
        ImmutableHashSet<LocalDungeonDefinition> Definitions,LocalAwakeningMaterialResource World,
        LocalAwakeningIndependentResource Independent,FrozenOculus Oculus,ImmutableArray<LocalBlackPurgatoryModeDefinition> BlackPurgatory);
    private sealed record FrozenOculus(ImmutableArray<LocalOculusModeDefinition> Modes):ILocalOculusCatalog
    {public LocalOculusModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(value=>value.Mode==mode);}
    private readonly PvfResourceProvider? _provider;
    private readonly LocalPvfItemTemplates? _items;
    private readonly object _gate=new();
    private Snapshot? _snapshot;
    public static ImmutableArray<uint> PrepareIds {get;}=[3051,3052];
    public LocalAwakeningMaterialDropCatalog(PvfResourceProvider provider,LocalPvfItemTemplates items)
    {_provider=provider;_items=items;}
    private LocalAwakeningMaterialDropCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    private Snapshot Current=>_snapshot??throw new InvalidOperationException("Awakening material drops must be prepared before listening");
    public string Hash=>Current.Hash;
    /// <summary>Number of valid stackable templates admitted from worlddrop.etc.</summary>
    public int PreparedItemCount=>Current.Templates.Count;
    public bool HasPreparedItem(uint item)=>Current.Templates.ContainsKey(item);

    public void Prepare(IEnumerable<LocalDungeonDefinition> definitions,IEnumerable<LocalOculusModeDefinition>? oculus=null,
        IEnumerable<LocalBlackPurgatoryModeDefinition>? blackPurgatory=null)
    {
        lock(_gate)
        {
            if(_snapshot is not null)return;
            if(_provider is null||_items is null)throw new InvalidOperationException("Synthetic material drops are already prepared");
            var resource=Parse(_provider.ReadText("etc/worlddrop.etc",1024*1024));
            var independent=ParseIndependent(_provider.ReadText("etc/independent_drop.etc",1024*1024));
            var ids=WorldItemIds(resource);
            var index=_provider.ReadCommerceIndex("stackable").Entries;
            // Resource selection never grants activity ownership. Keep these
            // original weights but do not prepare their templates in this owner.
            var ordinary=ids.Where(id=>index.TryGetValue(id,out var path)
                &&!path.Replace('\\','/').Split('/').Any(part=>part.Equals("event",StringComparison.OrdinalIgnoreCase)
                    ||part.Equals("cash",StringComparison.OrdinalIgnoreCase)));
            var templates=LocalMonsterDropItemTemplates.Prepare(_provider,_items,ordinary).Values
                .Where(LocalAwakeningMaterialDropRules.IsMaterialTemplate).ToArray();
            _snapshot=Create(resource,independent,templates,definitions,oculus,blackPurgatory);
        }
    }
    public static LocalAwakeningMaterialDropCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions)=>Parse(source,"[independent drop]\n[/independent drop]",templates,definitions);
    public static LocalAwakeningMaterialDropCatalog Parse(string world,string independent,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions,IEnumerable<LocalOculusModeDefinition>? oculus=null,
        IEnumerable<LocalBlackPurgatoryModeDefinition>? blackPurgatory=null)
        =>new(Create(Parse(world),ParseIndependent(independent),templates,definitions,oculus,blackPurgatory));
    private static Snapshot Create(LocalAwakeningMaterialResource resource,LocalAwakeningIndependentResource independent,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions,IEnumerable<LocalOculusModeDefinition>? oculus,
        IEnumerable<LocalBlackPurgatoryModeDefinition>? blackPurgatory)
    {
        var items=templates.ToImmutableDictionary(item=>item.TemplateId);
        if(items.Values.Any(item=>!LocalAwakeningMaterialDropRules.IsMaterialTemplate(item))
            ||PrepareIds.Any(id=>!items.TryGetValue(id,out var item)
                ||!LocalAwakeningMaterialDropRules.IsMaterialTemplate(item)
                ||!LocalAwakeningMaterialDropRules.IsSealReward(new(0,item))))
            throw new InvalidDataException("Awakening seal templates are not exact supported material cores");
        var inputs=definitions.Take(4097).ToArray();var sources=inputs.ToImmutableHashSet();
        if(sources.IsEmpty||inputs.Length>4096||sources.Any(d=>d.ResourceHash.Length!=64||!d.ResourceHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Awakening material dungeon sources are missing or exceed capacity");
        string text=LocalAwakeningMaterialDropRules.Policy+"\nWorldSource/terminated-pairs-empty-weights/v2\n"+resource.Hash+"\n"+independent.Hash+"\n"
            // v4 binds every complete source template. Historical receipts
            // keep their frozen hashes and are read through the v3 validator.
            +JsonSerializer.Serialize(items.OrderBy(pair=>pair.Key))+"\n"
            +JsonSerializer.Serialize(sources.Select(d=>new {d.Id,d.MazeIndex,d.ResourceHash}).Distinct().OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ThenBy(d=>d.ResourceHash));
        var modes=(oculus??[]).Take(4).OrderBy(mode=>mode.Mode).ToImmutableArray();
        if(modes.Length>3||modes.Select(mode=>mode.Mode).Distinct().Count()!=modes.Length
            ||modes.Any(mode=>mode.Mode is not (0 or 2 or 6)||!LocalOculusRewardRules.Supported(mode.Dungeon.Id)
                ||mode.SourceHash.Length!=64||!mode.SourceHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Awakening material Oculus sources are invalid");
        if(!modes.IsEmpty)text+="\nOculus\n"+JsonSerializer.Serialize(modes);
        var black=(blackPurgatory??[]).Take(5).OrderBy(mode=>mode.Mode).ToImmutableArray();
        if(black.Length>4||black.Select(mode=>mode.Mode).Distinct().Count()!=black.Length
            ||black.Any(mode=>mode.Mode is not (0 or 2 or 5 or 6)||mode.Mazes.IsDefaultOrEmpty
                ||mode.SourceHash.Length!=64||!mode.SourceHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Awakening material Black Purgatory sources are invalid");
        if(!black.IsEmpty)text+="\nBlackPurgatory\n"+JsonSerializer.Serialize(black);
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),items,sources,resource,independent,new(modes),black);
    }
    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        var snapshot=Current;
        if(run.RunId==Guid.Empty||run.Definition?.DropSource(run.Seed) is not {} definition
            ||!(snapshot.Definitions.Contains(definition)||MatchesBlackPurgatory(snapshot,run)
                 ||definition.ClassicHellActive&&snapshot.Definitions.Any(row=>row.MatchesPreparedVariant(definition))
                ||definition.Watcher is not null&&snapshot.Definitions.Any(row=>row.Watcher is not null&&row.MatchesPreparedVariant(definition))
                ||definition.HarlemHell is not null&&snapshot.Definitions.Any(row=>row.HarlemHell is not null&&row.MatchesPreparedVariant(definition))
                ||definition.Id==LocalWisdomRules.Dungeon&&snapshot.Definitions.Any(row=>row.MatchesPreparedVariant(definition))
                ||definition.ChallengeStages.Contains(definition.ChallengeStage)&&snapshot.Definitions.Contains(definition with {ChallengeStage=0})
                ||definition.Difficulty!=0&&definition.SelectableDifficulties.Contains(definition.Difficulty)
                &&snapshot.Definitions.Contains(definition with {Difficulty=0})))
            throw new InvalidDataException("Material drop source is not a frozen dungeon definition");
        return SampleRun(snapshot,run,actor,monster);
    }
    private static bool MatchesBlackPurgatory(Snapshot snapshot,LocalDungeonState run)
    {
        if(run.BlackPurgatoryEntry is not {} entry||!entry.Matches(run))return false;
        var mode=snapshot.BlackPurgatory.SingleOrDefault(mode=>mode.Mode==entry.Mode&&mode.DungeonId==entry.DungeonId
            &&mode.SourceHash==entry.ModeHash);
        if(mode is null||entry.SceneRunId!=entry.ChallengeId
            ||entry.Seed!=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(entry.ChallengeId.ToByteArray())))return false;
        // Rebuild only from the bounded immutable startup sources. Neither an
        // arbitrary matching ID/hash nor a copied marker authorizes new actors.
        var expected=LocalBlackPurgatoryLayoutRules.Create(mode,entry.ChallengeId);
        if(expected.PolicyHash!=entry.SourceHash||JsonSerializer.Serialize(expected.Dungeon)!=JsonSerializer.Serialize(run.Definition))return false;
        var room=run.Room??run.Definition!.Start;
        return expected.Dungeon.Rooms.Any(source=>source.X==room.X&&source.Y==room.Y
            &&JsonSerializer.Serialize(source)==JsonSerializer.Serialize(room));
    }
    public ImmutableArray<LocalDungeonDropReward> RollOculus(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        var snapshot=Current;
        var mode=LocalOculusLayoutRules.Resolve(snapshot.Oculus,party)
            ??throw new InvalidDataException("Material drop has no prepared Oculus mode");
        // Validate the complete run-specific layout and retained-scene history,
        // not just a matching dungeon ID or caller-supplied resource hash.
        LocalOculusSceneRules.Validate(account,assets,party,mode,run);
        return SampleRun(snapshot,run,actor,monster);
    }
    private static ImmutableArray<LocalDungeonDropReward> SampleRun(Snapshot snapshot,LocalDungeonState run,
        ushort actor,LocalDungeonMonster monster)
    {
        if(run.RunId==Guid.Empty||run.Definition is not {} definition)
            throw new InvalidDataException("Material drop requires a current dungeon run");
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Material drop actor does not match the current room");
        if(!LocalAwakeningMaterialDropRules.Eligible(run,monster))return [];
        Span<byte> source=stackalloc byte[60];
        BinaryPrimitives.WriteUInt32LittleEndian(source,run.Seed);run.RunId.TryWriteBytes(source[4..20]);
        BinaryPrimitives.WriteUInt16LittleEndian(source[20..],actor);
        BinaryPrimitives.WriteUInt32LittleEndian(source[22..],monster.Code);source[26]=monster.Level;source[27]=definition.Difficulty;
        Convert.FromHexString(snapshot.Hash).CopyTo(source[28..]);
        uint seed=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(source));
        return Sample(snapshot.World,snapshot.Independent,snapshot.Templates,monster.Code,monster.Level,definition.Difficulty,seed)
            .Select(id=>
            {
                var template=snapshot.Templates[id];
                return new LocalDungeonDropReward(0,template){StackCount=template.PvfGiftItem?1u:0u,PvfDungeonReward=template.PvfGiftItem};
            }).ToImmutableArray();
    }

    private static ImmutableArray<uint> WorldItemIds(LocalAwakeningMaterialResource resource)
        =>resource.AllRows.SelectMany(row=>row.Columns.Skip(2).Where((_,index)=>(index&1)==0))
            .Where(id=>id>0).Concat(PrepareIds).Distinct().Order().ToImmutableArray();

    internal static LocalAwakeningMaterialResource Parse(string source)
    {
        if(source.Length>1024*1024)throw new InvalidDataException("World-drop resource exceeds its bounded parser");
        var block=Regex.Match(source,@"\A\s*\[world drop\]\s*(.*?)\s*\[/world drop\]\s*\z",
            RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!block.Success)throw new InvalidDataException("World-drop resource requires one complete block");
        string[] tokens=block.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        // The pinned importer reads a level, an initial value, then item/rate
        // pairs up to -1. It overwrites the initial value with their total;
        // neither a fixed row width nor seal identity/weight is a PVF rule.
        if(tokens.Length>200*(3+2*256))throw new InvalidDataException("World-drop token capacity exceeded");
        var sources=new Dictionary<byte,LocalAwakeningMaterialResourceRow>();int cursor=0;
        var rows=ImmutableArray.CreateBuilder<LocalAwakeningMaterialResourceRow>();
        uint Unsigned()
        {
            if(cursor>=tokens.Length||!uint.TryParse(tokens[cursor++],NumberStyles.None,CultureInfo.InvariantCulture,out uint value))
                throw new InvalidDataException("World-drop row contains an invalid unsigned integer");
            return value;
        }
        while(cursor<tokens.Length)
        {
            uint key=Unsigned();
            if(key is <1 or >200||sources.ContainsKey((byte)key)||cursor>=tokens.Length
                ||!int.TryParse(tokens[cursor++],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int initial))
                throw new InvalidDataException("World-drop row identity or initial value is invalid");
            var columns=new List<uint>{key,unchecked((uint)initial)};long total=0;int pairs=0;
            while(cursor<tokens.Length&&tokens[cursor]!="-1")
            {
                if(++pairs>256)throw new InvalidDataException("World-drop item-pair capacity exceeded");
                uint item=Unsigned(),weight=Unsigned();total+=weight;
                if(total>int.MaxValue)throw new InvalidDataException("World-drop cumulative weight exceeds the supported integer range");
                columns.Add(item);columns.Add(weight);
            }
            if(cursor==tokens.Length)throw new InvalidDataException("World-drop row lacks its terminator");
            cursor++;
            var values=columns.ToImmutableArray();var seals=new List<(uint Item,uint Weight)>();
            for(int at=2;at<values.Length;at+=2)
                if(values[at] is 3051 or 3052)seals.Add((values[at],values[at+1]));
            var first=seals.FirstOrDefault();
            var row=new LocalAwakeningMaterialResourceRow((byte)key,first.Item,first.Weight,values);
            sources.Add((byte)key,row);
            // Legacy diagnostic projection only; sampling always uses the
            // complete native row, including repeated and empty item entries.
            foreach(var seal in seals)rows.Add(row with {Item=seal.Item,RawValue=seal.Weight});
        }
        var all=ImmutableArray.CreateBuilder<LocalAwakeningMaterialResourceRow>(200);
        for(int level=1;level<=200;level++)
            all.Add(sources.TryGetValue((byte)level,out var row)?row:new((byte)level,0,0,[(uint)level,0]));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))),rows.ToImmutable()){AllRows=all.MoveToImmutable()};
    }
}
