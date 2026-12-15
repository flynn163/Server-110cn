using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class NativeStatPotionTests
{
    private const string Attributes="`+` 1500 `hp max`\n`+` 1500 `mp max`\n`+` 100 `move speed`\n`+` 100 `cast speed`\n`+` 100 `attack speed`";
    private static string Text(string rows=Attributes,string duration="300000 `myself`",string extra="")=>
        PotionTests.Text("[stat change]\n"+rows+"\n[/stat change]\n[stat change duration]\n"+duration+"\n"+extra,
            "[cooltime group]\n62\n").Replace("`[waste]` 4","`[waste]` 0",StringComparison.Ordinal);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN combined food and speed consumables debit once and respect dungeon exclusions",CombinedFood);
        yield return("Native self-stat potion complete resource family retains raw values and rejects partial effects or unknown restrictions",Resources);
        yield return("Native self-stat potion raw defense and critical labels preserve amounts and verified aliases",PropertyMappings);
        yield return("Potion native cooldown scalar last-write validates every occurrence without relaxing other repeated fields",CooldownScalars);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Native self-stat potion MySQL debit cooldown rollback replay and reconnect do not invent saved base attributes",Storage);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Native self-stat potion matching PVF93 family sources and three mall potions complete acquisition and use registration",ActualResources);
    }
    private static async Task CombinedFood()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("food");
        var c=f.Account.Selected!;
        await f.Save(c with {Stats=c.Stats with {Values=c.Stats.Values.SetItem("hp_max",10000)},
            Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Hp=1000}}});
        const string extra="[hp recovery]\n`%` 20 1000 `myself`\n[limit dungeon]\n101 102\n[/limit dungeon]\n[item category]\n`disible limit dungeon`\n[/item category]\n";
        var food=Text("`%` 20 `physical attack` `%` 20 `physical defense` `%` 20 `magical attack` `%` 20 `magical defense`","20000 `myself`",extra);
        foreach(var id in new uint[]{920010,920011})
        {
            bool cake=id==920010;
            var template=PotionTests.Template(id);
            var text=(cake?food:Text("`+` 300 `attack speed` `+` 300 `move speed`","5000 `myself`").Replace("10000","1000"))
                .Replace("`[waste]` 0","`[waste]` 1").Replace("[cooltime group]\n62\n","");
            var catalog=new LocalPvfPotionCatalog();
            Check.True(catalog.Prepare(template,text,true));Check.True(catalog.Prepare(template,text,true));
            var definition=catalog.GetPotion(id)!;
            var stats=definition.NativeSelfStatChanges!;
            Check.Equal(cake?20000u:5000u,stats.DurationMilliseconds);
            Check.Equal(cake?4:2,stats.Changes.Length);
            Check.True(stats.Changes.All(c=>c.Percent==cake&&c.Amount==(cake?20:300)));
            var grant=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var assets=f.Assets;
            var source=LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==id);
            var request=new LocalPotionUseCommand(920,source.Slot,0,0x01020304,id);
            if(cake)
            {
                Check.Equal(new LocalPotionRecovery(true,20,1000),definition.Hp!);
                Check.True(definition.ExcludedDungeons.SetEquals([101,102]));
                var blocked=LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Ready,Definition=new(101,1,0,0,0,null!)};
                Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,assets,request,definition,1000000,blocked));
                foreach(var bad in new[]{text.Replace("101 102","0"),text.Replace("[/limit dungeon]",""),text.Replace("physical defense","move speed")})
                    Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad,true));
            }
            var plan=LocalPotionRules.Plan(f.Account,assets,request,definition,1000000);
            Check.Equal(cake?3000u:1000u,plan.Character.Gameplay.Progression.Hp);
            Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(i=>i.Template.TemplateId==id).Count);
            Check.Equal(cake?1010000L:1001000L,plan.Character.Gameplay.PotionCooldowns[$"item:{id}"]);
        }
    }
    private static Task Resources()
    {
        // A new synthetic ID must use the same resource contract as mall items.
        var template=PotionTests.Template(920001);
        var capsule=Text("`+` 300 `attack speed` `+` 300 `move speed`","5000 `myself`","[price]\n1\n")
            .Replace("`[waste]` 0","`[waste]` 1",StringComparison.Ordinal);
        var speed=LocalPvfPotionCatalog.Parse(PotionTests.Template(1298),capsule,true);
        Check.True(!speed.PreserveStack);
        Check.Equal(5000u,speed.NativeSelfStatChanges!.DurationMilliseconds);
        Check.Equal(new LocalPotionNativeStatChange(LocalPotionNativeStat.AttackSpeed,300),speed.NativeSelfStatChanges.Changes[0]);
        Check.Equal(new LocalPotionNativeStatChange(LocalPotionNativeStat.MoveSpeed,300),speed.NativeSelfStatChanges.Changes[1]);
        var copy=LocalPvfPotionCatalog.Parse(template,capsule.Replace("`[waste]` 1","`[waste]`\n1"),true);
        Check.True(!copy.PreserveStack);
        Check.Equal(speed.NativeSelfStatChanges.Changes[0],copy.NativeSelfStatChanges!.Changes[0]);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,capsule.Replace("`+`","`%`"),true));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(1298),capsule));
        var parsed=LocalPvfPotionCatalog.Parse(template,Text());
        var stats=parsed.NativeSelfStatChanges!;
        Check.Equal(300000u,stats.DurationMilliseconds);Check.Equal(5,stats.Changes.Length);
        Check.Equal(new LocalPotionNativeStatChange(LocalPotionNativeStat.HpMaximum,1500),stats.Changes[0]);
        Check.Equal(new LocalPotionNativeStatChange(LocalPotionNativeStat.AttackSpeed,100),stats.Changes[4]);
        Check.True(parsed.Hp is null&&parsed.Mp is null&&parsed.NativeAnyStatusRecoveryLevel is null);
        Check.Equal(template,parsed.AcquisitionTemplate!);Check.Equal(62u,parsed.CooldownGroup!.Value);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text()));
        Check.True(catalog.Prepare(template,Text()));Check.Equal(parsed,catalog.GetPotion(template.TemplateId)!);
        Check.True(!catalog.Prepare(template,Text().Replace("300000 `myself`","300000 `party`",StringComparison.Ordinal)));
        Check.Equal(parsed,catalog.GetPotion(template.TemplateId)!);
        Check.Throws<InvalidDataException>(()=>catalog.Prepare(template,Text(duration:"200000 `myself`")));
        var resistance=LocalPvfPotionCatalog.Parse(template,Text("`+` 1000 `all activestatus resistance`","10000 `myself`",
            "[active status recovery]\n`any` 999 `myself`\n"));
        Check.Equal(999u,resistance.NativeAnyStatusRecoveryLevel!.Value);
        Check.Equal(new LocalPotionNativeStatChange(LocalPotionNativeStat.AllActiveStatusResistance,1000),resistance.NativeSelfStatChanges!.Changes.Single());
        var attack=LocalPvfPotionCatalog.Parse(template,Text("`+` 150 `magical attack`\n`+` 150 `physical attack`"));
        Check.Equal(LocalPotionNativeStat.MagicalAttack,attack.NativeSelfStatChanges!.Changes[0].Stat);
        Check.Equal(LocalPotionNativeStat.PhysicalAttack,attack.NativeSelfStatChanges.Changes[1].Stat);
        var mixed=LocalPvfPotionCatalog.Parse(template,Text(extra:"[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`+` 10 0 `myself`\n"));
        Check.Equal(30m,mixed.Hp!.Amount);Check.Equal(10m,mixed.Mp!.Amount);Check.Equal(stats,mixed.NativeSelfStatChanges!);
        foreach(string rows in new[]{"","`%` 10 `attack speed`","`+` 0 `hp max`","`+` -1 `hp max`","`+` 1.5 `hp max`",
            "`+` 2147483648 `hp max`","`+` 10 `unknown`","`+` 10 `skill level`","`+` 10 `strength`","`+` 10 `upgrade luck`",
            "`+` 10 `hp max` 999","`+` 10 `hp max`\n`+` 20 `hp max`","`+` 10 `hp max`\n`%` 2 `mp max`"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(rows)));
        foreach(string duration in new[]{"","0 `myself`","-1 `myself`","2147483648 `myself`","300000 `party`",
            "300000 `enemy`","300000 `myself` 1","300000.5 `myself`"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(duration:duration)));
        foreach(string extra in new[]{"[stat change duration]\n10000 `myself`\n","[stat change]\n`+` 1 `hp max`\n[/stat change]\n",
            "[total usable count]\n1\n","[daily usable count]\n1\n","[usable time]\n1\n",
            "[need material]\n3033 1\n[/need material]\n","[action usable place]\n`[dungeon]`\n[/action usable place]\n",
            "[action usable dungeon]\n5347\n[/action usable dungeon]\n","[active status]\n`haste` 10\n",
            "[item category]\n`disible limit dungeon`\n[/item category]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(extra:extra)));
        foreach(string malformed in new[]{Text().Replace("[/stat change]\n","",StringComparison.Ordinal),
            Text().Replace("[/stat change]\n","[/stat change]\n1\n",StringComparison.Ordinal),
            Text().Replace("[stat change duration]\n300000 `myself`\n","",StringComparison.Ordinal),
            PotionTests.Text("[stat change duration]\n300000 `myself`\n"),
            PotionTests.Text("[/stat change]\n")})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,malformed));
        foreach(int subtype in new[]{1,3,4,5,6})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,
                Text().Replace("`[waste]` 0","`[waste]` "+subtype,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(8),Text()));
        string daily=Text(extra:"[daily delete item]\n1\n");
        var complete=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,daily,PotionTests.Hash);
        Check.True(complete.PvfGiftItem&&complete.DailyDeletion);
        Check.Equal(complete,LocalPvfPotionCatalog.Parse(complete,daily).AcquisitionTemplate!);
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,daily));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(complete with {DailyDeletion=false},daily));
        foreach(string lifetime in new[]{"[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n7\n",
            "[daily delete item]\n1\n","[weekly delete item]\n0\n"})
        {
            string timed=Text(extra:lifetime);
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(template.TemplateId,false,timed,PotionTests.Hash));
            var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,timed,PotionTests.Hash);
            Check.True(acquired.PvfGiftItem);
            Check.Equal(acquired,LocalPvfPotionCatalog.Parse(acquired,timed).AcquisitionTemplate!);
        }
        return Task.CompletedTask;
    }
    private static Task CooldownScalars()
    {
        var template=PotionTests.Template(920004);
        var final=LocalPvfPotionCatalog.Parse(template,Text(extra:"[cool time]\n500\n[cooltime group]\n0\n"));
        Check.Equal(500u,final.CooldownMilliseconds);Check.Equal(0u,final.CooldownGroup!.Value);
        var reversed=LocalPvfPotionCatalog.Parse(template,"[cool time]\n500\n[cooltime group]\n0\n"+Text());
        Check.Equal(10000u,reversed.CooldownMilliseconds);Check.Equal(62u,reversed.CooldownGroup!.Value);
        Check.True(LocalPvfPotionCatalog.Parse(template,Text().Replace("[cooltime group]\n62\n","",StringComparison.Ordinal)).CooldownGroup is null);
        foreach(string bad in new[]{"[cool time]\n-1\n","[cool time]\n2147483648\n","[cool time]\n1 2\n",
            "[cool time]\n\n","[cooltime group]\n-1\n","[cooltime group]\n4294967296\n","[cooltime group]\n1 2\n","[cooltime group]\n\n"})
        {
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad+Text()));
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(extra:bad)));
        }
        foreach(string extra in new[]{"[minimum level]\n1\n","[stat change duration]\n300000 `myself`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(extra:extra)));
        return Task.CompletedTask;
    }
    private static Task PropertyMappings()
    {
        // Independent PVF labels from the native parser return sites:
        // 0536500E/05365004 -> native3/2; 05364FA0/05364FAA -> native15/16.
        // These are local qualification kinds, never serialized native enums.
        foreach(var expected in new (string Label,LocalPotionNativeStat Stat)[]
        {
            ("physical defense",LocalPotionNativeStat.PhysicalDefense),("magical defense",LocalPotionNativeStat.MagicalDefense),
            ("physical critical hit",LocalPotionNativeStat.PhysicalCriticalHit),("physical critical hit rate",LocalPotionNativeStat.PhysicalCriticalHit),
            ("magical critical hit",LocalPotionNativeStat.MagicalCriticalHit),("magical critical hit rate",LocalPotionNativeStat.MagicalCriticalHit)
        })
        {
            var definition=LocalPvfPotionCatalog.Parse(PotionTests.Template(920002),Text($"`+` 17 `{expected.Label}`"));
            Check.Equal(new LocalPotionNativeStatChange(expected.Stat,17),definition.NativeSelfStatChanges!.Changes.Single());
            Check.Equal(300000u,definition.NativeSelfStatChanges.DurationMilliseconds);
        }
        // Two spellings of the same native property cannot bypass duplicate checks.
        foreach(string kind in new[]{"physical","magical"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(920002),
                Text($"`+` 17 `{kind} critical hit`\n`+` 19 `{kind} critical hit rate`")));
        var mixed=LocalPvfPotionCatalog.Parse(PotionTests.Template(920003),Text(
            "`+` 40 `physical defense`\n`+` 45 `magical defense`\n`+` 5 `physical critical hit`\n`+` 7 `magical critical hit`"));
        Check.True(mixed.NativeSelfStatChanges!.Changes.SequenceEqual(new LocalPotionNativeStatChange[]
        {new(LocalPotionNativeStat.PhysicalDefense,40),new(LocalPotionNativeStat.MagicalDefense,45),
            new(LocalPotionNativeStat.PhysicalCriticalHit,5),new(LocalPotionNativeStat.MagicalCriticalHit,7)}));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var template=PotionTests.Template(920001);var before=f.Account.Selected!;
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,before,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        var request=new LocalPotionUseCommand(920,source.Slot,0,0x01020304,template.TemplateId);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text()));
        var definition=catalog.GetPotion(template.TemplateId)!;
        long now=1_000_000;var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now);
        foreach(var invalid in new[]{definition with {NativeSelfStatChanges=new(0,definition.NativeSelfStatChanges!.Changes)},
            definition with {NativeSelfStatChanges=new(2147483648,definition.NativeSelfStatChanges!.Changes)},
            definition with {NativeSelfStatChanges=new(300000,default)},
            definition with {NativeSelfStatChanges=new(300000,[])},
            definition with {NativeSelfStatChanges=new(300000,[new((LocalPotionNativeStat)255,100)])},
            definition with {NativeSelfStatChanges=new(300000,[new(LocalPotionNativeStat.HpMaximum,0)])},
            definition with {NativeSelfStatChanges=new(300000,[new(LocalPotionNativeStat.HpMaximum,-1)])},
            definition with {NativeSelfStatChanges=new(300000,[new(LocalPotionNativeStat.HpMaximum,1),new(LocalPotionNativeStat.HpMaximum,2)])},
            definition with {NativeSelfStatChanges=null}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,invalid,now));
        string facts=await f.ReadFactsAsync();var old=f.Assets;
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_native_stat BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='stat rollback'");
        try
        {
            var rejected=await executor.ExecuteAsync(request,f.Context(),default);using var prepared=rejected.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?rejected:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,result.Result);Check.Equal(facts,await f.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(old,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_native_stat");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        LocalPotionOutcome used;using(var prepared=effect.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
        Check.True(before.Stats.Values.OrderBy(x=>x.Key).SequenceEqual(f.Account.Selected!.Stats.Values.OrderBy(x=>x.Key)));Check.Equal(before.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);
        Check.Equal(before.Gameplay.Quests,f.Account.Selected.Gameplay.Quests);
        // Native temporary values remain raw client effects. Only the item and
        // cooldown are durable; neither the speed100 nor maxHP1500 is converted.
        Check.Equal(1_010_000L,f.Account.Selected.Gameplay.PotionCooldowns["group:62"]);
        var left=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        Check.Equal(source.InstanceId,left.InstanceId);Check.Equal(1u,left.Count);Check.True(f.Assets.Receipts.IsEmpty);
        var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        var replay=await executor.ExecuteAsync(request,context,default);
        Check.True(replay.Prepared is null);Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)replay.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());
        Check.True(before.Stats.Values.OrderBy(x=>x.Key).SequenceEqual(f.Account.Selected!.Stats.Values.OrderBy(x=>x.Key)));Check.Equal(before.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId).Count);
        var blocked=await executor.ExecuteAsync(request with {Sequence=921},f.Context(),default);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)blocked.Outcome!).Result);
        now=1_010_000;
        var last=await executor.ExecuteAsync(request with {Sequence=922},f.Context(),default);Check.True(last.Prepared is not null);
        using(var prepared=last.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);Check.True(!LocalItemRules.All(used.Assets!).Any(i=>i.InstanceId==source.InstanceId));
        Check.True(before.Stats.Values.OrderBy(x=>x.Key).SequenceEqual(used.Account.Selected!.Stats.Values.OrderBy(x=>x.Key)));Check.Equal(before.Gameplay.Progression,used.Account.Selected.Gameplay.Progression);
    }
    private static readonly uint[] NativeFamily=
    [
        417,418,604,610,613,1134,1135,1136,7346,7347,
        7348,7747,7811,7822,7826,7827,7828,7862,7863,7864,
        7899,7937,7938,7939,8117,8126,8127,8128,8130,8131,
        8265,8278,8279,8280,8281,8282,8283,8284,8334,8335,
        8336,8337,8338,8339,8340,8395,8396,8397,8401,8402,
        2660672,2680334,2680335,2680347,2680348,2680349,2680352,2680353,2680376,2680383,2680384,2680385,
        2680419,2680420,2680452,2680537,2680751,2680752,2680765,2682612,2683264,2749001,2749002,2749003,2749367,
        2749368,2749434,2749502,2749504,2749701,2749702,2749703,2749904,2749905,2749906,
        10007342,10012098,10146710,10313696,10313697,490001381,490703930,490703931
    ];
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var items=new LocalPvfItemTemplates(provider);
        foreach(var expected in new (uint Id,uint Duration,uint Cooldown,uint Group,uint? Cure,LocalPotionNativeStatChange[] Changes)[]
        {
            (2660672,10000,10000,2,999,[new(LocalPotionNativeStat.AllActiveStatusResistance,1000)]),
            (490703930,300000,300000,61,null,[new(LocalPotionNativeStat.MagicalAttack,150),new(LocalPotionNativeStat.PhysicalAttack,150)]),
            (490703931,300000,300000,62,null,[new(LocalPotionNativeStat.HpMaximum,1500),new(LocalPotionNativeStat.MpMaximum,1500),
                new(LocalPotionNativeStat.MoveSpeed,100),new(LocalPotionNativeStat.CastSpeed,100),new(LocalPotionNativeStat.AttackSpeed,100)])
        })
        {
            string path=index.Entries[expected.Id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            LocalItemTemplate template;
            try{template=LocalPvfItemTemplates.Parse(expected.Id,false,text,hash);}
            catch(InvalidDataException){template=LocalPvfGiftItemTemplates.Parse(expected.Id,false,text,hash);}
            if(template.PvfGiftItem)items.RegisterGiftTemplates([template]);else items.Prepare([expected.Id]);
            var prepared=items.GetPotion(expected.Id);Check.True(prepared is not null,$"Actual self-stat source not prepared: {expected.Id}");
            Check.Equal(hash,prepared!.ResourceHash);Check.Equal(template,prepared.AcquisitionTemplate!);
            Check.Equal(expected.Duration,prepared.NativeSelfStatChanges!.DurationMilliseconds);
            Check.True(expected.Changes.SequenceEqual(prepared.NativeSelfStatChanges.Changes));
            Check.Equal(expected.Cooldown,prepared.CooldownMilliseconds);Check.Equal(expected.Group,prepared.CooldownGroup!.Value);
            Check.Equal(expected.Cure,prepared.NativeAnyStatusRecoveryLevel);Check.True(prepared.Hp is null&&prepared.Mp is null);
            Check.Equal((byte)1,prepared.MinimumLevel);Check.Equal((byte)255,prepared.MaximumLevel);Check.Equal(ushort.MaxValue,prepared.UsableJobs);
            Check.True(template.ResourceExpiration is null&&template.RelativeLifetimeSeconds==0&&!template.DailyDeletion&&template.WeeklyDeletionDay is null);
        }
        foreach(uint id in NativeFamily)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            LocalItemTemplate source;
            try{source=LocalPvfItemTemplates.Parse(id,false,text,hash);}
            catch(InvalidDataException){source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);}
            var definition=LocalPvfPotionCatalog.Parse(source,text);Check.True(definition.NativeSelfStatChanges is not null);
            if(source.PvfGiftItem)items.RegisterGiftTemplates([source]);else items.Prepare([id]);
            Check.Equal(definition,items.GetPotion(id)!);
        }
        Check.Equal(93,NativeFamily.Length);Check.Equal(93,NativeFamily.Distinct().Count());
        foreach(uint id in new uint[]{2680376,2680383,2680385,2680452,2680751,2749001,2749003,2749367})
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            var definition=LocalPvfPotionCatalog.Parse(source,text);
            Check.Equal(10000u,definition.CooldownMilliseconds);Check.Equal(2u,definition.CooldownGroup!.Value);
        }
        return Task.CompletedTask;
    }
}
