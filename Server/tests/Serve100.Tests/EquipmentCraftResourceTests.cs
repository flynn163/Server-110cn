using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentCraftResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in EquipmentSelectionResourceTests.Cases())yield return test;
        yield return("Equipment craft native100 upgrade rows select weapon and100lv prices with staged float rounding",()=>Run(UpgradeQuotes));
        yield return("Equipment craft strict24 operand grammar rejects obsolete19 rows and ambiguous resource fields",()=>Run(UpgradeMalformed));
        yield return("Equipment craft forging probabilities floor materials and enforce weapon and maximum level",()=>Run(ForgeQuotes));
        yield return("Equipment craft forging grammar rejects duplicate materials and invalid probability dimensions",()=>Run(ForgeMalformed));
        yield return("Equipment craft native100 destruction preserves cube floor selection fractional souls and independent capacity options",()=>Run(Destruction));
        yield return("Equipment craft destruction omits epic pieces while keeping other returns and rejecting weighted recipes",()=>Run(DestructionRestrictions));
        yield return("Equipment craft wisdom product remodel tables key groups select weighted failure penalties",()=>Run(RemodelQuotes));
        yield return("Equipment craft remodel grammar rejects invalid weights losses and duplicate groups",()=>Run(RemodelMalformed));
        yield return("Equipment craft named emerald12 tickets are usable from startup before any instance exists",()=>Run(NamedEmeraldTickets));
        yield return("Equipment craft parses portable reinforcement and amplification limits from item resources",()=>Run(PortableDevices));
        yield return("Equipment craft preparation cache preserves metadata destruction recipes and source IO failures",()=>Run(PreparationCache));
        yield return("Equipment craft upgrade remnants require their exact ordinary material shape",()=>Run(UpgradeRemnants));
        yield return("Pet-only enchant bead resolves creature card and preserves target restriction",()=>Run(PetEnchantBead));
        yield return("Ozma film resources freeze legal variant bytes and reject isolated import or option gaps",()=>Run(OzmaFilmResources));
        yield return("Golden confession resources isolate mode5 pool fees and malformed extensions from legacy mode3",()=>Run(GoldenExchangeResources));
        yield return("Sacred amplify protection ticket10007370 requires free-trade resource preserves level and allows trade mail and auction",()=>Run(SacredAmplifyProtectionResource));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        var pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        var profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(File.Exists(pvf)&&File.Exists(profile))
            yield return("110CN B53 craft actual PVF shoulder 100150950 stays bound after C19 wear and C80 reinforcement",()=>WearBoundShoulder(pvf,profile));
        yield return ("Mythology transformation actual two vouchers complete weighted groups MySQL and cold restore",MythologyTransformTests.ActualResources);
        yield return("Equipment inheritance actual100 NPC and voucher costs mythic state and eligibility",EquipmentInheritanceTests.ActualResources);
        yield return("Soul exchange actual PVF group3 complete outputs costs and placed NPC access",EpicExchangeTests.Actual);
        yield return("Golden confession actual100 mode5 freezes25 native Ozma outputs and exact fees",ActualGoldenExchangeResources);
        yield return("Golden confession actual100 quest box and channel chalice exchange the reported belt for a magic stone",ActualGoldenExchangeFlow);
        yield return("Epic converter actual100 keyed pools expiry and atomic consumption",BugfixRegressionTests.ActualEpicConverters);
        yield return("Title counted equip MySQL authentic move unseals and rejects forged binding",BugfixRegressionTests.TitleCountedEquipMySql);
        yield return("Equipment amalgamation actual100 checks scent option weights and Assassin pants material",ActualAmalgamation);
        yield return("Ozma film actual100 all85 registrations resolve25 imported pools to options1 through3",ActualOzmaFilms);
        yield return("Ozma film actual100 ordinary gift and GM templates retain their prepared option list",EquipmentAmalgamationTests.OzmaAcquisitionRegistration);
        yield return("Ozma film actual100 frozen gifts and raid boosters initialize variants and preserve historical claim grants",EquipmentAmalgamationTests.OzmaFrozenGiftAcquisition);
        yield return("Ozma condensed chaos box490021465 actual quest reward and all25 selections preserve exchange eligibility in native13 and14",EquipmentAmalgamationTests.ActualCondensedChaosGift);
        yield return("Ozma legacy condensed chaos eligibility uses verified archive exact frozen gift templates and leaves ambiguous assets unchanged",CondensedChaosLegacyTests.SourceGuards);
        yield return("Ozma legacy condensed chaos MySQL restores bag worn and locked reads without eager writes and preserves UID through ordinary moves",CondensedChaosLegacyTests.MySqlRestoration);
        yield return("Equipment texture actual portable490709546 native Airship request and complete acquisition",EquipmentTextureTests.ActualPortable);
        yield return("Equipment texture actual mythology profiles preserve variants through SQL rollback and reconnect",EquipmentTextureTests.ActualMythology);
        foreach(var test in EquipmentSelectionResourceTests.FullCases())yield return test;
        yield return("Equipment craft actual100 beamsword101040585 and wisdom sword101040708 prices materials penalties and forging limits",ActualResources);
        yield return("Prey pets actual100 amplify chance and gold apply only in the worn pet slot",ActualPreyAmplification);
        yield return("Equipment craft actual100 portable devices include the logged reinforcement source and amplification limits",ActualPortableDevices);
        yield return("Equipment craft actual100 epic sword101030891 permits risky reinforcement without epic-piece returns",ActualEpicDestruction);
        yield return("Equipment craft actual100 logged targets prepare all upgrade returns and portable success destruction",ActualUpgradeReturns);
        yield return("Pet enchant actual100 ordinary and event purchase beads resolve their creature cards",ActualPetEnchantBeads);
        yield return("Actual unsealed title400330325 accepts bead490708036 enchant in worn and bag slots",ActualUnsealedTitleEnchant);
        yield return("Sacred amplify protection10007370 actual PVF prepares free-trade preserve-level ticket and auction permission",ActualSacredAmplifyProtection);
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}

    private static Task WearBoundShoulder(string pvf,string profile)
    {
        const uint id=100150950,cube=3037;
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);catalog.Prepare([id,cube]);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([id,cube]);
        var shoulder=items.Get(id)!;
        Check.True(items.BindsOnWear(shoulder)&&catalog.FindEquipment(id) is {CanReinforce:true});
        var fixture=EquipmentSelectionTests.Fixture();
        var account=fixture.Account with {Selected=fixture.Account.Selected! with {Town=2,Area=2,Level=110}};
        var row=new LocalItemAsset(Guid.NewGuid(),shoulder,1,0,9,new(123456,21),new byte[119].ToImmutableArray(),[]);
        var material=new LocalItemAsset(Guid.NewGuid(),items.Get(cube)!,11,0,121,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=EquipmentSelectionTests.Match(account,LocalItemRules.WithItems(fixture.Assets,[row,material]) with {Gold=200000});
        var move=new LocalAssetMove(1,0,9,id,1,3,shoulder.WornSlot,0,0,uint.MaxValue,0,0);
        var worn=LocalAssetsRules.PlanContainerMove(before.Account,before.Assets,move,templates:items).Next;
        var current=LocalAssetsRules.ProposedGameplayAccount(before.Account,before.Assets,before.Account.Selected!,worn);
        var source=EquipmentSelectionTests.Item(worn,id);
        Check.True(source.Attributes.TradeState is {BoundByWear:true,Completed:1,Limit:1});
        var command=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Reinforce,3,shoulder.WornSlot,id,MaterialSlot:121,Npc:17);
        var plan=LocalEquipmentCraftRules.Plan(current,worn,command,catalog,items,0);
        Check.True(plan.Result.Succeeded);
        Check.Equal(52250L,plan.Assets.Gold);
        Check.True(LocalItemRules.Same(material with {Count=1},EquipmentSelectionTests.Item(plan.Assets,cube)));
        Check.True(LocalItemRules.Same(LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=1}),
            EquipmentSelectionTests.Item(plan.Assets,id)));
        Check.True(LocalEquipmentCraftRules.ValidateTransition(current,worn,current.Selected!,plan.Assets,catalog,items)
            .SetEquals([source.InstanceId]));
        return Task.CompletedTask;
    }

    private static void UpgradeRemnants()
    {
        const string text="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[item group name]\n`stuff etc`\n[stackable type]\n`[material]` 1\n";
        foreach(uint id in new uint[]{3243,3244})
        {
            var template=LocalPvfItemTemplates.Parse(id,false,text,new string('A',64));
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);
            foreach(string invalid in new[]{text.Replace("[free]","[account]"),text.Replace("stuff etc","mineral stuff"),
                text.Replace("[material]` 1","[material]` 0"),text.Replace("[all]","[swordman]"),text.Replace("level]\n1","level]\n2"),
                text+"[usable period]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new string('A',64)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(3245,false,text,new string('A',64)));
    }

    private static async Task ActualPreyAmplification()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);
        const uint weapon=101040585,material=3242,device=490705646;
        catalog.Prepare([weapon,device]);
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.TemplateIds.Append(weapon));
        string deviceText=provider.ReadText(provider.ReadCommerceIndex("stackable").Entries[device],1024*1024);
        items.RegisterGiftTemplates([LocalPvfGiftItemTemplates.Parse(device,false,deviceText,catalog.FindPortableDevice(device)!.ResourceHash)]);
        var pets=new LocalPvfSpecialTemplates(provider);
        pets.Prepare([400990277,400990278,400990570]);
        await using var f=await QuestCinematicTests.Fixture.Create("prey-amplification");
        var before=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(items.Get(weapon)!,1,DateTimeOffset.UtcNow,123456),
             LocalGiftBoxRules.Grant(items.Get(material)!,22,DateTimeOffset.UtcNow),
             LocalGiftBoxRules.Grant(items.Get(device)!,2,DateTimeOffset.UtcNow)],new(Gold:800000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,before,default))
        {write.Commit();f.Account=write.ProposedAccount;before=write.ProposedAssets;}
        before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId!=weapon?row:
            LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=10,AmplificationType=1})));
        var target=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==weapon);
        var amplifier=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==device);
        var npc=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Amplify,0,target.Slot,weapon,Npc:26);
        var portable=npc with {Npc=-1,MaterialSlot=checked((short)amplifier.Slot)};
        foreach(uint id in new uint[]{400990277,400990278,400990570})
        {
            var equipped=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,id:id) with {Template=pets.Get(id)!,Location=3,Slot=26};
            foreach(var pet in new[]{equipped,equipped with {Slot=33},equipped with {Location=7,Slot=0},
                equipped with {Attributes=equipped.Attributes with {ExpiresAt=1}},equipped with {Template=equipped.Template with {ResourceHash=new string('0',64)}}})
            {
                bool applies=id!=400990570&&pet==equipped;
                var character=f.Account.Selected! with {Town=2,Area=6,Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([pet])}};
                var account=f.Account with {Selected=character,Characters=f.Account.Characters.Replace(f.Account.Selected!,character)};
                foreach(var command in new[]{npc,portable})
                {
                    int threshold=applies?58000:60000;
                    foreach(int draw in new[]{threshold-1,threshold})
                    {
                        var plan=LocalEquipmentCraftRules.Plan(account,before,command,catalog,items,draw,17);
                        Check.Equal(draw>=threshold,plan.Result.Succeeded);
                        Check.Equal(before.Gold-(command==portable?0:applies?702240:739200),plan.Assets.Gold);
                        LocalEquipmentCraftRules.ValidateTransition(account,before,character,plan.Assets,catalog,items);
                    }
                }
            }
        }
    }

    private static async Task ActualUpgradeReturns()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        uint[] inputs=[101030891,100353401,490705643,490705646];catalog.Prepare(inputs);
        var items=new LocalPvfItemTemplates(provider);items.Prepare(inputs.Concat(catalog.TemplateIds));
        foreach(uint id in new uint[]{3243,3244})Check.True(items.Get(id) is {Kind:LocalItemKind.Stackable},"Missing upgrade return: "+id);
        foreach(uint id in new uint[]{490705643,490705646})
        {
            string text=provider.ReadText(provider.ReadCommerceIndex("stackable").Entries[id],1024*1024);
            items.RegisterGiftTemplates([LocalPvfGiftItemTemplates.Parse(id,false,text,catalog.FindPortableDevice(id)!.ResourceHash)]);
        }
        await using var f=await QuestCinematicTests.Fixture.Create("actual-upgrade-returns");
        foreach(var (targetId,deviceId,method) in new[]{(101030891u,490705643u,LocalEquipmentCraftMethod.Reinforce),
            (100353401u,490705646u,LocalEquipmentCraftMethod.Amplify)})
        {
            var template=items.Get(targetId)!;
            var before=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
                [LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow,123456),
                 LocalGiftBoxRules.Grant(items.Get(deviceId)!,2,DateTimeOffset.UtcNow)],new());
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,before,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=before=write.ProposedAssets;}
            before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId!=targetId?row:
                LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=12,
                    AmplificationType=method==LocalEquipmentCraftMethod.Amplify?(byte)1:(byte)0})));
            var target=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==targetId);
            var device=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==deviceId);
            var command=new LocalEquipmentCraftCommand(1,method,0,target.Slot,targetId,MaterialSlot:checked((short)device.Slot),Npc:-1);
            foreach(int draw in new[]{99999,0})
            {
                var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,items,draw,17);
                Check.Equal(draw==99999,plan.Result.Succeeded);Check.Equal(before.Gold,plan.Assets.Gold);
                Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==deviceId).Count);
                if(draw==99999)
                {
                    var upgraded=LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==targetId);
                    Check.Equal(target.InstanceId,upgraded.InstanceId);Check.Equal((byte)13,upgraded.Attributes.Reinforcement);
                }
                else
                {
                    Check.True(!LocalItemRules.All(plan.Assets).Any(x=>x.InstanceId==target.InstanceId));
                    Check.Equal(13u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==3243).Count);
                    if(method==LocalEquipmentCraftMethod.Amplify)
                        Check.Equal(13u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==3244).Count);
                }
            }
        }
    }

    private static Task ActualAmalgamation()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        string profile=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json");
        using var provider=new PvfResourceProvider(pvf,profile);
        var catalog=new LocalEquipmentCraftCatalog(provider);
        catalog.Prepare([101000860,100110791,100110736,100100783,100322827,100322713]);
        var templates=new LocalPvfItemTemplates(provider);
        uint[] fusionItems=[10316033,10312876,10309021,10316031,100110791,100322827];
        // Armor can already be registered by texture conversion; a jewelry film has no such fallback.
        Check.True(catalog.TemplateIds.Contains(100322827u),"Separation must prepare a consumed film even when no original donor remains in saved inventory");
        templates.Prepare(fusionItems);
        foreach(uint id in fusionItems)Check.True(templates.Get(id) is not null,"Fusion template missing at startup: "+id);
        Check.Equal(LocalItemKind.Equipment,templates.Get(100110791)!.Kind);
        var weapon=catalog.QuoteAmalgamation(10316033,101000860);
        Check.Equal((byte)1,weapon.Group);
        Check.Equal(10316031u,weapon.RerollMaterialId);
        Check.Equal(8u,weapon.RerollMaterialCount);
        Check.True(weapon.RerollResourceHash is {Length:64}&&weapon.RerollResourceHash!=weapon.ResourceHash);
        Check.True(catalog.TemplateIds.Contains(weapon.RerollMaterialId));
        Check.True(catalog.IsAmalgamationRerollBox(15)&&catalog.IsAmalgamationRerollBox(897));
        Check.True(!catalog.IsAmalgamationRerollBox(LocalQualityBoxCatalog.MythologySourceId));
        Check.Equal(50u,weapon.Materials[10312876]);
        Check.Equal(10u,weapon.Materials[10309021]);
        foreach(var pool in new[]{weapon.First,weapon.Second})
        {
            Check.Equal(18,pool.Length);
            Check.True(pool.Select(o=>(int)o.Id).SequenceEqual(Enumerable.Range(1,18)));
            Check.Equal(400,pool[0].Weight);Check.Equal(200,pool[2].Weight);
        }
        var pants=catalog.QuoteAmalgamation(100110791,100110736);
        Check.Equal((byte)2,pants.Group);Check.True(pants.First.IsEmpty);
        Check.Equal(0u,pants.RerollMaterialCount);
        Check.Equal((byte)2,catalog.QuoteAmalgamation(100322827,100322713).Group);
        Check.Throws<InvalidDataException>(()=>catalog.QuoteAmalgamation(100110791,100100783));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteAmalgamation(100110791,100322713));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteAmalgamation(100110791,100110791));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteAmalgamation(10316033,100110736));
        return Task.CompletedTask;
    }

    private static void PetEnchantBead()
    {
        const string bead="[stackable type]\n`[enchant waste]` 0\n[usable job]\n`[all]`\n[/usable job]\n"
            +"[minimum level]\n1\n[monster card id]\n490708072\n[/monster card id]\n"
            +"[bead limited usable item]\n400990606 400990607\n[/bead limited usable item]\n";
        const string card="[stackable type]\n`[material expert job]` 1\n[usable job]\n`[all]`\n[/usable job]\n"
            +"[item category]\n`monster card`\n[/item category]\n[string data]\n`image` `[creature]`\n[/string data]\n"
            +"[enchant table]\n[enchant index]\n0\n[physical attack]\n50\n[/enchant index]\n[/enchant table]\n";
        var parsed=LocalEquipmentCraftCatalog.ParseEnchant(490708061,bead,new string('A',64),card,new string('B',64));
        Check.Equal("[creature]",parsed.EquipmentTypes.Single());
        Check.Equal(490708072u,parsed.CardTemplateId);
        Check.Equal(400990606u,parsed.LimitedTemplateIds[0]);
        foreach(var (id,material) in new[]{(10315583u,"10315557 200"),(490017259u,"490017252 150"),(490019184u,"490017252 150")})
        {
            var purchaseBead=bead+"[need material]\n"+material+"\n[/need material]\n"
                +"[purchase limit]\n`account` `accumulate` 1\n[/purchase limit]\n[bead fail popup message]\n`pet only`\n";
            var purchase=LocalEquipmentCraftCatalog.ParseEnchant(id,purchaseBead,new string('A',64),card,new string('B',64));
            Check.Equal("[creature]",purchase.EquipmentTypes.Single());
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(id,purchaseBead.Replace(material,"1 1"),new string('A',64),card,new string('B',64)));
        }
        var oldCard=card.Replace("`monster card`","`ENUM_ITEM_CATEGORY_UNUPGRADABLE`");
        var oldBead=bead.Replace("490708072","10006119");
        Check.Equal("[creature]",LocalEquipmentCraftCatalog.ParseEnchant(10006118,oldBead,new string('A',64),oldCard,new string('B',64)).EquipmentTypes.Single());
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(10006117,oldBead,new string('A',64),oldCard,new string('B',64)));
    }

    private static Task ActualPortableDevices()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        catalog.Prepare([101030891,490705643,490705646,490708083,490018253,490018254,490012565]);
        var raidPortable=catalog.FindPortableDevice(490018253)!;Check.Equal(6,raidPortable.MaximumUpgradeLevel);
        var book=catalog.FindEquipmentTicket(490018254)!;Check.True(book.TargetRarities.SequenceEqual(new[]{4,7}));
        var bead=catalog.FindEnchant(490012565)!;Check.Equal(490012564u,bead.CardTemplateId);
        Check.True(bead.EquipmentTypes.SequenceEqual(new[]{"[shoulder]","[waist]","[shoes]"}));
        Check.Equal(100,catalog.FindEquipment(101030891)!.MinimumLevel);
        foreach(uint id in new uint[]{490705643,490708083})
        {
            var device=catalog.FindPortableDevice(id)!;
            Check.Equal(LocalEquipmentCraftMethod.Reinforce,device.Method);
            Check.Equal(1,device.MinimumTargetLevel);Check.Equal(100,device.MaximumTargetLevel);
        }
        var amplifier=catalog.FindPortableDevice(490705646)!;
        Check.Equal(LocalEquipmentCraftMethod.Amplify,amplifier.Method);
        Check.Equal(55,amplifier.MinimumTargetLevel);Check.Equal(100,amplifier.MaximumTargetLevel);
        return Task.CompletedTask;
    }
    private static Task ActualPetEnchantBeads()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        uint[] ids=[490708061,490709201,490017476,490705319,10006118,10315583,490017259,490019184];
        catalog.Prepare(ids);
        foreach(uint id in ids)Check.Equal("[creature]",catalog.FindEnchant(id)!.EquipmentTypes.Single());
        Check.True(catalog.FindEnchant(490709201)!.LimitedTemplateIds.Contains(400990606));
        return Task.CompletedTask;
    }

    private static Task ActualEpicDestruction()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        catalog.Prepare([101030891]);
        var equipment=catalog.FindEquipment(101030891)!;
        Check.Equal(3,catalog.QuoteUpgrade(equipment,12,LocalEquipmentCraftMethod.Reinforce).PenaltyType);
        var returns=catalog.DestructionRewards(equipment,17);
        Check.True(returns.Count>0);
        var options=catalog.DestructionCapacityOptions(equipment);
        Check.True(options.Any(option=>
            returns.All(pair=>option.GetValueOrDefault(pair.Key)>=pair.Value)));
        var rules=LocalEquipmentCraftCatalog.ParseDestructionRules(provider.ReadText("etc/disjoint.etc",1024*1024),
            provider.ReadText("equipment/pricetable.tbl",1024*1024),provider.ReadText("etc/epicpieceinfo.etc",1024*1024));
        Check.True(rules.EpicPieceItems.Count>0);
        Check.True(returns.Keys.All(id=>!rules.EpicPieceItems.Contains(id)));
        Check.True(options.All(option=>option.Keys.All(id=>!rules.EpicPieceItems.Contains(id))));
        var items=new LocalPvfItemTemplates(provider);
        var rewardIds=options.SelectMany(option=>option.Keys).Distinct().ToArray();
        items.Prepare(rewardIds);
        Check.True(rewardIds.All(id=>items.Get(id) is {Kind:LocalItemKind.Stackable}));
        return Task.CompletedTask;
    }

    private static LocalEquipmentCraftEquipmentDefinition Equipment(short slot=12,int level=100,int grade=50,int rarity=4)
        =>new(100,"synthetic-equipment",slot==12?"[weapon]":"[coat]",slot,level,grade,rarity);

    private static void PortableDevices()
    {
        var texts=new Dictionary<string,string>
        {
            ["etc/upgrade.etc"]=UpgradeText(),
            ["etc/amplifyupgrade.etc"]=UpgradeText().Replace("`normal`","`amplify`",StringComparison.Ordinal)
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n",
            ["etc/upgrade_separate.etc"]=ForgeText(),["etc/upgrade_remodel.etc"]=RemodelText(),
            ["etc/disjoint.etc"]=DestructionText(),["equipment/pricetable.tbl"]="[rate]\n500 300 200\n",
            ["etc/epicpieceinfo.etc"]=PiecesText()
        };
        var stackable=new Dictionary<long,string>();
        foreach(var (id,action,minimum) in new[]{(490705643u,"portable upgrade",1),(490705646u,"portable amplify",55),(490709546u,"portable texture change",1)})
        {
            string path=$"stackable/device-{id}.stk";stackable.Add(id,path);
            texts[path]=$"[stackable type]\n`[town and dungeon]` 0\n[action type]\n`[{action}]` 0 30\n[/action type]\n"
                +$"[check usable itemlevel]\n{minimum} 100\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n";
        }
        texts[stackable[490709546]]+="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
        texts[stackable[490709546]]=texts[stackable[490709546]].Replace("`[village]` `[seria room]`","`[village]` `[seria room]` `[dont use assult]`");
        LocalEquipmentCraftCatalog Catalog()=>LocalEquipmentCraftCatalog.Parse(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {["equipment"]=new Dictionary<long,string>(),["stackable"]=stackable});
        var catalog=Catalog();catalog.Prepare(stackable.Keys.Select(id=>(uint)id));
        Check.Equal(LocalEquipmentCraftMethod.Reinforce,catalog.FindPortableDevice(490705643)!.Method);
        Check.Equal(LocalEquipmentCraftMethod.Amplify,catalog.FindPortableDevice(490705646)!.Method);
        Check.Equal(55,catalog.FindPortableDevice(490705646)!.MinimumTargetLevel);
        Check.Equal(100,catalog.FindPortableDevice(490705646)!.MaximumTargetLevel);
        Check.Equal(LocalEquipmentCraftMethod.Texture,catalog.FindPortableDevice(490709546)!.Method);
        string texture=texts[stackable[490709546]];
        // Accept any other compliant portable texture converter, including [trade] and shop/category metadata.
        stackable.Add(490022986,"stackable/device-490022986.stk");
        texts[stackable[490022986]]=texture.Replace("`[account]`","`[trade]`")
            +"[icon mark]\n`item/iconmark.img`\n62\n[stack limit]\n1000\n[item category]\n`consume`\n[/item category]\n"
            +"[need material]\n1000 1\n[/need material]\n[purchase limit]\n1\n[/purchase limit]\n";
        var extended=Catalog();extended.Prepare([490022986]);
        var tradable=extended.FindPortableDevice(490022986)!;
        Check.Equal(LocalEquipmentCraftMethod.Texture,tradable.Method);
        Check.Equal(1,tradable.MinimumTargetLevel);Check.Equal(100,tradable.MaximumTargetLevel);
        foreach(string invalid in new[]{texture.Replace("`[portable texture change]` 0 30","`[portable texture change]` 0 99"),
            texture.Replace("`[account]`","`[free]`"),texture.Replace("`[town and dungeon]` 0","`[waste]` 0"),texture+"[unknown effect]\n1\n"})
        {
            texts[stackable[490709546]]=invalid;var rejected=Catalog();rejected.Prepare([490709546]);
            Check.True(rejected.FindPortableDevice(490709546) is null);
        }
        texts[stackable[490709546]]=texture;
        string valid=texts[stackable[490705643]];
        foreach(string invalid in new[]{valid.Replace("1 100","101 100"),valid.Replace("`[portable upgrade]` 0 30","`[portable upgrade]` 0 99"),
            valid.Replace("`[village]` `[seria room]`","`[dungeon]`")})
        {
            texts[stackable[490705643]]=invalid;
            var rejected=Catalog();rejected.Prepare([490705643]);
            Check.True(rejected.FindPortableDevice(490705643) is null);
        }
    }

    private static void NamedEmeraldTickets()
    {
        uint[] aliases=[490705955,490706453,490706482,490707448,490708597,490708617];
        var texts=new Dictionary<string,string>
        {
            ["etc/upgrade.etc"]=UpgradeText(),
            ["etc/amplifyupgrade.etc"]=UpgradeText().Replace("`normal`","`amplify`",StringComparison.Ordinal)
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n",
            ["etc/upgrade_separate.etc"]=ForgeText(),["etc/upgrade_remodel.etc"]=RemodelText(),
            ["etc/disjoint.etc"]=DestructionText(),["equipment/pricetable.tbl"]="[rate]\n500 300 200\n",
            ["etc/epicpieceinfo.etc"]=PiecesText()
        };
        var stackable=new Dictionary<long,string>();
        foreach(uint id in aliases)
        {
            string path=$"stackable/cash/chn_{id}.stk";stackable.Add(id,path);
            texts.Add(path,"[stackable type]\n`[etc]` 1\n[equipment reinforcement ticket]\n12 70 `fixed` -1\n[check usable itemlevel]\n55 95\n");
        }
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {["equipment"]=new Dictionary<long,string>(),["stackable"]=stackable});
        // Match the empty-server startup roots, then receive a ticket after startup.
        catalog.Prepare(LocalEquipmentCraftCatalog.TicketTemplateIds);
        foreach(uint id in aliases)
        {
            var ticket=catalog.FindEquipmentTicket(id);
            Check.True(ticket is not null,$"Named emerald ticket {id} was not prepared at startup");
            Check.Equal(LocalEquipmentTicketKind.Reinforce,ticket!.Kind);
            Check.Equal((byte)12,ticket.Level);Check.Equal(70,ticket.ChancePercent);
            var policy=System.Text.Json.JsonSerializer.SerializeToElement(ticket);
            Check.True(policy.TryGetProperty("MinimumTargetLevel",out var minimum),"Resource target-level policy was discarded");
            Check.Equal(55,minimum.GetInt32());Check.Equal(95,policy.GetProperty("MaximumTargetLevel").GetInt32());
        }
        string firstPath=stackable[aliases[0]],valid=texts[firstPath];
        foreach(string invalid in new[]{"0 95","96 55","55 256","55 95 100","55 -1"})
        {
            texts[firstPath]=valid.Replace("55 95",invalid,StringComparison.Ordinal);
            var rejected=LocalEquipmentCraftCatalog.Parse(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
                {["equipment"]=new Dictionary<long,string>(),["stackable"]=stackable});
            rejected.Prepare([aliases[0]]);Check.True(rejected.FindEquipmentTicket(aliases[0]) is null);
        }
        texts[firstPath]=valid.Replace("`fixed` -1","`fixed` 30",StringComparison.Ordinal);
        var unsupported=LocalEquipmentCraftCatalog.Parse(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {["equipment"]=new Dictionary<long,string>(),["stackable"]=stackable});
        unsupported.Prepare([aliases[0]]);Check.True(unsupported.FindEquipmentTicket(aliases[0]) is null);
    }
    private static void PreparationCache()
    {
        const string item="[equipment type]\n`[weapon]`\n[minimum level]\n100\n[grade]\n50\n[rarity]\n6\n[value]\n10000\n";
        const string accepted=item+"[impossible contents]\n`separate upgrade`\n";
        static (string Path,byte[] Body,int Type) Entry(string path,string body)=>(path,Encoding.ASCII.GetBytes(body),0);
        string source=ResourceCacheTests.Write("craft-equipment-cache",
            Entry("list/equipment.lst","100 `equipment/accepted.equ`\n101 `equipment/ambiguous.equ`\n102 `equipment/disabled.equ`\n103 `equipment/absent.equ`\n"
                +"104 `equipment/dedicated.equ`\n105 `equipment/no-recipe.equ`\n"),
            Entry("list/stackable.lst","999 `stackable/unused.stk`\n"),
            Entry("equipment/accepted.equ",accepted),
            Entry("equipment/ambiguous.equ",item+"[grade]\n50\n"),
            Entry("equipment/disabled.equ",item+"[no upgrade]\n"),
            Entry("equipment/dedicated.equ",item),
            Entry("equipment/no-recipe.equ",item+"[value]\n10000\n"),
            Entry("etc/upgrade.etc",UpgradeText()),
            Entry("etc/amplifyupgrade.etc",UpgradeText().Replace("`normal`","`amplify`",StringComparison.Ordinal)
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n"),
            Entry("etc/upgrade_separate.etc",ForgeText()),
            Entry("etc/upgrade_remodel.etc",RemodelText()),
            Entry("etc/disjoint.etc",DestructionText()+"104 3333 42\n"),
            Entry("equipment/pricetable.tbl","[rate]\n500 300 200\n"),
            Entry("etc/epicpieceinfo.etc",PiecesText()));
        string directory=Path.Combine(Program.Work,"craft-equipment-cache");
        string identity=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        var expected=Equipment(rarity:6) with {ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(accepted))),CanForge=false};
        PvfResourceProvider Open()=>new(source,cacheDirectory:directory,sourceSha256:identity);

        void PrepareAndCheck(LocalEquipmentCraftCatalog catalog)
        {
            Check.Equal(3,catalog.Prepare([100,101,102,104,105]));
            Check.Equal(expected,catalog.FindEquipment(100));
            Check.True(catalog.FindEquipment(101) is null && catalog.FindEquipment(102) is null);
            Check.Equal(75u,catalog.DestructionRewards(expected,1)[3037]);
            Check.Equal(42u,catalog.DestructionRewards(catalog.FindEquipment(104)!,1)[3333]);
            Check.Throws<InvalidDataException>(()=>catalog.DestructionRewards(catalog.FindEquipment(105)!,1));
            Check.Throws<InvalidDataException>(()=>catalog.DestructionRewards(expected with {Grade=51},1));
        }

        using(var cold=Open())
        {
            PrepareAndCheck(new(cold));
            cold.FlushPreparationCache();
        }
        using(var warm=Open())
        {
            var catalog=new LocalEquipmentCraftCatalog(warm);
            Check.Equal(0,catalog.Prepare([]));
            long before=warm.PreparationCacheInfo.Hits;
            PrepareAndCheck(catalog);
            // One batched equipment cache entry and three destruction recipes, followed by
            // two on-demand lookups of the cached unsupported equipment entries.
            Check.Equal(before+6,warm.PreparationCacheInfo.Hits);
            Check.Equal(0L,warm.PreparationCacheInfo.Misses);
            Check.Throws<FileNotFoundException>(()=>catalog.Prepare([103]));
            Check.Throws<FileNotFoundException>(()=>catalog.FindEquipment(103));
        }
    }

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);catalog.Prepare([101040585,101040708]);
        EquipmentTextureTests.ActualResources(provider,commerce,catalog);
        var character=new LocalCharacter(1,0,"catalog",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),2,2,0,0,0,0,"");
        commerce.RequireCraft(character,LocalEquipmentCraftMethod.Reinforce,17);
        commerce.RequireCraft(character with {Area=6},LocalEquipmentCraftMethod.Amplify,26);
        // Modern Klonter shares a valid NPC block with two off-screen rows.
        var modern=character with {Town=41,Area=1,Gameplay=character.Gameplay with
            {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.Add(3223,1)}}};
        commerce.RequireCraft(modern,LocalEquipmentCraftMethod.Amplify,26);
        commerce.RequireCraft(modern,LocalEquipmentCraftMethod.Amplify,-1);
        var restored=modern with {Gameplay=modern.Gameplay with {Quests=modern.Gameplay.Quests with
            {Cleared=modern.Gameplay.Quests.Cleared.Add(3254,1).Add(3280,1)}}};
        commerce.RequireCraft(restored,LocalEquipmentCraftMethod.Amplify,26);
        commerce.RequireCraft(restored,LocalEquipmentCraftMethod.Amplify,-1);
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(restored with {Gameplay=restored.Gameplay with
            {Quests=restored.Gameplay.Quests with {Cleared=restored.Gameplay.Quests.Cleared.SetItem(3280,0)}}},LocalEquipmentCraftMethod.Amplify,26));
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(character with {Town=41,Area=1},LocalEquipmentCraftMethod.Amplify,26));
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(modern with {Area=0},LocalEquipmentCraftMethod.Amplify,26));
        var shonan=character with {Town=11,Area=1};
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(shonan,LocalEquipmentCraftMethod.Forge,-1));
        shonan=shonan with {Gameplay=shonan.Gameplay with {Quests=shonan.Gameplay.Quests with {Cleared=shonan.Gameplay.Quests.Cleared.SetItem(3616,1)}}};
        commerce.RequireCraft(shonan,LocalEquipmentCraftMethod.Forge,-1);
        commerce.RequireCraft(shonan,LocalEquipmentCraftMethod.Forge,124);
        // Event NPC placement can provide a forge in town8/area2; use an
        // unmapped area to test absence instead of rejecting a supported NPC.
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(character with {Town=8,Area=255},LocalEquipmentCraftMethod.Forge,-1));
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(character with {Area=255},LocalEquipmentCraftMethod.Reinforce,-1));
        var equipment=catalog.FindEquipment(101040585)??throw new InvalidDataException("Actual100 beamsword crafting definition missing");
        Check.Equal(100,equipment.MinimumLevel);Check.Equal(105,equipment.Grade);Check.Equal(6,equipment.Rarity);
        Check.Equal((short)12,equipment.TargetEquipmentSlot);Check.Equal("[weapon]",equipment.EquipmentType);
        var first=catalog.QuoteUpgrade(equipment,0,LocalEquipmentCraftMethod.Reinforce);
        Check.Equal(354600L,first.Gold);Check.Equal(3037u,first.MaterialId);Check.Equal(10u,first.MaterialCount);
        Check.Equal(0,first.FailureWeight);
        var normal=catalog.QuoteUpgrade(equipment,10,LocalEquipmentCraftMethod.Reinforce);
        Check.Equal(1063800L,normal.Gold);Check.Equal(120u,normal.MaterialCount);
        Check.Equal(75000,normal.FailureWeight);Check.Equal(2,normal.PenaltyType);Check.Equal(3,normal.PenaltyLoss);
        var destroyed=catalog.QuoteUpgrade(equipment,12,LocalEquipmentCraftMethod.Reinforce);
        Check.Equal(3,destroyed.PenaltyType);Check.Equal(11u,destroyed.DestroyRewards[3243]);
        var amplify=catalog.QuoteUpgrade(equipment,10,LocalEquipmentCraftMethod.Amplify);
        Check.Equal(739200L,amplify.Gold);Check.Equal(3242u,amplify.MaterialId);Check.Equal(11u,amplify.MaterialCount);
        Check.Equal(60000,amplify.FailureWeight);Check.Equal(3,amplify.PenaltyType);
        Check.Equal(1u,amplify.DestroyRewards[3243]);Check.Equal(1u,amplify.DestroyRewards[3244]);
        Check.Equal(221625L,catalog.QuoteUpgrade(equipment with{MinimumLevel=95,Grade=101,Rarity=3},0,LocalEquipmentCraftMethod.Reinforce).Gold);
        Check.Equal(354600L,catalog.QuoteUpgrade(equipment with{MinimumLevel=96,Rarity=3},0,LocalEquipmentCraftMethod.Reinforce).Gold);
        var forge=catalog.QuoteForge(equipment,7);
        Check.Equal(0L,forge.Gold);Check.Equal(3326u,forge.MaterialId);Check.Equal(124u,forge.MaterialCount);
        Check.Equal(92500,forge.FailureWeight);Check.Equal(1,forge.PenaltyType);
        Check.Equal(71u,catalog.QuoteForge(equipment,0).MaterialCount);
        Check.Equal((ushort)0,catalog.AmplificationBonus(0,1));Check.Equal((ushort)35,catalog.AmplificationBonus(10,4));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteUpgrade(equipment,31,LocalEquipmentCraftMethod.Reinforce));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteForge(equipment,8));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteForge(equipment with{TargetEquipmentSlot=14},0));
        var wisdom=catalog.FindEquipment(101040708)??throw new InvalidDataException("Actual wisdom sword crafting definition missing");
        Check.True(wisdom.CanRemodel);Check.Equal(1,wisdom.RemodelGroup);Check.True(!wisdom.CanReinforce);
        var stage0=catalog.QuoteUpgrade(wisdom,0,LocalEquipmentCraftMethod.Remodel);
        Check.Equal(921960L,stage0.Gold);Check.Equal(10313659u,stage0.MaterialId);Check.Equal(5u,stage0.MaterialCount);
        Check.Equal(35000,stage0.FailureWeight);Check.Equal(0,stage0.RemodelPenalties.Length);
        Check.Equal(3u,stage0.DestroyRewards[10313659]);
        var stage1=catalog.QuoteUpgrade(wisdom,1,LocalEquipmentCraftMethod.Remodel);
        Check.Equal(1028340L,stage1.Gold);Check.Equal(10u,stage1.MaterialCount);Check.Equal(55000,stage1.FailureWeight);
        Check.True(stage1.RemodelPenalties.SequenceEqual(new[]{(0,80000),(1,20000)}));
        var stage5=catalog.QuoteUpgrade(wisdom,5,LocalEquipmentCraftMethod.Remodel);
        Check.True(stage5.RemodelPenalties.SequenceEqual(new[]{(-1,50000),(0,50000)}));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteUpgrade(wisdom,31,LocalEquipmentCraftMethod.Remodel));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteUpgrade(equipment,0,LocalEquipmentCraftMethod.Remodel));
        for(int seed=0;seed<20;seed++)
        {
            var returns=catalog.DestructionRewards(equipment,seed);
            // This beamsword has a dedicated event-result triple; it overrides ordinary cube/soul returns.
            Check.Equal(60u,returns[10313057]);Check.Equal(1,returns.Count);
        }
        return Task.CompletedTask;
    }

    private static void UpgradeQuotes()
    {
        var rules=LocalEquipmentCraftCatalog.ParseUpgradeRules(UpgradeText(),"normal","synthetic-normal");
        var weapon=rules.Quote(Equipment(),10);
        Check.Equal(11000,weapon.FailureWeight);Check.Equal(2,weapon.PenaltyType);Check.Equal(3,weapon.PenaltyLoss);
        Check.Equal(3037u,weapon.MaterialId);Check.Equal(110u,weapon.MaterialCount);
        Check.Equal(142u,weapon.DestroyRewards[3243]); // attempted11: (11-1)^2*1.42f, truncated.
        Check.Equal("synthetic-normal",weapon.ResourceHash);
        var armor=rules.Quote(Equipment(14),10);
        Check.Equal(22000,armor.FailureWeight);Check.Equal(3,armor.PenaltyType);
        Check.Equal(0,armor.PenaltyLoss);
        // Float32 prices are rounded after type, rarity, and level weighting separately.
        Check.Equal(8L,rules.Quote(Equipment(),0).Gold);
        Check.Equal(6L,rules.Quote(Equipment(level:95,grade:2),0).Gold);
        Check.Equal(8L,rules.Quote(Equipment(14),0).Gold);
        Check.Equal(9L,rules.Quote(Equipment(24),0).Gold);
        Check.Equal(3,rules.Quote(Equipment(rarity:0),8).PenaltyType);
        Check.Equal(rules.Quote(Equipment(),18).Gold,rules.Quote(Equipment(),30).Gold);
        foreach(var equipment in new[]{Equipment(13),Equipment(11),Equipment(26),Equipment(level:101),Equipment(rarity:8),Equipment(grade:-1)})
            Check.Throws<InvalidDataException>(()=>rules.Quote(equipment,0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(Equipment(),31));
        Check.Equal(0,rules.Quote(Equipment(grade:1),10).DestroyRewards.Count);
    }

    private static void UpgradeMalformed()
    {
        string text=UpgradeText();
        foreach(string invalid in new[]{
            text.Replace(Row(0),string.Join(' ',Row(0).Split(' ').Take(19))),
            text+"[type]\n1\n",text.Replace("[type]\n","[type missing]\n"),
            text.Replace("`common` 8","`common` 8 `common` 9"),
            text.Replace("`common` 8","`unknown` 8"),
            text.Replace("[cost weight by upgrade level]\n0 1.1 1.3","[cost weight by upgrade level]\n0 1.1"),
            text.Replace("3037 10","-1 10"),text.Replace("3037 10","3037 10.5"),
            text.Replace(Row(0),Row(0).Replace("1000 2000","100001 2000")),
            text.Replace(Row(0),Row(0)+" garbage")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(invalid,"normal","bad"));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(text,"absent","bad"));
        string another="[table]\n[table type]\n`event` "+Row(0)+"\n[/table]\n";
        Check.Equal(31,LocalEquipmentCraftCatalog.ParseUpgradeRules(text+another,"normal","good").Rows.Length);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(text+another.Replace("`event`","`normal`"),"normal","bad"));
        string absentLevelCost=text[..text.IndexOf("[cost weight by upgrade level]",StringComparison.Ordinal)];
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(absentLevelCost,"normal","bad"));
        Check.Equal(7L,LocalEquipmentCraftCatalog.ParseUpgradeRules(absentLevelCost,"normal","good",true).Quote(Equipment(),0).Gold);
    }

    private static void ForgeQuotes()
    {
        var rules=LocalEquipmentCraftCatalog.ParseForgeRules(ForgeText(),"synthetic-forge");
        var first=rules.Quote(Equipment(),0);
        Check.Equal(0L,first.Gold);Check.Equal(3326u,first.MaterialId);Check.Equal(71u,first.MaterialCount);
        Check.Equal(0,first.FailureWeight);Check.Equal(1,first.PenaltyType);Check.Equal(0,first.PenaltyLoss);
        Check.Equal(0,first.DestroyRewards.Count);Check.Equal("synthetic-forge",first.ResourceHash);
        Check.Equal(75000,rules.Quote(Equipment(),7).FailureWeight);
        Check.Equal(124u,rules.Quote(Equipment(),7).MaterialCount);
        Check.Equal(50u,rules.Quote(Equipment(level:95,grade:50,rarity:3),0).MaterialCount);
        Check.Equal(71u,rules.Quote(Equipment(level:96,rarity:3),0).MaterialCount);
        Check.Equal(1u,rules.Quote(Equipment(level:95,grade:1,rarity:0),0).MaterialCount);
        foreach(var equipment in new[]{Equipment(14),Equipment(level:101),Equipment(grade:108),Equipment(level:95,grade:2)})
            Check.Throws<InvalidDataException>(()=>rules.Quote(equipment,0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(Equipment(),8));
    }

    private static void ForgeMalformed()
    {
        string text=ForgeText();
        foreach(string invalid in new[]{
            text.Replace("[separate upgrade max]\n8","[separate upgrade max]\n9"),
            text.Replace("2 1 10000 1","2 1 10001 1"),
            text.Replace("2 1 10000 1","2 1 10000 -1"),
            text.Replace("1 3326 1","1 3326 1 1 3326 2"),
            text.Replace("[item weights by grade 100lv]\n","[item weights by grade 100lv]\n96 0 1 "),
            text.Replace("[item weights by rarity]\n0.4","[item weights by rarity]\n0.4 0.4"),
            text.Replace("[table]\n","[table]\n1 "),text+"[level]\n8\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseForgeRules(invalid,"bad"));
    }

    private static void RemodelQuotes()
    {
        var rules=LocalEquipmentCraftCatalog.ParseRemodelRules(RemodelText(),"synthetic-remodel");
        var equipment=Equipment() with{CanRemodel=true,RemodelGroup=1};
        var first=rules.Quote(equipment,0);
        Check.Equal(120L,first.Gold);Check.Equal(3037u,first.MaterialId);Check.Equal(5u,first.MaterialCount);
        Check.Equal(35000,first.FailureWeight);Check.Equal(0,first.RemodelPenalties.Length);
        Check.Equal(3u,first.DestroyRewards[3037]);Check.Equal("synthetic-remodel",first.ResourceHash);
        var second=rules.Quote(equipment,1);
        Check.Equal(10u,second.MaterialCount);Check.Equal(55000,second.FailureWeight);
        Check.True(second.RemodelPenalties.SequenceEqual(new[]{(0,80000),(1,20000)}));
        var third=rules.Quote(equipment,2);
        Check.True(third.RemodelPenalties.SequenceEqual(new[]{(-1,50000),(0,50000)}));
        Check.Equal(5u,rules.Quote(equipment with{RemodelGroup=2},0).MaterialCount);
        Check.Throws<InvalidDataException>(()=>rules.Quote(equipment with{RemodelGroup=0},0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(equipment with{RemodelGroup=3},0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(equipment,3));
    }

    private static void RemodelMalformed()
    {
        string text=RemodelText();
        foreach(string invalid in new[]{
            text.Replace("35000 3037 5 0","100001 3037 5 0"),
            text.Replace("0 80000 1 20000","0 80000 1 20001"),
            text.Replace("0 80000 1 20000","-2 80000 1 20000"),
            text.Replace("55000 3037 10 2","55000 3037 10 9"),
            text.Replace("[group key index]\n1","[group key index]\n9"),
            text.Replace("2 35000 3037 5 0","2 35000"),
            text+"[table for remodel]\n1 35000 3037 5 0\n[/table for remodel]\n",
            text.Replace("[cost weight by upgrade level]\n0 1 1","[cost weight by upgrade level]\n0 1")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseRemodelRules(invalid,"bad"));
    }

    private static string RemodelText()=>"[table for remodel]\n"+
        "1 35000 3037 5 0 55000 3037 10 2 0 80000 1 20000 85000 3037 24 2 -1 50000 0 50000\n[/table for remodel]\n"+
        "[table for remodel]\n2 35000 3037 5 0\n[/table for remodel]\n"+
        "[remodel group info]\n[remodel group]\n[group key index]\n1\n[item break bonus]\n3037 3\n[/remodel group]\n"+
        "[remodel group]\n[group key index]\n2\n[item break bonus]\n3038 4\n[/remodel group]\n[/remodel group info]\n"+
        "[notice]\n5\n[type]\n1.2 0 1 1 1 1 1 1 1 1 1 1 1\n"+
        "[cost weights by rarity]\n1 1 1 1 1 1 1 1\n[cost weights by rarity 100lv]\n1 1 1 1 1 1 1 1\n"+
        "[cost]\n0 1 1\n[cost 100lv]\n100 100 100 100 100\n"+
        "[cost weight by upgrade level]\n0 1 1 1 1 1 5 1 1\n";

    private static void Destruction()
    {
        var rules=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText(),"[rate]\n500 300 200\n",PiecesText());
        var definition=rules.Prepare(Equipment(rarity:6),"[value]\n10000\n");
        var random=new SequenceRandom([1,200000,0,400000,400000,50000]);
        var rewards=definition.Roll(random);
        Check.Equal(75u,rewards[3037]);Check.Equal(5u,rewards[11]);Check.Equal(4u,rewards[12]);Check.Equal(3,rewards.Count);
        Check.True(random.Bounds.SequenceEqual(new[]{2,1000000,1000000,1000000,1000000,1000000}));
        var excluded=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText().Replace("[exclude additional result expand]\n","[exclude additional result expand]\n100\n"),"[rate]\n500 300 200\n",PiecesText())
            .Prepare(Equipment(rarity:6),"[value]\n10000\n").Roll(new Random(1));
        Check.True(!excluded.ContainsKey(12));
        foreach(string suffix in new[]{"[impossible contents]\n`[disjoint]`\n","[attach type]\n`[trade delete]`\n"})
        {
            var prohibited=rules.Prepare(Equipment(rarity:6),"[value]\n10000\n"+suffix);
            Check.Equal(0,prohibited.Roll(new Random(1)).Count);
            Check.Equal(1,prohibited.CapacityOptions().Length);Check.Equal(0,prohibited.CapacityOptions()[0].Count);
        }
        var options=definition.CapacityOptions();Check.Equal(2,options.Length);
        Check.True(options.All(option=>option[3037]==75 && option[12]==4 && option.Count==3));
        Check.True(options.Any(option=>option.GetValueOrDefault(10u)==5 && !option.ContainsKey(11)));
        Check.True(options.Any(option=>option.GetValueOrDefault(11u)==5 && !option.ContainsKey(10)));
        var noSoul=definition with {SuppressSoul=true};Check.True(noSoul.CapacityOptions().All(option=>!option.ContainsKey(12)));
        var noAdditional=definition with {Row=definition.Row with {Additional=[]}};
        Check.Equal(1,noAdditional.CapacityOptions().Length);Check.Equal(2,noAdditional.CapacityOptions()[0].Count);
        var normalOnly=definition with {Row=definition.Row with {AdditionalGreatChance=0,AdditionalNormalChance=0}};
        Check.True(normalOnly.CapacityOptions().All(option=>option.GetValueOrDefault(10u)+option.GetValueOrDefault(11u)==2));
        var greatOnly=definition with {Row=definition.Row with {AdditionalGreatChance=100,NormalDivisor=1}};
        Check.True(greatOnly.CapacityOptions().All(option=>option.GetValueOrDefault(10u)+option.GetValueOrDefault(11u)==5));
        var noSoulChance=definition with {Row=definition.Row with {SoulNormalChance=0}};
        Check.True(noSoulChance.CapacityOptions().All(option=>!option.ContainsKey(12)));
        var noGreatSoul=definition with {Row=definition.Row with {SoulGreatChance=0}};
        Check.True(noGreatSoul.CapacityOptions().All(option=>option[12]==3));
        var sharedIdentity=definition with {Row=definition.Row with {Additional=[3037],SoulId=3037}};
        Check.Equal(84u,sharedIdentity.CapacityOptions()[0][3037]);Check.Equal(1,sharedIdentity.CapacityOptions()[0].Count);
        for(int seed=0;seed<20;seed++)
        {
            var first=definition.Roll(new Random(seed));var second=definition.Roll(new Random(seed));
            Check.True(first.Count==second.Count && first.All(p=>second.GetValueOrDefault(p.Key)==p.Value));
            Check.True(options.Any(option=>first.All(pair=>option.GetValueOrDefault(pair.Key)>=pair.Value)));
        }
    }
    private static void DestructionRestrictions()
    {
        const string price="[rate]\n500 300 200\n";
        string specific="[particular item]\n[input index]\n100\n[output index]\n3333 1000 7\n[/particular item]\n";
        var fixedRule=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText()+specific,price,PiecesText());
        var fixedDefinition=fixedRule.Prepare(Equipment(),"[value]\n10000\n");
        Check.Equal(7u,fixedDefinition.Roll(new Random(1))[3333]);
        Check.Equal(1,fixedDefinition.CapacityOptions().Length);Check.Equal(7u,fixedDefinition.CapacityOptions()[0][3333]);
        Check.Equal(1,fixedDefinition.CapacityOptions()[0].Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText()+specific.Replace("1000 7","999 7"),price,PiecesText())
            .Prepare(Equipment(),"[value]\n10000\n"));
        var epicPieces=PiecesText().Replace("999 900","100 900");
        var epicRule=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText(),price,epicPieces);
        var epic=epicRule.Prepare(Equipment(),"[value]\n10000\n");
        Check.Equal(75u,epic.Roll(new Random(1))[3037]);
        Check.True(!epic.Roll(new Random(1)).ContainsKey(900));
        Check.True(epic.CapacityOptions().All(option=>option[3037]==75 && !option.ContainsKey(900)));
        var pieceOnly=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText()
            +specific.Replace("3333","900"),price,epicPieces).Prepare(Equipment(),"[value]\n10000\n");
        Check.Equal(0,pieceOnly.Roll(new Random(1)).Count);
        Check.Equal(0,pieceOnly.CapacityOptions()[0].Count);
        foreach(string invalid in new[]{DestructionText().Replace("3037 3037 3037","3038 3037 3037"),
            DestructionText().Replace("[cube creation const]\n100","[cube creation const]\n0"),
            DestructionText().Replace("[additional result]\n","[additional result]\n1 "),
            DestructionText().Replace("20 50 25 20","20 50 101 20"),
            DestructionText()+specific.Replace("[/particular item]","")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseDestructionRules(invalid,price,PiecesText()));
    }
    private sealed class SequenceRandom(int[] values):Random
    {
        private int _at;internal List<int> Bounds{get;}=[];
        public override int Next(int maximum){Bounds.Add(maximum);int value=values[_at++];Check.True(value>=0 && value<maximum);return value;}
    }
    private static string PiecesText()=>"[equipment piece drop info]\n[piece list]\n999 900\n[/piece list]\n[/equipment piece drop info]\n";
    private static string DestructionText()=>"[cube index]\n`[no element]` 3037 3037 3037 3037 3037 3037 3037 3037 3037 3037\n"+
        "[cube creation const]\n100 1.5 1.5 1.5 1.5 1.5 1.5 1.5 1.5\n[additional result]\n0 0 0 0 0 0 2 10 11 0\n"+
        "[additional result const]\n0 0 0 0 0 0 20 50 25 20 0\n[additional result expand]\n0 0 0 0 0 0 1 12 0\n"+
        "[additional result expand const]\n0 0 0 0 0 0 40 10 50 0\n[exclude additional result expand]\n[event result]\n";

    private static string Row(int index)
    {
        string[] values=Enumerable.Repeat("0",24).ToArray();
        values[0]="0.125";values[8]=((index+1)*1000).ToString(CultureInfo.InvariantCulture);
        values[9]=((index+1)*2000).ToString(CultureInfo.InvariantCulture);
        values[10]="2";values[11]="3";values[12]="3";values[13]="0";
        values[14]="3037";values[15]=((index+1)*10).ToString(CultureInfo.InvariantCulture);
        return string.Join(' ',values);
    }
    internal static string UpgradeText()=>"[table]\n[table type]\n`normal` "+string.Join(' ',Enumerable.Range(0,31).Select(Row))+"\n[/table]\n"+
        "[notice]\n12\n[cost weights by rarity]\n1 1 1 1 1.3 1 1 1\n[cost weights by rarity 100lv]\n1 1 1 1 1.4 1 1 1\n"+
        "[type]\n1.2 0 1 1 1 1 1 1 1 1 1 1 1\n[cost]\n0 2 3\n[cost 100lv]\n4 4 4 4 4\n"+
        "[destroy level by rarity]\n`common` 8\n[disjoint bonus item]\n3243\n[equip level const]\n2\n"+
        "[upgrade failed bonus weight by rarity]\n`epic` 1.42\n[upgrade const for bonus item count]\n1\n[correction grade by rarity]\n`epic` 1\n"+
        "[cost weight by upgrade level]\n0 1.1 1.3 18 16 16\n";
    internal static string ForgeText()=>"[table]\n2 1 10000 1 3 2 5000 1.11 4 3 5000 1.21 6 4 3000 1.32 8 5 3000 1.42 13 9 1500 1.53 18 12 1500 1.63 25 18 2500 1.74\n"+
        "[separate upgrade max]\n8\n[level]\n8\n[item weights by grade]\n1 3326 1 50 3326 40\n"+
        "[item weights by grade 100lv]\n96 3326 51 100 3326 51\n[item weights by rarity]\n0.4 0.7 1 1.25 1.4 1.1 1.3 1.4\n"+
        "[item weights by rarity 100lv]\n0.4 0.7 1 1.4 1.4 1.1 1.4 1.4\n";
    private static void SacredAmplifyProtectionResource()
    {
        const uint sacredId=LocalEquipmentCraftCatalog.SacredAmplifyProtectionTemplateId,ordinaryId=490705412;
        const string sacredText="[name]\n`<13::chn_name_10007370>`\n[explain]\n`<13::chn_explain_10007370>`\n[grade]\n1\n[rarity]\n1\n"
            +"[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[minimum level]\n1\n[weight]\n1\n"
            +"[icon]\n`Item/stackable/material.img` 452\n[stackable type]\n`[material]` 0\n[move wav]\n`PAPER_TOUCH`\n"
            +"[action type]\n`[amplify protect equipment]`\n[/action type]\n";
        const string ordinaryText="[name]\n`装备增幅保护券`\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n"
            +"[minimum level]\n1\n[weight]\n1\n[stackable type]\n`[material]` 0\n[action type]\n`[amplify protect equipment]`\n[/action type]\n";
        var texts=new Dictionary<string,string>
        {
            ["etc/upgrade.etc"]=UpgradeText(),
            ["etc/amplifyupgrade.etc"]=UpgradeText().Replace("`normal`","`amplify`",StringComparison.Ordinal)
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n",
            ["etc/upgrade_separate.etc"]=ForgeText(),["etc/upgrade_remodel.etc"]=RemodelText(),
            ["etc/disjoint.etc"]=DestructionText(),["equipment/pricetable.tbl"]="[rate]\n500 300 200\n",
            ["etc/epicpieceinfo.etc"]=PiecesText(),
            ["etc/goldlimitbylevel.etc"]="[gold limit from level]\n"+string.Join(' ',Enumerable.Range(0,101).Select(lv=>$"{lv} 1000000000"))+"\n[/gold limit from level]\n",
            ["stackable/sacred.stk"]=sacredText,["stackable/ordinary.stk"]=ordinaryText
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["equipment"]=new Dictionary<long,string>(),
            ["stackable"]=new Dictionary<long,string>{[sacredId]="stackable/sacred.stk",[ordinaryId]="stackable/ordinary.stk"}
        };
        Check.True(LocalEquipmentCraftCatalog.TicketTemplateIds.Contains(sacredId));
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);
        catalog.Prepare([sacredId,ordinaryId]);
        var sacred=catalog.FindProtectionTicket(sacredId)!;
        Check.Equal(LocalEquipmentCraftMethod.Amplify,sacred.Method);Check.True(sacred.PreserveLevelOnFailure);
        Check.True(catalog.TemplateIds.Contains(sacredId));
        var ordinary=catalog.FindProtectionTicket(ordinaryId)!;
        Check.Equal(LocalEquipmentCraftMethod.Amplify,ordinary.Method);Check.True(!ordinary.PreserveLevelOnFailure);

        // Ordinary item template, player mail, player trade and auction all treat 10007370 as freely tradable:
        var template=LocalPvfItemTemplates.Parse(sacredId,false,sacredText,sacred.ResourceHash);
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);Check.Equal((ushort)176,template.LastBagSlot);
        var mail=LocalPlayerMailPolicy.Parse(texts,indices,new SingleTemplate(template));
        mail.Prepare([sacredId]);
        var mailPolicy=mail.Attachment(sacredId)!;
        Check.Equal(LocalMailAttachmentRule.Free,mailPolicy.Rule);Check.True(!mailPolicy.LifetimeRestricted);
        var auctionPerm=LocalAuctionItemCatalog.ParsePermission(sacredId,sacredText,sacred.ResourceHash);
        Check.Equal(LocalMailAttachmentRule.Free,auctionPerm.Rule);Check.True(!auctionPerm.LifetimeRestricted);Check.Equal(0,auctionPerm.TradeLimit);
        var asset=new LocalItemAsset(Guid.NewGuid(),template,2,0,121,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        Check.True(LocalPlayerTradeRules.OfferRejection(asset,1,mail,1_700_000_000) is null);
        LocalAuctionItemRules.RequireTradable(asset,new SingleAuctionPolicy(mail,auctionPerm),1_700_000_000);

        // Tampering 10007370 binding, trade limit or action kind must reject protection registration:
        foreach(string invalid in new[]{
            sacredText.Replace("`[free]`","`[account]`"),
            sacredText+"[trade limit]\n1 `[account]`\n",
            sacredText.Replace("`[amplify protect equipment]`","`[protect equipment]`")})
        {
            texts["stackable/sacred.stk"]=invalid;
            var rejected=LocalEquipmentCraftCatalog.Parse(texts,indices);rejected.Prepare([sacredId]);
            Check.True(rejected.FindProtectionTicket(sacredId) is null);
        }
    }
    private sealed class SingleTemplate(LocalItemTemplate template) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
    }
    private sealed class SingleAuctionPolicy(ILocalPlayerMailPolicy mail,LocalAuctionItemPermission permission) : ILocalAuctionPolicy
    {
        public long GoldAmount(uint templateId)=>0;
        public long GoldCarryLimit(byte level)=>mail.GoldCarryLimit(level);
        public long ItemWeight(uint templateId)=>mail.ItemWeight(templateId);
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)=>mail.Attachment(templateId);
        public LocalItemTemplate? TradeTemplate(uint templateId)=>mail.TradeTemplate(templateId);
        public LocalAuctionItemPermission? AuctionAttachment(uint templateId)=>templateId==permission.TemplateId?permission:null;
    }

    private static Task ActualSacredAmplifyProtection()
    {
        string? candidate=Environment.GetEnvironmentVariable("S9A1_SACRED_PROTECT_CANDIDATE");
        string pvf=string.IsNullOrWhiteSpace(candidate)?Path.Combine(Program.ExternalFixtures,"Script.pvf"):candidate;
        string profile=Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json");
        if(!File.Exists(profile))profile=Path.Combine(Program.ExternalFixtures,"Client100Profile.json");
        using var provider=new PvfResourceProvider(pvf,profile);
        const uint sacredId=LocalEquipmentCraftCatalog.SacredAmplifyProtectionTemplateId;
        var catalog=new LocalEquipmentCraftCatalog(provider);
        catalog.Prepare(LocalEquipmentCraftCatalog.TicketTemplateIds);
        var protection=catalog.FindProtectionTicket(sacredId);
        Check.True(protection is not null,"Sacred amplify protection ticket10007370 must load from PVF");
        Check.Equal(LocalEquipmentCraftMethod.Amplify,protection!.Method);
        Check.True(protection.PreserveLevelOnFailure);
        Check.True(catalog.TemplateIds.Contains(sacredId));
        var items=new LocalPvfItemTemplates(provider);
        items.Prepare(catalog.TemplateIds);
        var template=items.Get(sacredId);
        Check.True(template is {Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176},"Sacred ticket must prepare as ordinary material stackable");
        var mail=new LocalPlayerMailPolicy(provider,items);
        mail.Prepare([sacredId]);
        var mailPerm=mail.Attachment(sacredId);
        Check.True(mailPerm is {Rule:LocalMailAttachmentRule.Free,LifetimeRestricted:false});
        var auction=new LocalAuctionCatalog(provider,mail);
        auction.Prepare([sacredId]);
        var auctionPerm=auction.AuctionAttachment(sacredId);
        Check.True(auctionPerm is {Rule:LocalMailAttachmentRule.Free,LifetimeRestricted:false,TradeLimit:0});
        Check.True(auction.ItemInfo(sacredId) is not null);
        var asset=new LocalItemAsset(Guid.NewGuid(),template!,3,0,121,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        Check.True(LocalPlayerTradeRules.OfferRejection(asset,1,mail,1_700_000_000) is null);
        LocalAuctionItemRules.RequireTradable(asset,auction,1_700_000_000);
        if(!string.IsNullOrWhiteSpace(candidate))
        {
            string path=provider.ReadCommerceIndex("stackable").Entries[sacredId];
            string text=provider.ReadText(path,1024*1024);
            Check.True(text.Contains("不会掉落增幅等级",StringComparison.Ordinal),"Patched candidate PVF must carry updated sacred explain text");
        }
        return Task.CompletedTask;
    }

    private static async Task ActualUnsealedTitleEnchant()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        const uint titleId=400330325,beadId=490708036;
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([titleId,beadId]);
        var items=new LocalPvfItemTemplates(provider);
        string titlePath=provider.ReadCommerceIndex("equipment").Entries[titleId];
        string beadPath=provider.ReadCommerceIndex("stackable").Entries[beadId];
        items.RegisterGiftTemplates([
            LocalPvfGiftItemTemplates.Parse(titleId,true,provider.ReadText(titlePath,1024*1024),provider.Probe(titlePath).Sha256),
            LocalPvfGiftItemTemplates.Parse(beadId,false,provider.ReadText(beadPath,1024*1024),provider.Probe(beadPath).Sha256)]);
        await using var f=await QuestCinematicTests.Fixture.Create("actual-unsealed-title-enchant");
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(items.Get(titleId)!,1,DateTimeOffset.UtcNow,123456),
             LocalGiftBoxRules.Grant(items.Get(beadId)!,2,DateTimeOffset.UtcNow)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var title=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==titleId);
        Check.True(title.Template.InitialSealed&&title.Attributes.Binding==1);
        var equip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,new(1,0,title.Slot,titleId,1,3,13,0,0,uint.MaxValue,0,0));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,equip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        ushort beadSlot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==beadId).Slot;
        var wornPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,new(2,LocalEquipmentCraftMethod.Enchant,3,13,0,SourceSlot:beadSlot),catalog,items,0);
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,wornPlan.Assets,catalog,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.True(f.Assets.Worn.Single(x=>x.Slot==13).Attributes.Enchantment>0||f.Assets.Worn.Single(x=>x.Slot==13).Attributes.TitleEnchant is not null);
        var unequip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,new(3,0,12,0,1,3,13,titleId,0,uint.MaxValue,0,0));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,unequip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var bagPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,new(4,LocalEquipmentCraftMethod.Enchant,0,12,0,SourceSlot:beadSlot),catalog,items,0);
        using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,bagPlan.Assets,catalog,items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.True(!LocalItemRules.All(f.Assets).Any(x=>x.Template.TemplateId==beadId));
    }
}
