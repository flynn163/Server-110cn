using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepares verified PVF seven-day, thirty-day and permanent prices before any purchase owner runs.</summary>
public sealed partial class LocalCashAvatarCatalog : ILocalCashAvatarCatalog
{
    private readonly CommerceResourceTexts? _resources;
    private sealed record Product(LocalSpecialTemplate Template,uint Cera,ImmutableDictionary<byte,ushort> Abilities,byte Model,uint Voucher);
    private sealed record CachedCashAvatarEntry(uint Commodity,Product Product);
    private sealed record CachedCashAvatarCatalog(CachedCashAvatarEntry[] Products,LocalItemTemplate[] Vouchers,
        Dictionary<uint,ImmutableDictionary<byte,ushort>> AbilityCases,
        Dictionary<uint,LocalAvatarBoxDefinition> GiftBoxes,uint[] GiftAttempted);
    private ImmutableDictionary<uint,Product> _products=ImmutableDictionary<uint,Product>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _vouchers=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private bool _prepared;
    public ImmutableArray<uint> TemplateIds=>_products.Values.Select(p=>p.Template.TemplateId).Distinct().Order().ToImmutableArray();
    public LocalCashAvatarCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    private LocalCashAvatarCatalog(){ }

    public int Prepare()
    {
        if(_prepared)return _products.Count;
        var resources=_resources!;
        var cached=resources.Cached("cash-avatar-catalog-v1","all",()=>
        {
            PrepareCore(resources.Text("etc/(r)cerashop.etc"),resources.Text("skill/abilitydatas.dat"),id=>
            {
                string path=resources.Resolve("equipment",id);
                return(resources.Text(path),resources.Hash(path));
            },resources.Text("etc/chn_coupon.etc"),resources.Text("etc/chn_cerashop_multibonus.etc"),id=>
            {
                string path=resources.Resolve("stackable",id);
                return(resources.Text(path),resources.Hash(path));
            });
            return new CachedCashAvatarCatalog(
                _products.Select(p=>new CachedCashAvatarEntry(p.Key,p.Value)).ToArray(),
                _vouchers.Values.ToArray(),
                _giftAbilityCases.ToDictionary(p=>p.Key,p=>p.Value),
                _giftBoxes.ToDictionary(p=>p.Key,p=>p.Value),
                _giftAttempted.ToArray());
        });
        if(!_prepared)
        {
            _products=cached.Products.ToImmutableDictionary(e=>e.Commodity,e=>e.Product);
            _vouchers=cached.Vouchers.ToImmutableDictionary(v=>v.TemplateId);
            _giftAbilityCases=cached.AbilityCases.ToImmutableDictionary();
            _giftBoxes=cached.GiftBoxes.ToImmutableDictionary();
            _giftAttempted=new HashSet<uint>(cached.GiftAttempted);
            _prepared=true;
        }
        return _products.Count;
    }

    public static LocalCashAvatarCatalog Parse(string cerashop,
        IReadOnlyDictionary<uint,(string Definition,string Hash)> equipment,string abilityDatas,string coupons="",string bonuses="",
        IReadOnlyDictionary<uint,(string Definition,string Hash)>? vouchers=null)
    {
        var result=new LocalCashAvatarCatalog();
        result.PrepareCore(cerashop,abilityDatas,id=>equipment.TryGetValue(id,out var row)?row:
            throw new InvalidDataException("Cash avatar template is absent"),coupons,bonuses,id=>
                vouchers is not null&&vouchers.TryGetValue(id,out var source)?source:throw new InvalidDataException("Cash avatar voucher is absent"));
        return result;
    }

    private void PrepareCore(string cerashop,string abilityDatas,Func<uint,(string Definition,string Hash)> read,string coupons,string bonuses,
        Func<uint,(string Definition,string Hash)> readVoucher)
    {
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"discount list"));
        var couponRows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(coupons,"coupon"));
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || couponRows.Length%3!=0)
            throw new InvalidDataException("Cash avatar supplemental policy grammar is invalid");
        var unsupported=Enumerable.Range(0,restrictions.Length/5).Select(i=>restrictions[i*5+1])
            .Concat(Enumerable.Range(0,discounts.Length/2).Select(i=>discounts[i*2]))
            .Concat(Enumerable.Range(0,couponRows.Length/3).Select(i=>couponRows[i*3+2]))
            .Concat(CommerceResourceTexts.Numbers(bonuses)).ToHashSet();
        var pointItems=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"buy only cera point")).ToHashSet();
        var cases=ParseAbilityCases(abilityDatas);
        string avatarRows=CommerceResourceTexts.Block(cerashop,"avatar");
        var rows=Regex.Matches(avatarRows,@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        RequireConsumed(avatarRows,rows,"catalog");
        var products=ImmutableDictionary.CreateBuilder<uint,Product>();
        var templates=new Dictionary<(uint Id,byte Model),Product?>();var sources=new Dictionary<uint,(string Definition,string Hash)>();var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint commodity=uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
            if(commodity is 0 or uint.MaxValue || !seen.Add(commodity))throw new InvalidDataException("Cash avatar commodity is invalid or duplicated");
            // The SKU owns its creation model. Column4 is the display flag, not request AvatarFlag.
            if(row.Groups[3].Value is not ("1" or "2" or "3") || row.Groups[4].Value is not ("0" or "1")
                || row.Groups[5].Value!="0" || row.Groups[6].Value!="-1")continue;
            uint template=uint.Parse(row.Groups[2].Value,CultureInfo.InvariantCulture);
            byte model=byte.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture);
            if(unsupported.Contains(commodity) || pointItems.Contains(template))continue;
            if(!templates.TryGetValue((template,model),out var product))
            {
                try
                {
                    if(!sources.TryGetValue(template,out var source)){source=read(template);sources.Add(template,source);}
                    product=model==LocalCashAvatarRules.PermanentModel?ParseProduct(template,source.Definition,source.Hash,cases)
                        :ParseModelProduct(template,source.Definition,source.Hash,cases,model);
                }
                catch(InvalidDataException){product=null;}
                templates.Add((template,model),product);
            }
            if(product is not null)products.Add(commodity,product);
        }
        var vouchers=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(var (id,family) in LocalCashAvatarRules.VoucherSources.OrderBy(row=>row.Key))
        {
            try
            {
                var source=readVoucher(id);var script=new GiftResourceScript(source.Definition);
                string type=family==LocalCashAvatarRules.RareVoucher?"9":(family-2681587).ToString(CultureInfo.InvariantCulture);
                if(script.Section("stackable type")=="`[avatar gift]` 0"
                    && script.Section("avatar gift type")==type
                    && (id is 490707419 or LocalCashAvatarRules.TimedRareVoucher
                        ?script.Section("attach type")==""&&script.Section("trade limit")=="1 `[account]`"
                            &&script.Section("usable period")=="30"&&script.Section("stack limit")=="1"
                        :script.Section("attach type")== (id is 490708255 or 490708256?"`[trade]`":"`[account]`")
                            &&script.Section("usable period")==""&&script.Section("trade limit")==""
                            && (id==family || script.Section("expiration date")!="" || LocalFixedExpirationPolicy.DisableFixedExpirations)))
                    vouchers.Add(id,LocalPvfGiftItemTemplates.Parse(id,false,source.Definition,source.Hash));
            }
            catch(InvalidDataException) { }
        }
        if(_resources is not null)PrepareBoxes(cases);
        _vouchers=vouchers.ToImmutable();
        _products=products.ToImmutable();_prepared=true;
    }

    private static Product ParseProduct(uint id,string equipment,string hash,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
        =>ParseModelProduct(id,equipment,hash,cases,LocalCashAvatarRules.PermanentModel);

    private static Product ParseModelProduct(uint id,string equipment,string hash,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases,byte model)
    {
        // Native052CEECE..052CEF10 maps avatar-trade to attach1 plus a resource
        // trade-qualification flag. The original template ID/hash retain that
        // client-side flag; it does not require a sealed/bound instance core.
        if(CommerceResourceTexts.Section(equipment,"attach type").Trim() is not ("`[trade]`" or "`[avatar trade]`"))
            throw new InvalidDataException("Cash avatar attachment is unsupported");
        if(Regex.IsMatch(equipment,@"(?im)^\[(?:daily delete item|weekly delete item|monthly delete item)\][ \t]*\r?$"))
            throw new InvalidDataException("Cash avatar has an additional deletion calendar");
        string typeRows=CommerceResourceTexts.Block(equipment,"avatar type select");
        // Decoded price models can share a physical line. Each model has seven
        // integers followed by any socket labels before the next numeric model.
        var prices=Regex.Matches(typeRows,@"(?<!\S)([0-9]+)\s+([0-9]+)\s+([0-9]+)\s+([0-9]+)\s+([0-9]+)\s+([0-9]+)\s+([0-9]+)(?!\S)((?:\s+`\[[^\]\r\n]+\]`)*)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=0;
        foreach(Match row in prices)
        {
            if(!typeRows.AsSpan(consumed,row.Index-consumed).IsWhiteSpace())
                throw new InvalidDataException("Cash avatar price models grammar is invalid");
            consumed=row.Index+row.Length;
        }
        if(!typeRows.AsSpan(consumed).IsWhiteSpace())
            throw new InvalidDataException("Cash avatar price models grammar is invalid");
        if(model is not (1 or 2 or 3)||prices.Count<model)throw new InvalidDataException("Cash avatar creation model is absent");
        var selected=prices[model-1];uint lifetime=LocalCashAvatarRules.LifetimeSeconds(model);
        if(selected.Groups[1].Value!=(lifetime/86400).ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("Cash avatar creation period differs from its verified model");
        foreach(int field in new[]{2,3,5,6,7})
            if(selected.Groups[field].Value!="0")throw new InvalidDataException("Cash avatar currency or sockets are unsupported");
        if(selected.Groups[8].Length!=0)throw new InvalidDataException("Cash avatar currency or sockets are unsupported");
        if(!uint.TryParse(selected.Groups[4].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint cera) || cera is 0 or >int.MaxValue)
            throw new InvalidDataException("Cash avatar price is outside the wallet contract");
        var template=LocalPvfSpecialTemplates.Parse(id,equipment,hash) with {RelativeLifetimeSeconds=lifetime};
        if(template.Kind!=LocalSpecialItemKind.Avatar)throw new InvalidDataException("Cash avatar template is not an avatar");
        uint voucher=0;
        if(template.WornSlot<=8)
        {
            var script=new GiftResourceScript(equipment);
            var grades=script.Fields.Where(field=>field.Name=="grade").ToArray();
            if(grades is [{Value:"1"}])voucher=LocalCashAvatarRules.ProductVoucher(1,model);
            else if(grades is [{Value:"2"}])voucher=LocalCashAvatarRules.ProductVoucher(2,model);
            else if(model==LocalCashAvatarRules.PermanentModel && grades is [{Value:"3"}] && template.WornSlot<=7
                && script.Fields.Where(field=>field.Name=="rarity").ToArray() is [{Value:"2"}])
                voucher=LocalCashAvatarRules.RareVoucher;
        }
        return new(template,cera,ParseSelectedAbilities(equipment,cases),model,voucher);
    }

    internal static ImmutableDictionary<byte,ushort> ParseSelectedAbilities(string equipment,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases,bool allowDuplicateIds=false)
        =>ParseSelectedAbilities(equipment,new GiftResourceScript(equipment).Fields,cases,out _,allowDuplicateIds);

    internal static ImmutableDictionary<byte,ushort> ParseSelectedAbilities(string equipment,
        IReadOnlyList<GiftResourceScript.Field> fields,IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>> cases,
        out uint? sharedCase,bool allowDuplicateIds=false)
    {
        sharedCase=null;
        var inlineFields=fields.Where(f=>f.Name=="avatar select ability").ToArray();
        var caseFields=fields.Where(f=>f.Name=="ability case index").ToArray();
        ImmutableDictionary<byte,ushort> abilities;
        if(caseFields.Length>0)
        {
            // Native05342F65..05342F95 writes each occurrence to the same resource field.
            // Identical repetitions are unambiguous; conflicting definitions remain unsupported.
            foreach(var field in caseFields)
            {
                if(!uint.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                    || sharedCase is uint previous && previous!=value)
                    throw new InvalidDataException("Cash avatar shared ability case is invalid or conflicting");
                sharedCase=value;
            }
            if((!allowDuplicateIds && inlineFields.Length>0) || !cases.TryGetValue(sharedCase!.Value,out abilities!))
                throw new InvalidDataException("Cash avatar shared ability case is absent or ambiguous");
            if(allowDuplicateIds && inlineFields.Length>0)
            {
                int end=equipment.Replace("\r","").Length;
                var merged=abilities.ToBuilder();
                foreach(var field in inlineFields)
                {
                    foreach(var pair in ParseAbilities(field.Value,field.End==end,allowDuplicateIds:true))
                        merged.TryAdd(pair.Key,pair.Value);
                }
                abilities=merged.ToImmutable();
            }
        }
        else if(inlineFields.Length==0)
        {
            // Native C2S64 for weapon avatar619004 has ability0 and no selectable ability section.
            // No-option templates use the neutral core value; an empty/malformed declared table is still rejected.
            abilities=ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue);
        }
        else
        {
            // Native05342AC1 clears this map before reading every inline block.
            // Validate every declared table, then keep the last table rather than unioning IDs.
            abilities=ImmutableDictionary<byte,ushort>.Empty;
            int end=equipment.Replace("\r","").Length;
            foreach(var field in inlineFields)abilities=ParseAbilities(field.Value,field.End==end,allowDuplicateIds);
        }
        return abilities;
    }
    internal static ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>> ParseAbilityCases(string abilityDatas)
        =>ParseAbilityCases(abilityDatas,null);

    internal static ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>> ParseAbilityCases(string abilityDatas,
        Action<uint,string,ImmutableDictionary<byte,ushort>>? onCase)
    {
        var cases=ImmutableDictionary.CreateBuilder<uint,ImmutableDictionary<byte,ushort>>();
        foreach(Match block in Regex.Matches(abilityDatas,@"(?ims)^\[ability case\]\s*(.*?)^\[/ability case\]",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            var header=Regex.Match(block.Groups[1].Value,@"^\s*(\d+)\s+");
            if(!header.Success || !uint.TryParse(header.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id))
                throw new InvalidDataException("Cash avatar ability case header is invalid");
            string body=block.Groups[1].Value[header.Length..];
            var abilities=ParseAbilities(body);
            if(!cases.TryAdd(id,abilities))
                throw new InvalidDataException("Cash avatar ability case is duplicated");
            onCase?.Invoke(id,body,abilities);
        }
        return cases.ToImmutable();
    }

    private static ImmutableDictionary<byte,ushort> ParseAbilities(string text,bool allowTrailingDefaultNone=false,bool allowDuplicateIds=false)
    {
        try{return ParseCompleteAbilities(text,allowDuplicateIds);}
        catch(InvalidDataException) when(allowTrailingDefaultNone)
        {
            // Native05342B0A ignores an EOF string-read failure, then05342EFE inserts
            // the already-read ID with constructor05290910's type0 [none] record.
            // Only a physical EOF after a complete table and one bare ID has that contract.
            var tail=Regex.Match(text,@"\s+(\d+)\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!tail.Success || !byte.TryParse(tail.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte id) || id==255)
                throw;
            var complete=ParseCompleteAbilities(text[..tail.Index],allowDuplicateIds);
            if(complete.ContainsKey(id))throw new InvalidDataException("Cash avatar default-none ability ID is duplicated");
            return complete.Add(id,ushort.MaxValue);
        }
    }

    private static ImmutableDictionary<byte,ushort> ParseCompleteAbilities(string text,bool allowDuplicateIds=false)
    {
        var rows=Regex.Matches(text,@"\G\s*(\d+)\s+`(\[[^\]]+\])`\s+`([^`]+)`\s+(-?\d+(?:\.\d+)?)(?:\s+(\d+)(?=\s+\d+\s+`|\s*$))?",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        RequireConsumed(text,rows,"selectable abilities");
        var abilities=ImmutableDictionary.CreateBuilder<byte,ushort>();
        foreach(Match row in rows)
        {
            if(!byte.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte id) || id==255)
                throw new InvalidDataException("Cash avatar ability ID is outside the request field");
            string kind=row.Groups[2].Value,argument=row.Groups[3].Value;ushort jobs=ushort.MaxValue;
            if(kind=="[SKILL_LEVEL]")
            {
                if(!row.Groups[5].Success)throw new InvalidDataException("Cash avatar skill ability is incomplete");
                if(argument!="[common]")jobs=LocalPvfItemTemplates.Parse(1,false,
                    "[stackable type]\n`[material]` 0\n[usable job]\n`"+argument+"`\n",new string('0',64)).UsableJobs;
            }
            else if(row.Groups[5].Success || argument is not ("+" or "%" or "="))
                throw new InvalidDataException("Cash avatar ability operator is unsupported");
            if(!abilities.TryAdd(id,jobs)&&!allowDuplicateIds)throw new InvalidDataException("Cash avatar ability ID is duplicated");
        }
        if(abilities.Count==0)throw new InvalidDataException("Cash avatar selectable abilities are absent");
        return abilities.ToImmutable();
    }

    private static void RequireConsumed(string text,MatchCollection rows,string field)
    {
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(!string.IsNullOrWhiteSpace(text[consumed..]))throw new InvalidDataException("Cash avatar "+field+" grammar is invalid");
    }

    public LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel)
    {
        if(!_prepared)throw new InvalidOperationException("Cash avatar catalog must be prepared before requests");
        if(!_products.TryGetValue(commodity,out var product) || purchaseModel!=product.Model
            || avatarFlag>1
            || character.Level<product.Template.MinimumLevel || !LocalItemRules.PermitsJob(product.Template.UsableJobs,character.Job)
            || !product.Abilities.TryGetValue(abilityId,out ushort jobs) || !LocalItemRules.PermitsJob(jobs,character.Job))
            throw new InvalidDataException("Cash avatar commodity, purchase model, selected ability or buyer is unavailable");
        if(avatarFlag==0)return new(commodity,product.Template,avatarFlag,abilityId,purchaseModel,product.Cera);
        uint expected=product.Voucher;
        if(LocalCashAvatarRules.RareVoucherCommodity(commodity)?expected!=LocalCashAvatarRules.RareVoucher
            :expected is <2681588 or >2681593)
            throw new InvalidDataException("Cash avatar commodity has a different voucher grade");
        if(!_vouchers.TryGetValue(expected,out var voucher))
            throw new InvalidDataException("Cash avatar has no matching exchange voucher and product period");
        return new(commodity,product.Template,avatarFlag,abilityId,purchaseModel,0)
        {
            RequiredVoucher=voucher,
            AlternateVouchers=_vouchers.Values.Where(source=>source.TemplateId!=expected&&LocalCashAvatarRules.VoucherFamily(source.TemplateId)==expected).OrderBy(source=>source.TemplateId).ToImmutableArray()
        };
    }
}
