using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Acquisition of intact ordinary gift items; resource use effects are not executed here.</summary>
public static class LocalPvfGiftItemTemplates
{
    private const string LotterySourceType="`[upgradable legacy]` 1";

    public static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens=null,
        bool battlePassSource=false,bool monsterTemplateSource=false,bool shopProductSource=false)
        =>Parse(id,equipment,definition,hash,tokens,battlePassSource,monsterTemplateSource,shopProductSource,lotteryUseSource:false,giftBoxSource:false);

    internal static LocalItemTemplate ParseClient110Background(uint id,string definition,string hash)
        =>Parse(id,false,definition,hash,null,false,false,true,lotteryUseSource:false,giftBoxSource:false,isClient110:true);

    internal static LocalItemTemplate ParseGiftBoxAcquisition(uint id,bool equipment,string definition,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens=null,bool isClient110=false)
    {
        try
        {
            return Parse(id,equipment,definition,hash,tokens,false,false,false,lotteryUseSource:false,giftBoxSource:true,isClient110:isClient110);
        }
        catch(InvalidDataException) when(isClient110 && (equipment || id is not (0 or 1 or 2)))
        {
            if(LocalPvfItemTemplates.ParseGm(id,equipment,definition,hash,tokens) is {} fallback)
                return fallback;
            throw;
        }
    }

    internal static LocalItemTemplate ParseLotteryUseSource(uint id,string definition,string hash,bool isClient110=false)
        =>Parse(id,false,definition,hash,null,false,false,false,lotteryUseSource:true,giftBoxSource:false,isClient110:isClient110);

    private static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens,
        bool battlePassSource,bool monsterTemplateSource,bool shopProductSource,bool lotteryUseSource,bool giftBoxSource,bool isClient110=false)
    {
        if(!equipment && id is 0 or 1 or 2)
            throw new InvalidDataException("Gift virtual balance requires its wallet owner, not an ordinary inventory instance");
        if(LocalMedalInventory.GuardianGemId(id))
            return LocalPvfItemTemplates.Parse(id,equipment,definition,hash,tokens);
        // A known card's exact classification/first-trade contract must not be
        // weakened by the generic intact-gift fallback after a parse refusal.
        if(!equipment&&(LocalPvfItemTemplates.IsOculusMonsterCard(id)||LocalPvfItemTemplates.IsRubyMonsterCard(id)))
        {
            if(lotteryUseSource)throw new InvalidDataException("Lottery source cannot replace a monster card");
            return LocalPvfItemTemplates.Parse(id,false,definition,hash,tokens);
        }
        var script=new GiftResourceScript(definition);
        bool raidEffectCoin=id==LocalRaidEffectCoinExecutor.Item&&!equipment;
        if(raidEffectCoin&&!(script.Section("stackable type")=="`[random reward item]` 0"
            &&script.Section("unlimited waste")=="1"&&script.Section("shared effect")=="1"
            &&script.Section("stack limit")=="1"&&script.Section("action usable place")=="`[village]`"
            &&script.Section("cool time")=="300000"&&script.Section("attach type")=="`[trade]`"
            &&script.Section("minimum level")=="1"&&script.Section("usable job")=="`[all]`"
            &&Regex.IsMatch(script.Section("chn random image percent"),
                @"^0 30000 0 `[^`]+` `` 1 30000 0 `[^`]+` `` 2 30000 0 `[^`]+` ``$",
                RegexOptions.CultureInvariant)))
            throw new InvalidDataException("Unsupported Siroco coin effect or use requirements");
        if(lotteryUseSource&&script.Section("stackable type")!=LotterySourceType)
            throw new InvalidDataException("Lottery use requires the exact source subtype");
        bool experienceBook=!equipment&&(LocalExperienceBookResources.RequireMetadata(id,script)
            ||isClient110&&LocalExperienceBookResources.RequireSkillBookMetadata(id,script));
        bool questRuneSource=!equipment&&LocalQuestRewardItems.RuneBoxSource(id,script);
        bool runeGiftSource=!equipment&&LocalRuneGiftCatalog.RequireSourceMetadata(script,id);
        bool monsterSource=!equipment&&monsterTemplateSource&&LocalPvfMonsterSourceAcquisition.Matches(script);
        bool avatarSource=!equipment&&LocalPvfAvatarSourceAcquisition.RequireMetadata(script);
        bool actionSource=!equipment&&LocalPvfActionSourceAcquisition.RequireMetadata(script,id,isClient110);
        bool plainUnlimited=!equipment&&LocalPvfAvatarSourceAcquisition.PlainUnlimited(script);
        bool questTicket=!equipment&&LocalQuestTicketResources.IsTicket(definition);
        bool levelTicket=!equipment&&LocalLevelTicketResources.CanAcquire(script,isClient110);
        bool passReward=!equipment&&battlePassSource&&LocalPvfBattlePassRewardAcquisition.Matches(script);
        bool reinforcementTicket=!equipment&&script.Section("stackable type")=="`[etc]` 1"
            &&script.Fields.Any(f=>f.Name is "equipment reinforcement ticket" or "equipment amplify reinforcement ticket" or "equipment separate reinforcement ticket");
        if(reinforcementTicket&&!monsterSource)
        {
            var tickets=script.Fields.Where(f=>f.Name is "equipment reinforcement ticket" or "equipment amplify reinforcement ticket" or "equipment separate reinforcement ticket").ToArray();
            // Resource-defined probability tickets acquire the same intact ordinary
            // ticket as the 100-percent family. Its use probability is resource data,
            // not a grant-time roll or an equipment attribute.
            bool supported=tickets.Length==1&&(tickets[0].Name=="equipment separate reinforcement ticket"
                ?Regex.IsMatch(tickets[0].Value,@"^[1-8]\s+(?:[1-9]\d?|100)\s+`fixed`\s+-1$",RegexOptions.CultureInvariant)
                :Regex.IsMatch(tickets[0].Value,@"^(?:[1-9]|[12]\d|3[01])\s+(?:[1-9]\d?|100)\s+`fixed`\s+-1$",RegexOptions.CultureInvariant)
                    ||tickets[0].Name=="equipment amplify reinforcement ticket"&&Regex.IsMatch(tickets[0].Value,@"^9\s+100\s+`fixed`\s+-1$",RegexOptions.CultureInvariant));
            // The 2021 gift sources include forge8 and amplification9 tickets.
            // Preserve them intact; acquiring a ticket never upgrades equipment.
            if(!supported
                ||script.Section("stack limit") is {Length:>0} stackLimit
                    &&(!uint.TryParse(stackLimit,NumberStyles.None,CultureInfo.InvariantCulture,out uint maximum)||maximum==0)
                ||script.Fields.Any(f=>f.Name=="action type"))
                throw new InvalidDataException("Reinforcement ticket acquisition metadata is outside the verified intact source family");
        }
        if(questTicket)LocalQuestTicketResources.Parse(id,definition,hash,isClient110);
        bool calendar=script.Fields.Any(f=>Regex.IsMatch(f.Name,@"(?i)daily delete|weekly delete|monthly delete"));
        string attach=script.Section("attach type");bool sealedItem=attach=="`[sealing]`" || equipment && attach=="`[sealing trade]`";
        // Reuse every existing acquisition contract verbatim, including shared materials.
        // New gift metadata must not reinterpret already persisted ordinary templates.
        try
        {
            var existing=LocalPvfItemTemplates.Parse(id,equipment,definition,hash,tokens);
            if(!calendar&&!script.Fields.Any(f=>f.Name=="stack in account common item inventory"))
            {
                if(!equipment&&LocalPvfPotionCatalog.IsOculusStat(id))
                    throw new InvalidDataException("Native Oculus stat potion requires its complete calendar contract");
                if(sealedItem)existing=existing with {PvfGiftItem=true,InitialSealed=true};
                if(!LocalItemRules.ValidTemplate(existing))throw new InvalidDataException("Gift sealed item requires a complete equipment template");
                return existing;
            }
        }
        catch(InvalidDataException) when(equipment || tokens is null && !LocalPvfItemTemplates.HasQualificationField(definition)){/* Only previously unsupported intact gift items enter the fallback. */}
        bool emblem=script.Section("stackable type")=="`[avatar emblem]` 0";
        // Matched N9 resource parsing consumes each token and ORs its socket mask
        // at052EBF20..052EBF50; multi-color emblems declare several targets.
        // These are resource permissions, not per-instance acquisition detail.
        var emblemTargets=script.Fields.Where(field=>field.Name=="avatar emblem target type").ToArray();
        if(emblem && (emblemTargets.Length==0||emblemTargets.Any(field=>!Regex.IsMatch(field.Value,
            @"^`\[[ABCDSM] socket\]`(?:\s+`\[[ABCDSM] socket\]`)*$",RegexOptions.CultureInvariant))))
            throw new InvalidDataException("Gift emblem socket target is unsupported");
        string tradeLimit=script.Section("trade limit");
        string stackableType=script.Section("stackable type");bool feed=stackableType=="`[feed]` 1";
        // This Operation Hope book refers to conversion table 23. Trading the intact
        // book needs only its ordinary consumable stack, including when it pays for a return pot.
        bool hopeConversionBook=!equipment&&id==10308623&&stackableType=="`[etc]` 1"
            &&script.Section("emancipate ticket")=="23"&&script.Section("need material")=="10308622 8"
            &&script.Section("attach type")=="`[trade]`"
            &&script.Fields.All(f=>f.Name is "name" or "explain" or "grade" or "rarity" or "usable job" or "/usable job"
                or "attach type" or "minimum level" or "icon" or "stackable type" or "move wav" or "emancipate ticket"
                or "need material" or "/need material");
        // Erika takes the intact recipe in exchange. Its socket flag only governs crafting the output equipment.
        bool lukeRecipe=!equipment&&id is >=10304471 and <=10304473&&stackableType=="`[recipe]` 1"
            &&script.Section("maintain ability")=="`normal`"&&script.Fields.Count(field=>field.Name=="maintain socket stat")==1
            &&script.Section("maintain socket stat")==""&&script.Section("need material")=="10159142 950"
            &&(id,script.Section("input item"),script.Section("output item")) is
                (10304471,"100344513 1 10159623 40 10158964 5 3262 100","100344527 1") or
                (10304472,"100352817 1 10159623 40 10158964 5 3262 100","100352839 1") or
                (10304473,"100390005 1 10159623 40 10158964 5 3262 100","100390011 1");
        bool shopStatPotion=!equipment&&shopProductSource&&stackableType=="`[waste]` 4"&&ShopStatPotionSource(id,script);
        bool upgradeBuff=!equipment&&stackableType is "`[item upgrad buff usual upgrade]` 1000" or "`[item upgrad buff amplify upgrade]` 1000";
        if(upgradeBuff)RequireUpgradeBuffSource(script,stackableType);
        bool monsterCard=!equipment&&stackableType=="`[material expert job]` 1"
            &&script.Section("item category")=="`monster card`";
        if(monsterCard)RequireFreshMonsterCard(script);
        bool monsterTarotCard=!equipment&&id is >=10159697 and <=10159718&&MonsterTarotCardSource(script);
        // These intact ordinary reward sources occur in the Battle Pass reward table.
        // Ordinary NPC shop products acquire the intact source into the main inventory;
        // random loot stays a later use effect owned by its own consumer.
        // Gift rewards acquire the same intact source; its complete pool and opening remain owned by C27.
        bool lotterySource=!equipment&&(lotteryUseSource||giftBoxSource||battlePassSource||monsterSource||shopProductSource)&&stackableType==LotterySourceType;
        // Their use effects remain outside this acquisition path.
        // Matched action29/275 sources use039E9EC0 -> ordinary03B038E0 independently of Battle Pass; use has its own owner.
        bool keyedRandomBox=!equipment&&stackableType=="`[random upgradable legacy]` 1"&&script.Section("action type")=="`[randombox]` 1";
        string luckyAction=script.Section("action type");
        bool ancientLuckyBox=!equipment
            &&(stackableType=="`[lucky box]` 1"&&luckyAction=="`[ancient hero lucky box]`"
                ||(stackableType is "`[new lucky box]` 1" or "`[new lucky box gold]` 1")&&luckyAction=="`[danjin jar lucky box]`");
        var couponMatch=Regex.Match(stackableType,@"^`\[coupon\]`\s+([1-9]\d*)\s+0$");
        bool couponSource=couponMatch.Success&&int.TryParse(couponMatch.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _);
        // Native kind9 uses the ordinary stackable constructor (039E8050 ->03B038E0).
        // Its creature level is a use qualification, not a Pet/detail acquisition field.
        bool creatureConsumable=!equipment&&stackableType=="`[creature]` 1";
        if(creatureConsumable && script.Fields.Any(f=>f.Name=="creature minimum level")
            && !int.TryParse(script.Section("creature minimum level"),NumberStyles.None,CultureInfo.InvariantCulture,out _))
            throw new InvalidDataException("Gift creature use qualification is malformed");
        bool accountAfterFirstTrade=tradeLimit.Length!=0;
        if(accountAfterFirstTrade && (!Regex.IsMatch(tradeLimit,@"^1\s+`\[account\]`$")
            || attach is not ("" or "`[free]`")))
            throw new InvalidDataException("Gift acquisition trade limit requires an unsupported instance policy");
        string tradeMaximum=script.Section("trade limit max");
        // For account-bound boosters the empty marker does not initialize a trade-count byte.
        // The native reward constructor assigns StackTradeCount only to attach type [trade limit].
        bool accountBox=giftBoxSource&&!equipment&&attach=="`[account]`"&&stackableType=="`[booster]` 0"
            &&script.Fields.Count(f=>f.Name=="set trade limit")==1&&script.Section("set trade limit").Length==0;
        if(script.Fields.Any(f=>f.Name=="trade limit max") && (!uint.TryParse(tradeMaximum,NumberStyles.None,CultureInfo.InvariantCulture,out uint maximumTrades)
            || maximumTrades>15))
            throw new InvalidDataException("Gift trade-count maximum is outside its verified fresh-instance range");
        foreach(var field in script.Fields.Where(f=>!f.Name.StartsWith('/')))
            if(Regex.IsMatch(field.Name,@"(?i)trade limit|spend trade|expiry|expiration|daily delete|weekly delete|monthly delete|create date|packagable|avatar|creature|artifact|socket|seal count")
                && field.Name!="expiration date" && field.Name is not ("avatar" or "creature" or "special avatar"
                    or "avatar package preview info" or "avatar booster preview" or "trade limit max" or "daily delete item" or "weekly delete item" or "fatiguetime monthly delete")
                && !(emblem && field.Name=="avatar emblem target type")
                && !((monsterSource||actionSource||lukeRecipe)&&field.Name=="maintain socket stat")
                && !(avatarSource && field.Name is "avatar gift type" or "avatar select ability change" or "use only with period avatar")
                && !(actionSource&&field.Name=="action expiration info")
                && !(accountBox&&field.Name=="set trade limit")
                && !(isClient110&&(giftBoxSource||lotteryUseSource)&&field.Name is "set trade limit" or "book of change package avatar preview" or "dont draw trade limit icon mark")
                && !((feed||creatureConsumable) && field.Name=="creature minimum level")
                && !(field.Name=="trade limit" && accountAfterFirstTrade))
                throw new InvalidDataException("Gift acquisition requires unsupported instance metadata: "+field.Name);
        if(attach is not ("" or "`[free]`" or "`[account]`" or "`[trade]`" or "`[trade delete]`" or "`[sealing]`")
            && !(equipment && attach=="`[sealing trade]`")
            && !(equipment && attach=="`[avatar trade]`")
            && !(!equipment && attach is "`[trade limit]`" or "`[trade limit account]`"))
            throw new InvalidDataException("Gift acquisition requires unsupported attachment or sealing state: "+attach);
        long? expiration=Expiration(script.Section("expiration date"));
        uint lifetime=RelativeLifetime(script.Section("usable period"));
        if(lifetime==0 && script.Fields.Any(f=>f.Name=="usable period" && f.Value.Length==0))
            throw new InvalidDataException("Gift relative lifetime is empty");
        bool daily=false;byte? weekly=null;
        bool monthly=script.Fields.Any(f=>f.Name=="fatiguetime monthly delete");
        if(monthly&&(equipment||script.Fields.Count(f=>f.Name=="fatiguetime monthly delete")!=1||script.Section("fatiguetime monthly delete").Length!=0))
            throw new InvalidDataException("Monthly deletion requires the exact empty stackable marker");
        if(script.Fields.Any(f=>f.Name=="daily delete item"))
        {
            if(script.Section("daily delete item")!="1")throw new InvalidDataException("Gift daily deletion mode is unsupported");
            daily=true;
        }
        if(script.Fields.Any(f=>f.Name=="weekly delete item"))
            weekly=LocalPvfDeletionCalendar.Weekly(script.Section("weekly delete item"));
        if(daily && weekly is not null)throw new InvalidDataException("Gift combines daily and weekly deletion calendars");
        if(monthly&&(daily||weekly is not null))throw new InvalidDataException("Gift combines incompatible monthly deletion calendars");
        LocalItemTemplate result;
        if(equipment)
        {
            string plain=definition.Replace("\r","");
            foreach(var field in script.Fields.Where(f=>f.Name is "usable period" or "expiration date").OrderByDescending(f=>f.Start))
                plain=plain.Remove(field.Start,field.End-field.Start);
            result=LocalPvfItemTemplates.Parse(id,true,plain,hash,tokens);
        }
        else
        {
            // Native kind45 carries its coupon group in the resource, but acquires
            // through ordinary03B038E0. The selection is a C64 row, not item detail.
            string type=couponSource?"`[coupon]` 0":upgradeBuff||monsterTarotCard?"`[waste]` 0":stackableType;
            // AF044 kind1/subtype2 takes 039E85AF..85C8 ->03B038E0; it is an intact ordinary material.
            bool ordinaryMaterial=stackableType=="`[material]` 2"
                ||stackableType=="`[material]` 4"&&!LocalSharedMaterialRules.TrySlot(id,out _);
            // AF044 resource kinds24/54/32 ->039E8575 ->03B038E0; kind1,
            // subtype4 ->039E85AF ->03B038E0. These acquire intact ordinary
            // items, retaining their later use data in the unchanged resource.
            // Kind68(compass) is deliberately excluded: its container getter returns48.
            bool intactOrdinary=stackableType is "`[disguise]` 0" or "`[gold kaleido]` 0" or "`[upgrade limit cube]` 0"
                // N9 stores remodel-lottery kind70 at052F38AB. Its factory
                //039E815D..8188 ->04093680 ->03B038E0 adds no instance detail.
                // Acquire the intact jar; equipment and remodel draws belong to use.
                ||giftBoxSource&&stackableType=="`[remodel lottery]` 0"
                ||stackableType=="`[material]` 4"&&ordinaryMaterial;
            if(intactOrdinary&&!monsterTemplateSource&&(script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"))
                throw new InvalidDataException("Intact gift source is outside its verified ordinary acquisition qualifications");
            var match=Regex.Match(type,monsterTemplateSource?@"^`\[([^\]]+)\]`\s+(0|1|2|3|4|5|6|8|10)$":@"^`\[([^\]]+)\]`\s+(0|1|2|3|4|6)$");
            if(!match.Success)throw new InvalidDataException("Gift acquisition stackable subtype is unsupported");
            bool throwable=match.Groups[1].Value=="throw"&&match.Groups[2].Value is "1" or "2" or "3";
            bool recovery=match.Groups[1].Value=="waste"&&match.Groups[2].Value is "1" or "4"
                &&LocalPvfItemTemplates.BasicRecoveryPotion(definition);
            // Old .mob item declarations still reference ordinary material,
            // profession-material and consumable source classes. Acquire their
            // intact standard core only; do not claim their use effects work.
            // Material8 includes ordinary seal/cube resources. N9 stores the
            // material class separately from that parameter and constructs it
            // through035B53A0 -> ordinary03B038E0. Epic-piece identity belongs
            // to epicpieceinfo.etc, not the material subtype number.
            bool monsterOrdinary=monsterTemplateSource&&(match.Groups[1].Value switch
            {
                "material"=>match.Groups[2].Value is "2" or "3" or "4" or "8" or "10",
                "material expert job"=>match.Groups[2].Value=="1",
                "waste"=>match.Groups[2].Value is "1" or "3" or "4" or "5",
                _=>false
            });
            if(match.Groups[2].Value!="0" && !(match.Groups[2].Value=="1" && match.Groups[1].Value is "booster" or "material" or "feed" or "recipe")
                && !experienceBook&&!ordinaryMaterial&&!creatureConsumable&&!lotterySource&&!keyedRandomBox&&!ancientLuckyBox&&!reinforcementTicket&&!monsterCard&&!monsterSource&&!hopeConversionBook
                && !(match.Groups[2].Value=="1"&&match.Groups[1].Value=="waste"&&LocalPvfPotionCatalog.IsOculusStat(id))
                && !((questTicket||levelTicket)&&match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc")
                && !(actionSource&&match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc")
                && !(passReward&&match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc")
                && !(match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc"&&script.Section("action type").Contains("mistgear ticket",StringComparison.OrdinalIgnoreCase))
                && !(match.Groups[2].Value=="6" && match.Groups[1].Value=="booster selection")&&!recovery&&!throwable&&!monsterOrdinary&&!shopStatPotion)
                throw new InvalidDataException("Gift acquisition stackable subtype requires an unsupported item owner");
            string storageType=match.Groups[1].Value switch
            {
                "material"=>"material","quest"=>"quest","material expert job"=>"material expert job","avatar emblem" when emblem=>"waste","feed" when feed=>"waste",
                // AF044 recipe/throw sources share039E85EF ->04097CD0;
                // the parser stores the recipe class independently of its0/1 parameter,
                // which only calls ordinary03B038E0 and replaces the vtable.
                // Acquire the intact source in65..120; do not run its use effect.
                "recipe" when match.Groups[2].Value=="1"||(monsterTemplateSource||shopProductSource)&&match.Groups[2].Value=="0"=>"waste",
                // C1B772 parser kinds38/42: kind38 directly constructs03B038E0;
                // kind42 constructs040A6D50 ->03B038E0 and replaces only its vtable.
                // 030D8D90 keeps both in ordinary list0. Acquire their intact core;
                // extraction/teleport execution remains with its separate command owner.
                "unlimited town and dungeon" or "teleport potion" when match.Groups[2].Value=="0"=>"waste",
                "throw" when throwable=>"waste",
                "creature" when creatureConsumable=>"waste",
                "upgradable legacy" when lotterySource=>"waste",
                "random upgradable legacy" when keyedRandomBox=>"waste",
                "lucky box" or "new lucky box" or "new lucky box gold" when ancientLuckyBox=>"waste",
                "coupon" when couponSource=>"waste",
                "disguise" or "gold kaleido" or "upgrade limit cube" when intactOrdinary=>"waste",
                "remodel lottery" when intactOrdinary=>"waste",
                "random reward item" when raidEffectCoin=>"waste",
                // Native kind12 shares the ordinary source core; rendering is a later use operation.
                "only effect" when monsterSource=>"waste",
                // AF044 legacy kind7 and etc kind11 use ordinary03B038E0 storage.
                "legacy" when passReward||questRuneSource||runeGiftSource=>"waste",
                // Native kinds33/18 use the same ordinary constructor with no selected use target.
                "avatar gift" when avatarSource=>"waste","unlimited waste" when plainUnlimited=>"waste",
                "waste" or "etc" or "expert town potion" or "booster selection" or "booster"
                    // 契约道具(成长/晶)的 stackable type 是 [contract] 0，原生按普通主背包堆叠物取得；
                    // 开包后由 ActivateContracts 折算成账号特权并移出背包，不做任何使用效果。
                    or "contract"
                    or "usable cera package" or "cera package" or "cera booster" or "booster random"
                    // Native kinds37/46 use039E8050's ordinary03B038E0 constructor.
                    // Their use effects do not allocate special detail when acquiring the source.
                    or "enchant waste" or "auto enchant" or "dye" or "town and dungeon" or "equipment effect"=>"waste",
                _=>throw new InvalidDataException("Gift acquisition requires an unsupported special item owner")
            };
            // A minimal storage definition reuses the established number/job/container validation.
            // The original resource hash remains the identity; no resource bytes are altered.
            string minimum=Default(script.Section("minimum level"),"1");
            if(questTicket&&minimum=="0"
                ||id==10304122&&minimum=="0"&&stackableType=="`[waste]` 0"&&script.Section("action type")=="`[quest_growth_drug]`"
                ||minimum=="-1"&&id==10316681&&stackableType=="`[etc]` 0"
                    &&script.Section("increase status type")=="`[honorExpUp]` 10000000")minimum="1";
            else if(minimum=="-1"&&LocalExperienceBookResources.TryReadMasteryCapsule(script,out _))
                minimum=monthly?"110":"1";
            string usableJobs=LocalEvildomWarGiftCompatibility.Jobs(id,script);
            // These shipped booster families put their attachment in [usable job].
            // Preserve the 110 island chests, contracts and guide-stone variants as
            // well as the Ruby containers. Never change the resource hash or rewards.
            if(usableJobs=="`[account]`"&&attach=="`[account]`"&&stackableType=="`[booster]` 0"&&script.Section("minimum level")=="1"
                &&(LocalRubyTreasure.BoxIds.Contains(id)||id is 10319993 or 10319994 or 10319995 or 10319997
                    or >=10312935 and <=10312950 or >=10318809 and <=10318822 or 10323709
                    or >=490017525 and <=490017528 or 490710434))
                usableJobs="`[all]`";
            if((stackableType is "`[booster]` 0" or "`[legacy]` 0")
                &&usableJobs.Contains("`[account]`",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Gift usable-job account label requires verified resource identity and metadata");
            string plain="[minimum level]\n"+minimum
                +"\n[usable job]\n"+usableJobs+"\n[/usable job]\n[stackable type]\n`["
                +storageType+"]` 0\n[stack limit]\n"+Default(script.Section("stack limit"),uint.MaxValue.ToString(CultureInfo.InvariantCulture))+"\n";
            result=LocalPvfItemTemplates.Parse(id,false,plain,hash);
        }
        if(emblem)result=result with {FirstBagSlot=289,LastBagSlot=360};
        if(feed||creatureConsumable)result=result with {PetConsumable=true,FirstBagSlot=216,LastBagSlot=271};
        if(script.Fields.Any(f=>f.Name=="stack in account common item inventory"))
        {
            if(equipment||script.Section("stackable type")!="`[material]` 0"||script.Section("attach type")!="`[account]`"
                ||script.Fields.Count(f=>f.Name=="stack in account common item inventory")!=1||script.Section("stack in account common item inventory").Length!=0)
                throw new InvalidDataException("Account common reward requires its complete native material marker");
            result=result with {AccountCommonInventory=true};
        }
        if(expiration.HasValue||monthly)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        if(LocalFixedExpirationPolicy.DisableFixedExpirations){expiration=null;monthly=false;}
        result=result with {PvfGiftItem=true,ResourceExpiration=expiration,RelativeLifetimeSeconds=lifetime,
            DailyDeletion=daily,WeeklyDeletionDay=weekly,FatigueTimeMonthlyDeletion=monthly,AccountAfterFirstTrade=accountAfterFirstTrade,InitialSealed=sealedItem};
        if(tradeLimit.Length!=0||tradeMaximum.Length!=0||attach is "`[trade limit]`" or "`[trade limit account]`")
        {
            var permission=LocalAuctionItemCatalog.ParsePermission(id,definition,hash);
            if(permission.TradeLimit>0&&permission.Rule is LocalMailAttachmentRule.Free or LocalMailAttachmentRule.TradeLimit)
                result=result with {TradePolicy=new(permission.TradeLimit,permission.AccountAfterTrade,hash),
                    AccountAfterFirstTrade=result.AccountAfterFirstTrade||permission.AccountAfterTrade};
        }
        result=AccountMaterialInventory(result,script);
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Gift acquisition template is invalid");
        if(!equipment&&LocalPvfPotionCatalog.IsOculusStat(id))_ = LocalPvfPotionCatalog.Parse(result,definition);
        return result;
    }

    internal static LocalItemTemplate AccountMaterialInventory(LocalItemTemplate template,GiftResourceScript script)
    {
        if(!LocalAccountMaterialInventory.Supports(template.TemplateId)||script.Section("stack in account inventory")!="1")return template;
        string attachment=template.TemplateId==10341835?"`[account]`":"`[trade]`";
        if(script.Section("stackable type")!="`[material]` 1"||script.Section("attach type")!=attachment
            ||script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"
            ||script.Fields.Count(f=>f.Name=="stack in account inventory")!=1
            ||script.Fields.Any(f=>f.Name=="stack in account common item inventory"))
            throw new InvalidDataException("110CN account core material requires its complete inventory44 resource shape");
        return template with {AccountMaterialInventory=true};
    }

    private static string Default(string value,string fallback)=>value.Length==0?fallback:value;
    private static bool ShopStatPotionSource(uint id,GiftResourceScript script)
    {
        // The matched shop sources retain the same ordinary waste/4 core as
        // recovery potions. The stat block is a later use effect, never applied
        // by acquiring the intact source; unknown subtype/instance owners stay closed.
        var starts=script.Fields.Where(f=>f.Name=="stat change").ToArray();
        var ends=script.Fields.Where(f=>f.Name=="/stat change").ToArray();
        if(script.Section("item group name")!="`potion`"||starts.Length!=1||ends.Length!=1
            ||starts[0].End!=ends[0].Start||ends[0].Value.Length!=0)
            return false;
        if(id==490021209)
            return script.Section("stat change")=="`%` 30 `physical attack bonus` `%` 30 `magical attack bonus`"
                &&script.Section("stat change duration")=="30000 `myself`"
                &&script.Section("action usable place")=="`[dungeon]`";
        var stat=Regex.Match(script.Section("stat change"),@"^`\+`\s+([1-9]\d*)\s+`(physical attack|magical attack)`$");
        var duration=Regex.Match(script.Section("stat change duration"),@"^([1-9]\d*)\s+`myself`$");
        return stat.Success&&script.Section("appendage group")== (stat.Groups[2].Value=="physical attack"?"3":"4")
            &&int.TryParse(stat.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _)
            &&duration.Success&&int.TryParse(duration.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _);
    }
    private static void RequireUpgradeBuffSource(GiftResourceScript script,string type)
    {
        // These are intact stackable reward sources. The 1000 argument belongs
        // to their use effect, not a special inventory/detail subtype. Acquiring
        // one neither activates the effect nor changes equipment probabilities.
        string group=type=="`[item upgrad buff usual upgrade]` 1000"?"351":"352";
        if(script.Section("usable job")!="`[all]`"||script.Section("minimum level") is not ("" or "1")
            ||script.Section("cool time")!="1800000"||script.Section("cooltime group")!=group
            ||script.Section("cooltime maintenance")!="1 1 1"||script.Section("effect maintenance")!="1 1 1 0"
            ||script.Section("stat change duration")!="1800000 `myself`"
            ||script.Section("action usable place")!="`[village]` `[seria room]`"
            ||script.Fields.Any(f=>f.Name is not ("name" or "explain" or "flavor text" or "grade" or "rarity"
                or "usable job" or "/usable job" or "attach type" or "minimum level" or "cool time" or "cooltime group"
                or "icon" or "field image" or "stackable type" or "item group name" or "move wav" or "expiration date"
                or "stack limit" or "expert type" or "cooltime maintenance" or "effect maintenance" or "stat change duration"
                or "action usable place" or "/action usable place")))
            throw new InvalidDataException("Upgrade buff reward is outside its verified intact source family");
    }
    private static bool MonsterTarotCardSource(GiftResourceScript script)
        =>Regex.IsMatch(script.Section("stackable type"),@"^`\[monster tarot card\]`\s+\d+$",RegexOptions.CultureInvariant)
            &&script.Section("usable job")=="`[all]`"
            &&script.Section("attach type")=="`[trade]`"
            &&script.Section("minimum level")=="1"
            &&uint.TryParse(script.Section("lottery use cost"),NumberStyles.None,CultureInfo.InvariantCulture,out _)
            &&script.Fields.All(f=>f.Name is "name" or "explain" or "grade" or "rarity"
                or "usable job" or "/usable job" or "attach type" or "minimum level"
                or "weight" or "price" or "cool time" or "icon" or "field image"
                or "stackable type" or "move wav" or "lottery use cost" or "int data" or "/int data");
    private static void RequireFreshMonsterCard(GiftResourceScript script)
    {
        // AF044 material-expert kind2/subtype1 ->04095550 ->03B038E0 and the common
        // 039E92B0 initializer: a fresh card has ordinary core/detail, upgrade0.
        // int data identifies resource tables; it is not an instance upgrade.
        if(script.Section("sub type")!="1"||script.Section("minimum level")!="1"
            ||script.Section("usable job")!="`[all]`"||script.Section("item category")!="`monster card`"
            ||script.Section("attach type") is not ("" or "`[free]`" or "`[trade]`" or "`[account]`"))
            throw new InvalidDataException("Gift monster card requires its complete ordinary acquisition classification");
        uint[] data=GiftResourceScript.Integers(script.Section("int data"));
        if(data.Length is <1 or >2||data.Any(value=>value>int.MaxValue)
            ||script.Fields.Any(field=>field.Name is "action type" or "monster card id" or "use action packet"
                ||Regex.IsMatch(field.Name,@"(?i)detail|packagable|card upgrade|seal count")))
            throw new InvalidDataException("Gift monster card requires an unsupported acquisition state");
    }
    internal static uint RelativeLifetime(string value)
    {
        if(value.Length==0)return 0;
        if(!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint days) || days>int.MaxValue/86400u)
            throw new InvalidDataException("Gift relative lifetime days exceed the native expiration range");
        return checked(days*86400u);
    }
    internal static long? Expiration(string value)
    {
        if(value.Length==0)return null;
        if(!Regex.IsMatch(value,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$")
            || !DateTime.TryParseExact(value.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
            throw new InvalidDataException("Gift absolute expiration grammar is unsupported");
        long seconds=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        if(seconds is <=0 or >int.MaxValue)throw new InvalidDataException("Gift absolute expiration is outside the native core range");
        return seconds;
    }
}

// Tags inside localized multiline backtick strings are text, not executable fields.
internal sealed class GiftResourceScript
{
    internal sealed record Field(string Name,string Value,int Start,int End);
    private readonly string _text;
    internal IReadOnlyList<Field> Fields { get; }
    internal GiftResourceScript(string text)
    {
        _text=text.Replace("\r","");
        var markers=new List<(string Name,int Start,int End)>();
        for(int at=0;at<_text.Length;at++)
        {
            if(_text[at]=='`')
            {
                int end=_text.IndexOf('`',at+1);if(end<0)throw new InvalidDataException("Gift resource has an unterminated string");at=end;continue;
            }
            if(_text[at]!='[' || at>0 && _text[at-1]!='\n')continue;
            int close=_text.IndexOf(']',at+1),line=_text.IndexOf('\n',at);
            if(line<0)line=_text.Length;
            if(close<0 || close>=line || !_text.AsSpan(close+1,line-close-1).Trim().IsEmpty)continue;
            markers.Add((_text[(at+1)..close],at,line<_text.Length?line+1:line));at=line-1;
        }
        var fields=new List<Field>(markers.Count);
        for(int i=0;i<markers.Count;i++)
        {
            var marker=markers[i];int end=i+1<markers.Count?markers[i+1].Start:_text.Length;
            fields.Add(new(marker.Name,_text[marker.End..end].Trim(),marker.Start,end));
        }
        Fields=fields;
    }
    internal string Section(string name)
    {
        string? value=null;
        foreach(var field in Fields)
        {
            if(field.Name!=name)continue;
            if(value is null){value=field.Value;continue;}
            // Only identical attachment assignments may repeat; all other
            // duplicate fields retain the same refusal.
            if(name!="attach type"||field.Value!=value)
                throw new InvalidDataException("Ambiguous gift resource field: "+name);
        }
        return value??"";
    }
    internal static uint[] Integers(string value,bool allowEmpty=false)
    {
        if(value.Length==0)return allowEmpty?[]:throw new InvalidDataException("Gift integer list is empty");
        if(!Regex.IsMatch(value,@"^\d+(?:\s+\d+)*$"))throw new InvalidDataException("Gift integer list grammar is unsupported");
        return value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(v=>uint.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:
                throw new InvalidDataException("Gift integer is outside the supported range")).ToArray();
    }
}
