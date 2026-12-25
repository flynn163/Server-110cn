using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Administrative creation chooses a declared permanent model when one exists;
// an item without cash-price rows uses its ordinary base/socket creation facts.
public static class LocalPvfGmSpecialResources
{
    public static LocalGiftSpecialProduct Parse(uint id,string definition,string hash,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>>? cases=null)
    {
        definition=LocalPvfItemTemplates.NormalizeGmFields(definition);
        var script=new GiftResourceScript(definition);uint model=0;
        if(script.Section("equipment type").Contains(" avatar]",StringComparison.Ordinal))
        {
            string text=script.Section("avatar type select");
            var rows=Regex.Matches(text,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)((?:\s+`\[[^\]]+\]`)*)");
            if(rows.Count==0&&text.Length==0)
            {
                string sockets=script.Section("emblem socket default");
                int count=Regex.Matches(sockets,@"`\[[^\]]+\]`").Count;
                definition+=$"\n[avatar type select]\n0 0 0 0 0 0 {count} {sockets}\n[/avatar type select]\n";
                model=1;
            }
            else
            {
                string declared=script.Section("avatar emblem socket num");
                // GM 直接创建优先选永久且带徽章孔的模型行（第 4 行 6500 带 socket），
                // 避免落到第 3 行无孔模型导致神兽/稀有装扮创建后没有镶嵌孔。
                var selected=rows.Cast<Match>().Select((row,index)=>(row,index))
                    .Where(r=>r.row.Groups[1].Value=="0"&&(declared.Length==0||r.row.Groups[7].Value==declared))
                    .OrderBy(r=>declared.Length==0&&r.row.Groups[7].Value!="0"?0:1)
                    .ThenBy(r=>r.index==2?0:1).ThenBy(r=>r.index).FirstOrDefault();
                model=selected.row is not null?checked((uint)selected.index+1):1;
            }
        }
        return LocalPvfGiftSpecialResources.Parse(id,definition,hash,model,cases:cases,
            verifiedLifetimeSeconds:LocalPvfGiftItemTemplates.RelativeLifetime(script.Section("usable period")),gmDirect:true);
    }
}
