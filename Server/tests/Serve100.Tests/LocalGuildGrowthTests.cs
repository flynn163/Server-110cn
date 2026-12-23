using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalGuildGrowthTests
{
    internal const string GuildText="""
        [guild storage upgrade info]
        8 1000000 2000 1800 8 16 1500000 3000 2700 16 32 2300000 4000 4000 16
        [/guild storage upgrade info]
        [guild cargo size limit]
        56
        [guild contents list]
        11 4 16 -1 0 10149668 0 10000 ``
        12 4 8 -1 0 10150915 0 5000 ``
        16 6 500 -1 0 10153531 0 100000 ``
        17 6 700 -1 0 10153532 0 200000 ``
        18 6 1000 -1 0 10153533 0 500000 ``
        3 1 10 1 0 10149666 1 200 ``
        [/guild contents list]
        [Guild Mileage for Dungeon Clear]
        10
        [guild contribute]
        [guild donate]
        1000
        [proper dungeon clear]
        10
        [/guild contribute]
        """;
    internal const string ReformText="""
        [guild level exp]
        `low class` 1 150000 `low class` 2 305250
        [/guild level exp]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild growth resource preserves complete prices distinct capacities and raw level experience",Catalog);
        yield return("Guild point expansions preserve personal assets funds and reject skipped stale or excessive tiers",Purchases);
        yield return("Guild credit keeps points monthly contribution funds gauges and experience separate",Credit);
        yield return("Guild growth executor publishes only committed facts and replays permanent complete native requests",Executor);
        yield return("110CN B101 guild cargo expansion cannot charge an unopened coupon stack",()=>CouponCapacity(97,0));
        yield return("110CN B101 guild cargo expansion counts only accessible coupons across stacks",()=>CouponCapacity(97,0,true));
        yield return("110CN B101 guild cargo expansion charges the expanded stack and preserves the surplus",()=>CouponCapacity(97,8,true));
        yield return("110CN B101 guild cargo expansion still accepts the last open coupon slot",()=>CouponCapacity(96,0));
        yield return("Guild cargo paid tiers require real personal war points gold and complete coupon instances",UpgradeCargo);
        yield return("Local86 guild donation transfers only real character gold into its separate bounded fund",Donation);
        yield return("Guild guardian promotion charges real guild balances once and completes at the deadline",GuardianPromotion);
    }
    internal static readonly string GuardianReformText=
        "[guild level exp]\n"+string.Join(' ',Enumerable.Range(1,10).Select(level=>$"`low class` {level} {level*150000}"))
        +"\n[/guild level exp]\n"+"""

        [npc info]
        [npc index]
        400001060
        [contract type]
        `free`
        [level info]
        1 `low class` `low class` 10 `public funds` 100000 `guild crystal` 1 5
        2 `mid class` `mid class` 0 `public funds` 0 `guild crystal` 0 0
        [/level info]
        [/npc index]
        """+"\n"+string.Join("\n",Enumerable.Range(1,7).Select(index=>$"""
        [npc index]
        {400001060+index}
        [contract type]
        `{(index<4?"free":"contract")}`
        [level info]
        1 `low class` `mid class` 1 `public funds` 100000 `guild crystal` 1 5
        2 `mid class` `mid class` 0 `public funds` 0 `guild crystal` 0 0
        [/level info]
        [/npc index]
        """))+"\n"+"""
        [/npc info]
        [guild crystal max]
        5000
        """;
    private static Task GuardianPromotion()
    {
        const uint guardian=400001060;
        var definition=LocalGuildGrowthCatalog.Parse(GuildText,GuardianReformText);
        var (account,assets,guild)=Fixture();
        var progress=LocalGuildProgressState.Empty(guild.Id) with{Experience=1350000,PublicFunds=100000,GuildCrystal=1};
        var cargo=new LocalGuildCargoSnapshot(guild.Id,0,8,[]);
        var instant=DateTimeOffset.FromUnixTimeSeconds(2000000000);
        var command=new LocalGuildGrowthCommand(1762,guardian){HallTime=instant};
        LocalGuildGrowthPlan Plan(LocalGuildProgressState state)=>LocalGuildGrowthRules.CreatePlan(account,assets,new(guild,state,cargo),command,definition);
        Check.Throws<LocalGuildGuardianRequirementException>(()=>Plan(progress with{GuildCrystal=0}));
        Check.Throws<LocalGuildGuardianRequirementException>(()=>Plan(progress with{Experience=1349999}));
        Check.Throws<LocalGuildGuardianRequirementException>(()=>Plan(progress with{PublicFunds=99999}));
        Check.True(LocalGuildGrowthRules.SameRequest(command,command with{HallTime=instant.AddSeconds(1),NativeRequestIsNew=false}));
        var upgraded=Plan(progress);
        Check.Equal(0U,upgraded.Progress.GuildCrystal);
        Check.Equal(0U,upgraded.Progress.PublicFunds);
        Check.Equal(assets.Gold,upgraded.Assets.Gold);
        Check.Throws<InvalidDataException>(()=>Plan(upgraded.Progress));
        var waiting=LocalGuildGrowthRules.Hall(upgraded.Progress,definition,instant);
        Check.Equal((byte)0,waiting.Class);
        Check.Equal((byte)10,waiting.Level);
        Check.Equal(8,waiting.Npcs.Length);
        var waitingGuardian=waiting.Npcs.Single(npc=>npc.Id==guardian);
        Check.Equal((byte)1,waitingGuardian.Level);
        Check.Equal(instant.AddDays(5).ToUnixTimeSeconds(),waitingGuardian.UpgradeEndsAt);
        var restored=System.Text.Json.JsonSerializer.Deserialize<LocalGuildProgressState>(
            System.Text.Json.JsonSerializer.Serialize(upgraded.Progress))!;
        Check.True(LocalGuildGrowthRules.Same(upgraded.Progress,restored));
        var done=LocalGuildGrowthRules.Hall(upgraded.Progress,definition,DateTimeOffset.FromUnixTimeSeconds(waitingGuardian.UpgradeEndsAt));
        Check.Equal((byte)1,done.Class);
        Check.Equal((byte)1,done.Level);
        Check.Equal((byte)2,done.Npcs.Single(npc=>npc.Id==guardian).Level);
        Check.Equal(0L,done.Npcs.Single(npc=>npc.Id==guardian).UpgradeEndsAt);
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 guild growth preserves every complete expansion cost content row and reform experience source",ActualResources);}
    private static Task ActualResources()
    {
        string directory=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(directory,"Script.pvf"),Path.Combine(directory,"Client100Profile.json"));
        var catalog=new LocalGuildGrowthCatalog(resources);var definition=catalog.Definition;
        Check.True(ReferenceEquals(definition,catalog.Definition));
        Check.Equal("AE812E4B64D9D3A8A393C23C043ED75CDA19C56C4465AC49D400558A8F0D3A3A",definition.ResourceHash);
        Check.True(definition.CargoUpgrade.SequenceEqual(new LocalGuildCargoUpgradeTier[]{new(8,1000000,2000,1800,8),
            new(16,1500000,3000,2700,16),new(32,2300000,4000,4000,16)}));
        Check.Equal((ushort)56,definition.MaximumCargoCapacity);Check.Equal((ushort)300,definition.InitialMemberCapacity);
        LocalGuildGrowthContent[] contents=[new(1,5,169,-1,0,10150602,0,36000,""),new(2,3,167,1,0,10149667,1,200,""),
            new(3,1,10,1,0,10149666,1,200,""),new(5,3,167,7,0,10149667,0,1400,""),new(6,1,10,7,0,10149666,0,1400,""),
            new(8,3,167,30,0,10149667,0,6000,""),new(9,1,10,30,0,10149666,0,6000,""),
            new(11,4,16,-1,0,10149668,0,10000,""),new(12,4,8,-1,0,10150915,0,5000,""),
            new(13,7,10,-1,1,10153534,0,300,""),new(14,7,100,-1,1,10153535,0,2850,""),new(15,7,1000,-1,1,10153536,0,27000,""),
            new(16,6,500,-1,0,10153531,0,100000,""),new(17,6,700,-1,0,10153532,0,200000,""),new(18,6,1000,-1,0,10153533,0,500000,"")];
        Check.True(definition.Contents.OrderBy(p=>p.Key).Select(p=>p.Value).SequenceEqual(contents));
        Check.Equal(10U,definition.DungeonClearGuildPoints);Check.Equal(10U,definition.ProperDungeonContribution);Check.Equal(1000U,definition.DonationUnit);
        Check.Equal(50,definition.LevelExperience.Length);Check.Equal(new LocalGuildLevelExperience("low class",1,150000),definition.LevelExperience[0]);
        Check.Equal(8,definition.HallNpcs.Length);
        Check.Equal(5000U,definition.HallCrystalLimit);
        Check.Equal(new LocalGuildHallTier(1,0,0,10,100000,1,5),definition.HallNpcs.Single(npc=>npc.Id==LocalGuildGrowthRules.GuildGuardianNpc).Tiers[0]);
        Check.Equal(new LocalGuildLevelExperience("conqueror",10,371740446),definition.LevelExperience[^1]);
        string[] classes=["low class","mid class","high class","guardian","conqueror"];
        for(int i=0;i<50;i++){Check.Equal(classes[i/10],definition.LevelExperience[i].Class);Check.Equal((byte)(i%10+1),definition.LevelExperience[i].Level);}
        var (account,assets,guild)=Fixture();var state=LocalGuildProgressState.Empty(guild.Id) with{GuildPoints=100000};
        var cargo=new LocalGuildCargoSnapshot(guild.Id,0,8,[]);
        var members=LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo,16,definition);
        Check.Equal(0U,members.Progress.GuildPoints);Check.Equal((ushort)500,members.Progress.MemberCapacity);
        var storage=LocalGuildGrowthRules.BuyContent(account,assets,guild,state with{GuildPoints=10000},cargo,11,definition);
        Check.Equal(0U,storage.Progress.GuildPoints);Check.Equal<ushort?>(24,storage.CargoCapacityNext);
        return Task.CompletedTask;
    }
    private static Task Catalog()
    {
        var definition=LocalGuildGrowthCatalog.Parse(GuildText,ReformText);
        Check.Equal((ushort)300,definition.InitialMemberCapacity);Check.Equal((ushort)56,definition.MaximumCargoCapacity);
        Check.Equal(new LocalGuildCargoUpgradeTier(8,1000000,2000,1800,8),definition.CargoUpgrade[0]);
        Check.Equal((ushort)48,(ushort)(definition.CargoUpgrade[^1].Capacity+definition.CargoUpgrade[^1].Add));
        Check.Equal(100000U,definition.Contents[16].Price);Check.Equal(500U,definition.Contents[16].Value);
        Check.Equal(10U,definition.DungeonClearGuildPoints);Check.Equal(1000U,definition.DonationUnit);Check.Equal(10U,definition.ProperDungeonContribution);
        Check.Equal(new LocalGuildLevelExperience("low class",2,305250),definition.LevelExperience[1]);
        foreach(string invalid in new[]{GuildText.Replace("1800 8","1800"),GuildText.Replace("2000 1800","-1 1800"),
            GuildText.Replace("32 2300000","16 2300000"),GuildText.Replace("\n56\n","\n40\n"),
            GuildText.Replace("18 6 1000","18 6 1001"),GuildText.Replace("17 6 700","16 6 700"),
            GuildText.Replace("10153533 0 500000 ``","10153533 0 500000 garbage"),
            GuildText+"\n[guild donate]\n1000\n"})
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthCatalog.Parse(invalid,ReformText));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthCatalog.Parse(GuildText,ReformText.Replace("305250","100000")));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthCatalog.Parse(GuildText,""));
        Check.True(definition.ResourceHash!=LocalGuildGrowthCatalog.Parse(GuildText+"\n",ReformText).ResourceHash);
        return Task.CompletedTask;
    }
    private static Task Purchases()
    {
        var definition=LocalGuildGrowthCatalog.Parse(GuildText,ReformText);var (account,assets,guild)=Fixture();
        var state=LocalGuildProgressState.Empty(guild.Id) with{GuildPoints=1000000,PublicFunds=177,Experience=123,
            DungeonGauges=ImmutableDictionary<uint,uint>.Empty.Add(8500,150)};
        var cargo=new LocalGuildCargoSnapshot(guild.Id,4,8,[]);
        var first=LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo,16,definition);
        var wrongIntent=System.Text.Json.JsonSerializer.Deserialize<LocalGuildGrowthCommand>("{\"Opcode\":753,\"Argument\":16,\"ExpectedMemberCapacity\":700}")!;
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.CreatePlan(account,assets,new(guild,state,cargo),wrongIntent,definition));
        var intent=new LocalGuildGrowthCommand(753,16){ExpectedMemberCapacity=500};
        Check.True(LocalGuildGrowthRules.Same(first.Progress,LocalGuildGrowthRules.CreatePlan(account,assets,new(guild,state,cargo),intent,definition).Progress));
        Check.True(!LocalGuildGrowthRules.SameRequest(intent,intent with{ExpectedMemberCapacity=700}));
        foreach(var changed in new[]{intent with{Argument=11},intent with{Opcode=346,Argument=1000},intent with{ExpectedMemberCapacity=0}})
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.CreatePlan(account,assets,new(guild,state,cargo),changed,definition));
        foreach(var changed in new[]{definition with{Contents=definition.Contents.SetItem(16,definition.Contents[16] with{Value=700})},
            definition with{Contents=definition.Contents.SetItem(16,definition.Contents[16] with{Type=4})}})
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.CreatePlan(account,assets,new(guild,state,cargo),intent,changed));
        Check.True(!System.Text.Json.JsonSerializer.Serialize(intent with{ExpectedMemberCapacity=null}).Contains("ExpectedMemberCapacity",StringComparison.Ordinal));
        Check.Equal((ushort)500,first.Progress.MemberCapacity);Check.Equal(900000U,first.Progress.GuildPoints);
        Check.True(ReferenceEquals(assets,first.Assets));Check.True(ReferenceEquals(account.Selected,first.Character));
        Check.Equal(177U,first.Progress.PublicFunds);Check.Equal(123UL,first.Progress.Experience);Check.Equal(150U,first.Progress.DungeonGauges[8500]);
        Check.Equal(1L,first.Progress.Revision);Check.Equal<ushort?>(null,first.CargoCapacityNext);
        LocalGuildGrowthRules.ValidatePurchase(account,assets,guild,state,cargo,16,definition,first);
        var move=new LocalAssetMove(1,0,57,3261,1,0,58,0,0,uint.MaxValue,0,0);
        var beforeMove=assets with{LastMove=new(move,new(0,57,1,0,58),assets.Revision)};
        using(var erasedMove=new GrowthWrite(account,assets,new(guild,first.Progress,cargo),LocalGuildGrowthStatus.Changed,()=>{}))
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.ValidatePrepared(account,beforeMove,new(guild,state,cargo),new(753,16,1,1,true),definition,erasedMove));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.ValidatePurchase(account,assets,guild,state,cargo,16,definition,
            first with{Progress=first.Progress with{PublicFunds=178}}));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo,17,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,first.Progress,cargo,16,definition));
        var second=LocalGuildGrowthRules.BuyContent(account,assets,guild,first.Progress,cargo,17,definition);
        var final=LocalGuildGrowthRules.BuyContent(account,assets,guild,second.Progress,cargo,18,definition);
        Check.Equal((ushort)1000,final.Progress.MemberCapacity);Check.Equal(200000U,final.Progress.GuildPoints);
        var cargoExpanded=LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo,11,definition);
        Check.Equal<ushort?>(24,cargoExpanded.CargoCapacityNext);Check.Equal((ushort)300,cargoExpanded.Progress.MemberCapacity);
        Check.Equal(990000U,cargoExpanded.Progress.GuildPoints);
        var maximum=LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo with{Capacity=48},12,definition);
        Check.Equal<ushort?>(56,maximum.CargoCapacityNext);
        foreach(Action reject in new Action[]{
            ()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo with{Capacity=48},11,definition),
            ()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo,3,definition),
            ()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state with{GuildPoints=99999},cargo,16,definition),
            ()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state,cargo with{GuildId=2},16,definition),
            ()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state with{GuildId=2},cargo,16,definition),
            ()=>LocalGuildGrowthRules.BuyContent(account with{Selected=account.Selected! with{Gameplay=account.Selected.Gameplay with{Guild=new(guild.Id,guild.Name,4,guild.Mark)}}},assets,guild,state,cargo,16,definition)})
            Check.Throws<InvalidDataException>(reject);
        Check.Throws<OverflowException>(()=>LocalGuildGrowthRules.BuyContent(account,assets,guild,state with{Revision=long.MaxValue},cargo,16,definition));
        return Task.CompletedTask;
    }
    private static Task Credit()
    {
        var state=LocalGuildProgressState.Empty(7) with{PublicFunds=99,DungeonGauges=ImmutableDictionary<uint,uint>.Empty.Add(8500,10000)};
        var first=LocalGuildGrowthRules.Credit(state,2,202611,10,10,150000);
        Check.Equal(10U,first.GuildPoints);Check.Equal(new LocalGuildMemberProgress(10,202611),first.Members[2]);
        Check.Equal(150000UL,first.Experience);Check.Equal(99U,first.PublicFunds);Check.Equal(10000U,first.DungeonGauges[8500]);Check.Equal(0L,first.Revision);
        var second=LocalGuildGrowthRules.Credit(first,2,202611,10,10,5);
        Check.Equal(20U,second.Members[2].MonthlyContribution);Check.Equal(20U,second.GuildPoints);
        var nextMonth=LocalGuildGrowthRules.Credit(second,2,202612,10,10,0);
        Check.Equal(10U,nextMonth.Members[2].MonthlyContribution);Check.Equal(30U,nextMonth.GuildPoints);
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.Credit(nextMonth,2,202611,10,10,0));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.Credit(first,2,202613,10,10,0));
        Check.Throws<OverflowException>(()=>LocalGuildGrowthRules.Credit(state with{GuildPoints=uint.MaxValue},2,202611,1,0,0));
        Check.Throws<OverflowException>(()=>LocalGuildGrowthRules.Credit(state with{Experience=ulong.MaxValue},2,202611,0,0,1));
        return Task.CompletedTask;
    }
    private static Task CouponCapacity(ushort slot,ushort expansion,bool split=false)
    {
        var (account,assets,guild)=Fixture();
        var character=account.Selected! with{Stats=new(account.Selected.Stats.Values.Add(LocalGuildGrowthRules.PowerWarStat,2500))};
        account=account with{Selected=character,Characters=[character]};
        var template=new LocalItemTemplate(3261,LocalItemKind.Stackable,65,120,ushort.MaxValue,2000,0,1,ushort.MaxValue,new string('B',64));
        var last=new LocalItemAsset(Guid.NewGuid(),template,split?1000u:2000u,0,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
        var first=last with{InstanceId=Guid.NewGuid(),Slot=65};
        assets=assets with{Gold=2000000,BagExpansion=expansion,Items=split?[first,last]:[last]};
        var definition=LocalGuildGrowthCatalog.Parse(GuildText,ReformText);
        LocalAssetsRules.Validate(assets,account);
        var state=LocalGuildProgressState.Empty(guild.Id);
        var cargo=new LocalGuildCargoSnapshot(guild.Id,4,8,[]);
        if(slot==97&&expansion==0)
        {
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(account,assets,guild,state,cargo,definition));
            Check.Equal(2000000L,assets.Gold);
            Check.Equal(2500L,character.Stats.Get(LocalGuildGrowthRules.PowerWarStat));
        }
        else
        {
            var plan=LocalGuildGrowthRules.UpgradeCargo(account,assets,guild,state,cargo,definition);
            Check.True(LocalItemRules.Same(last with{Count=200},plan.Assets.Items.Single()));
            Check.Equal(1000000L,plan.Assets.Gold);
            Check.Equal(500L,plan.Character.Stats.Get(LocalGuildGrowthRules.PowerWarStat));
            Check.Equal<ushort?>(16,plan.CargoCapacityNext);
        }
        return Task.CompletedTask;
    }
    private static Task UpgradeCargo()
    {
        var (account,assets,guild)=Fixture();var definition=LocalGuildGrowthCatalog.Parse(GuildText,ReformText);
        var character=account.Selected! with{Stats=new(account.Selected.Stats.Values.Add(LocalGuildGrowthRules.PowerWarStat,2500).Add("unrelated",13))};
        account=account with{Selected=character,Characters=[character]};
        var template=new LocalItemTemplate(3261,LocalItemKind.Stackable,57,104,ushort.MaxValue,2000,0,1,ushort.MaxValue,new string('B',64))
            {WeaponQualification=LocalWeaponQualification.None};
        var first=new LocalItemAsset(Guid.NewGuid(),template,1000,0,57,new(0,0),new byte[119].ToImmutableArray(),[]);
        var second=first with{InstanceId=Guid.NewGuid(),Slot=58};
        assets=assets with{Gold=2000000,Items=[first,second]};
        var state=LocalGuildProgressState.Empty(guild.Id) with{GuildPoints=12,PublicFunds=34};var cargo=new LocalGuildCargoSnapshot(guild.Id,4,8,[]);
        var plan=LocalGuildGrowthRules.UpgradeCargo(account,assets,guild,state,cargo,definition);
        Check.Equal(1000000L,plan.Assets.Gold);Check.Equal(500L,plan.Character.Stats.Get(LocalGuildGrowthRules.PowerWarStat));
        Check.Equal(13L,plan.Character.Stats.Get("unrelated"));Check.Equal<ushort?>(16,plan.CargoCapacityNext);
        Check.Equal(1,plan.Assets.Items.Length);Check.Equal(second.InstanceId,plan.Assets.Items[0].InstanceId);Check.Equal(200U,plan.Assets.Items[0].Count);
        Check.True(LocalItemRules.Same(second with{Count=200},plan.Assets.Items[0]));Check.Equal(12U,plan.Progress.GuildPoints);Check.Equal(34U,plan.Progress.PublicFunds);
        Check.Equal(1L,plan.Progress.Revision);
        var materialized=plan.Assets with{Revision=checked(assets.Revision+1)};
        var proposed=LocalAssetsRules.ProposedGameplayAccount(account,assets,plan.Character,materialized);
        var request=new LocalGuildGrowthCommand(265,0,21,21,true);
        using(var write=new GrowthWrite(proposed,materialized,new(guild,plan.Progress,cargo with{Revision=5,Capacity=16}),LocalGuildGrowthStatus.Changed,()=>{}))
        {
            LocalGuildGrowthRules.ValidatePrepared(account,assets,new(guild,state,cargo),request,definition,write);
            Check.Equal(1L,write.ProposedAccount.Selected!.Revision);
        }
        using(var invalid=new GrowthWrite(proposed,materialized with{Gold=1000001},new(guild,plan.Progress,cargo with{Revision=5,Capacity=16}),LocalGuildGrowthStatus.Changed,()=>{}))
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.ValidatePrepared(account,assets,new(guild,state,cargo),request,definition,invalid));
        var missing=account with{Selected=character with{Stats=new(character.Stats.Values.Remove(LocalGuildGrowthRules.PowerWarStat))}};
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(missing,assets,guild,state,cargo,definition));
        foreach(long points in new[]{-1L,1999L,(long)uint.MaxValue+1})
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(account with{Selected=character with{Stats=new(character.Stats.Values.SetItem(LocalGuildGrowthRules.PowerWarStat,points))}},assets,guild,state,cargo,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(account,assets with{Gold=999999},guild,state,cargo,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(account,assets with{Items=[first,second with{Attributes=second.Attributes with{Locked=true}}]},guild,state,cargo,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(account,assets with{Items=[first]},guild,state,cargo,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.UpgradeCargo(account,assets,guild,state,cargo with{Capacity=48},definition));
        Check.Equal(2500L,account.Selected!.Stats.Get(LocalGuildGrowthRules.PowerWarStat));Check.Equal(2000000L,assets.Gold);Check.Equal(2000U,assets.Items.Aggregate(0U,(n,r)=>n+r.Count));
        return Task.CompletedTask;
    }
    private static async Task Executor()
    {
        var (account,assets,guild)=Fixture();var definition=LocalGuildGrowthCatalog.Parse(GuildText,ReformText);
        var initial=LocalGuildProgressState.Empty(guild.Id) with{GuildPoints=100000};
        var store=new GrowthStore(account,assets,new(guild,initial,new(guild.Id,0,8,[])));
        var executor=new LocalGuildGrowthExecutor(store,store,new GrowthCatalog(definition),new FoundationExecutor());
        var context=new CommandContext(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)));
        var request=new LocalGuildGrowthCommand(753,16,17,17,true);
        var effect=await executor.ExecuteAsync(request,context,default);
        Check.True(effect.Outcome is null&&effect.Prepared is not null);Check.Equal(100000U,store.Snapshot.Progress.GuildPoints);
        using(var prepared=effect.Prepared!){Check.True(prepared.Commit() is null);Check.Equal(LocalGuildGrowthStatus.Changed,((LocalGuildGrowthOutcome)prepared.Success.Outcome!).Result);}
        Check.Equal(0U,store.Snapshot.Progress.GuildPoints);Check.Equal((ushort)500,store.Snapshot.Progress.MemberCapacity);
        var replay=await executor.ExecuteAsync(request with{NativeRequestIsNew=false},context,default);
        using(var prepared=replay.Prepared!){Check.True(prepared is not null);Check.True(prepared!.Commit() is null);Check.Equal(LocalGuildGrowthStatus.Replayed,((LocalGuildGrowthOutcome)prepared.Success.Outcome!).Result);}
        Check.Equal(0U,store.Snapshot.Progress.GuildPoints);Check.Equal(1,store.Receipts.Count);
        foreach(var invalid in new[]{request with{Argument=17,NativeRequestIsNew=false},request with{Sequence=18,NativeRequestPosition=18,NativeRequestIsNew=false},
            request with{NativeRequestPosition=null},request with{Sequence=18},request with{Opcode=1}})
        {
            var rejected=await executor.ExecuteAsync(invalid,context,default);Check.True(rejected.Prepared is null);
            Check.Equal(LocalGuildGrowthStatus.Rejected,((LocalGuildGrowthOutcome)rejected.Outcome!).Result);
        }
        Check.True(LocalGuildGrowthRules.SameRequest(request,request with{NativeRequestIsNew=false}));
        Check.True(!LocalGuildGrowthRules.SameRequest(request,request with{Argument=17}));
        Check.True(LocalGuildGrowthRules.SourceKey(account,request)!=LocalGuildGrowthRules.SourceKey(account,request with{NativeRequestPosition=65553}));
        Check.True(LocalGuildGrowthRules.SourceKey(account,request)!=LocalGuildGrowthRules.SourceKey(account with{Epoch=account.Epoch+1},request));
        var trade=new LocalPlayerTradeState(Guid.NewGuid(),account.OwnerGuid,account.Epoch,account.Selected!.Id,Guid.NewGuid(),3,100,false,true,[]);
        int reads=store.Reads;var trading=await executor.ExecuteAsync(request,context with{Snapshot=context.Snapshot with{Modules=context.Snapshot.Modules!.Add(typeof(LocalPlayerTradeState),trade)}},default);
        Check.Equal(LocalGuildGrowthStatus.Rejected,((LocalGuildGrowthOutcome)trading.Outcome!).Result);Check.Equal(reads,store.Reads);
        var lost=await executor.ExecuteAsync(request,context with{SessionId=Guid.NewGuid()},default);
        Check.Equal(LocalGuildGrowthStatus.LeaseLost,((LocalGuildGrowthOutcome)lost.Outcome!).Result);
        foreach(bool unknown in new[]{false,true})
        {
            var failing=new GrowthStore(account,assets,new(guild,initial,new(guild.Id,0,8,[]))){CommitFailure=unknown?new IOException("uncertain commit"):new LocalEntryPersistenceException("Commit",new IOException("rollback"))};
            var failure=await new LocalGuildGrowthExecutor(failing,failing,new GrowthCatalog(definition),new FoundationExecutor()).ExecuteAsync(request,context,default);
            using var prepared=failure.Prepared!;
            if(unknown)Check.Throws<IOException>(()=>prepared.Commit());
            else Check.Equal(LocalGuildGrowthStatus.PersistenceFailure,((LocalGuildGrowthOutcome)prepared.Commit()!.Outcome!).Result);
            Check.Equal(100000U,failing.Snapshot.Progress.GuildPoints);Check.Equal(0,failing.Receipts.Count);
        }
    }
    private static async Task Donation()
    {
        var (account,assets,guild)=Fixture();var definition=LocalGuildGrowthCatalog.Parse(GuildText,ReformText);
        assets=assets with{Gold=10000000};
        var state=LocalGuildProgressState.Empty(guild.Id) with{GuildPoints=123,PublicFunds=456,Experience=789,
            Members=ImmutableDictionary<ushort,LocalGuildMemberProgress>.Empty.Add(2,new(17,202611)),
            DungeonGauges=ImmutableDictionary<uint,uint>.Empty.Add(8500,150)};
        var cargo=new LocalGuildCargoSnapshot(guild.Id,3,8,[]);var request=new LocalGuildGrowthCommand(346,1000,17,17,true);
        var snapshot=new LocalGuildGrowthSnapshot(guild,state,cargo);
        var plan=LocalGuildGrowthRules.CreatePlan(account,assets,snapshot,request,definition);
        Check.Equal(9999000L,plan.Assets.Gold);Check.Equal(1000U,plan.Progress.LegacyGoldFund);Check.Equal(1L,plan.Progress.Revision);
        Check.True(ReferenceEquals(account.Selected,plan.Character));Check.Equal<ushort?>(null,plan.CargoCapacityNext);
        Check.True(LocalGuildGrowthRules.Same(state,plan.Progress with{Revision=0,LegacyGoldFund=0}));
        Check.True(!LocalGuildGrowthRules.Same(state,state with{LegacyGoldFund=1}));
        var maximum=LocalGuildGrowthRules.DonateGold(account,assets,guild,state,10000000,definition);
        Check.Equal(0L,maximum.Assets.Gold);Check.Equal(10000000U,maximum.Progress.LegacyGoldFund);
        foreach(byte grade in new byte[]{1,2,3,4,5})
        {
            var member=account.Selected! with{Gameplay=account.Selected.Gameplay with{Guild=account.Selected.Gameplay.Guild! with{Grade=grade}}};
            var donor=account with{Selected=member,Characters=[member]};
            var roster=guild with{Members=guild.Members.Select(m=>m.Id==member.Id?m with{Grade=grade}:m).ToImmutableArray()};
            Check.Equal(1000U,LocalGuildGrowthRules.DonateGold(donor,assets,roster,state,1000,definition).Progress.LegacyGoldFund);
        }
        foreach(uint amount in new uint[]{0,1,999,1001,10000001,int.MaxValue,0x80000000,uint.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.DonateGold(account,assets,guild,state,amount,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.DonateGold(account,assets with{Gold=999},guild,state,1000,definition));
        Check.Equal((uint)int.MaxValue,LocalGuildGrowthRules.DonateGold(account,assets,guild,state with{LegacyGoldFund=(uint)int.MaxValue-1000},1000,definition).Progress.LegacyGoldFund);
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.DonateGold(account,assets,guild,state with{LegacyGoldFund=int.MaxValue},1000,definition));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.Validate(state with{LegacyGoldFund=(uint)int.MaxValue+1}));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.DonateGold(account,assets,guild,state,1000,definition with{DonationUnit=1}));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.DonateGold(account,assets,guild,state,1000,definition with{ResourceHash=""}));
        Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.DonateGold(account with{Selected=account.Selected! with{Gameplay=account.Selected.Gameplay with{Guild=null}}},assets,guild,state,1000,definition));
        var materialized=plan.Assets with{Revision=1};var proposed=LocalAssetsRules.ProposedGameplayAccount(account,assets,plan.Character,materialized);
        using(var write=new GrowthWrite(proposed,materialized,new(guild,plan.Progress,cargo),LocalGuildGrowthStatus.Changed,()=>{}))
            LocalGuildGrowthRules.ValidatePrepared(account,assets,snapshot,request,definition,write);
        using(var wrongCurrency=new GrowthWrite(proposed,materialized,new(guild,plan.Progress with{PublicFunds=1456},cargo),LocalGuildGrowthStatus.Changed,()=>{}))
            Check.Throws<InvalidDataException>(()=>LocalGuildGrowthRules.ValidatePrepared(account,assets,snapshot,request,definition,wrongCurrency));
        var store=new GrowthStore(account,assets with{Gold=1000},snapshot);
        var executor=new LocalGuildGrowthExecutor(store,store,new GrowthCatalog(definition),new FoundationExecutor());
        CommandContext Context(LocalAccountSnapshot current)=>new(current.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),current)));
        var effect=await executor.ExecuteAsync(request,Context(account),default);
        Check.True(effect.Prepared is not null);Check.Equal(0U,store.Snapshot.Progress.LegacyGoldFund);
        LocalGuildGrowthOutcome committed;
        using(var prepared=effect.Prepared!){Check.True(prepared.Commit() is null);committed=(LocalGuildGrowthOutcome)prepared.Success.Outcome!;}
        Check.Equal(0L,committed.Assets!.Gold);Check.Equal(1000U,store.Snapshot.Progress.LegacyGoldFund);
        var replay=await executor.ExecuteAsync(request with{NativeRequestIsNew=false},Context(committed.Account),default);
        using(var prepared=replay.Prepared!){Check.True(prepared is not null);Check.True(prepared!.Commit() is null);Check.Equal(LocalGuildGrowthStatus.Replayed,((LocalGuildGrowthOutcome)prepared.Success.Outcome!).Result);}
        Check.Equal(1000U,store.Snapshot.Progress.LegacyGoldFund);Check.Equal(1,store.Receipts.Count);
        var conflict=await executor.ExecuteAsync(request with{Argument=2000,NativeRequestIsNew=false},Context(committed.Account),default);
        Check.Equal(LocalGuildGrowthStatus.Rejected,((LocalGuildGrowthOutcome)conflict.Outcome!).Result);Check.True(conflict.Prepared is null);
    }
    private sealed record GrowthCatalog(LocalGuildGrowthDefinition Definition):ILocalGuildGrowthCatalog;
    private sealed class GrowthStore(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildGrowthSnapshot snapshot):ILocalGuildGrowthStore,ILocalAssetsStore
    {
        public LocalGuildGrowthSnapshot Snapshot=snapshot;
        public readonly Dictionary<string,LocalGuildGrowthCommand> Receipts=[];
        public int Reads;
        public Exception? CommitFailure;
        public ValueTask<LocalGuildGrowthSnapshot> ReadGuildGrowthAsync(LocalAccountSnapshot expected,CancellationToken token)
        {Reads++;return ValueTask.FromResult(Snapshot);}
        public ValueTask<IPreparedLocalGuildGrowthWrite> PrepareGuildGrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalGuildGrowthSnapshot old,
            LocalGuildGrowthCommand command,LocalGuildGrowthDefinition definition,CancellationToken token)
        {
            string key=LocalGuildGrowthRules.SourceKey(expected,command);
            if(Receipts.TryGetValue(key,out var prior))
            {
                if(!LocalGuildGrowthRules.SameRequest(prior,command))throw new InvalidDataException("Receipt conflict");
                return ValueTask.FromResult<IPreparedLocalGuildGrowthWrite>(new GrowthWrite(account,before,Snapshot,LocalGuildGrowthStatus.Replayed,()=>{}));
            }
            if(command.NativeRequestIsNew==false)throw new InvalidDataException("Old native request");
            var plan=LocalGuildGrowthRules.CreatePlan(expected,before,old,command,definition);
            bool personal=plan.Character!=expected.Selected||!LocalItemRules.SameAssets(before,plan.Assets);
            var proposedAssets=personal?plan.Assets with{Revision=checked(before.Revision+1)}:before;
            var proposedAccount=personal?LocalAssetsRules.ProposedGameplayAccount(expected,before,plan.Character,proposedAssets):expected;
            var next=new LocalGuildGrowthSnapshot(old.Guild,plan.Progress,plan.CargoCapacityNext is {} capacity?old.Cargo with{Revision=old.Cargo.Revision+1,Capacity=capacity}:old.Cargo);
            return ValueTask.FromResult<IPreparedLocalGuildGrowthWrite>(new GrowthWrite(proposedAccount,proposedAssets,next,LocalGuildGrowthStatus.Changed,()=>
            {if(CommitFailure is {} error)throw error;Snapshot=next;account=proposedAccount;assets=proposedAssets;Receipts.Add(key,command);}));
        }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(assets);
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected,CancellationToken token)=>ValueTask.FromResult<LocalGuildSnapshot?>(Snapshot.Guild);
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,string name,LocalGuildDefinition definition,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
    }
    private sealed class GrowthWrite(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildGrowthSnapshot snapshot,LocalGuildGrowthStatus result,Action commit):IPreparedLocalGuildGrowthWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public LocalGuildSnapshot Guild=>snapshot.Guild;
        public LocalGuildProgressState Progress=>snapshot.Progress;
        public LocalGuildCargoSnapshot Cargo=>snapshot.Cargo;
        public LocalGuildGrowthStatus ResultKind=>result;
        public uint ResultValue=>0;
        public void Commit()=>commit();
        public void Dispose(){}
    }
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalGuildSnapshot Guild) Fixture()
    {
        var member=new LocalGuildMembership(7,"Alpha",1,1);
        var character=new LocalCharacter(2,0,"Cinema",0,22,1,0,new(ImmutableDictionary<string,long>.Empty),1,0,1,1,1,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Progression=LocalProgressionState.Empty with{Hp=100},Guild=member}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        return(account,assets,new(7,"Alpha",1,[new(2,"Cinema",0,0,22,1)]));
    }
}
