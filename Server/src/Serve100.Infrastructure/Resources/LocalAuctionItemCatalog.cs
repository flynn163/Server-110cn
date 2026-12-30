using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalAuctionItemCatalog
{
    public static LocalAuctionItemPermission ParsePermission(uint id,string text,string resourceHash,LocalItemTemplate? wearLimitedEquipment=null)
    {
        if(id is 0 or >int.MaxValue||resourceHash is not {Length:64}||!resourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Auction resource identity is invalid");
        var fields=Fields(text);
        string Read(string name)
        {
            var rows=fields.Where(f=>f.Name==name).ToArray();
            if(rows.Length>1&&(name!="attach type"||rows.Any(row=>row.Value!=rows[0].Value)))
                throw new InvalidDataException("Auction resource repeats its "+name+" permission");
            return rows.Length==0?"":rows[0].Value;
        }
        string attach=Read("attach type");
        var rule=attach switch
        {
            "`[free]`"=>LocalMailAttachmentRule.Free,
            "`[sealing]`" or "`[seal]`" or "`[sealing trade]`"=>LocalMailAttachmentRule.Sealed,
            "`[account]`" or "`[account bound]`" or "`[account-bind]`"=>LocalMailAttachmentRule.Account,
            "`[trade limit]`" or "`[trade limit account]`"=>LocalMailAttachmentRule.TradeLimit,
            _=>LocalMailAttachmentRule.Unsupported
        };
        string trade=Read("trade limit"),maximum=Read("trade limit max");int limit=0;bool account=false;
        bool tradeOnlyAuction=fields.Any(f=>f.Name=="trade only auction"&&f.Value.Length==0);
        // The equipment catalog must independently recognize the same wear-bound source.
        bool wearLimit=wearLimitedEquipment is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment,InitialSealed:false}
            &&wearLimitedEquipment.TemplateId==id&&wearLimitedEquipment.ResourceHash==resourceHash
            &&tradeOnlyAuction&&fields.Count(f=>f.Name=="trade only auction")==1
            &&!fields.Any(f=>f.Name is "attach type" or "trade limit max")
            &&LocalPvfItemTemplates.HasWearLimit110(text);
        if(wearLimit)
        {
            limit=1;account=true;rule=LocalMailAttachmentRule.TradeLimit;
        }
        else if(trade.Length>0)
        {
            var match=Regex.Match(trade,@"\A([1-9][0-9]*)\s+`\[(account|trade)\]`\z",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!match.Success||!int.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out limit)||limit>15)
                throw new InvalidDataException("Auction finite trade policy requires an exact bounded resource counter");
            account=match.Groups[2].Value=="account";
        }
        if(maximum.Length>0)
        {
            if(!int.TryParse(maximum,NumberStyles.None,CultureInfo.InvariantCulture,out int max)||max is <0 or >15||limit!=0&&limit!=max)
                throw new InvalidDataException("Auction finite trade maximum conflicts with its source policy");
            limit=max;
        }
        if(rule==LocalMailAttachmentRule.TradeLimit&&limit==0)rule=LocalMailAttachmentRule.Unsupported;
        if(attach=="`[trade limit account]`")account=true;
        // The existing pinned monster-card acquisition contract proves this
        // exact omitted-attach shape; no other absent permission is inferred.
        if(!wearLimit&&attach.Length==0&&limit==1&&account)rule=LocalMailAttachmentRule.Free;
        var lifetimes=fields.Where(f=>!(LocalFixedExpirationPolicy.DisableFixedExpirations && f.Name is "expiration date" or "fatiguetime monthly delete")
            && f.Name is "expiration date" or "usable period" or "period" or "expire time" or "lifetime"
            or "equipment duration" or "daily delete item" or "weekly delete item" or "monthly delete item" or "fatiguetime monthly delete"
            or "usable datetime" or "usable period after unsealing" or "title expiry date").ToArray();
        bool daily=LocalAuctionItemRules.DailyTicket(id)&&lifetimes is [{Name:"daily delete item",Value:"1"}];
        if(fields.Any(f=>Regex.IsMatch(f.Name,@"(?i)trade|sealing|seal count|packagable",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
            &&f.Name is not ("attach type" or "trade limit" or "trade limit max")
            &&!(f.Name=="trade only auction"&&f.Value.Length==0)))rule=LocalMailAttachmentRule.Unsupported;
        return new(id,resourceHash,rule,lifetimes.Length!=0,limit,account,daily,tradeOnlyAuction)
            {WearLimitedEquipment=wearLimit?wearLimitedEquipment:null};
    }
    public static ImmutableDictionary<ushort,ImmutableHashSet<byte>> ParseOptionCategories(string text)
    {
        var sections=Fields(text).Where(f=>f.Name=="random category").ToArray();
        if(sections.Length!=1)throw new InvalidDataException("Auction random option category section is absent or repeated");
        string value=sections[0].Value;
        var matches=Regex.Matches(value,@"\G\s*(?:-?[0-9]+|`[^`]*`)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var tokens=matches.Select(m=>m.Value.Trim()).ToArray();
        int end=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(value[end..]))throw new InvalidDataException("Auction option category has an unknown token");
        var result=ImmutableDictionary.CreateBuilder<ushort,ImmutableHashSet<byte>>();
        for(int offset=0;offset<tokens.Length;)
        {
            if(tokens.Length-offset<4||!int.TryParse(tokens[offset],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int rawKey)
                ||!tokens[offset+1].StartsWith('`')||!tokens[offset+2].StartsWith('`')
                ||!int.TryParse(tokens[offset+3],NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count is <0 or >255
                ||tokens.Length-offset-4<count)throw new InvalidDataException("Auction option category record is incomplete");
            if(rawKey==-1&&count==0){offset+=4;continue;} // Native PVF section headings have no selectable ID.
            if(rawKey is <1 or >ushort.MaxValue||count==0)throw new InvalidDataException("Auction option category ID is outside its selector width");
            ushort key=checked((ushort)rawKey);
            var options=ImmutableHashSet.CreateBuilder<byte>();
            foreach(string token in tokens.Skip(offset+4).Take(count))
                if(!byte.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out byte option)||option==0||!options.Add(option))
                    throw new InvalidDataException("Auction option category ID is invalid or repeated");
            if(!result.TryAdd(key,options.ToImmutable()))throw new InvalidDataException("Auction option category key is repeated");
            offset+=4+count;
        }
        return result.ToImmutable();
    }
    private static (string Name,string Value)[] Fields(string text)
    {
        if(text.Length>1024*1024)throw new InvalidDataException("Auction item metadata exceeds its bounded text size");
        text=text.Replace("\r","");var tags=new List<(string Name,int Start,int End)>();
        for(int at=0;at<text.Length;at++)
        {
            if(text[at]=='`')
            {
                int end=text.IndexOf('`',at+1);if(end<0)throw new InvalidDataException("Auction resource has an unterminated string");
                at=end;continue;
            }
            if(text[at]!='['||at>0&&text[at-1]!='\n')continue;
            int line=text.IndexOf('\n',at),close=text.IndexOf(']',at+1);if(line<0)line=text.Length;
            if(close<0||close>=line||!text.AsSpan(close+1,line-close-1).Trim().IsEmpty)continue;
            tags.Add((text[(at+1)..close],at,line<text.Length?line+1:line));at=line-1;
        }
        return tags.Select((tag,index)=>(tag.Name,text[tag.End..(index+1<tags.Count?tags[index+1].Start:text.Length)].Trim())).ToArray();
    }
}
