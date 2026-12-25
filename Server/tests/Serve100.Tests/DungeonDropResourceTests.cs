using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private const string Common="""
        [gold drop ref table]
        3 31 0 5 44 13 18 163 13
        """;
    // Synthetic profile deliberately makes every successful equipment trigger white.
    private const string Ground="""
        [item drop ref table]
        3 2 3 5 3 3 18 7 3
        [basis of rarity dicision]
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        """;
    private const string NativeGround="""
        [drop prob count]
        1
        [drop prob]
        1 5 10000 10000 10000 10000 0
        [basis of rarity dicision]
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        0 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        0 0 1000000 1000000 1000001 1000002 1000003 1000004
        0 0 0 1000000 1000001 1000002 1000003 1000004
        [party member drop bonusrate]
        1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
        [dungeon difficulty drop bonusrate]
        1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
        [monster type drop bonusrate]
        1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
        [item drop ref table]
        5 0 3
        """;
    private const string NativeGoldGround="""
        [drop prob count]
        1
        [drop prob]
        1 5 10000 0 0 0 0
        [basis of rarity dicision]
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        [party member drop bonusrate]
        1 2 3 4 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
        [dungeon difficulty drop bonusrate]
        1 2 3 4 5 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
        [monster type drop bonusrate]
        1 2 3 4 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
        [item drop ref table]
        5 0 3
        """;
    private const string Equipment="""
        [grade]
        5
        [rarity]
        0
        [creation rate]
        1
        [minimum level]
        1
        [equipment type]
        `[weapon]` 18
        [attach type]
        `[free]`
        [usable job]
        `[all]`
        [durability]
        45
        """;
    private const string Stackable="""
        [grade]
        5
        [rarity]
        0
        [creation rate]
        1
        [minimum level]
        1
        [attach type]
        `[free]`
        [usable job]
        `[all]`
        [stackable type]
        `[material]` 0
        [stack limit]
        100
        """;
    private const string FixedGoldCommon="""
        [gold drop ref table]
        5 100 0
        """;
    private const string DefinitionHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly Guid RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Storm Lane Iolite material uses local one percent times50 ordinary chance and final Boss guarantee without cleanup or story rewards",StormMineral);
        yield return ("Storm Lane gold amounts and item chances multiply50 only in ordinary and hidden routes",StormLaneRates);
        yield return ("Storm Lane item multiplier reaches extra object monster-local independent and card sources",StormLaneSourceRates);
        yield return ("Synthetic ground resources reject malformed rows special detail and unprepared level expansion",InvalidSources);
        yield return ("Equipment effect scopes do not become instance expiration or character ownership",EquipmentEffectScopes);
        yield return ("Static equipment evolution recipes preserve source acquisition without granting their output",EquipmentEvolutionRecipe);
        yield return ("Native named markers preserve default last-value and legacy-range precedence",NativeNamedClassification);
        yield return ("First hunt keeps character monster difficulty history and excludes unsupported actors",FirstHuntHistory);
        yield return ("First hunt legacy facts require unique difficulty and preserve unknown modern classification",FirstHuntLegacyHistory);
        yield return ("First hunt rejects missing tampered or detached committed history",FirstHuntIntegrity);
        yield return ("First hunt accepts a settled party boss before solo repeats and requires personal proof",FirstHuntAfterParty);
        yield return ("First hunt warm history lookup stays bounded by target monster code",FirstHuntTargetedHistory);
        yield return ("First hunt scales only main equipment and consumes qualification despite extra or restrictions",FirstHuntSampling);
        yield return ("Native monster drop channels independently produce gold stackables and equipment",NativeChannels);
        yield return ("Creature artifact channels retain generic equipment eligibility and extra precedence without luck debit",ArtifactChannels);
        yield return ("Native ground recipes and throwable consumables preserve acquisition and unsupported weights",GroundConsumables);
        yield return ("Recipe channels exclude materials and throws while generic channels retain recipes without rerolls",RecipeChannels);
        yield return ("Ordinary and extra probability rows use dungeon basis while gold amounts and pools retain monster level",DungeonBasisProbability);
        yield return ("Extra selection suppresses ordinary item channels without adding gold or rerolling unsupported items",ExtraSelection);
        yield return ("Monster resource restrictions separate native item gold and exp bits and gate all random item sources without luck debit",ResourceDropRestrictions);
        yield return ("Object equipment generation preserves extra policy and unsupported weights",ObjectEquipmentGeneration);
        yield return ("Initial equipment durability reads PVF percentage and preserves reference truncation boundaries",InitialDurabilityParameters);
        yield return ("Initial equipment durability reaches independent drops through the production ground owner",IndependentInitialDurability);
        yield return ("Initial equipment durability varies main object and extra drops without adding extra upgrade",InitialDurabilitySampling);
        yield return ("Ordinary generated upgrade reads PVF rarity weights and first-row gap factor with inclusive boundaries",GeneratedUpgradeParameters);
        yield return ("Ordinary generated quality preserves five opaque seeds level-gap endpoints and absent-rate fallback",GeneratedQualityParameters);
        yield return ("Generated upgrade qualification preserves forge-only restrictions and legacy zero-field receipts",GeneratedUpgradeEligibility);
        yield return ("Main ordinary equipment freezes PVF upgrade without leaking to extra sources or disabled candidates",GeneratedUpgradeSampling);
        yield return ("Ordinary luck parameters preserve native upper bounds gap pairs and level100 absence without activation",LuckParameters);
        yield return ("Ordinary and extra equipment sampling consumes the character luck band and freezes rare debit once",LuckSampling);
        yield return ("Native monster drop channels apply difficulty party and monster multipliers",NativeMultipliers);
        yield return ("Solo native gold rate placement applies difficulty party and type to chance and retains base amount for monster and object",SoloGoldRatePlacement);
        yield return ("Inactive market leaves both gold and artifact channels intact for monster and object",ZeroGoldControlArtifacts);
        yield return ("Gold reference policy applies type to chance once and preserves percentage amount steps across sources",GoldReferencePolicy);
        yield return ("Solo Boss gold uses PVF condition tiers inclusive pile ranges and per-pile volume after a gold hit",BossGoldReference);
        yield return ("Boss gold vectors reject incomplete or unrepresentable sources before sampling",BossGoldInvalidSources);
        yield return ("Native market control reads floating phase profiles signed level coefficients and malformed bounds without party reinterpretation",MarketProfiles);
        yield return ("Uninitialized solo market preserves normal gold and equipment without interpreting sensitivities as multipliers",NativeControlBoundaries);
        yield return ("Native monster auxiliary vectors remain frozen and deterministic for non-Boss actors",NativeAuxiliaryVectors);
        yield return ("Native monster drops reject disabled friendly dummy and scripted actors",NativeEligibility);
        yield return ("Secondary ordinary monster and object pools use their own grade windows over the complete candidate source",SecondaryWindows);
        yield return ("Native grade windows include the lower edge exclude the upper edge and retain maximum200",NativeGradeWindows);
        yield return ("Classic hell rolls registered unique and epic templates with positive durability",ClassicHellDrops);
        yield return ("Ordinary deaths retain extra drops when the dungeon supports hell and never double-roll special phases",HellCapabilityRouting);
        yield return ("LocalInherited ground SHA samples preserve gold equipment empty outcomes and exact replay",StableSamples);
        yield return ("Finite ground pool retains unsupported weights and excludes grade minimum and rarity without fallback",NoReroll);
        yield return ("Puppet level21 ground expansion retains unsupported weights and leaves legacy level20 pool unchanged",Level21Expansion);
        yield return ("Golem level22 ground expansion retains existing pools and unsupported source weights without reroll",Level22Expansion);
        yield return ("Mainline ground levels23 through100 retain unsupported weights legacy pools and exact upper windows",MainlineLevels);
        yield return ("Mainline ground preparation accepts hundreds of distinct mazes with bounded duplicate and expansion rejection",MainlineDefinitions);
        yield return ("Ground rule identity binds complete tables current candidate definitions and supported qualifications",Provenance);
    }
    // The Full resource case supplies its already open shared provider and item
    // templates. This helper does not open another PVF or rescan the full index.
    public static void ActualResources(PvfResourceProvider provider,LocalPvfItemTemplates items,LocalDungeonCatalog dungeons)
    {
        var definitions=dungeons.PreparedDefinitions();
        var catalog=new LocalDungeonDropCatalog(provider,items);
        int count=catalog.Prepare(definitions);
        Check.True(count is >0 and <=65536);Check.Equal(count,catalog.PoolCount);
        Check.True(catalog.UnsupportedCount is >=0 && catalog.UnsupportedCount<=count);
        Check.Equal(5,catalog.SecondarySourceCount);
        Check.Equal(794,catalog.SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra,100));
        Check.Equal(794,catalog.SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind.MonsterHell,100));
        Check.Equal(3059,catalog.SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind.Object,100));
        Check.True(catalog.NativeControlLoaded);
        var firstHunt=catalog.FirstHuntPolicy??throw new InvalidDataException("Actual first-hunt source was not prepared");
        Check.Equal(1U,firstHunt.BossMultiplier);Check.Equal(1U,firstHunt.NamedMultiplier);
        Check.True(firstHunt.IsNamed(70142));Check.True(!firstHunt.IsNamed(109011603));Check.True(firstHunt.IsNamed(59101));
        Check.True(!firstHunt.IsNamed(61457));
        foreach(var definition in definitions)Check.True(firstHunt.Matches(definition));
        var luck=catalog.LuckParameters??throw new InvalidDataException("Actual ordinary luck parameters were not prepared");
        Check.Equal(10,luck.PointsPerFatigue);Check.Equal(10,luck.PointsPerPlayInterval);Check.Equal(10,luck.PlayIntervalMinutes);
        Check.Equal(8,luck.Bands.Length);Check.Equal(4,luck.RareDeduction.Length);
        Check.Equal(3000,luck.LookupMultiplier(0));Check.Equal(40000,luck.LookupMultiplier(99999));
        Check.Equal(5500,luck.LookupRareDeduction(99,0));Check.Equal(0,luck.LookupRareDeduction(100,0));
        Check.Equal(64,catalog.Hash.Length);
        var generation=catalog.EquipmentGeneration??throw new InvalidDataException("Actual PVF upgrade weights were not prepared");
        Check.Equal((byte?)100,generation.DamagedEquipmentRatio);
        Check.Equal(11,generation.Rarities[2].Length);Check.Equal(926,generation.Rarities[2].Sum(row=>row.Weight));
        Check.Equal(.4f,generation.LookupFactor(8));Check.Equal(1.225f,generation.LookupFactor(-3));
        foreach(uint id in new uint[]{6001,6002,6003,10090091})
        {
            var consumable=items.Get(id);
            Check.True(consumable is {Kind:LocalItemKind.Stackable,PvfGiftItem:true,FirstBagSlot:65,LastBagSlot:120},
                "Prepared native recipe/throw sources must retain their acquisition owner");
        }
        var levels=definitions.SelectMany(d=>LocalDungeonNavigation.OrderedRooms(d)).SelectMany(room=>room.Monsters)
            .Select(monster=>monster.Level).Distinct().Order();
        Check.True(catalog.PreparedLevels.SequenceEqual(levels));
        string hash=catalog.Hash;Check.Equal(count,catalog.Prepare(definitions));Check.Equal(hash,catalog.Hash);
        foreach(var definition in definitions)
        {
            var run=Run(definition,1);var room=definition.Start;
            for(int index=0;index<room.Monsters.Length;index++)
            {
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));
                var rewards=catalog.Roll(run,actor,room.Monsters[index]);
                Check.True(rewards.SequenceEqual(catalog.Roll(run,actor,room.Monsters[index])));
                foreach(var reward in rewards)
                {
                    LocalDungeonDropRules.ValidateReward(reward);
                    Check.True(reward.PvfDungeonReward
                        ?reward.Gold==0&&reward.Template is {Kind:LocalItemKind.Stackable} pvf
                            &&LocalItemRules.ValidTemplate(pvf)&&reward.StackCount is >0 and <=16
                        :reward.Artifact is not null||reward.Gold>0&&reward.Template is null || reward.Gold==0&&reward.Template is {} template
                            &&LocalItemRules.ValidTemplate(template)&&template.Kind!=LocalItemKind.Stackable
                            &&reward.Durability==template.MaximumDurability);
                }
            }
        }
    }
    private static LocalDungeonDefinition Definition(byte level=5,string hash=DefinitionHash,byte type=0)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(1,level,type)]);
        return new(3,1,0,0,0,room){Rooms=[room],ResourceHash=hash};
    }
    private static LocalDungeonState Run(LocalDungeonDefinition definition,uint seed=0)=>new(Guid.NewGuid(),1,1,
        LocalDungeonPhase.Ready,2,[3],definition,seed){RunId=RunId,Room=definition.Start,ActorFirst=402};
    private static LocalDungeonDropCandidate Candidate(uint id=10,string script=Equipment)
        =>LocalDungeonDropCatalog.ParseEquipment(id,script,DefinitionHash);
    private static LocalDungeonDropCandidate StackCandidate(uint id=11,string script=Stackable)
        =>LocalDungeonDropCatalog.ParseStackable(id,script,DefinitionHash);

    internal static LocalDungeonDropCatalog StoryDrops(LocalDungeonDefinition definition)
        =>LocalDungeonDropCatalog.Parse("[gold drop ref table]\n100 44 0",
            NativeGoldGround.Replace("1 5 10000 0 0 0 0","100 100 0 0 0 0 0").Replace("5 0 3","100 0 3"),
            [Candidate()],[definition]);

    private static Task SecondaryWindows()
    {
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string primary=NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0");
        string source="[drop prob count]\n1\n[drop prob]\n1 5 0 0 10000 0 0\n[basis of rarity dicision]\n"
            +rarity+"\n"+rarity+"\n"+rarity+"\n"+rarity+"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 4\n";
        var room=Definition().Start with {PassiveObjectCodes=[13099]};
        var original=Definition() with {Start=room,Rooms=[room]};
        // Primary window is grade[5,8). Grade8 only belongs to the secondary
        // table; minimum wear level30 is unrelated to its native grade row.
        var outside=Candidate(12,Equipment.Replace("[grade]\n5","[grade]\n8").Replace("[minimum level]\n1","[minimum level]\n30"));
        foreach(string path in new[]{"etc/itemdropinfo_monseter_extra.etc","etc/itemdropinfo_object.etc"})
        {
            bool isObject=path.Contains("object",StringComparison.Ordinal);
            var definition=original;
            var secondary=LocalDungeonSecondaryDropSource.Parse([(path,source,DefinitionHash)]);
            var catalog=LocalDungeonDropCatalog.Parse(Common,primary,[outside],[definition],secondary:secondary);
            var run=Run(definition) with {RewardLevel=5};
            ImmutableArray<LocalDungeonDropReward> Draw()=>isObject?catalog.RollObject(run,room,13099):catalog.Roll(run,402,room.Monsters[0]);
            var actual=Draw();Check.Equal(1,actual.Length);Check.Equal(12U,actual[0].Template!.TemplateId);
            Check.True(actual.SequenceEqual(Draw()));LocalDungeonDropRules.ValidateReward(actual[0]);
            var narrow=LocalDungeonSecondaryDropSource.Parse([(path,source.Replace("5 0 4","5 0 3"),DefinitionHash)]);
            var narrowCatalog=LocalDungeonDropCatalog.Parse(Common,primary,[outside],[definition],secondary:narrow);
            Check.True(catalog.Hash!=narrowCatalog.Hash);
            Check.True((isObject?narrowCatalog.RollObject(run,room,13099):narrowCatalog.Roll(run,402,room.Monsters[0])).IsEmpty);
            // Unsupported rows retain their weight inside the half-open interval;
            // neither the below-lower nor exact-upper row can absorb a roll.
            var weighted=LocalDungeonDropCatalog.Parse(Common,primary,[outside,
                outside with {Id=13,Template=null,CreationWeight=3},
                outside with {Id=14,Template=null,Grade=4,CreationWeight=uint.MaxValue},
                outside with {Id=15,Template=null,Grade=9,CreationWeight=uint.MaxValue}],
                [definition],secondary:secondary);
            bool received=false,unsupported=false;
            for(uint seed=0;seed<64;seed++)
            {
                var sample=run with {Seed=seed};
                var result=isObject?weighted.RollObject(sample,room,13099):weighted.Roll(sample,402,room.Monsters[0]);
                if(result.IsEmpty)unsupported=true;
                else {Check.Equal(1,result.Length);Check.Equal(12U,result[0].Template!.TemplateId);received=true;}
            }
            Check.True(received&&unsupported,"A selected unsupported row must remain empty without deleting its weight or rerolling");
            var lower=outside with {Grade=5};
            var lowerCatalog=LocalDungeonDropCatalog.Parse(Common,primary,[lower],[definition],secondary:secondary);
            Check.Equal(1,(isObject?lowerCatalog.RollObject(run,room,13099):lowerCatalog.Roll(run,402,room.Monsters[0])).Length);
            string incomplete=source.Split("[item drop ref table]",StringSplitOptions.None)[0];
            var noWindow=LocalDungeonSecondaryDropSource.Parse([(path,incomplete,DefinitionHash)]);
            var noWindowCatalog=LocalDungeonDropCatalog.Parse(Common,primary,[Candidate()],[definition],secondary:noWindow);
            Check.True((isObject?noWindowCatalog.RollObject(run,room,13099):noWindowCatalog.Roll(run,402,room.Monsters[0])).IsEmpty);
        }
        // The object's reward level can differ from every monster level in
        // the prepared map. It still uses its own native level22 window.
        string object22=source.Replace("1 5 0 0 10000 0 0","1 22 0 0 10000 0 0")
            .Replace("1 0 0 2 0 0 3 0 0 4 0 0 5 0 4",string.Join(' ',Enumerable.Range(1,22).Select(level=>$"{level} 0 4")));
        var objectSource=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_object.etc",object22,DefinitionHash)]);
        var reward22=Candidate(22,Equipment.Replace("[grade]\n5","[grade]\n25"));
        var objectCatalog=LocalDungeonDropCatalog.Parse(Common+" 22 100 0",primary,[reward22],[original],secondary:objectSource);
        var objectRun=Run(original) with {RewardLevel=22};
        Check.Equal(22U,objectCatalog.RollObject(objectRun,room,13099).Single().Template!.TemplateId);
        Check.True(objectCatalog.RollObject(objectRun,room,13098).IsEmpty);
        return Task.CompletedTask;
    }
    private static Task NativeChannels()
    {
        var definition=Definition();var catalog=LocalDungeonDropCatalog.Parse(Common,NativeGround,
            [Candidate(10,Equipment.Replace("[rarity]\n0","[rarity]\n1")),StackCandidate(),
                StackCandidate(12,Stackable.Replace("[rarity]\n0","[rarity]\n2").Replace("`[material]` 0","`[recipe]` 1"))],[definition]);
        var rewards=catalog.Roll(Run(definition),402,definition.Start.Monsters[0]);
        Check.Equal(4,rewards.Length);
        Check.Equal(1,rewards.Count(reward=>reward.Template is null&&reward.Gold>0));
        Check.Equal(1,rewards.Count(reward=>reward.Template?.Kind==LocalItemKind.Weapon&&reward.Template.TemplateId==10));
        var stacks=rewards.Where(reward=>reward.Template?.Kind==LocalItemKind.Stackable).ToArray();
        Check.Equal(2,stacks.Length);
        Check.True(stacks.Any(reward=>reward.Template!.TemplateId==11));
        Check.True(stacks.Any(reward=>reward.Template!.TemplateId==12));
        foreach(var stack in stacks)
        {
            Check.Equal(1U,stack.StackCount);LocalDungeonDropRules.ValidateReward(stack);
        }
        // A native stack is bounded by its PVF template, not by the former
        // Oculus-only 1..5/23..28 quantity check.
        LocalDungeonDropRules.ValidateReward(stacks[0] with {StackCount=29});
        return Task.CompletedTask;
    }
    private static Task GroundConsumables()
    {
        var definition=Definition();var run=Run(definition);
        string oneStackChannel=NativeGround.Replace("10000 10000 10000 10000 0","0 10000 0 0 0");
        foreach(string type in new[]{"`[recipe]` 1","`[throw]` 1","`[throw]` 2","`[throw]` 3"})
        {
            string script=Stackable.Replace("`[material]` 0",type);
            var row=StackCandidate(11,script);
            Check.True(row.Template is not null,"A native ordinary consumable must not lose its selected drop");
            Check.Equal((ushort)65,row.Template!.FirstBagSlot);Check.Equal((ushort)120,row.Template.LastBagSlot);
            Check.Equal(DefinitionHash,row.Template.ResourceHash);Check.True(row.Template.PvfGiftItem);
            Check.Equal(1U,row.CreationWeight);
            var catalog=LocalDungeonDropCatalog.Parse(Common,oneStackChannel,[row],[definition]);
            var reward=catalog.Roll(run,402,definition.Start.Monsters[0]).Single();
            Check.Equal(row.Template,reward.Template);Check.Equal(1U,reward.StackCount);Check.True(reward.PvfDungeonReward);
            LocalDungeonDropRules.ValidateReward(reward);
            const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
            string secondary="[drop prob count]\n1\n[drop prob]\n1 5 0 10000 0 0 0\n[basis of rarity dicision]\n"
                +rarity+"\n"+rarity+"\n"+rarity+"\n"+rarity+"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 1\n";
            var secondarySource=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",secondary,DefinitionHash)]);
            var secondaryCatalog=LocalDungeonDropCatalog.Parse(Common,NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0"),
                [row],[definition],secondary:secondarySource);
            var secondaryReward=secondaryCatalog.Roll(run,402,definition.Start.Monsters[0]).Single();
            Check.Equal(reward,secondaryReward);LocalDungeonDropRules.ValidateReward(secondaryReward);
            foreach(string suffix in new[]{"[usable period]\n1\n","[daily delete item]\n1\n","[weekly delete item]\n4\n",
                "[fatiguetime monthly delete]\n","[required permission]\n1\n"})
            {
                var unsupported=StackCandidate(12,script+suffix);
                Check.True(unsupported.Template is null);Check.Equal(1U,unsupported.CreationWeight);
            }
            var weighted=LocalDungeonDropCatalog.Parse(Common,oneStackChannel,
                [row with {Id=13,CreationWeight=0,Template=null},row with {Id=12,CreationWeight=3,Template=null},row],[definition]);
            Check.Equal(2,weighted.PoolCount);
            bool acquired=false,empty=false;
            for(uint seed=0;seed<64;seed++)
            {
                var seededRun=run with {Seed=seed};
                var sample=weighted.Roll(seededRun,402,definition.Start.Monsters[0]);
                // Gold, channel chance and rarity draws precede the weighted pick.
                Check.Equal(ReferenceDraw(seededRun,weighted.Hash,3,4)==0?1:0,sample.Length);
                if(sample.IsEmpty)empty=true;else{acquired=true;Check.Equal(11U,sample.Single().Template!.TemplateId);}
            }
            Check.True(acquired&&empty,"Unsupported selected entries keep their source weight without rerolling");
        }
        foreach(string unsupported in new[]{"`[recipe]` 0","`[recipe]` 2","`[throw]` 0","`[throw]` 4","`[material]` 3"})
            Check.True(StackCandidate(11,Stackable.Replace("`[material]` 0",unsupported)).Template is null);
        return Task.CompletedTask;
    }
    private static Task NativeMultipliers()
    {
        static uint Gold(LocalDungeonDefinition definition,byte party)
        {
            var catalog=LocalDungeonDropCatalog.Parse(FixedGoldCommon,NativeGoldGround,[Candidate()],[definition]);
            var run=Run(definition) with {PartyMemberCount=party};
            return catalog.Roll(run,402,definition.Start.Monsters[0]).Single().Gold;
        }
        Check.Equal(100U,Gold(Definition(),1));
        Check.Equal(100U,Gold(Definition() with {Difficulty=2},1));
        Check.Equal(400U,Gold(Definition(),4));
        Check.Equal(100U,Gold(Definition(type:3),1));
        // Native bonus tables may contain a zero slot.  It disables that
        // multiplier without making the complete itemdropinfo snapshot invalid.
        var zeroParty=NativeGround.Replace(
            "[party member drop bonusrate]\n1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1",
            "[party member drop bonusrate]\n0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0",StringComparison.Ordinal);
        var zeroDefinition=Definition();
        var zeroCatalog=LocalDungeonDropCatalog.Parse(Common,zeroParty,
            [Candidate(),StackCandidate(),StackCandidate(12,Stackable.Replace("[rarity]\n0","[rarity]\n2"))],[zeroDefinition]);
        var zeroRewards=zeroCatalog.Roll(Run(zeroDefinition),402,zeroDefinition.Start.Monsters[0]);
        Check.True(zeroRewards.IsEmpty,"Zero amount and probability multipliers cannot create a minimum-one gold drop");
        return Task.CompletedTask;
    }

    private static Task NativeControlBoundaries()
    {
        string Control(int gold,int equipment)=>$"[control of gold drop amount rate]\n1 2 4 6 8 1 1 1 1 1\n[control of gold drop amount rate per level]\n5 {gold}\n"
            +$"[control of equipment drop prob]\n1 2 4 6 8 1 1 1 1 1\n[control of equipment drop prob per level range]\n0 1000 {equipment} {equipment} {equipment} {equipment} {equipment}\n"
            +"[control of durability decrease rate]\n1 2 4 6 8 1 1 1 1 1\n";
        LocalDungeonSecondaryDropSource Controls(int gold,int equipment)=>LocalDungeonSecondaryDropSource.Parse([
            ("etc/itemdropinfo_control.etc",Control(gold,equipment),DefinitionHash)]);
        var definition=Definition();var run=Run(definition);var monster=definition.Start.Monsters[0];
        var equipment=Candidate(10,Equipment.Replace("[rarity]\n0","[rarity]\n1"));
        string one=string.Join(' ',Enumerable.Repeat("1",25)),two=string.Join(' ',Enumerable.Repeat("2",25));
        string equipmentOnly=NativeGround.Replace("10000 10000 10000 10000 0","0 0 10000 0 0").Replace(one,two);
        var capped=LocalDungeonDropCatalog.Parse(FixedGoldCommon,equipmentOnly,[equipment],[definition],secondary:Controls(1000,500));
        // A raw0.5 sensitivity is neutral before the market stage is loaded.
        for(uint seed=0;seed<64;seed++)
        {
            var current=run with {Seed=seed};var result=capped.Roll(current,402,monster);
            Check.Equal(10U,result.Single().Template!.TemplateId);
            Check.True(result.SequenceEqual(capped.Roll(current,402,monster)));
        }
        var noEquipment=LocalDungeonDropCatalog.Parse(FixedGoldCommon,equipmentOnly,[equipment],[definition],secondary:Controls(1000,0));
        Check.True(noEquipment.Roll(run,402,monster).Single().Template is not null);
        // A zero sensitivity does not initialize the market or disable its loot.
        var mixed=LocalDungeonDropCatalog.Parse(FixedGoldCommon,NativeGround,[equipment,StackCandidate()],[definition],secondary:Controls(0,1000));
        var items=mixed.Roll(run,402,monster);Check.Equal(3,items.Length);Check.Equal(100U,items.Single(row=>row.IsGold).Gold);Check.Equal(2,items.Count(row=>!row.IsGold));
        foreach(int rate in new[]{550,600,1000})
        {
            var positive=LocalDungeonDropCatalog.Parse(FixedGoldCommon,NativeGoldGround,[equipment],[definition],secondary:Controls(rate,1000));
            Check.Equal(100U,positive.Roll(run,402,monster).Single().Gold);
        }
        // Secondary monster and passive-object gold pass through the same control.
        string secondary=NativeGoldGround.Replace("5 0 3","1 0 0 2 0 0 3 0 0 4 0 0 5 0 3");
        string primary=NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0");
        var room=definition.Start with {PassiveObjectCodes=[500]};
        var objectDefinition=definition with {Start=room,Rooms=[room]};var objectRun=Run(objectDefinition) with {RewardLevel=5};
        var sources=LocalDungeonSecondaryDropSource.Parse([
            ("etc/itemdropinfo_monseter_extra.etc",secondary,DefinitionHash),
            ("etc/itemdropinfo_object.etc",secondary,DefinitionHash),
            ("etc/itemdropinfo_control.etc",Control(0,1000),DefinitionHash)]);
        var other=LocalDungeonDropCatalog.Parse(FixedGoldCommon,primary,[equipment],[objectDefinition],secondary:sources);
        Check.True(other.Roll(objectRun,402,monster).IsEmpty);
        Check.True(other.SupportsObject(objectRun,room,500));Check.Equal(100U,other.RollObject(objectRun,room,500).Single().Gold);
        return Task.CompletedTask;
    }

    private static Task NativeAuxiliaryVectors()
    {
        const string auxiliary="""
            [first boss/named mob hunting]
            1 1
            [condition rate]
            95 5 93 7 90 10 85 15
            [gold quantity]
            1 2 4 6
            [gold volume]
            100 110
            [item drop rarity control]
            2 13 17 0 -5 3 13 17 0 -5
            """;
        var definition=Definition();
        var catalog=LocalDungeonDropCatalog.Parse(Common,NativeGround+"\n"+auxiliary,[Candidate()],[definition]);
        Check.True(catalog.NativeAuxiliarySectionsLoaded);
        Check.Equal(2+8+4+2+10,catalog.NativeAuxiliaryFieldCount);
        var baseline=LocalDungeonDropCatalog.Parse(Common,NativeGround,[Candidate()],[definition]);
        Check.True(catalog.Hash!=baseline.Hash,"Auxiliary PVF vectors must invalidate the frozen rule identity");
        var rewards=catalog.Roll(Run(definition),402,definition.Start.Monsters[0]);
        Check.True(rewards.SequenceEqual(catalog.Roll(Run(definition),402,definition.Start.Monsters[0])),
            "Non-Boss auxiliary vectors must preserve deterministic replay");
        return Task.CompletedTask;
    }
    private static Task NativeEligibility()
    {
        var source=Definition();
        var catalog=LocalDungeonDropCatalog.Parse(Common,NativeGround,[Candidate()],[source]);
        LocalDungeonDefinition Variant(LocalDungeonMonster monster)
        {
            var room=source.Start with {Monsters=[monster]};
            return source with {Start=room,Rooms=[room]};
        }
        var friendly=Variant(new(1,5,0,false));
        Check.True(catalog.Roll(Run(source) with {Room=friendly.Start},402,friendly.Start.Monsters[0]).IsEmpty);
        var dummy=Variant(new(1,5,0){Dummy=true});
        Check.True(catalog.Roll(Run(source) with {Room=dummy.Start},402,dummy.Start.Monsters[0]).IsEmpty);
        var scripted=Variant(new(1,5,0){AiScriptIndex=1});
        Check.True(catalog.Roll(Run(source) with {Room=scripted.Start},402,scripted.Start.Monsters[0]).IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.ParseEquipment(10,
            Equipment+"\n[disable random drop]\n",DefinitionHash));
        // The marker inside an unrelated scoped declaration is not the native
        // top-level exclusion and therefore remains an unsupported-detail
        // candidate rather than silently changing the candidate set.
        var scoped=Candidate(10,Equipment+"\n[example]\n[disable random drop]\n[/example]\n");
        Check.Equal(1U,scoped.CreationWeight);
        return Task.CompletedTask;
    }
    private static Task InvalidSources()
    {
        var definition=Definition();var row=Candidate();
        Check.True(row.Template is {Kind:LocalItemKind.Weapon});
        Check.True(Candidate(script:Equipment+"\n[usable period]\n1").Template is null);
        Check.True(Candidate(script:Equipment.Replace("`[weapon]` 18","`[avatar]`")).Template is null);
        foreach(string extra in new[]{"[random option]\n1","[required ability]\n1","[account bound]\n1","[socket]\n1","[emancipate]\n1","[equipment duration]\n1"})
        {
            var unsupported=Candidate(11,Equipment+"\n"+extra);
            Check.True(unsupported.Template is null);
            Check.Equal(1U,unsupported.CreationWeight);
        }
        foreach(string attach in new[]{"trade","sealing","sealing trade"})
        {
            var acquired=Candidate(script:Equipment.Replace("`[free]`","`["+attach+"]`"));
            Check.True(acquired.Template is not null);
            Check.Equal(attach!="trade",acquired.Template!.InitialSealed);
            Check.Equal(attach!="trade",acquired.Template.PvfGiftItem);
        }
        var magic=Candidate(script:Equipment.Replace("[rarity]\n0","[rarity]\n2")+"\n[random option]\n1");
        Check.True(magic.Template is not null&&magic.RequiresMagicSeal&&!magic.Template.InitialSealed);
        Check.True(Candidate(script:Equipment.Replace("[rarity]\n0","[rarity]\n2")+"\n[random option]\n2").Template is null);
        Check.True(Candidate(script:Equipment.Replace("`[free]`","`[account]`")).Template is null);
        Check.True(Candidate(script:Equipment+"\n[attach type]\n`[free]`").Template is null);
        Check.True(Candidate(script:Equipment+"\n[random option]\n0").Template is not null);
        Check.True(Candidate(script:Equipment+"\n[skill apply condition]\n[lower bound level]\n1\n[upper bound level]\n15").Template is not null);
        foreach(string extra in new[]{"[name] `[fixture]` [random option] 1","[name] `[fixture]` [required ability] 1",
            "[ required ability ]\n1","[random option]\n0 [random option] 1","[name] `[fixture]` [attach type] `[free]`"})
            Check.True(Candidate(script:Equipment+"\n"+extra).Template is null);
        Check.True(Candidate(script:Equipment+"\n[basic explain]\n`[required ability] 1 [random option] 1`").Template is not null);
        foreach(string common in new[]{"",Common+"\n[gold drop ref table]\n5 1 0",Common.Replace("5 44 13","5 44"),
            Common.Replace("5 44 13","5 -1 13"),Common.Replace("5 44 13","5 44 100"),Common.Replace("5 44 13","3 44 13")})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(common,Ground,[row],[definition]));
        foreach(string ground in new[]{"",Ground.Replace("5 3 3","5 3"),Ground.Replace("5 3 3","5 -1 3"),
            Ground.Replace("1000000 1000000","1000000 1"),Ground.Replace("1000004","1000005")})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,ground,[row],[definition]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[row,row],[definition]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[],[definition]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[row],[Definition(101)]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[row],[Definition(2)]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[row],[Definition(hash:"")]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.ParseEquipment(10,Equipment.Replace("[creation rate]\n1","[creation rate]\n-1"),DefinitionHash));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.ParseEquipment(10,Equipment+"\n[grade]\n5",DefinitionHash));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.ParseEquipment(10,Equipment.Replace("[minimum level]\n1\n",""),DefinitionHash));
        // Real ground tables include zero upper windows at levels outside this finite pool.
        Check.True(LocalDungeonDropCatalog.Parse(Common,Ground.Replace("5 3 3","5 3 3 89 6 0"),[row],[definition]).PoolCount==1);
        return Task.CompletedTask;
    }
    private static Task EquipmentEffectScopes()
    {
        const string then="[then]\n[target]\n`myself` -1\n[equipment duration]\n5000\n[attack speed]\n`+` 10\n[/then]\n";
        const string avatar="[if]\n[avatar count in my pocket]\n`>` 7\n[avatar count in my pocket]\n`<` 20\n[/if]\n";
        foreach(string effect in new[]{then,"[multiple then]\n"+then+then+"[/multiple then]\n",
            "[if]\n[character]\n`swordman` -1 -1\n[/if]\n"+then,avatar+then})
        {
            var row=Candidate(script:Equipment+"\n"+effect);
            Check.True(row.Template is not null);
            Check.Equal(Candidate().Template,row.Template);
            Check.True(row.Template!.ResourceExpiration is null&&row.Template.RelativeLifetimeSeconds==0);
        }
        foreach(string invalid in new[]{"[equipment duration]\n5000",then.Replace("[/then]",""),
            then.Replace("[/then]","[/if]"),"[other]\n"+then+"[/other]",
            "[character]\n`swordman` -1 -1","[if]\n[usable period]\n1\n[/if]",
            then.Replace("[equipment duration]","[expiration date]"),then+"[usable period]\n1",
            "[avatar count in my pocket]\n`>` 7",avatar.Replace("[/if]",""),avatar.Replace("[if]","[other]").Replace("[/if]","[/other]"),
            avatar.Replace("`>` 7","`>` -1"),avatar.Replace("`>` 7","`>` 2147483648"),avatar.Replace("avatar count in my pocket","avatar gift type")})
        {
            var row=Candidate(script:Equipment+"\n"+invalid);
            Check.True(row.Template is null);Check.Equal(1U,row.CreationWeight);
        }
        Check.True(StackCandidate(script:Stackable+"\n"+avatar).Template is null);
        return Task.CompletedTask;
    }
    private static Task EquipmentEvolutionRecipe()
    {
        const string recipe="[emancipate]\n[input]\n11 10 12 30\n[/input]\n[output]\n13 1\n[/output]\n[emancipate type]\n9\n[/emancipate]\n";
        foreach(string block in new[]{recipe,"[emancipate]\n[emancipate type]\n21\n[/emancipate]\n"})
        {
            var row=Candidate(script:Equipment+"\n"+block);
            Check.Equal(Candidate().Template,row.Template);Check.Equal(10U,row.Template!.TemplateId);
            Check.Equal(1U,row.CreationWeight);Check.True(!row.RequiresMagicSeal);
            var sealedRow=Candidate(script:Equipment.Replace("`[free]`","`[sealing]`")+"\n"+block);
            Check.True(sealedRow.Template is {InitialSealed:true,RelativeLifetimeSeconds:0});
        }
        foreach(string invalid in new[]{recipe+recipe,recipe.Replace("[/emancipate]",""),
            recipe.Replace("11 10 12 30","11 10 12"),recipe.Replace("13 1","13 0"),
            recipe.Replace("13 1","-1 1"),recipe.Replace("13 1","2147483648 1"),
            recipe.Replace("[emancipate type]\n9","[emancipate type]\n-1"),
            recipe.Replace("[emancipate type]\n9","[emancipate type]\n`9`"),
            recipe.Replace("[/input]","[/output]"),recipe.Replace("[output]","[unknown output]"),
            recipe.Replace("[emancipate]\n","[emancipate]\n1\n"),
            recipe.Replace("[emancipate type]","[usable period]"),
            "[then]\n"+recipe+"[/then]\n",recipe+"[emancipate type]\n9\n"})
        {
            var row=Candidate(script:Equipment+"\n"+invalid);
            Check.True(row.Template is null);Check.Equal(1U,row.CreationWeight);
        }
        Check.True(StackCandidate(script:Stackable+"\n"+recipe).Template is null);
        return Task.CompletedTask;
    }
    private static Task StableSamples()
    {
        var definition=Definition();var row=Candidate();var catalog=LocalDungeonDropCatalog.Parse(Common,Ground,[row],[definition]);
        Check.Equal(1,catalog.PoolCount);Check.Equal(0,catalog.UnsupportedCount);Check.Equal((byte)5,catalog.PreparedLevels.Single());
        int gold=0,equipment=0,empty=0;
        for(uint seed=0;seed<128;seed++)
        {
            var run=Run(definition,seed);var monster=definition.Start.Monsters[0];
            var rewards=catalog.Roll(run,402,monster);
            Check.True(rewards.SequenceEqual(catalog.Roll(run,402,monster)),"Exact death identity must reproduce its frozen reward");
            ulong trigger=ReferenceDraw(run,catalog.Hash,0,100);
            if(trigger<35)
            {
                gold++;Check.Equal(1,rewards.Length);Check.True(rewards[0].Template is null);
                uint amount=(uint)(44*(100+(long)ReferenceDraw(run,catalog.Hash,1,27)-13)/100);
                Check.Equal(amount,rewards[0].Gold);Check.True(amount is >=38 and <=49);
            }
            else if(trigger<43)
            {
                equipment++;Check.Equal(1,rewards.Length);Check.Equal(row.Template,rewards[0].Template);
                Check.Equal((uint)0,rewards[0].Gold);Check.Equal((ushort)45,rewards[0].Durability);
                Check.Equal((uint)ReferenceDraw(run,catalog.Hash,3,999999998)+1,rewards[0].QualitySeed);
            }
            else {empty++;Check.True(rewards.IsEmpty);}
        }
        Check.True(gold>0 && equipment>0 && empty>0,"Fixture must exercise all inherited trigger boundaries");
        var original=Run(definition);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(original,403,definition.Start.Monsters[0]));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(original,402,new(2,5,0)));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(original with {RunId=Guid.Empty},402,definition.Start.Monsters[0]));
        return Task.CompletedTask;
    }
    private static Task NoReroll()
    {
        var definition=Definition();var known=Candidate();
        var unknown=Candidate(11,Equipment.Replace("[creation rate]\n1","[creation rate]\n3")+"\n[usable period]\n1");
        Check.True(unknown.Template is null);
        var catalog=LocalDungeonDropCatalog.Parse(Common,Ground,[known,unknown],[definition]);
        Check.Equal(2,catalog.PoolCount);Check.Equal(1,catalog.UnsupportedCount);
        int supported=0,unsupported=0;
        for(uint seed=0;seed<256;seed++)
        {
            var run=Run(definition,seed);ulong trigger=ReferenceDraw(run,catalog.Hash,0,100);
            if(trigger is <35 or >=43)continue;
            var result=catalog.Roll(run,402,definition.Start.Monsters[0]);
            if(ReferenceDraw(run,catalog.Hash,2,4)==0)
            {supported++;Check.Equal(10u,result.Single().Template!.TemplateId);}
            else {unsupported++;Check.True(result.IsEmpty,"Unsupported selection retains its original weight and cannot be rerolled");}
        }
        Check.True(supported>0 && unsupported>0);
        foreach(var excluded in new[]{known with {Grade=1},known with {Grade=8},known with {MinimumLevel=8,Template=known.Template! with {MinimumLevel=8}},
            known with {Rarity=1},known with {CreationWeight=0}})
        {
            var empty=LocalDungeonDropCatalog.Parse(Common,Ground,[excluded],[definition]);
            for(uint seed=0;seed<128;seed++)
            {
                var run=Run(definition,seed);if(ReferenceDraw(run,empty.Hash,0,100) is >=35 and <43)
                    Check.True(empty.Roll(run,402,definition.Start.Monsters[0]).IsEmpty,"Empty rarity pool cannot fall back to another grade or rarity");
            }
        }
        return Task.CompletedTask;
    }
    private static Task Level21Expansion()=>LevelExpansion(21);
    private static Task Level22Expansion()=>LevelExpansion(22);
    private static Task LevelExpansion(byte level)
    {
        const string common="[gold drop ref table]\n20 100 0 21 100 0 22 100 0 23 100 0";
        const string ground="[item drop ref table]\n20 7 3 21 7 3 22 7 3 23 7 3\n[basis of rarity dicision]\n1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        var known=Candidate() with {Grade=20};
        // Actual supplemental IDs enter at levels21 and22 respectively. Synthetic
        // weights make retaining both unsupported outcomes independently observable.
        var unsupported=Candidate(101000245,Equipment+"\n[usable period]\n1") with {Grade=22,CreationWeight=3};
        var golemUnsupported=Candidate(10061,Equipment+"\n[usable period]\n1") with {Grade=24,CreationWeight=5};
        var oldDefinition=Definition(20);
        var legacy=LocalDungeonDropCatalog.Parse(common,ground,[known,unsupported,golemUnsupported],[oldDefinition]);
        Check.Equal(1,legacy.PoolCount);Check.Equal(0,legacy.UnsupportedCount);
        var definition=Definition(level);
        var expanded=LocalDungeonDropCatalog.Parse(common,ground,[known,unsupported,golemUnsupported],[definition]);
        Check.Equal(level==21?2:3,expanded.PoolCount);Check.Equal(level==21?1:2,expanded.UnsupportedCount);
        Check.Equal(level,expanded.PreparedLevels.Single());
        int supported=0,empty=0;
        // Rule-hash changes move deterministic SHA samples. Search a bounded
        // range for both rare branches instead of assuming the first256 hit both.
        for(uint seed=0;seed<4096&&(seed<256||supported==0||empty==0);seed++)
        {
            var oldRun=Run(oldDefinition,seed);
            if(ReferenceDraw(oldRun,legacy.Hash,0,100) is >=35 and <43)
                Check.Equal(10U,legacy.Roll(oldRun,402,oldRun.Definition!.Start.Monsters[0]).Single().Template!.TemplateId);
            var run=Run(definition,seed);
            if(ReferenceDraw(run,expanded.Hash,0,100) is <35 or >=43)continue;
            var rewards=expanded.Roll(run,402,definition.Start.Monsters[0]);
            if(ReferenceDraw(run,expanded.Hash,2,level==21?4UL:9UL)==0)
            {supported++;Check.Equal(10U,rewards.Single().Template!.TemplateId);}
            else {empty++;Check.True(rewards.IsEmpty,"New unsupported source weight cannot be removed or rerolled");}
        }
        Check.True(supported>0 && empty>0);
        Check.True(LocalDungeonDropCatalog.Parse(common,ground,[known],[Definition(23)]).PreparedLevels.SequenceEqual(new byte[]{23}));
        return Task.CompletedTask;
    }
    private static Task MainlineLevels()
    {
        // The new IDs belong to the complete export, outside all three legacy
        // subsets. Synthetic grades test preservation independently of the PVF.
        var known=Candidate();
        var unsupported=Candidate(100050884,Equipment+"\n[usable period]\n1") with {CreationWeight=3};
        for(byte level=3;level<=100;level++)
        {
            string common=$"[gold drop ref table]\n{level} 100 0";
            string ground=$"[item drop ref table]\n{level} 7 3\n[basis of rarity dicision]\n1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
            var definition=Definition(level);
            var allowed=known with {Grade=level};
            var retained=unsupported with {Grade=level};
            var catalog=LocalDungeonDropCatalog.Parse(common,ground,[allowed,retained],[definition]);
            Check.Equal(level<=22?1:2,catalog.PoolCount);
            Check.Equal(level<=22?0:1,catalog.UnsupportedCount);
            if(level is not (23 or 100))continue;
            int supported=0,empty=0,gold=0;
            for(uint seed=0;seed<512;seed++)
            {
                var run=Run(definition,seed);ulong trigger=ReferenceDraw(run,catalog.Hash,0,100);
                var rewards=catalog.Roll(run,402,definition.Start.Monsters[0]);
                Check.True(rewards.SequenceEqual(catalog.Roll(run,402,definition.Start.Monsters[0])));
                if(trigger<35){gold++;Check.Equal(100U,rewards.Single().Gold);}
                else if(trigger<43)
                {
                    if(ReferenceDraw(run,catalog.Hash,2,4)==0)
                    {supported++;Check.Equal(10U,rewards.Single().Template!.TemplateId);}
                    else {empty++;Check.True(rewards.IsEmpty,"Unsupported high-level candidate keeps its source weight");}
                }
                else Check.True(rewards.IsEmpty);
            }
            Check.True(supported>0 && empty>0 && gold>0);
            var lower=allowed with {Grade=level-7};
            var upper=allowed with {Grade=level+2,MinimumLevel=level+2,Template=allowed.Template! with {MinimumLevel=(byte)(level+2)}};
            Check.Equal(1,LocalDungeonDropCatalog.Parse(common,ground,[lower],[definition]).PoolCount);
            Check.Equal(1,LocalDungeonDropCatalog.Parse(common,ground,[upper],[definition]).PoolCount);
            foreach(var excluded in new[]{lower with {Grade=level-8},upper with {Grade=level+3},
                upper with {MinimumLevel=level+3,Template=upper.Template! with {MinimumLevel=(byte)(level+3)}}})
                Check.Equal(0,LocalDungeonDropCatalog.Parse(common,ground,[excluded],[definition]).PoolCount);
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(common,ground.Replace($"{level} 7 3",$"{level-1} 7 3"),[allowed],[definition]));
        }
        const string limitCommon="[gold drop ref table]\n101 100 0";
        const string limitGround="[item drop ref table]\n101 7 3\n[basis of rarity dicision]\n1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(limitCommon,limitGround,[known],[Definition(101)]));
        return Task.CompletedTask;
    }
    private static Task MainlineDefinitions()
    {
        var definition=Definition();var candidate=Candidate();
        var definitions=Enumerable.Range(1,700).Select(id=>definition with {Id=(uint)id}).ToArray();
        var catalog=LocalDungeonDropCatalog.Parse(Common,Ground,[candidate],definitions);
        Check.Equal(1,catalog.PoolCount);
        foreach(var selected in new[]{definitions[0],definitions[^1]})
        {
            var run=Run(selected,1);
            Check.True(catalog.Roll(run,402,selected.Start.Monsters[0]).SequenceEqual(catalog.Roll(run,402,selected.Start.Monsters[0])));
        }
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[candidate],definitions.Append(definitions[0])));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,Ground,[candidate],
            Enumerable.Range(1,4097).Select(id=>definition with {Id=(uint)id})));
        return Task.CompletedTask;
    }
    private static Task Provenance()
    {
        var definition=Definition();var known=Candidate();var other=Candidate(11);
        var first=LocalDungeonDropCatalog.Parse(Common,Ground,[known,other],[definition]);
        var reordered=LocalDungeonDropCatalog.Parse(Common,Ground,[other,known],[definition]);
        Check.Equal(first.Hash,reordered.Hash);
        foreach(var changed in new[]{
            LocalDungeonDropCatalog.Parse(Common+"\n[unused future parameter]\n1",Ground,[known,other],[definition]),
            LocalDungeonDropCatalog.Parse(Common,Ground+"\n[unused future parameter]\n1",[known,other],[definition]),
            LocalDungeonDropCatalog.Parse(Common,Ground,[known with {Template=null},other],[definition]),
            LocalDungeonDropCatalog.Parse(Common,Ground,[known with {DefinitionHash=new string('B',64),Template=known.Template! with {ResourceHash=new string('B',64)}},other],[definition]),
            LocalDungeonDropCatalog.Parse(Common,Ground,[known,other],[Definition(hash:new string('B',64))])})
            Check.True(first.Hash!=changed.Hash,"Complete source text and ordinary qualification are frozen rule identity");
        var wrong=Definition(hash:new string('B',64));
        Check.Throws<InvalidDataException>(()=>first.Roll(Run(wrong),402,wrong.Start.Monsters[0]));
        return Task.CompletedTask;
    }

    // Independent BinaryWriter encoding of the documented 60-byte SHA input.
    // This checks the stable algorithm and trigger boundaries, not a statistical
    // guarantee from a small sample or a production-created expected reward.
    private static ulong ReferenceDraw(LocalDungeonState run,string ruleHash,uint counter,ulong maximum,ushort actor=402)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
        {
            writer.Write(run.Seed);writer.Write(run.RunId.ToByteArray());writer.Write(actor);
            var monster=run.Definition!.Start.Monsters[0];writer.Write(monster.Code);writer.Write(monster.Level);writer.Write(monster.Type);
            writer.Write(Convert.FromHexString(ruleHash));
        }
        byte[] digest=SHA256.HashData(stream.ToArray());byte[] input=new byte[36];digest.CopyTo(input,0);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),counter);
        byte[] output=SHA256.HashData(input);
        ulong sample=BitConverter.ToUInt64(output,0);
        // Every synthetic selected vector is outside the tiny rejection prefix.
        Check.True(sample>=unchecked(0UL-maximum)%maximum);
        return sample%maximum;
    }
}
