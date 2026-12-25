using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // Native source: explicit selected-maze rows take priority. Root-level
    // declarations are default tables. Some older resources (101 maze0,
    // 104 quest variants) do not repeat the table: only a DGN-wide identical
    // declaration of that index is usable as a conservative compatibility
    // fallback; contradictory definitions are never merged.
    internal static ImmutableArray<LocalLostLandItemTable> NativeSpecialMaterialTables(string text,string selected)
    {
        if(!text.Contains("[special passive object item]",StringComparison.OrdinalIgnoreCase))return [];
        const string pattern=@"(?ims)^\[special passive object item\]\s*(.*?)^\[/special passive object item\]";
        var all=new Dictionary<int,List<LocalLostLandItemTable?>>();
        var local=new Dictionary<int,List<LocalLostLandItemTable?>>();
        var root=new Dictionary<int,List<LocalLostLandItemTable?>>();
        void Parse(string source,Dictionary<int,List<LocalLostLandItemTable?>> output)
        {
            foreach(Match block in Regex.Matches(source,pattern))
            {
                string body=block.Groups[1].Value;
                if(!Regex.IsMatch(body,@"\A\s*(?:-?\d+\s*)*\z"))continue;
                var tokens=Numbers(body);
                for(int i=0;i<tokens.Length;)
                {
                    if(tokens.Length-i<3||tokens[i] is <0 or >int.MaxValue||tokens[i+2] is <0 or >128
                        ||tokens.Length-i<3+2*tokens[i+2])break;
                    int index=(int)tokens[i],count=(int)tokens[i+2];
                    LocalLostLandItemTable? table=null;
                    if(tokens[i+1]==-1)
                    {
                        var rows=ImmutableArray.CreateBuilder<LocalLostLandItemRow>();
                        long total=0;bool valid=true;
                        for(int j=0;j<count;j++)
                        {
                            long item=tokens[i+3+j*2],weight=tokens[i+4+j*2];
                            if(item is <=0 or >uint.MaxValue||weight is <0 or >10000){valid=false;break;}
                            total+=weight;rows.Add(new((uint)item,(int)weight));
                        }
                        // Same bounded weighting as the existing 4000 N29 box
                        // materializer: unused space below 10000 is empty;
                        // totals above 10000 retain all original weights.
                        // 311 food table 8000+4000 is an actual such row.
                        if(valid&&total<=int.MaxValue)table=new(index,rows.ToImmutable());
                    }
                    if(!output.TryGetValue(index,out var list))output[index]=list=[];
                    list.Add(table);
                    i+=3+count*2;
                }
            }
        }
        Parse(text,all);Parse(selected,local);
        var marker=Regex.Match(text,@"(?im)^\[maze info\]\s*$");
        Parse(marker.Success?text[..marker.Index]:text,root);
        var result=ImmutableArray.CreateBuilder<LocalLostLandItemTable>();
        foreach(int index in all.Keys.Order())
        {
            var values=local.TryGetValue(index,out var l)?l:root.TryGetValue(index,out var r)?r:all[index];
            var first=values[0];
            if(first is null||first.Rows.IsEmpty||!first.Rows.Any(row=>row.Weight>0)
                ||values.Any(table=>table is null||!table.Rows.SequenceEqual(first.Rows)))continue;
            result.Add(first);
        }
        return result.ToImmutable();
    }

    internal static string NativeSpecialMaterialHash(ImmutableArray<LocalLostLandItemTable> tables)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("NativeSpecialMapMaterials/v1\n"+
            string.Join("\n",tables.Select(t=>t.Index+":"+string.Join(";",t.Rows.Select(r=>$"{r.ItemId},{r.Weight}")))))));

    // Native ordinal counts ALL placed special objects, including traps and
    // other itemless objects. Unknown row shape aborts only this optional
    // reward projection, never the map or its ordinary combat.
    internal static LocalDungeonRoom AttachNativeSpecialMaterials(LocalDungeonRoom room,string text,ImmutableArray<LocalLostLandItemTable> tables)
    {
        string body=Block(text,"special passive object",optional:true);
        if(string.IsNullOrWhiteSpace(body)||tables.IsEmpty)return room;
        var matches=Regex.Matches(body,@"\G\s*(\x60\[[^\]\x60]+\]\x60|-?\d+)");
        int consumed=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(body[consumed..]))return room;
        var values=matches.Select(m=>m.Groups[1].Value).ToArray();
        var result=ImmutableArray.CreateBuilder<LocalLostLandObjectDrop>();
        int pos=0,ordinal=0;
        bool Read(out int n)
        {
            n=0;if(pos>=values.Length||!int.TryParse(values[pos],out n))return false;
            pos++;return true;
        }
        while(pos<values.Length)
        {
            if(!Read(out int code)||!Read(out _)||!Read(out _)||!Read(out _)||!Read(out int count)
                ||count<0||count>128||ordinal>byte.MaxValue)return room;
            var indexes=ImmutableArray.CreateBuilder<int>();
            for(int j=0;j<count;j++)
            {
                if(pos>=values.Length||!values[pos].StartsWith("`[",StringComparison.Ordinal))return room;
                var tag=values[pos++];
                if(!Read(out int index)||!Read(out int attempts)||!Read(out int a)||!Read(out int b)||!Read(out int c))return room;
                // Only proven native repeated unconditional item rolls. Other
                // declarations occupy their true ordinal but no material.
                if(tag=="`[item]`"&&attempts is >=1 and <=16&&a==-1&&b==-1&&c==-1
                    &&tables.Any(t=>t.Index==index))
                    for(int attempt=0;attempt<attempts;attempt++)indexes.Add(index);
            }
            if(code >=402&&indexes.Count>0&&indexes.Count<=16)
                result.Add(new((uint)code,indexes.ToImmutable(),ordinal));
            ordinal++;
        }
        return result.Count==0?room:room with {LostLandObjectDrops=result.ToImmutable()};
    }
}
