using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ExperienceItemTests
{
    private static readonly string Hash=new('A',64);
    private static readonly Progression ProgressionCatalog=new();
    private static readonly Skills SkillCatalog=new();
    private static readonly Towns TownCatalog=new();
    private static LocalItemTemplate Template(uint id=7001)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
    private static LocalExperienceItemDefinition Definition(uint id=7001)=>new(Template(id),LocalExperienceItemKind.Fixed,450,[],99,10000,0,[]);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Experience item fixed percent inclusive table endpoints U32 rejection and exact level thresholds",Awards);
        yield return("Experience item U64 cumulative growth level100 cap and novice free skills retain profession and quests",Growth);
        yield return("110 mastery capsule consumes exactly one at Lv110 after class advancement via C30",MasteryCapsule);
        yield return("110 SP and TP skill books grant points at max level sync skill builds and enforce level and U16 guards",SkillPointBooks);
        yield return("Experience item SQLite growth source debit shared cooldown replay reconnect and last unit are atomic",Lifecycle);
        yield return("Experience item source scene lifetime permission cancellation and SQL rollback preserve every fact",Guards);
        yield return("Experience item loaded dungeon guards projection flag and immediate replay bind run room and scene",Dungeon);
        yield return("Experience item uncertain COMMIT preserves cause retires owner and restores actual debit and growth",UnknownCommit);
    }
    private static LocalCharacter Character(byte level=2,ulong experience=150)=>new(1,0,"EXP",0,level,1,0,
        new(ImmutableDictionary<string,long>.Empty.Add("sentinel",77).Add("hp_max",10000).Add("mp_max",8000)),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([new(10,3,8)],new(experience,13,3,0x21,100,156,0,1000,500),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,2)},true)
            {DuelSkills=new([new(10,1,12)],57,7)}};

    private static Task Awards()
    {
        var fixedItem=Definition();var character=Character();
        Check.Equal(450u,LocalExperienceItemRules.Award(character,fixedItem,ProgressionCatalog));
        var percent=fixedItem with {Kind=LocalExperienceItemKind.Percent,Value=33};
        Check.Equal(66u,LocalExperienceItemRules.Award(character,percent,ProgressionCatalog));
        // Award uses this level's complete threshold width, not remaining EXP.
        Check.Equal(66u,LocalExperienceItemRules.Award(Character(2,299),percent,ProgressionCatalog));
        Check.Equal(33u,LocalExperienceItemRules.Award(Character(1,0),percent,ProgressionCatalog));
        var table=fixedItem with {Kind=LocalExperienceItemKind.Table,Value=0,Bands=[new(1,2,25),new(3,99,75)]};
        foreach(var pair in new (byte Level,ulong Experience,uint Award)[]{(1,0,25),(2,150,25),(3,300,75),(99,485100,75)})
            Check.Equal(pair.Award,LocalExperienceItemRules.Award(Character(pair.Level,pair.Experience),table,ProgressionCatalog));
        foreach(var invalid in new[]{fixedItem with {Value=0},fixedItem with {Value=uint.MaxValue},fixedItem with {Bands=[new(1,2,1)]},
            percent with {Value=0},percent with {Value=uint.MaxValue},table with {Value=1},table with {Bands=[]},
            table with {Bands=[new(1,3,1),new(3,99,2)]},table with {Bands=[new(0,2,1)]},
            table with {Bands=[new(1,2,0)]},table with {Bands=[new(3,99,10)]},
            table with {Bands=[new(1,99,(uint)int.MaxValue+1)]},
            fixedItem with {Kind=(LocalExperienceItemKind)255}})
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Award(character,invalid,ProgressionCatalog));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Award(Character(100,495000),fixedItem,ProgressionCatalog));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Award(Character(2,99),fixedItem,ProgressionCatalog));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Award(Character(2,300),fixedItem,ProgressionCatalog));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Award(character,fixedItem,new Progression{InvalidThresholds=true}));
        Check.Throws<OverflowException>(()=>LocalExperienceItemRules.Award(Character(1,0),percent with {Value=int.MaxValue},new Progression{HugeThresholds=true}));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Award(Character(1,0),percent with {Value=100},new Progression{LargeThresholds=true,Scale=5_000_000_000L}));
        Check.Equal((uint)int.MaxValue,LocalExperienceItemRules.Award(character,fixedItem with {Value=int.MaxValue},ProgressionCatalog));
        return Task.CompletedTask;
    }

    private sealed class Progression:ILocalProgressionCatalog
    {
        public bool InvalidThresholds,HugeThresholds,LargeThresholds;
        public byte EffectiveMaxLevel {get;init;}=100;
        public LocalExperiencePresentationPolicy? ExperiencePresentation {get;init;}
        public long Scale=3_000_000_000L;
        public long ThresholdForNext(byte level)=>InvalidThresholds?1:HugeThresholds?level*90_000_000_000_000_000L:LargeThresholds?level*Scale:(long)level*(level+1)*50;
        public ushort SkillPointsAtLevel(byte level)=>2;
        public ushort TraitPointsAtLevel(byte level)=>(ushort)(level>=3?1:0);
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)
            =>saved with {Values=saved.Values.SetItem("hp_max",10000+level)};
    }

    private static async Task Growth()
    {
        var f=await Fixture.Create();var original=f.F.Account.Selected!;
        var large=original with {Gameplay=original.Gameplay with {Progression=original.Gameplay.Progression with {Experience=4_000_000_000UL}}};
        var account=f.F.Account with {Selected=large};
        var plan=LocalExperienceItemRules.Plan(account,f.F.Assets,f.Request(),Definition() with {Value=int.MaxValue},
            new Progression{LargeThresholds=true},SkillCatalog,TownCatalog,f.Now);
        Check.Equal(6_147_483_647UL,plan.Character.Gameplay.Progression.Experience);Check.Equal((byte)3,plan.Character.Level);
        Check.Equal((uint)int.MaxValue,plan.ExperienceAward);Check.Equal(2u,LocalItemRules.All(plan.Assets).Single().Count);
        var novice=original with {Gameplay=original.Gameplay with {Progression=original.Gameplay.Progression with {GrowType=0}}};
        plan=LocalExperienceItemRules.Plan(f.F.Account with {Selected=novice},f.F.Assets,f.Request(),Definition() with {Value=int.MaxValue},
            ProgressionCatalog,SkillCatalog,TownCatalog,f.Now);
        Check.Equal((byte)100,plan.Character.Level);Check.Equal((byte)0,plan.Character.Gameplay.Progression.GrowType);
        Check.Equal(novice.Gameplay.Quests,plan.Character.Gameplay.Quests);Check.True(plan.Character.Gameplay.Skills.Any(s=>s.Id==20));
        var progression110=new Progression{EffectiveMaxLevel=110};
        var level109=original with {Level=109,Gameplay=original.Gameplay with
            {Progression=original.Gameplay.Progression with {Experience=(ulong)progression110.ThresholdForNext(109)-10}}};
        var table=Definition() with {Kind=LocalExperienceItemKind.Table,Value=0,Bands=[new(100,110,10)],MaximumLevel=110};
        var account109=f.F.Account with {Selected=level109};
        plan=LocalExperienceItemRules.Plan(account109,f.F.Assets,f.Request(),table,progression110,SkillCatalog,TownCatalog,f.Now);
        Check.Equal((byte)110,plan.Character.Level);
        Check.Equal(10u,plan.ExperienceAward);
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(account109 with {Selected=plan.Character},
            f.F.Assets,f.Request(),table,progression110,SkillCatalog,TownCatalog,f.Now));

        Check.Equal(original.Gameplay.Progression.Experience,f.F.Account.Selected!.Gameplay.Progression.Experience);
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is 10 or 20
            ?new(id,id==10,1,0,[20],[],[],[],[],[20],[],id==20?(byte)1:(byte)0,"SYNTHETIC"):null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)
            =>job==0&&level>=3?[new(20,1)]:[];
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 38 or 39;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class Catalog:ILocalExperienceItemCatalog
    {
        public LocalExperienceItemDefinition Current=Definition();
        public LocalExperienceItemDefinition? GetExperienceItem(uint id)=>id==Current.Template.TemplateId?Current:null;
    }
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required PotionTests.FaultStore Store;
        public readonly Catalog Catalog=new();
        public long Now=1_000_000;
        public LocalExperienceItemReplay? Replay;
        public LocalDungeonState? Run;
        public LocalTownRecovery? Recovery;
        public LocalDungeonSettlementState? Settlement;
        public LocalExperienceItemCommand Request(ushort sequence=321)=>new(sequence,
            LocalItemRules.All(F.Assets).FirstOrDefault(i=>i.Template.TemplateId==7001)?.Slot??65,0,0x01020304,7001);
        public ICommandExecutor Executor=>new LocalExperienceItemExecutor(Store,Catalog,ProgressionCatalog,SkillCatalog,TownCatalog,new FoundationExecutor(),()=>Now);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);var modules=context.Snapshot.Modules!;
            if(Replay is not null)modules=modules.SetItem(typeof(LocalExperienceItemReplay),Replay);
            if(Run is not null)modules=modules.SetItem(typeof(LocalDungeonState),Run);
            if(Recovery is not null)modules=modules.SetItem(typeof(LocalTownRecovery),Recovery);
            if(Settlement is not null)modules=modules.SetItem(typeof(LocalDungeonSettlementState),Settlement);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public uint Count=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==7001).Aggregate(0u,(n,i)=>n+i.Count);
        public async Task<LocalExperienceItemOutcome> Apply(LocalExperienceItemStatus expected,LocalExperienceItemCommand? request=null)
        {
            var effect=await Executor.ExecuteAsync(request??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalExperienceItemOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(expected,result.Result);
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalExperienceItemReplay r:Replay=r;break;}
            return result;
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(assets,await F.Store.ReadAssetsAsync(F.Account,default)));}
        public static async Task<Fixture> Create(Guid? owner=null)
        {
            var f=await QuestCinematicTests.Fixture.Create("experience-item",owner);var sample=Character();var c=f.Account.Selected!;
            await f.Save(c with {Level=sample.Level,Stats=sample.Stats,Gameplay=sample.Gameplay});
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new(Template(),3,new(0,0))]);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return new(){F=f,Store=new(f.Store)};
        }
    }

    private static async Task MasteryCapsule()
    {
        var f=await Fixture.Create();
        var template=Template(10327268);
        var presentation=new LocalExperiencePresentationPolicy(599500,[100_000_000],110);
        var progression=new Progression{EffectiveMaxLevel=110,ExperiencePresentation=presentation};
        var character=f.F.Account.Selected!;
        await f.F.Save(character with {Level=110,Gameplay=character.Gameplay with
            {Progression=character.Gameplay.Progression with {Experience=presentation.MaximumExperience}}});
        var grants=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,[new(template,2,new(0,0))]);
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,grants,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        var account=f.F.Account;
        var assets=f.F.Assets;
        var promoted=account.Selected!;
        ushort slot=LocalItemRules.All(assets).Single(item=>item.Template.TemplateId==template.TemplateId).Slot;
        var definition=new LocalExperienceItemDefinition(template,LocalExperienceItemKind.Mastery,50_000_000,[],110,0,null,[])
            {NativeBook=true};
        f.Catalog.Current=definition;
        var executor=new LocalExperienceItemExecutor(f.Store,f.Catalog,progression,SkillCatalog,TownCatalog,new FoundationExecutor(),()=>f.Now);
        var effect=await executor.ExecuteAsync(new LocalExperienceBookCommand(11,slot),f.Context(),default);
        using var prepared=effect.Prepared;
        var outcome=(LocalExperienceItemOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
        Check.True(outcome.Result==LocalExperienceItemStatus.Used,outcome.Reason??outcome.Status);
        Check.True(outcome.MasteryAward);
        var next=outcome.Account.Selected!;
        Check.Equal((byte)110,next.Level);
        Check.Equal(50_000_000UL,presentation.Project(next.Level,next.Gameplay.Progression.Experience).MasteryExperience);
        Check.Equal(1u,LocalItemRules.All(outcome.Assets!).Single(item=>item.Template.TemplateId==template.TemplateId).Count);
        Check.Equal(promoted.Gameplay.Quests,next.Gameplay.Quests);
        Check.Equal(promoted.Gameplay.Progression.Sp,next.Gameplay.Progression.Sp);
        var use=new LocalExperienceItemCommand(11,slot,0,0,template.TemplateId){NativeBook=true};
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(account,assets,
            use with {NativeBook=false,NativeReference=1},definition,progression,SkillCatalog,TownCatalog,f.Now));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(account with {Selected=promoted with {Level=109}},
            assets,use,definition,progression,SkillCatalog,TownCatalog,f.Now));
        var novice=promoted with {Gameplay=promoted.Gameplay with {Progression=promoted.Gameplay.Progression with {GrowType=0}}};
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(account with {Selected=novice},assets,use,definition,
            progression,SkillCatalog,TownCatalog,f.Now));
        foreach(byte job in new byte[]{9,10})
        {
            var natural=novice with {Job=job};
            var plan=LocalExperienceItemRules.Plan(account with {Selected=natural},assets,use,definition,
                progression,SkillCatalog,TownCatalog,f.Now);
            Check.Equal(job,plan.Character.Job);
            Check.Equal(50_000_000u,plan.ExperienceAward);
            var invalid=promoted with {Job=job,Gameplay=promoted.Gameplay with
                {Progression=promoted.Gameplay.Progression with {GrowType=1}}};
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(account with {Selected=invalid},
                assets,use,definition,progression,SkillCatalog,TownCatalog,f.Now));
        }
    }

    private static async Task SkillPointBooks()
    {
        var f=await Fixture.Create();
        var progression=new Progression{EffectiveMaxLevel=110};
        var baseChar=f.F.Account.Selected!;
        await f.F.Save(baseChar with
        {
            Level=110,
            Gameplay=baseChar.Gameplay with
            {
                Progression=baseChar.Gameplay.Progression with {Experience=599500,Sp=100,Tp=20},
                DuelSkills=new([new(10,1,12)],57,7)
            }
        });
        var spTemplate=Template(1038);
        var tpTemplate=Template(1205) with {MinimumLevel=50};
        var grants=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,[new(spTemplate,2,new(0,0)),new(tpTemplate,2,new(0,0))]);
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,grants,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}

        ushort spSlot=LocalItemRules.All(f.F.Assets).Single(item=>item.Template.TemplateId==1038).Slot;
        ushort tpSlot=LocalItemRules.All(f.F.Assets).Single(item=>item.Template.TemplateId==1205).Slot;
        var spDef=new LocalExperienceItemDefinition(spTemplate,LocalExperienceItemKind.SkillPoint,20,[],110,0,null,[]){NativeBook=true};
        var tpDef=new LocalExperienceItemDefinition(tpTemplate,LocalExperienceItemKind.TraitPoint,5,[],110,0,null,[]){NativeBook=true};
        var executor=new LocalExperienceItemExecutor(f.Store,f.Catalog,progression,SkillCatalog,TownCatalog,new FoundationExecutor(),()=>f.Now);

        // Dual skill style page 2 propagation + transition validation.
        var styledChar=f.F.Account.Selected! with
        {
            Gameplay=f.F.Account.Selected!.Gameplay with {SkillStyles=new(0,new([new(10,3,8)],200,30))}
        };
        var styledSpPlan=LocalExperienceItemRules.Plan(f.F.Account with {Selected=styledChar},f.F.Assets,
            new(20,spSlot,0,0,1038){NativeBook=true},spDef,progression,SkillCatalog,TownCatalog,f.Now);
        Check.Equal((ushort)220,styledSpPlan.Character.Gameplay.SkillStyles!.Other.Sp);
        LocalSkillStyles.ValidateTransition(styledChar.Gameplay,styledSpPlan.Character.Gameplay);
        var styledTpPlan=LocalExperienceItemRules.Plan(f.F.Account with {Selected=styledChar},f.F.Assets,
            new(20,tpSlot,0,0,1205){NativeBook=true},tpDef,progression,SkillCatalog,TownCatalog,f.Now);
        Check.Equal((ushort)35,styledTpPlan.Character.Gameplay.SkillStyles!.Other.Tp);
        LocalSkillStyles.ValidateTransition(styledChar.Gameplay,styledTpPlan.Character.Gameplay);

        // SP +20 at max level (Lv110): updates active Sp and DuelSkills.Sp, leaves Level/Exp/Tp intact.
        f.Catalog.Current=spDef;
        var spEffect=await executor.ExecuteAsync(new LocalExperienceBookCommand(21,spSlot),f.Context(),default);
        using(var prepared=spEffect.Prepared)
        {
            var outcome=(LocalExperienceItemOutcome)(prepared!.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalExperienceItemStatus.Used,outcome.Result);
            Check.Equal(0u,outcome.ExperienceAward);
            Check.Equal(20u,outcome.SkillPointAward);
            Check.Equal(0u,outcome.TraitPointAward);
            var next=outcome.Account.Selected!;
            Check.Equal((byte)110,next.Level);
            Check.Equal(599500UL,next.Gameplay.Progression.Experience);
            Check.Equal((ushort)120,next.Gameplay.Progression.Sp);
            Check.Equal((ushort)20,next.Gameplay.Progression.Tp);
            Check.Equal((ushort)77,next.Gameplay.DuelSkills!.Sp);
            Check.Equal(1u,LocalItemRules.All(outcome.Assets!).Single(item=>item.Template.TemplateId==1038).Count);
            f.F.Account=outcome.Account;f.F.Assets=outcome.Assets!;
        }

        // TP +5 at max level (Lv110): updates active Tp and DuelSkills.Tp.
        f.Catalog.Current=tpDef;
        var tpEffect=await executor.ExecuteAsync(new LocalExperienceBookCommand(22,tpSlot),f.Context(),default);
        using(var prepared=tpEffect.Prepared)
        {
            var outcome=(LocalExperienceItemOutcome)(prepared!.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalExperienceItemStatus.Used,outcome.Result);
            Check.Equal(0u,outcome.ExperienceAward);
            Check.Equal(0u,outcome.SkillPointAward);
            Check.Equal(5u,outcome.TraitPointAward);
            var next=outcome.Account.Selected!;
            Check.Equal((ushort)120,next.Gameplay.Progression.Sp);
            Check.Equal((ushort)25,next.Gameplay.Progression.Tp);
            Check.Equal((ushort)12,next.Gameplay.DuelSkills!.Tp);
            Check.Equal(1u,LocalItemRules.All(outcome.Assets!).Single(item=>item.Template.TemplateId==1205).Count);
            f.F.Account=outcome.Account;f.F.Assets=outcome.Assets!;
        }

        // Persisted across reconnect.
        await f.F.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)120,f.F.Account.Selected!.Gameplay.Progression.Sp);
        Check.Equal((ushort)25,f.F.Account.Selected!.Gameplay.Progression.Tp);

        // Below minimum level (Lv49 for TP book) is rejected cleanly without consuming the item.
        var lowLevel=f.F.Account with {Selected=f.F.Account.Selected! with {Level=49}};
        var tpUse=new LocalExperienceItemCommand(23,tpSlot,0,0,1205){NativeBook=true};
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(lowLevel,f.F.Assets,tpUse,tpDef,progression,SkillCatalog,TownCatalog,f.Now));

        // U16 overflow is rejected cleanly without consuming the item.
        var nearCap=f.F.Account with
        {
            Selected=f.F.Account.Selected! with
            {
                Gameplay=f.F.Account.Selected!.Gameplay with
                {
                    Progression=f.F.Account.Selected.Gameplay.Progression with {Sp=ushort.MaxValue}
                }
            }
        };
        var spUse=new LocalExperienceItemCommand(24,spSlot,0,0,1038){NativeBook=true};
        Check.Throws<OverflowException>(()=>LocalExperienceItemRules.Plan(nearCap,f.F.Assets,spUse,spDef,progression,SkillCatalog,TownCatalog,f.Now));
    }

    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var original=f.F.Account.Selected!;var source=LocalItemRules.All(f.F.Assets).Single();
        var request=f.Request();var used=await f.Apply(LocalExperienceItemStatus.Used,request);
        Check.True(!used.InDungeon);
        Check.Equal(450u,used.ExperienceAward);Check.Equal(2u,f.Count);var next=f.F.Account.Selected!;
        Check.Equal((byte)4,next.Level);Check.Equal(600UL,next.Gameplay.Progression.Experience);
        Check.Equal((ushort)17,next.Gameplay.Progression.Sp);Check.Equal((ushort)5,next.Gameplay.Progression.Tp);
        Check.Equal((ushort)61,next.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)9,next.Gameplay.DuelSkills.Tp);
        Check.Equal(new LocalLearnedSkill(10,3,8),next.Gameplay.Skills.Single(s=>s.Id==10));
        Check.Equal(new LocalLearnedSkill(10,1,12),next.Gameplay.DuelSkills.Skills.Single(s=>s.Id==10));
        Check.True(next.Gameplay.Skills.Any(s=>s.Id==20));Check.True(next.Gameplay.DuelSkills.Skills.Any(s=>s.Id==20));
        Check.Equal(original.Gameplay.Progression.GrowType,next.Gameplay.Progression.GrowType);Check.Equal(original.Gameplay.Quests,next.Gameplay.Quests);
        Check.Equal(77L,next.Stats.Get("sentinel"));Check.Equal(10004L,next.Stats.Get("hp_max"));
        Check.Equal(original.Gameplay.Progression.Hp,next.Gameplay.Progression.Hp);Check.Equal(1_010_000L,next.Gameplay.PotionCooldowns["group:0"]);
        Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).Single().InstanceId);Check.True(f.F.Assets.Receipts.IsEmpty);
        string facts=f.F.Facts();var assets=f.F.Assets;await f.Apply(LocalExperienceItemStatus.Replay,request);await f.Unchanged(facts,assets);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=322});await f.Unchanged(facts,assets);
        var stale=f.Context();await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=323});Check.Equal(2u,f.Count);
        var old=await f.Executor.ExecuteAsync(request,stale,default);Check.Equal(LocalExperienceItemStatus.LeaseLost,((LocalExperienceItemOutcome)old.Outcome!).Result);
        f.Now=1_009_999;await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=324});
        f.Now=1_010_000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=325});Check.Equal(1u,f.Count);
        f.Now+=10000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=326});Check.Equal(0u,f.Count);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=327});
        var restarted=new SqliteStateStore(f.F.File);await restarted.InitializeLocalEntryAsync(default);
        var restored=await restarted.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default);
        Check.Equal(1500UL,restored.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)6,restored.Selected.Level);
        Check.True(LocalItemRules.All(await restarted.ReadAssetsAsync(restored,default)).IsEmpty);
    }

    private static async Task Guards()
    {
        var f=await Fixture.Create();var request=f.Request();string facts=f.F.Facts();var assets=f.F.Assets;
        foreach(var invalid in new[]{request with {List=2},request with {Slot=64},request with {Reserved=1},
            request with {NativeReference=0},request with {TemplateId=7002}})
        {await f.Apply(LocalExperienceItemStatus.Rejected,invalid);await f.Unchanged(facts,assets);}
        var definition=f.Catalog.Current;
        foreach(var invalid in new[]{definition with {MaximumLevel=1},definition with {ImpossibleJobs=1},definition with {Template=definition.Template with {UsableJobs=2}},
            definition with {Template=definition.Template with {ResourceHash=new string('B',64)}},
            definition with {Template=definition.Template with {ResourceExpiration=999}},definition with {UsablePlaces=["seria room"]},
            definition with {UsablePlaces=["dungeon"]},definition with {UsablePlaces=["village","unknown"]}})
        {f.Catalog.Current=invalid;await f.Apply(LocalExperienceItemStatus.Rejected);await f.Unchanged(facts,assets);}
        f.Catalog.Current=definition;
        var loading=await f.Executor.ExecuteAsync(request,f.Context(f.F.Account with {Phase=LocalEntryPhase.TownLoading}),default);
        Check.Equal(LocalExperienceItemStatus.Rejected,((LocalExperienceItemOutcome)loading.Outcome!).Result);
        var c=f.F.Account.Selected!;
        foreach(var state in new[]{LocalDungeonPhase.Selecting,LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
        {
            f.Run=new(f.F.Account.OwnerGuid,f.F.Account.Epoch,c.Id,state,1,[],null);
            await f.Apply(LocalExperienceItemStatus.Rejected);await f.Unchanged(facts,assets);
        }
        f.Run=null;f.Recovery=new(f.F.Account.OwnerGuid,f.F.Account.Epoch,c.Id,Guid.NewGuid());
        await f.Apply(LocalExperienceItemStatus.Rejected);f.Recovery=null;
        foreach(string change in new[]{"'$.Locked',json('true')","'$.ExpiresAt',999"})
        {
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,"+change+")");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);var prior=f.F.Assets;
            await f.Apply(LocalExperienceItemStatus.Rejected);await f.Unchanged(facts,prior);
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',NULL)");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);
        }
        using(var cancel=new CancellationTokenSource())
        {cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(request,f.Context(),cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(request,f.Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        await f.Unchanged(facts,assets);
        f.F.Sql("CREATE TRIGGER reject_experience_item BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'experience item rollback'); END");
        try{await f.Apply(LocalExperienceItemStatus.PersistenceFailure);await f.Unchanged(facts,assets);}
        finally{f.F.Sql("DROP TRIGGER reject_experience_item");}
        // Existing potion group0 state blocks the EXP source using that group.
        await f.F.Save(c with {Gameplay=c.Gameplay with {PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("group:0",f.Now+1)}});
        await f.Apply(LocalExperienceItemStatus.Rejected);f.Now++;
        await f.Apply(LocalExperienceItemStatus.Used);Check.Equal(2u,f.Count);
    }

    private static async Task Dungeon()
    {
        var f=await Fixture.Create();
        // A loaded dungeon does not borrow the origin town's position rules.
        await f.F.Position(99,0,1,1);var account=f.F.Account;var character=account.Selected!;
        var first=new LocalDungeonRoom(0,0,501,[]);var second=new LocalDungeonRoom(1,0,502,[]);
        var definition=new LocalDungeonDefinition(1,1,0,1,0,first){Rooms=[first,second],ResourceHash=Hash};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Ready,1,[],definition)
            {RunId=Guid.NewGuid(),Room=first,InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty.Add((0,0))};
        Check.True(LocalExperienceItemRules.CanUse(account,run,null));
        string facts=f.F.Facts();var assets=f.F.Assets;var request=f.Request();
        foreach(var invalid in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {Phase=LocalDungeonPhase.Selecting},
            run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1},run with {CharacterId=999},
            run with {RunId=Guid.Empty},run with {Definition=null},run with {Death=new(0,0,0,0,"")}})
        {
            Check.True(!LocalExperienceItemRules.CanUse(account,invalid,null));f.Run=invalid;
            await f.Apply(LocalExperienceItemStatus.Rejected,request);await f.Unchanged(facts,assets);
        }
        f.Run=run;f.Settlement=new(account.OwnerGuid,account.Epoch,character.Id,run.RunId,402);
        Check.True(!LocalExperienceItemRules.CanUse(account,run,null,f.Settlement));
        await f.Apply(LocalExperienceItemStatus.Rejected,request);await f.Unchanged(facts,assets);f.Settlement=null;
        f.Recovery=new(account.OwnerGuid,account.Epoch,character.Id,run.RunId);
        await f.Apply(LocalExperienceItemStatus.Rejected,request);await f.Unchanged(facts,assets);f.Recovery=null;
        var dead=account with {Selected=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=0}}}};
        Check.True(!LocalExperienceItemRules.CanUse(dead,run,null));
        var deadOutcome=await f.Executor.ExecuteAsync(request,f.Context(dead),default);
        Check.Equal(LocalExperienceItemStatus.Rejected,((LocalExperienceItemOutcome)deadOutcome.Outcome!).Result);
        var item=f.Catalog.Current;f.Catalog.Current=item with {UsablePlaces=["village"]};
        await f.Apply(LocalExperienceItemStatus.Rejected,request);await f.Unchanged(facts,assets);
        // No explicit restriction is the common native resource shape.
        f.Catalog.Current=item with {CooldownMilliseconds=0};
        var used=await f.Apply(LocalExperienceItemStatus.Used,request);Check.True(used.InDungeon);
        Check.True(ReferenceEquals(run,f.Run));Check.Equal(2u,f.Count);Check.Equal(600UL,f.F.Account.Selected!.Gameplay.Progression.Experience);
        facts=f.F.Facts();assets=f.F.Assets;var replay=await f.Apply(LocalExperienceItemStatus.Replay,request);
        Check.True(replay.InDungeon);await f.Unchanged(facts,assets);
        f.Run=run with {RunId=Guid.NewGuid()};
        Check.True(LocalExperienceItemRules.Scene(f.F.Account,run)!=LocalExperienceItemRules.Scene(f.F.Account,f.Run));
        await f.Apply(LocalExperienceItemStatus.Used,request);Check.Equal(1u,f.Count);
        var previous=f.Run!;f.Run=previous with {Room=second,InitializedRooms=previous.InitializedRooms.Add((1,0))};
        Check.True(LocalExperienceItemRules.Scene(f.F.Account,previous)!=LocalExperienceItemRules.Scene(f.F.Account,f.Run));
        f.Catalog.Current=f.Catalog.Current with {UsablePlaces=["dungeon"]};
        await f.Apply(LocalExperienceItemStatus.Used,request);Check.Equal(0u,f.Count);
        Check.Equal(1500UL,f.F.Account.Selected!.Gameplay.Progression.Experience);
        facts=f.F.Facts();assets=f.F.Assets;await f.Apply(LocalExperienceItemStatus.Replay,request);await f.Unchanged(facts,assets);
        var cinematic=second with {CinematicLayer=new(1,0,503,[])};
        var scene=f.Run! with {Room=cinematic,InCinematicLayer=true};
        Check.True(LocalExperienceItemRules.Scene(f.F.Account,f.Run)!=LocalExperienceItemRules.Scene(f.F.Account,scene));
        // The same request after another loaded room is a new attempt, not a
        // permanent frame-number receipt; an empty source then rejects it.
        f.Run=scene;await f.Apply(LocalExperienceItemStatus.Rejected,request);await f.Unchanged(facts,assets);
    }

    private sealed record Boot(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticExperienceBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticExperienceBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticExperienceBoot",new Boot(Fixture)))
                :Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.Fixture=f;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticExperienceBoot"));var before=f.F.Assets;f.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(f.Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.F.Reconnect(Guid.NewGuid());f.Replay=null;bool committed=fault==PotionTests.Fault.After;
            Check.Equal(committed?2u:3u,f.Count);Check.Equal(committed?600UL:150UL,f.F.Account.Selected!.Gameplay.Progression.Experience);
            Check.Equal(committed?(byte)4:(byte)2,f.F.Account.Selected.Level);Check.True(f.F.Assets.Receipts.IsEmpty);
            await f.Apply(committed?LocalExperienceItemStatus.Rejected:LocalExperienceItemStatus.Used);
        }
    }
}
