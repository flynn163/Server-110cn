using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ExperienceItemResourceTests
{
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Effect="[increase status type]\n`[expUp]` 200000\n[/increase status type]\n";
    private static string Text(string effect=Effect)=>
        "[name]\n`Synthetic direct EXP item`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
        +"[attach type]\n`[trade]`\n[stackable type]\n`[etc]` 0\n[item group name]\n`potion`\n[stack limit]\n1000\n"+effect;
    private static LocalItemTemplate Acquire(string text,uint id=9_100_001)=>LocalPvfGiftItemTemplates.Parse(id,false,text,Hash);
    private static LocalExperienceItemDefinition Parse(string text)=>LocalExperienceItemResources.Parse(Acquire(text),text);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Direct EXP resource fixed percent inclusive table and complete acquisition identity",Definitions);
        yield return("Direct EXP resource purchase metadata event professions and frozen lifetimes",Qualifications);
        yield return("110 mastery capsule exact PVF contract registers independently of template identity",MasteryCapsule);
        yield return("110 SP and TP skill books register with native etc 1 and 8 metadata and match GM templates",SkillPointBooks);
        yield return("110 direct EXP registers split known restrictions and empty legacy expiry flag",Client110LegacyQualifications);
        yield return("Direct EXP resource rejects unknown effects malformed blocks and unsupported qualifications",RejectedDefinitions);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Direct EXP actual PVF all111 registered templates preserve 80fixed 20percent 11table and qualifications",ActualResources);
    }

    private static Task Definitions()
    {
        var fixedItem=Parse(Text());Check.Equal(LocalExperienceItemKind.Fixed,fixedItem.Kind);Check.Equal(200000u,fixedItem.Value);
        Check.True(fixedItem.Bands.IsEmpty);Check.Equal((byte)1,fixedItem.Template.MinimumLevel);Check.Equal((byte)99,fixedItem.MaximumLevel);
        Check.Equal(ushort.MaxValue,fixedItem.Template.UsableJobs);Check.Equal((ushort)0,fixedItem.ImpossibleJobs);
        Check.True(fixedItem.Template.PvfGiftItem);Check.Equal(Hash,fixedItem.Template.ResourceHash);
        Check.Equal(0u,fixedItem.CooldownMilliseconds);Check.True(fixedItem.CooldownGroup is null);Check.True(fixedItem.UsablePlaces.IsEmpty);
        var percent=Parse(Text(Effect.Replace("[expUp]` 200000","[expUpByPercent]` 3",StringComparison.Ordinal)));
        Check.Equal(LocalExperienceItemKind.Percent,percent.Kind);Check.Equal(3u,percent.Value);Check.True(percent.Bands.IsEmpty);
        var table=Parse(Text(Effect.Replace("[expUp]` 200000","[expUpByTable]` 1 20 104000 21 99 824000",StringComparison.Ordinal)));
        Check.Equal(LocalExperienceItemKind.Table,table.Kind);Check.Equal(0u,table.Value);
        Check.True(table.Bands.SequenceEqual(new[]{new LocalExperienceBand(1,20,104000),new LocalExperienceBand(21,99,824000)}));
        string bounded=Text()+"[maximum level]\n22\n[cool time]\n1000\n[cooltime group]\n0\n"
            +"[action usable place]\n`[village]` `[seria room]` `[dungeon]`\n[/action usable place]\n";
        var qualified=Parse(bounded);Check.Equal((byte)22,qualified.MaximumLevel);Check.Equal(1000u,qualified.CooldownMilliseconds);
        Check.Equal(0u,qualified.CooldownGroup!.Value);Check.True(qualified.UsablePlaces.SequenceEqual(new[]{"village","seria room","dungeon"}));
        var acquired=Acquire(Text());var frozen=new LocalExperienceItemResources();Check.True(frozen.Prepare(acquired,Text()));
        Check.True(ReferenceEquals(acquired,frozen.GetExperienceItem(acquired.TemplateId)!.Template));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {PvfGiftItem=false},Text()));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {MinimumLevel=2},Text()));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {StackLimit=999},Text()));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {FirstBagSlot=121},Text()));
        return Task.CompletedTask;
    }

    private static Task Qualifications()
    {
        const string purchase="[need material]\n10315309 20\n[/need material]\n[purchase limit]\n`account` `weekly` 5\n[/purchase limit]\n";
        var ordinary=Parse(Text());var purchased=Parse(Text()+purchase);
        // The native purchase price reader owns these fields; no per-use cost enters this definition.
        Check.Equal(ordinary.Kind,purchased.Kind);Check.Equal(ordinary.Value,purchased.Value);
        Check.Equal(ordinary.Template,purchased.Template);Check.Equal(ordinary.MaximumLevel,purchased.MaximumLevel);
        Check.Equal(ordinary.CooldownMilliseconds,purchased.CooldownMilliseconds);Check.True(purchased.UsablePlaces.IsEmpty);
        foreach(string category in new[]{"","`event`"})
        {
            string metadata="[item category]\n"+category+"\n[/item category]\n"
                +"[impossible contents]\n`hardcore mode` `charac cargo` `ban redeemitem`\n[/impossible contents]\n[display exp up info]\n1\n";
            Check.Equal(200000u,Parse(Text()+metadata).Value);
        }
        string[] jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
            "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
        for(int i=0;i<jobs.Length;i++)
        {
            var job=Parse(Text().Replace("`[all]`","`["+jobs[i]+"]`",StringComparison.Ordinal)
                +"[impossible jobs]\n`"+jobs[i]+"`\n[/impossible jobs]\n");
            Check.Equal((ushort)(1<<i),job.Template.UsableJobs);Check.Equal((ushort)(1<<i),job.ImpossibleJobs);
        }
        foreach(string lifetime in new[]{"[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n7\n","[daily delete item]\n1\n"})
        {
            string text=Text()+lifetime;var item=Parse(text);var source=item.Template;
            Check.True(source.PvfGiftItem);Check.Equal(200000u,item.Value);
            if(lifetime.StartsWith("[expiration date]",StringComparison.Ordinal))
            {
                Check.Equal(1922220000L,source.ResourceExpiration!.Value);
                Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(source with {ResourceExpiration=1922220001L},text));
            }
            else if(lifetime.StartsWith("[usable period]",StringComparison.Ordinal))
            {
                Check.Equal(604800u,source.RelativeLifetimeSeconds);
                Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(source with {RelativeLifetimeSeconds=86400},text));
            }
            else
            {
                Check.True(source.DailyDeletion);
                Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(source with {DailyDeletion=false},text));
            }
        }
        return Task.CompletedTask;
    }

    private static Task MasteryCapsule()
    {
        const string text="[name]\n`Synthetic mastery capsule`\n[explain]\n`Synthetic`\n[grade]\n1\n[rarity]\n3\n"
            +"[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n-1\n[maximum level]\n110\n"
            +"[icon]\n`synthetic.img` 1\n[stackable type]\n`[etc]` 0\n[item group name]\n`potion`\n[move wav]\n`POTION_TOUCH`\n"
            +"[increase status type]\n`[honorExpUp]` 50000000\n[/increase status type]\n";
        var template=Acquire(text,10327272);
        var catalog=new LocalExperienceItemResources();
        Check.True(!catalog.Prepare(template,text));
        Check.True(!catalog.Prepare(template,text+"[unknown effect]\n1\n",isClient110:true));
        Check.True(!catalog.Prepare(template,text.Replace("50000000","4294967296",StringComparison.Ordinal),isClient110:true));
        Check.True(catalog.Prepare(template,text,isClient110:true));
        var definition=catalog.GetExperienceItem(template.TemplateId)!;
        Check.Equal(LocalExperienceItemKind.Mastery,definition.Kind);
        Check.Equal(50_000_000u,definition.Value);
        Check.True(definition.NativeBook);
        Check.Equal((byte)110,definition.MaximumLevel);
        return Task.CompletedTask;
    }

    private static Task SkillPointBooks()
    {
        foreach(var (id,stackableType,minLevel,expectedKind,expectedValue) in new (uint,string,byte,LocalExperienceItemKind,uint)[]
        {
            (1031,"`[etc]` 8",1,LocalExperienceItemKind.SkillPoint,5),
            (1038,"`[etc]` 1",1,LocalExperienceItemKind.SkillPoint,20),
            (1204,"`[etc]` 8",50,LocalExperienceItemKind.TraitPoint,1),
            (1205,"`[etc]` 8",50,LocalExperienceItemKind.TraitPoint,5)
        })
        {
            string text="[name]\n`Synthetic skill book`\n[explain]\n`Synthetic`\n[grade]\n1\n[attach type]\n`[trade]`\n[rarity]\n3\n"
                +$"[weight]\n10\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n{minLevel}\n[stack limit]\n1000\n"
                +$"[icon]\n`Item/IconMaterial2.img` 57\n[field image]\n`Item/FieldImage.img` 31\n[stackable type]\n{stackableType}\n"
                +"[price]\n10\n[move wav]\n`BOOK_TOUCH`\n[use wav]\n`SP_UP_ITEM`\n";
            var gmTemplate=LocalPvfItemTemplates.ParseGm(id,false,text,Hash)!;
            var giftTemplate=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,text,Hash,isClient110:true);
            Check.True(LocalItemRules.SameBoxSourceTemplate(gmTemplate,giftTemplate));
            Check.Equal(minLevel,giftTemplate.MinimumLevel);
            var catalog=new LocalExperienceItemResources();
            Check.True(!catalog.Prepare(gmTemplate,text,isClient110:false));
            Check.True(!catalog.Prepare(gmTemplate,text+"[unknown effect]\n1\n",isClient110:true));
            Check.True(catalog.Prepare(gmTemplate,text,isClient110:true));
            var definition=catalog.GetExperienceItem(id)!;
            Check.Equal(expectedKind,definition.Kind);
            Check.Equal(expectedValue,definition.Value);
            Check.True(definition.NativeBook);
            Check.Equal((byte)110,definition.MaximumLevel);
        }
        return Task.CompletedTask;
    }

    private static Task Client110LegacyQualifications()
    {
        const string first="[impossible contents]\n`gift` `hardcore mode`\n[/impossible contents]\n";
        const string second="[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n";
        string percent=Text(Effect.Replace("[expUp]` 200000","[expUpByPercent]` 10",StringComparison.Ordinal));
        foreach(var (id,material) in new (uint,uint)[]{(490013628,490013621),(490028689,490031795)})
        {
            string text=percent.Replace("[minimum level]\n1\n","[minimum level]\n70\n",StringComparison.Ordinal)
                +"[maximum level]\n109\n[cool time]\n1000\n[weekly delete item]\n4\n"
                +$"[need material]\n{material} 5\n[/need material]\n[purchase limit]\n`account` `weekly` 10\n[/purchase limit]\n"
                +first+second;
            var template=Acquire(text,id);
            var catalog=new LocalExperienceItemResources();
            Check.True(catalog.Prepare(template,text,isClient110:true));
            var item=catalog.GetExperienceItem(id)!;
            Check.Equal(LocalExperienceItemKind.Percent,item.Kind);
            Check.Equal(10u,item.Value);
            Check.Equal((byte)109,item.MaximumLevel);
            Check.Equal(1000u,item.CooldownMilliseconds);
            Check.True(item.Template.WeeklyDeletionDay.HasValue);
            Check.True(!catalog.Prepare(template,text.Replace("`ban redeemitem`","`unknown restriction`",StringComparison.Ordinal),isClient110:true));
            Check.True(!catalog.Prepare(template,text+Effect,isClient110:true));
        }
        var ordinary=Acquire(percent+first);
        Check.True(!new LocalExperienceItemResources().Prepare(ordinary,percent+first+second));
        foreach(string invalid in new[]{percent+first+second.Replace("[/impossible contents]","",StringComparison.Ordinal),
            percent+first.Replace("[/impossible contents]","",StringComparison.Ordinal)+second+"[/impossible contents]\n",
            percent+"[/impossible contents]\n"+first,
            percent+first+second+"1\n"})
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(ordinary,invalid,isClient110:true));

        string legacy=Text(Effect.Replace("[expUp]` 200000","[expUpByPercent]` 2",StringComparison.Ordinal))
            +"[maximum level]\n84\n[expiration date]\n`2014-10-01 00:00:00`\n";
        const string flag="[usable expired item]\n";
        var old=Acquire(legacy,10096276);
        var definition=LocalExperienceItemResources.Parse(old,legacy+flag,isClient110:true);
        Check.Equal((byte)84,definition.MaximumLevel);
        Check.Equal(2u,definition.Value);
        Check.Equal(old.ResourceExpiration,definition.Template.ResourceExpiration);
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(old,legacy+flag+"1\n",isClient110:true));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(old,legacy+flag+flag,isClient110:true));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(old,legacy+flag));
        return Task.CompletedTask;
    }

    private static Task RejectedDefinitions()
    {
        var acquired=Acquire(Text());
        foreach(string effect in new[]{"[expUp]` 0","[expUp]` -1","[expUp]` 2147483648","[expUp]` 4294967296",
            "[expUp]` 1 2","[expUpByPercent]` 0","[expUpByPercent]` 1 2","[expPercentUp]` 50",
            "[levelUpByTable]` 1 99 100","[expUpByCrackOfDimension]` 1","[petExpUp]` 100",
            "[expUpByTable]` 1 20","[expUpByTable]` 0 20 1","[expUpByTable]` 20 1 1",
            "[expUpByTable]` 1 101 1","[expUpByTable]` 1 20 1 20 99 2","[expUpByTable]` 21 99 1 1 20 2",
            "[expUpByTable]` 1 99 0","[expUpByTable]` 1 99 2147483648"})
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired,
                Text(Effect.Replace("[expUp]` 200000",effect,StringComparison.Ordinal))));
        foreach(string invalid in new[]{Text(""),Text()+Effect,Text().Replace("[/increase status type]\n","",StringComparison.Ordinal),
            Text().Replace("[/usable job]\n","",StringComparison.Ordinal),Text()+"[increase status type]\n[/increase status type]\n",
            Text().Replace("[/increase status type]\n","[/increase status type]\n1\n",StringComparison.Ordinal),
            Text()+"[action type]\n`[jumping lv]`\n[/action type]\n",Text()+"[stat change]\n`+` 10 `attack`\n[/stat change]\n",
            Text()+"[unknown use qualification]\n1\n",Text()+"[maximum level]\n0\n",Text()+"[maximum level]\n101\n",
            Text()+"[maximum level]\n99\n[maximum level]\n99\n",Text()+"[display exp up info]\n2\n",
            Text()+"[item category]\n`disible limit dungeon`\n[/item category]\n",
            Text()+"[impossible contents]\n`raid dungeon`\n[/impossible contents]\n",
            Text()+"[impossible jobs]\n`unknown profession`\n[/impossible jobs]\n",
            Text()+"[impossible jobs]\n`mage` `mage`\n[/impossible jobs]\n",
            Text()+"[action usable place]\n`[unknown scene]`\n[/action usable place]\n",
            Text()+"[need material]\n10315309\n[/need material]\n",Text()+"[need material]\n10315309 0\n[/need material]\n",
            Text()+"[need material]\n10315309 20\n",Text()+"[purchase limit]\n`account` `weekly` 0\n[/purchase limit]\n",
            Text()+"[purchase limit]\n`account` `daily` 5\n[/purchase limit]\n",
            Text().Replace("`[etc]` 0","`[etc]` 1",StringComparison.Ordinal)})
        {
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired,invalid));
            var catalog=new LocalExperienceItemResources();Check.True(!catalog.Prepare(acquired,invalid));
            Check.True(catalog.GetExperienceItem(acquired.TemplateId) is null);
        }
        foreach(string invalid in new[]{Text()+Effect,Text()+"[action type]\n`[jumping lv]`\n[/action type]\n",
            Text()+"[action usable place]\n`[unknown scene]`\n[/action usable place]\n"})
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired,invalid,isClient110:true));
        return Task.CompletedTask;
    }

    // Registered ordinary direct-EXP family in the reviewed 6D379111... PVF, not an ID-based production allowlist.
    private static readonly uint[] ActualIds=
    [
        10012130,10013004,10013005,10013010,10013011,10013012,10013013,10013014,10013015,
        10013017,10013018,10013019,10013020,10013021,10013022,10013023,10013024,10013025,10013026,
        10013027,10013028,10013029,10013030,10013031,10013032,10013033,10013034,10013035,10013036,
        10013037,10013038,10013039,10013040,10013041,10013042,10013043,10013044,10013045,10013046,
        10013047,10013048,10013049,10013050,10013051,10013052,10013053,10013054,10013055,10013056,
        10013057,10013058,10013059,10013060,10013061,10013062,10013063,10013064,10015014,10015134,
        10015199,10095994,10095995,10095996,10147584,10304327,10306593,10313510,10313511,10313605,
        10313706,10314692,10314971,10314972,10314973,10314974,10315098,10315259,10315402,10316244,
        10316245,10316565,10316570,10316571,10317144,10317992,10317993,10318842,10319517,10319770,
        10319771,490707265,2683276,690001552,690001553,690001554,2749682,10002954,10004614,10004615,
        10004673,10004674,10005054,10005055,10005056,10005057,2749909,10002910,8480,10006059,10320728,10321157
    ];

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var catalog=new LocalExperienceItemResources();
        var definitions=new Dictionary<uint,LocalExperienceItemDefinition>();var texts=new Dictionary<uint,string>();
        Check.Equal(111,ActualIds.Length);Check.Equal(111,ActualIds.Distinct().Count());
        foreach(uint id in ActualIds)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            Check.True(catalog.Prepare(template,text),"Direct EXP template did not prepare: "+id);
            var item=catalog.GetExperienceItem(id)??throw new InvalidDataException("Missing prepared EXP template: "+id);
            Check.True(ReferenceEquals(template,item.Template));Check.Equal(hash,item.Template.ResourceHash);
            Check.True(item.Template.PvfGiftItem);Check.Equal(LocalItemKind.Stackable,item.Template.Kind);
            Check.True(item.UsablePlaces.IsEmpty);Check.Equal(0u,item.CooldownMilliseconds);Check.True(item.CooldownGroup is null);
            definitions.Add(id,item);texts.Add(id,text);
        }
        Check.Equal(80,definitions.Values.Count(d=>d.Kind==LocalExperienceItemKind.Fixed));
        Check.Equal(20,definitions.Values.Count(d=>d.Kind==LocalExperienceItemKind.Percent));
        Check.Equal(11,definitions.Values.Count(d=>d.Kind==LocalExperienceItemKind.Table));
        Check.Equal(22,definitions.Values.Count(d=>d.Template.ResourceExpiration is not null));
        Check.Equal(13,definitions.Values.Count(d=>d.Template.RelativeLifetimeSeconds!=0));
        Check.Equal(5,definitions.Values.Count(d=>d.Template.DailyDeletion));
        Check.Equal(6,texts.Values.Count(t=>t.Replace("\r","").Contains("\n[need material]\n",StringComparison.Ordinal)));
        Check.Equal(5,texts.Values.Count(t=>t.Replace("\r","").Contains("\n[purchase limit]\n",StringComparison.Ordinal)));
        Check.Equal(200000u,definitions[10012130].Value);Check.Equal((byte)20,definitions[10012130].Template.MinimumLevel);
        Check.Equal((ushort)(1<<11),definitions[10012130].ImpossibleJobs);
        Check.Equal(1,definitions.Values.Count(d=>d.ImpossibleJobs!=0));
        Check.Equal((ushort)(1<<1),definitions[10316571].Template.UsableJobs);
        Check.Equal((ushort)(1<<8),definitions[10319771].Template.UsableJobs);
        Check.Equal((ushort)(1<<3),definitions[490707265].Template.UsableJobs);
        Check.Equal(3,definitions.Values.Count(d=>d.Template.UsableJobs!=ushort.MaxValue));
        Check.Equal(3u,definitions[10313510].Value);Check.Equal((byte)96,definitions[10313510].Template.MinimumLevel);
        Check.Equal((byte)99,definitions[10313510].MaximumLevel);Check.Equal(4u,definitions[10313511].Value);
        Check.Equal(50u,definitions[10095994].Value);Check.Equal((byte)20,definitions[10095994].Template.MinimumLevel);
        Check.Equal((byte)22,definitions[10095994].MaximumLevel);Check.Equal(432000u,definitions[10095994].Template.RelativeLifetimeSeconds);
        Check.True(definitions[10315402].Bands.SequenceEqual(new[]{new LocalExperienceBand(1,16,103300),
            new LocalExperienceBand(17,45,1400000),new LocalExperienceBand(46,54,5030000),new LocalExperienceBand(55,84,11910000),
            new LocalExperienceBand(85,88,94500000),new LocalExperienceBand(89,93,117800000),new LocalExperienceBand(94,99,119750000)}));
        Check.Equal(new DateTimeOffset(2030,4,16,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),definitions[10315402].Template.ResourceExpiration!.Value);
        Check.True(definitions[10147584].Template.DailyDeletion);Check.True(definitions[690001552].Template.DailyDeletion);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(ActualIds);
        Check.Equal(111,gifts.Templates.Count);Check.Equal(0,gifts.UnavailableReasons.Count);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(gifts.Templates.Values);
        foreach(uint id in ActualIds)
        {
            var registered=items.GetExperienceItem(id)??throw new InvalidDataException("EXP use owner omitted acquired template: "+id);
            Check.Equal(definitions[id].Template,registered.Template);Check.Equal(definitions[id].Kind,registered.Kind);
            Check.Equal(definitions[id].Value,registered.Value);Check.True(definitions[id].Bands.SequenceEqual(registered.Bands));
        }
        return Task.CompletedTask;
    }
}
