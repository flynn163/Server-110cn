using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<uint,LocalItemTemplate> _client110CashTemplates=[];
    private readonly Dictionary<uint,(uint Group,uint Original)> _client110CouponMappings=[];
    private readonly object _client110PackageGate=new();
    private ImmutableHashSet<uint> _client110UnavailablePackages=ImmutableHashSet<uint>.Empty;
    public ImmutableArray<LocalItemTemplate> Client110CashTemplates {get;private set;}=[];
    public bool HasCashPackage(uint template)=>_packages.ContainsKey(template)||(_resources.BudgetPolicy.IsClient110&&EnsureCashPackage(template) is not null);

    // 2023 年耕耘(劳动)/夏日/金秋(国庆)/奥特曼与 2023 新春原生点券大礼包（2024 客户端商城已下架，保留按原生 ID 预加载与开包支持）。
    private static readonly uint[] Client110Festival2023Packages=[
        // 2023 耕耘(劳动)：缘定永恒礼包 + 弓箭手版
        490713141u, 490713193u, 490713194u,
        // 2023 夏日：夏梦水上乐园礼包
        490713345u,
        // 2023 金秋(国庆)：魔幻星座礼包
        490713631u,
        // 2023 奥特曼联动礼包
        490713787u, 490713788u,
        // 2023 新春三觉·顿悟之境礼包（全职业 + 弓箭手/预约版）
        490712378u, 490712379u, 490712380u, 490712381u, 490712382u, 490712383u, 490712384u,
        490712385u, 490712386u, 490712387u, 490712388u, 490712389u, 490712390u, 490712391u,
        490712443u, 490712445u, 490712446u
    ];

    // 2023 年耕耘/夏日/金秋多买多送阶梯礼盒与首购/点唱机礼盒。
    private static readonly uint[] Client110Festival2023BonusBoxes=[
        // 2023 耕耘 1~6 套阶梯与第 7 套起尾奖（保留 490712743/490712746 预热以兼容旧背包已有道具）
        490712740u, 490712741u, 490712742u, 490712743u, 490712744u, 490712745u, 490712746u, 490712747u, 490712686u,
        // 2023 夏日首购 & 幸运/欢乐点唱机
        490713430u, 490713353u, 490713405u,
        // 2023 金秋 1~10 套阶梯、第 11 套起特别凭证 & 瑞兔送福礼盒
        490713657u, 490713658u, 490713659u, 490713660u, 490713661u,
        490713662u, 490713663u, 490713664u, 490713665u, 490713666u,
        490713644u,
        490713543u, 490713544u, 490713545u, 490713546u,
        490713782u, 490713783u, 490713784u, 490713785u,
        490713646u, 490713702u
    ];

    public LocalCashPackageOffer? EnsureCashPackage(uint templateId)
    {
        if(_packages.TryGetValue(templateId,out var existing))return existing;
        if(!_resources.BudgetPolicy.IsClient110||_client110UnavailablePackages.Contains(templateId))return null;
        lock(_client110PackageGate)
        {
            if(_packages.TryGetValue(templateId,out var cached))return cached;
            if(_client110UnavailablePackages.Contains(templateId))return null;
            var built=TryBuildClient110PackageOffer(templateId);
            if(built is null)
            {
                _client110UnavailablePackages=_client110UnavailablePackages.Add(templateId);
                return null;
            }
            _packages=_packages.SetItem(templateId,built);
            return built;
        }
    }

    private static readonly string[] Client110PackageSections=["package","community package"];
    private static readonly string[] Client110NineColumnSections=[
        "recoveryitem","item","item etc","avatar cube","creature","item mod or ext",
        "premium","item event","item event second category","item event third category",
        "material","community item"
    ];

    private void PrepareClient110CashCatalog(HashSet<uint> supported)
    {
        string? script=_resources.OptionalText("etc/(r)cerashop.etc");
        if(string.IsNullOrWhiteSpace(script))
        {
            Client110CashTemplates=_client110CashTemplates.Values.ToImmutableArray();
            return;
        }
        var packageTemplates=new HashSet<uint>();
        foreach(var offer in _cash.Values)
            if(IsCashPackageStackable(offer.TemplateId))packageTemplates.Add(offer.TemplateId);

        foreach(string section in Client110PackageSections)
        {
            string block=CommerceResourceTexts.Block(script,section);
            if(string.IsNullOrWhiteSpace(block))continue;
            var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
            foreach(Match row in rows)
            {
                if(!uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint sku)
                    ||!uint.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                    ||!uint.TryParse(row.Groups[5].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint price)
                    ||sku is 0 or uint.MaxValue||id is 0 or 1 or 2 or uint.MaxValue||price is 0 or >int.MaxValue
                    ||_cash.ContainsKey(sku))continue;
                if(TryBuildClient110StackableTemplate(id,allowCashPackage:true) is not {} template)continue;
                _cash.Add(sku,new(sku,id,1,price));
                _client110CashTemplates.TryAdd(id,template);
                supported.Add(id);
                if(template.CashPackage)packageTemplates.Add(id);
            }
        }

        foreach(string section in Client110NineColumnSections)
        {
            string block=CommerceResourceTexts.Block(script,section);
            if(string.IsNullOrWhiteSpace(block))continue;
            var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
            foreach(Match row in rows)
            {
                if(!uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint sku)
                    ||!uint.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                    ||!uint.TryParse(row.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint count)
                    ||!uint.TryParse(row.Groups[4].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint gold)
                    ||!uint.TryParse(row.Groups[6].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint price)
                    ||sku is 0 or uint.MaxValue||id is 0 or 1 or 2 or uint.MaxValue||id==LocalCharacterSlots.TemplateId||id==LocalSkillStyles.TemplateId
                    ||sku is >=106378u and <=106392u||id is >=10333160u and <=10333174u
                    ||LocalCashAvatarCapacityRules.Stages.Any(s=>s.Commodity==sku||s.TemplateId==id)
                    ||LocalCashCargoRules.Client110Stages.Any(s=>s.Commodity==sku||s.TemplateId==id)
                    ||count is 0 or >ushort.MaxValue
                    ||_cash.ContainsKey(sku))continue;
                bool ceraOffer=price is >0 and <=int.MaxValue && gold==0;
                bool goldOffer=price==0 && gold is >0 and <=int.MaxValue;
                if(!ceraOffer&&!goldOffer)continue;
                if(TryBuildClient110StackableTemplate(id,allowCashPackage:true) is not {} template)continue;
                _cash.Add(sku,goldOffer?new(sku,id,count,0){Gold=gold}:new(sku,id,count,price));
                _client110CashTemplates.TryAdd(id,template);
                supported.Add(id);
                if(template.CashPackage)packageTemplates.Add(id);
            }
        }

        foreach(uint festivalPkgId in Client110Festival2023Packages)
            packageTemplates.Add(festivalPkgId);

        var packages=_packages.ToBuilder();
        foreach(uint packageId in packageTemplates)
        {
            if(packages.ContainsKey(packageId))continue;
            if(TryBuildClient110PackageOffer(packageId) is not {} offer)continue;
            packages[packageId]=offer;
            _client110CashTemplates.TryAdd(packageId,offer.Template);
            supported.Add(packageId);
            foreach(var item in offer.Contents)
            {
                _client110CashTemplates.TryAdd(item.Template.TemplateId,item.Template);
                supported.Add(item.Template.TemplateId);
            }
        }
        _packages=packages.ToImmutable();
        foreach(uint bonusBoxId in Client110Festival2023BonusBoxes)
        {
            if(TryBuildClient110StackableTemplate(bonusBoxId,allowCashPackage:true) is not {} bonusTpl)continue;
            _client110CashTemplates.TryAdd(bonusBoxId,bonusTpl);
            supported.Add(bonusBoxId);
        }
        AttachClient110MultiBonuses(supported);
        AttachClient110Festival2023Bonuses();
        LoadClient110CouponMappings();
        Client110CashTemplates=_client110CashTemplates.Values.ToImmutableArray();
    }

    private void LoadClient110CouponMappings()
    {
        string? text=_resources.OptionalText("etc/chn_coupon.etc");
        if(string.IsNullOrWhiteSpace(text))return;
        string block=CommerceResourceTexts.Block(text,"coupon");
        if(string.IsNullOrWhiteSpace(block))return;
        foreach(Match m in Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)))
        {
            if(uint.TryParse(m.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint group)
                &&uint.TryParse(m.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint original)
                &&uint.TryParse(m.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint destination)
                &&group is >0 and <=int.MaxValue&&original is >0 and <=int.MaxValue&&destination is >0 and <=int.MaxValue&&destination!=original)
                _client110CouponMappings.TryAdd(destination,(group,original));
        }
    }

    private LocalCashOffer TryAttachClient110Coupon(LocalCashOffer offer,uint couponTemplate)
    {
        if(!_client110CouponMappings.TryGetValue(offer.Commodity,out var mapping))return offer;
        if(TryBuildClient110StackableTemplate(couponTemplate,allowCashPackage:false) is not {} tpl)return offer;
        if(tpl.Kind!=LocalItemKind.Stackable||tpl.FirstBagSlot!=65||tpl.LastBagSlot!=120)
            tpl=tpl with {FirstBagSlot=65,LastBagSlot=120};
        if(!tpl.PvfGiftItem)tpl=tpl with {PvfGiftItem=true};
        if(!LocalItemRules.ValidTemplate(tpl))return offer;
        return offer with {OriginalCommodity=mapping.Original,RequiredCouponTemplates=[tpl],AllowCouponBonusItems=!offer.BonusItems.IsDefaultOrEmpty};
    }

    private void AttachClient110Festival2023Bonuses()
    {
        var labor=new LocalFestivalPurchaseBonusDefinition(20235,[
            new(1,[new(490712740u,1)]),
            new(2,[new(490712741u,1)]),
            new(3,[new(490712742u,1)]),
            new(4,[new(490712744u,1)]),
            new(5,[new(490712745u,1)]),
            new(6,[new(490712747u,1)])
        ]){Tail=new(7,[new(490712686u,1)])};
        var summer=new LocalFestivalPurchaseBonusDefinition(20237,[new(1,[new(490713430u,1)])]);
        var autumnThresholds=Enumerable.Range(1,9).Select(n=>new LocalFestivalPurchaseBonusThreshold((uint)n,[new((uint)(490713656+n),1)])).ToList();
        autumnThresholds.Add(new(10,[new(490713666u,1)]));
        var autumn=new LocalFestivalPurchaseBonusDefinition(20239,[..autumnThresholds])
            {Tail=new(11,[new(490713644u,100)])};
        var bySource=new Dictionary<uint,LocalFestivalPurchaseBonusDefinition>
        {
            [490713141u]=labor,[490713193u]=labor,
            [490713345u]=summer,
            [490713631u]=autumn
        };
        foreach(var offer in _cash.Values.ToArray())
        {
            if(offer.FestivalBonus is not null||!bySource.TryGetValue(offer.TemplateId,out var bonus))continue;
            var updated=offer with {FestivalBonus=bonus};
            LocalFestivalPurchaseBonusRules.RequireOffer(updated);
            _cash[offer.Commodity]=updated;
        }
    }

    private void AttachClient110MultiBonuses(HashSet<uint> supported)
    {
        string? text=_resources.OptionalText("etc/chn_cerashop_multibonus.etc");
        if(string.IsNullOrWhiteSpace(text))return;
        string block=CommerceResourceTexts.Block(text,"one plus one bonus item info ipg");
        if(string.IsNullOrWhiteSpace(block))return;
        var rows=new Dictionary<uint,double[]>();
        foreach(Match entry in Regex.Matches(block,@"(?is)\[bonus item\](.*?)\[/bonus item\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)))
        {
            var nums=CommerceResourceTexts.Numbers(entry.Groups[1].Value);
            if(nums.Length==0)continue;
            double rawSku=nums[0];
            if(rawSku is <=0 or >=uint.MaxValue||rawSku!=Math.Truncate(rawSku))continue;
            uint sku=(uint)rawSku;
            if(!_cash.TryGetValue(sku,out var offer)||!offer.BonusItems.IsEmpty)continue;
            if(!rows.TryAdd(sku,nums))rows[sku]=[];
        }
        foreach(var (sku,nums) in rows)
        {
            // 联赠是整单价格的一部分。缺行、重复声明或任一赠品不可发放时，仅关闭该商品。
            if(nums.Length is <3 or >511||nums.Length%2==0){_cash.Remove(sku);continue;}
            var bonuses=new List<(LocalItemTemplate Template,uint Count)>();
            for(int i=1;i<nums.Length;i+=2)
            {
                double rawItem=nums[i],rawCount=nums[i+1];
                if(rawItem is <=0 or >=uint.MaxValue||rawItem!=Math.Truncate(rawItem)
                    ||rawCount is <=0 or >ushort.MaxValue||rawCount!=Math.Truncate(rawCount))break;
                if(TryBuildClient110StackableTemplate((uint)rawItem,allowCashPackage:true) is not {} template)break;
                bonuses.Add((template,(uint)rawCount));
            }
            if(bonuses.Count!=nums.Length/2){_cash.Remove(sku);continue;}
            foreach(var (template,_) in bonuses)
            {
                _client110CashTemplates.TryAdd(template.TemplateId,template);
                supported.Add(template.TemplateId);
            }
            _cash[sku]=_cash[sku] with {BonusItems=bonuses.Select(b=>new LocalCashBonus(b.Template.TemplateId,b.Count)).ToImmutableArray()};
        }
    }

    private bool IsCashPackageStackable(uint id)
    {
        if(_resources.TryResolve("stackable",id) is not {} path)return false;
        string text=_resources.Text(path);
        return CommerceResourceTexts.Section(text,"stackable type").Trim().StartsWith("`[usable cera package]`",StringComparison.OrdinalIgnoreCase);
    }

    private LocalCashPackageOffer? TryBuildClient110PackageOffer(uint packageId)
    {
        if(_resources.TryResolve("stackable",packageId) is not {} path)return null;
        string definition=_resources.Text(path);
        var packageTemplate=TryBuildClient110StackableTemplate(packageId,allowCashPackage:true);
        if(packageTemplate is null||!packageTemplate.CashPackage)return null;
        var contents=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(definition,"package data"));
        if(contents.Length is <2 or >510||contents.Length%2!=0)return null;
        var grants=ImmutableArray.CreateBuilder<LocalCashPackageContent>();
        for(int i=0;i<contents.Length;i+=2)
        {
            double rawId=contents[i],rawCount=contents[i+1];
            if(rawId is <=0 or >=uint.MaxValue||rawId!=Math.Truncate(rawId)
                ||rawCount is <=0 or >ushort.MaxValue||rawCount!=Math.Truncate(rawCount))return null;
            uint rewardId=(uint)rawId;
            if(TryBuildClient110StackableTemplate(rewardId,allowCashPackage:true,asPackageReward:true) is not {} rewardTemplate)return null;
            grants.Add(new(rewardTemplate,(uint)rawCount));
        }
        return grants.Count==0?null:new(packageTemplate,grants.ToImmutable());
    }

    private LocalItemTemplate? TryBuildClient110StackableTemplate(uint id,bool allowCashPackage,bool asPackageReward=false)
    {
        if(id is 0 or 1 or 2 or uint.MaxValue||id==LocalCharacterSlots.TemplateId||id==LocalSkillStyles.TemplateId)return null;
        if(_resources.TryResolve("stackable",id) is not {} path)return null;
        string text=_resources.Text(path);
        string hash=_resources.Hash(path);
        string stackableType=CommerceResourceTexts.Section(text,"stackable type").Trim();
        if(string.IsNullOrWhiteSpace(stackableType))return null;
        // Skip account-level services/contracts that do not belong in ordinary bag slots,
        // except registered contract items (LocalContractRegistry) which auto-activate on grant.
        if(stackableType.Contains("contract",StringComparison.OrdinalIgnoreCase))
        {
            if(!LocalContractRegistry.TryGet(id,out _))
                LocalPvfContractResources.Register(_resources,id,new GiftResourceScript(text));
            if(!LocalContractRegistry.TryGet(id,out _))
                return null;
        }
        else if(stackableType.Contains("avatar",StringComparison.OrdinalIgnoreCase)&&!stackableType.Contains("cube",StringComparison.OrdinalIgnoreCase)&&!stackableType.Contains("emblem",StringComparison.OrdinalIgnoreCase)
            ||stackableType.Contains("creature",StringComparison.OrdinalIgnoreCase)&&!stackableType.Contains("feed",StringComparison.OrdinalIgnoreCase)&&!stackableType.Contains("booster",StringComparison.OrdinalIgnoreCase))
            return null;

        bool isCashPackage=stackableType.StartsWith("`[usable cera package]`",StringComparison.OrdinalIgnoreCase);
        if(isCashPackage)
        {
            if(!allowCashPackage)return null;
            LocalItemTemplate pkg;
            try
            {
                pkg=LocalPvfCashPackageTemplates.Parse(id,text,hash);
            }
            catch(InvalidDataException)
            {
                long? pkgExpiry=ParseClient110Expiration(id,text);
                byte pkgLevel=ParseClient110MinimumLevel(text);
                uint pkgLimit=ParseClient110StackLimit(text,uint.MaxValue);
                pkg=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,pkgLimit,0,pkgLevel,ushort.MaxValue,hash)
                    {CashPackage=true,ResourceExpiration=pkgExpiry};
            }
            if(asPackageReward)pkg=pkg with {CashPackageReward=true};
            if(text.Contains("[archer]",StringComparison.OrdinalIgnoreCase))pkg=pkg with {ArcherPermitted=true};
            return LocalItemRules.ValidTemplate(pkg)?pkg:null;
        }

        try
        {
            var parsed=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            if(parsed.Kind==LocalItemKind.Stackable&&!parsed.CashPackage)
            {
                if(asPackageReward)parsed=parsed with {CashPackageReward=true};
                if(text.Contains("[archer]",StringComparison.OrdinalIgnoreCase))parsed=parsed with {ArcherPermitted=true};
                if(LocalItemRules.ValidTemplate(parsed))return parsed;
            }
        }
        catch(InvalidDataException)
        {
            // Fall back to bounded 110CN stackable acquisition template below.
        }

        bool isAccountCommon=Regex.IsMatch(text,@"(?im)^\s*\[stack in account common item inventory\]",RegexOptions.CultureInvariant);
        bool hasActionType=Regex.IsMatch(text,@"(?im)^\s*\[action type\]",RegexOptions.CultureInvariant);
        // 110CN 客户端所有 `[etc]` 道具均归入消耗品栏 (65..120)，仅 `[material]` 归入材料栏 (121..176)。
        bool isMaterial=stackableType.StartsWith("`[material]`",StringComparison.OrdinalIgnoreCase);
        ushort firstSlot=isMaterial?(ushort)121:(ushort)65;
        ushort lastSlot=isMaterial?(ushort)176:(ushort)120;
        long? expiry=ParseClient110Expiration(id,text);
        byte level=ParseClient110MinimumLevel(text);
        uint stackLimit=ParseClient110StackLimit(text);
        var template=new LocalItemTemplate(id,LocalItemKind.Stackable,firstSlot,lastSlot,ushort.MaxValue,stackLimit,0,level,ushort.MaxValue,hash)
        {
            PvfGiftItem=!asPackageReward||hasActionType,
            CashPackageReward=asPackageReward,
            AccountCommonInventory=isAccountCommon,
            ResourceExpiration=expiry
        };
        return LocalItemRules.ValidTemplate(template)?template:null;
    }

    private static long? ParseClient110Expiration(uint id,string text)
    {
        string raw=CommerceResourceTexts.Section(text,"expiration date").Trim().Trim('`');
        bool hasMonthly=Regex.IsMatch(text,@"(?im)^\s*\[fatiguetime monthly delete\]",RegexOptions.CultureInvariant);
        if(raw.Length!=0||hasMonthly)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        if(LocalFixedExpirationPolicy.DisableFixedExpirations||raw.Length==0)return null;
        if(!DateTime.TryParseExact(raw,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return null;
        long unix=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        return unix is >0 and <=int.MaxValue?unix:null;
    }

    private static byte ParseClient110MinimumLevel(string text)
    {
        try
        {
            double value=CommerceResourceTexts.Number(text,"minimum level",1);
            return value is >=1 and <=255&&value==Math.Truncate(value)?(byte)value:(byte)1;
        }
        catch(InvalidDataException){return 1;}
    }

    private static uint ParseClient110StackLimit(string text,uint defaultLimit=1000u)
    {
        try
        {
            double value=CommerceResourceTexts.Number(text,"stack limit",defaultLimit);
            return value is >=1 and <=uint.MaxValue&&value==Math.Truncate(value)?(uint)value:defaultLimit;
        }
        catch(InvalidDataException){return defaultLimit;}
    }
}
