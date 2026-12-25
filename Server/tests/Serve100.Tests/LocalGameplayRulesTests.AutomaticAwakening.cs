using System.Collections.Immutable;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private sealed class AutomaticAwakeningCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition Second {get;}=new(238,true,85,5,[40],[0,0,0,0,0,0],[],[2],
            [0,0,0,0,0,0,0,0,0,30,30,30,0,0,0,0,0,0],[200,100],[],0,"SYNTHETIC")
            {QuestDiscount=new(6413,[200,100])};
        public LocalSkillDefinition Passive {get;}=new(233,false,75,3,[40],[0,0,0,0,0,0],[],[2],
            [0,0,0,0,0,0,0,0,0,30,30,30,0,0,0,0,0,0],[80],[],0,"SYNTHETIC")
            {QuestDiscount=new(6413,[35])};
        public LocalSkillDefinition Ordinary {get;}=new(19,true,1,0,[20],[],[],[],[],[10],[],0,"SYNTHETIC");
        public LocalSkillDefinition Foreign {get;init;}=new(303,true,85,5,[40],[],[],[2],
            [0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,30,30,30],[200,100],[],0,"SYNTHETIC")
            {QuestDiscount=new(6413,[200,100])};
        public LocalSkillDefinition? Get(byte job,ushort id)=>job!=0?null:id switch {238=>Second,233=>Passive,19=>Ordinary,303=>Foreign,_=>null};
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow is 1 or 3;
        public ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)=>job==0?[Second,Foreign]:[];
    }
    private static LocalGameplayProfile AutomaticProfile(bool cleared=true)=>LocalGameplayProfile.Empty with
    {
        Initialized=true,Skills=[],Progression=LocalProgressionState.Empty with {GrowType=0x33,Sp=99,Tp=7,Hp=100,Mp=80},
        Quests=LocalQuestState.Empty with {Cleared=cleared?ImmutableDictionary<ushort,byte>.Empty.Add(6413,1):ImmutableDictionary<ushort,byte>.Empty}
    };
    private static IEnumerable<(string,Func<Task>)> AutomaticAwakeningCases()
    {
        yield return("Gameplay automatic awakening restores zero cost second active without free ordinary or passive skills",AutomaticAwakeningRestore);
        yield return("Gameplay automatic awakening restores zero cost passive creator second awakening with contract and passive slot",AutomaticAwakeningCreatorPassive);
        yield return("Gameplay automatic awakening missing primary cap respects branch and removes foreign free ranks",AutomaticAwakeningForeign);
        yield return("Gameplay automatic awakening quest refund precedes automatic ranks and remains idempotent",AutomaticAwakeningQuest);
        yield return("Gameplay automatic awakening reset retains learned ranks and refuses manual refund",AutomaticAwakeningReset);
        yield return("Gameplay automatic awakening recovery restores independent pages contract expiry and exact proof",AutomaticAwakeningRecovery);
        yield return("Gameplay automatic awakening SQLite recovery rollback owner fence reconnect and atomic page switch",()=>AutomaticAwakeningStorage(false));
        yield return("Gameplay automatic awakening online contract activation restores pages before native skill projection",AutomaticAwakeningContractProjection);
        yield return("Gameplay automatic awakening contract purchase keeps exact commerce replay without double payment",AutomaticAwakeningPurchaseReplay);
    }
    private static Task AutomaticAwakeningRestore()
    {
        var catalog=new AutomaticAwakeningCatalog();var profile=AutomaticProfile();
        var restored=LocalSkillsRules.Advance(0,100,profile,0x33,catalog);
        Check.Equal((byte)4,restored.Skills.Single(s=>s.Id==238).Level);
        Check.Equal(profile.Progression,restored.Progression);
        Check.True(restored.Skills.All(s=>s.Id is not (19 or 233)));
        Check.True(LocalSkillsRules.Advance(0,100,AutomaticProfile(false),0x33,catalog).Skills.IsEmpty);
        Check.True(LocalSkillsRules.Advance(0,100,profile with {Progression=profile.Progression with {GrowType=0x31}},0x31,catalog).Skills.IsEmpty);
        Check.True(LocalSkillsRules.Advance(0,84,profile,0x33,catalog).Skills.IsEmpty);
        Check.Equal((byte)3,LocalSkillsRules.Advance(0,95,profile,0x33,catalog).Skills.Single().Level);
        return Task.CompletedTask;
    }
    private static Task AutomaticAwakeningCreatorPassive()
    {
        var createSpace=new LocalSkillDefinition(262,false,85,5,[50],[0,0,0,0,0,0],[],[2],
            [40,40,40,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0],[150,100],[],0,"SYNTHETIC")
            {QuestDiscount=new(6413,[150,100])};
        var theCreation=new LocalSkillDefinition(274,false,75,3,[50],[0,0,0,0,0,0],[],[2],
            [40,40,40,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0],[80],[],0,"SYNTHETIC")
            {QuestDiscount=new(6413,[35])};
        var catalog=new CreatorAutomaticCatalog(createSpace,theCreation);
        var profile=AutomaticProfile() with
        {
            Progression=LocalProgressionState.Empty with {GrowType=0x30,Sp=99,Tp=7,Hp=100,Mp=80},
            Skills=[new(262,4,105)]
        };
        var restored=LocalAutomaticAwakeningRules.RestorePage(10,110,profile,catalog,false);
        Check.Equal(new LocalLearnedSkill(262,6,105),restored.Skills.Single());
        var withContract=LocalAutomaticAwakeningRules.RestorePage(10,110,profile,catalog,true);
        Check.Equal(new LocalLearnedSkill(262,7,105),withContract.Skills.Single());
        var fresh=LocalAutomaticAwakeningRules.RestorePage(10,110,profile with {Skills=[]},catalog,true);
        Check.Equal((byte)7,fresh.Skills.Single().Level);
        Check.True(fresh.Skills.Single().Slot>=102);
        return Task.CompletedTask;
    }
    private sealed class CreatorAutomaticCatalog(LocalSkillDefinition createSpace,LocalSkillDefinition theCreation) : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job!=10?null:id switch {262=>createSpace,274=>theCreation,_=>null};
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)=>job==10?[createSpace,theCreation]:[];
    }
    private static Task AutomaticAwakeningQuest()
    {
        var catalog=new AutomaticAwakeningCatalog();var before=AutomaticProfile(false) with {Skills=[new(238,2,7)]};
        var after=before with {Quests=AutomaticProfile().Quests};
        ImmutableArray<LocalSkillQuestEffect> effects=[new(0,238,true,false)];
        var result=LocalSkillsRules.ApplyQuestEffects(0,100,before,after,effects,catalog,true);
        Check.Equal((ushort)399,result.Progression.Sp);Check.Equal((byte)5,result.Skills.Single().Level);
        Check.Equal((ushort)7,result.Skills.Single().Slot);
        var replay=LocalSkillsRules.ApplyQuestEffects(0,100,result,result,effects,catalog,true);
        Check.Equal(result.Progression,replay.Progression);Check.True(result.Skills.SequenceEqual(replay.Skills));
        var missing=LocalSkillsRules.ApplyQuestEffects(0,100,AutomaticProfile(false),AutomaticProfile(),effects,catalog);
        Check.Equal((byte)4,missing.Skills.Single().Level);Check.Equal((ushort)99,missing.Progression.Sp);
        return Task.CompletedTask;
    }
    private static Task AutomaticAwakeningForeign()
    {
        var catalog=new AutomaticAwakeningCatalog();var profile=AutomaticProfile();var foreign=catalog.Foreign;
        Check.Equal(0,foreign.Cap(100,0x33));Check.Equal(4,foreign.Cap(100,0x35));
        Check.Equal(0,foreign.Cap(100,0x23));Check.Equal(4,foreign.Cap(100,0x25));
        Check.Equal(0,foreign.Cap(100,5));
        Check.Equal(4,(foreign with {SecondMaximum=[]}).Cap(100,0x33));
        Check.Equal(4,(foreign with {GrowMaximum=[0,0,0,30,0,0]}).Cap(100,0x33));
        var polluted=profile with {Skills=[new(238,1,7),new(303,4,8),new(19,2,2),new(233,2,102)]};
        var restored=LocalAutomaticAwakeningRules.RestorePage(0,100,polluted,catalog);
        Check.True(restored.Skills.All(s=>s.Id!=303));Check.Equal(profile.Progression,restored.Progression);
        Check.Equal(new LocalLearnedSkill(238,4,7),restored.Skills.Single(s=>s.Id==238));
        Check.Equal(new LocalLearnedSkill(19,2,2),restored.Skills.Single(s=>s.Id==19));
        Check.Equal(new LocalLearnedSkill(233,2,102),restored.Skills.Single(s=>s.Id==233));
        Check.True(ReferenceEquals(restored,LocalAutomaticAwakeningRules.RestorePage(0,100,restored,catalog)));
        var unpaid=polluted with {Quests=AutomaticProfile(false).Quests};
        Check.True(ReferenceEquals(unpaid,LocalAutomaticAwakeningRules.RestorePage(0,100,unpaid,catalog)));
        var shortTable=new AutomaticAwakeningCatalog {Foreign=foreign with {GrowMaximum=[0,0,0]}};
        Check.True(LocalAutomaticAwakeningRules.RestorePage(0,100,polluted,shortTable).Skills.All(s=>s.Id!=303));
        var paid=new AutomaticAwakeningCatalog {Foreign=foreign with {QuestDiscount=new(6413,[100])}};
        Check.True(LocalAutomaticAwakeningRules.RestorePage(0,100,polluted,paid).Skills.Any(s=>s.Id==303));
        var initial=new AutomaticAwakeningCatalog {Foreign=foreign with {FreeLevel=1}};
        Check.True(LocalAutomaticAwakeningRules.RestorePage(0,100,polluted,initial).Skills.Any(s=>s.Id==303));
        var earlierStage=new AutomaticAwakeningCatalog {Foreign=foreign with
            {SecondMaximum=[0,0,0,0,0,0,0,0,0,30,0,0,0,0,0,0,0,0]}};
        Check.True(LocalAutomaticAwakeningRules.RestorePage(0,100,polluted,earlierStage).Skills.Any(s=>s.Id==303));
        var owner=profile with {Progression=profile.Progression with {GrowType=0x35}};
        Check.Equal(new LocalLearnedSkill(303,5,0),LocalAutomaticAwakeningRules.RestorePage(0,100,owner,catalog,true).Skills.Single());
        return Task.CompletedTask;
    }
    private static Task AutomaticAwakeningReset()
    {
        var catalog=new AutomaticAwakeningCatalog();var profile=AutomaticProfile() with {Skills=[new(238,4,7),new(19,2,3),new(233,3,102)]};
        var reset=LocalSkillResetRules.Reset(0,100,profile,0,catalog);
        Check.Equal((byte)4,reset.Skills.Single(s=>s.Id==238).Level);Check.Equal((ushort)7,reset.Skills.Single().Slot);
        Check.Equal((ushort)254,reset.Sp);Check.Equal((ushort)7,reset.Tp);
        SkillError(18,()=>LocalSkillsRules.Train(0,100,profile,new(0,0,[new(238,1,true)]),catalog));
        var missing=LocalSkillResetRules.Reset(0,100,AutomaticProfile(),0,catalog);
        Check.Equal((byte)4,missing.Skills.Single().Level);Check.Equal((ushort)99,missing.Sp);
        return Task.CompletedTask;
    }
    private static Task AutomaticAwakeningRecovery()
    {
        var catalog=new AutomaticAwakeningCatalog();var now=new DateTimeOffset(2026,11,12,12,0,0,TimeSpan.Zero);
        var profile=AutomaticProfile() with {SkillStyles=new(0,new([],17,8)),DuelSkills=new([],31,9)};
        var character=new LocalCharacter(1,0,"AUTOMATIC",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Selected=character,Characters=[character],
            Premium=LocalAccountPremium.Empty with {SkillMasterExpiresAt=now.AddHours(1).ToUnixTimeSeconds()}};
        var restored=LocalAutomaticAwakeningRules.Recover(account,catalog,now);
        Check.Equal((byte)5,restored.Skills.Single().Level);Check.Equal((byte)5,restored.SkillStyles!.Other.Skills.Single().Level);
        Check.Equal((byte)4,restored.DuelSkills!.Skills.Single().Level);
        Check.Equal(profile.Progression,restored.Progression);Check.Equal((ushort)17,restored.SkillStyles.Other.Sp);
        Check.Equal((ushort)31,restored.DuelSkills.Sp);Check.Equal((ushort)8,restored.SkillStyles.Other.Tp);Check.Equal((ushort)9,restored.DuelSkills.Tp);
        var next=character with {Gameplay=restored};var proof=new LocalAutomaticAwakeningRecovery(now);
        LocalAutomaticAwakeningRules.ValidatePlan(account,next,proof,catalog);
        Check.Throws<InvalidDataException>(()=>LocalAutomaticAwakeningRules.ValidatePlan(account,next with {Level=99},proof,catalog));
        Check.Throws<InvalidDataException>(()=>LocalAutomaticAwakeningRules.ValidatePlan(account,next with
            {Gameplay=restored with {Progression=restored.Progression with {Sp=100}}},proof,catalog));
        var after=account with {Selected=next};Check.True(ReferenceEquals(restored,LocalAutomaticAwakeningRules.Recover(after,catalog,now)));
        var expired=LocalAutomaticAwakeningRules.Recover(after,catalog,now.AddHours(2));
        Check.Equal((byte)4,expired.Skills.Single().Level);Check.Equal((byte)4,expired.SkillStyles!.Other.Skills.Single().Level);
        Check.Equal((byte)4,expired.DuelSkills!.Skills.Single().Level);Check.Equal(restored.Progression,expired.Progression);
        var switched=next with {Gameplay=LocalSkillStyles.Switch(restored,0)};
        LocalAutomaticAwakeningRules.ValidatePlan(account,switched,proof with {SwitchCurrent=0},catalog);
        var oldBranch=profile with {Progression=profile.Progression with {GrowType=0x31}};
        var replaced=LocalClassReplacementSkills.Replace(0,100,oldBranch,0x33,catalog,true);
        Check.Equal((byte)5,replaced.Skills.Single().Level);Check.Equal((byte)5,replaced.SkillStyles!.Other.Skills.Single().Level);
        Check.Equal((byte)4,replaced.DuelSkills!.Skills.Single().Level);Check.Equal(profile.Progression.Sp,replaced.Progression.Sp);
        return Task.CompletedTask;
    }
    private static async Task AutomaticAwakeningStorage(bool mysql)
    {
        await using var fixture=mysql?await QuestCinematicTests.Fixture.CreateMySql():await QuestCinematicTests.Fixture.Create("automatic-awakening");
        var profile=AutomaticProfile() with {Skills=[new(238,1,7),new(303,4,8)],SkillStyles=new(0,new([new(303,4,8)],17,8)),DuelSkills=new([new(303,4,8)],31,9)};
        await SeedProfile(profile);await fixture.Reconnect(Guid.NewGuid());
        var now=new DateTimeOffset(2026,11,12,12,0,0,TimeSpan.Zero);var catalog=new AutomaticAwakeningCatalog();
        var executor=new LocalSkillsExecutor(fixture.AssetsStore,catalog,new ProgressionCatalog(),new FoundationExecutor(),()=>now);
        string before=await fixture.ReadFactsAsync();var oldAccount=fixture.Account;var oldAssets=fixture.Assets;
        var proposed=await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),fixture.Context(),default);
        Check.True(proposed.Prepared is not null,(proposed.Outcome as LocalGameplayOutcome)?.Reason??"Recovery did not prepare a write");using(proposed.Prepared!){}
        Check.Equal(before,await fixture.ReadFactsAsync());Check.Equal((byte)1,fixture.Account.Selected!.Gameplay.Skills.Single(s=>s.Id==238).Level);
        var next=fixture.Account.Selected with {Gameplay=LocalAutomaticAwakeningRules.Recover(fixture.Account,catalog,now)};
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {
            using var forged=await fixture.AssetsStore.PrepareAutomaticAwakeningRecoveryAsync(fixture.Account,fixture.Assets,
                next with {Level=99},new(now),catalog,default);
        });
        string trigger=mysql
            ?"CREATE TRIGGER fail_automatic_awakening BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic automatic awakening failure'; END IF; END;"
            :"CREATE TRIGGER fail_automatic_awakening BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic automatic awakening failure'); END;";
        await Sql(trigger);
        try
        {
            var failed=await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),fixture.Context(),default);
            Check.True(failed.Prepared is null);var refusal=(LocalGameplayOutcome)failed.Outcome!;
            Check.Equal(LocalGameplayStatus.PersistenceFailure,refusal.Result);Check.True(refusal.StateChanges.IsEmpty);
            Check.Equal(before,await fixture.ReadFactsAsync());
        }
        finally{await Sql("DROP TRIGGER fail_automatic_awakening");}
        var committed=Commit(await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),fixture.Context(),default));
        Check.Equal(LocalGameplayStatus.Initialized,committed.Result);fixture.Account=committed.Account;fixture.Assets=committed.Assets!;
        AssertRecovered(fixture.Account.Selected!.Gameplay);Check.Equal((ushort)7,fixture.Account.Selected.Gameplay.Skills.Single().Slot);
        string saved=await fixture.ReadFactsAsync();var repeat=await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),fixture.Context(),default);
        Check.True(repeat.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)repeat.Outcome!).Result);
        Check.Equal(saved,await fixture.ReadFactsAsync());
        await fixture.Reconnect(Guid.NewGuid());AssertRecovered(fixture.Account.Selected!.Gameplay);
        var stale=await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),Context(oldAccount,oldAssets),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);Check.True(stale.Prepared is null);
        await SeedProfile(profile);await fixture.Reconnect(Guid.NewGuid());
        var switched=Commit(await executor.ExecuteAsync(new LocalSkillStyleSwitchCommand(0),fixture.Context(),default));
        Check.Equal(LocalGameplayStatus.SkillStyleSwitched,switched.Result);fixture.Account=switched.Account;fixture.Assets=switched.Assets!;
        Check.Equal((byte)1,fixture.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal((byte)4,fixture.Account.Selected.Gameplay.Skills.Single().Level);
        Check.Equal((ushort)17,fixture.Account.Selected.Gameplay.Progression.Sp);
        Check.Equal((ushort)99,fixture.Account.Selected.Gameplay.SkillStyles.Other.Sp);
        await fixture.Reconnect(Guid.NewGuid());Check.Equal((byte)1,fixture.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal((byte)4,fixture.Account.Selected.Gameplay.Skills.Single().Level);

        async Task SeedProfile(LocalGameplayProfile value)
        {
            await using DbConnection db=mysql?await fixture.OpenMySqlAsync():new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=fixture.File,Pooling=false}.ToString());
            if(db.State==System.Data.ConnectionState.Closed)await db.OpenAsync();
            using var command=db.CreateCommand();command.CommandText="UPDATE local_entry_characters SET level=100,gameplay_json=@profile WHERE id=@id";
            var data=command.CreateParameter();data.ParameterName="@profile";
            string json=JsonSerializer.Serialize(value);data.Value=mysql?Encoding.UTF8.GetBytes(json):json;command.Parameters.Add(data);
            var id=command.CreateParameter();id.ParameterName="@id";id.Value=(int)fixture.Account.Selected!.Id;command.Parameters.Add(id);
            Check.Equal(1,await command.ExecuteNonQueryAsync());
        }
        async Task Sql(string text){if(mysql)await fixture.ExecuteMySqlAsync(text);else fixture.Sql(text);}
        static void AssertRecovered(LocalGameplayProfile value)
        {
            Check.Equal((byte)4,value.Skills.Single().Level);Check.Equal((byte)4,value.SkillStyles!.Other.Skills.Single().Level);
            Check.Equal((byte)4,value.DuelSkills!.Skills.Single().Level);Check.Equal((ushort)99,value.Progression.Sp);
            Check.Equal((ushort)17,value.SkillStyles.Other.Sp);Check.Equal((ushort)31,value.DuelSkills.Sp);
        }
    }
    private static Task AutomaticAwakeningActual()
    {
        using var settings=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(settings.PvfPath,settings.ClientProfilePath);
        var catalog=new LocalSkillCatalog(resources);catalog.Prepare(Enumerable.Range(0,16).Select(i=>(byte)i));
        Check.True(catalog.AutomaticAwakeningSkills(0).Any(d=>d.Id==238));
        var before=AutomaticProfile(false);var after=AutomaticProfile();var blood=catalog.Get(0,238)!;
        Check.Equal(200,blood.Cost(1,before.Quests));Check.Equal(0,blood.Cost(1,after.Quests));
        Check.True(LocalSkillsRules.Advance(0,100,before,0x33,catalog).Skills.All(s=>s.Id!=238));
        var restored=LocalSkillsRules.Advance(0,100,after,0x33,catalog);
        Check.Equal((byte)4,restored.Skills.Single(s=>s.Id==238).Level);Check.Equal(after.Progression,restored.Progression);
        var contract=LocalSkillsRules.ApplyQuestEffects(0,100,before,after,[new(0,238,true,false)],catalog,true);
        Check.Equal((byte)5,contract.Skills.Single(s=>s.Id==238).Level);
        var reset=LocalSkillResetRules.Reset(0,100,contract,0,catalog,true);
        Check.Equal((byte)5,reset.Skills.Single(s=>s.Id==238).Level);Check.Equal(after.Progression.Sp,reset.Sp);
        foreach(var id in new ushort[]{233,339,345})Check.Equal((byte)0,LocalAutomaticAwakeningRules.FreeLevel(catalog.Get(0,id)!,100,after,true));
        Check.True(restored.Skills.All(s=>s.Id!=303));
        for(byte job=0;job<16;job++)for(byte branch=1;branch<=5;branch++)
        {
            if(!catalog.SupportsBranch(job,branch))continue;
            var profile=after with {Progression=after.Progression with {GrowType=(byte)(0x30|branch)}};
            var page=LocalAutomaticAwakeningRules.RestorePage(job,100,profile,catalog,true);
            foreach(var skill in catalog.AutomaticAwakeningSkills(job))
            {
                bool primary=!skill.GrowMaximum.IsEmpty&&(skill.GrowMaximum.Length==1?skill.GrowMaximum[0]:skill.GrowMaximum[branch])>0;
                bool secondary=skill.SecondMaximum.IsEmpty||Enumerable.Range(0,3).Any(stage=>skill.SecondMaximum[branch*3+stage]>0);
                if(!primary&&!secondary)
                {
                    Check.Equal(0,skill.Cap(100,profile.Progression.GrowType,true));
                    Check.True(page.Skills.All(s=>s.Id!=skill.Id),$"Foreign awakening job={job} branch={branch} id={skill.Id}");
                }
            }
        }
        return Task.CompletedTask;
    }
    private sealed record AutomaticProjectionBootstrap(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record AutomaticProjectionActivate:SessionCommand;
    private sealed record AutomaticProjectionState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class AutomaticProjectionExecutor(ILocalSkillCatalog catalog,DateTimeOffset now):ICommandExecutor
    {
        public int Recoveries;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is AutomaticProjectionBootstrap bootstrap)return ValueTask.FromResult(new CommandEffect("SyntheticBootstrap",
                new AutomaticProjectionState(bootstrap.Account with {OwnerGuid=context.SessionId},bootstrap.Assets with {Owner=context.SessionId})));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            if(command is AutomaticProjectionActivate)
            {
                var premium=account.Premium with {SkillMasterExpiresAt=now.AddHours(1).ToUnixTimeSeconds()};
                return ValueTask.FromResult(new CommandEffect("SyntheticActivation",new AutomaticProjectionState(account with {Premium=premium},assets with {Premium=premium})));
            }
            if(command is not LocalAutomaticAwakeningRecoverCommand)throw new InvalidOperationException("Unexpected synthetic command");
            Recoveries++;var profile=LocalAutomaticAwakeningRules.Recover(account,catalog,now);
            var character=account.Selected! with {Gameplay=profile};
            account=account with {Selected=character,Characters=[character]};
            return ValueTask.FromResult(new CommandEffect("SyntheticRecovery",new LocalGameplayOutcome(LocalGameplayStatus.Initialized,account,assets,Apply:true)));
        }
    }
    private sealed class AutomaticActivationHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new AutomaticProjectionActivate(),token);return new("SyntheticPremiumActivated");}
    }
    private static async Task AutomaticAwakeningContractProjection()
    {
        var now=new DateTimeOffset(2026,11,12,12,0,0,TimeSpan.Zero);var catalog=new AutomaticAwakeningCatalog();
        var profile=AutomaticProfile() with {SkillStyles=new(0,new([],17,8)),DuelSkills=new([],31,9)};
        var character=new LocalCharacter(1,0,"CONTRACT",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Epoch=1,Phase=LocalEntryPhase.TownReady,Selected=character,Characters=[character]};
        character=character with {Gameplay=LocalAutomaticAwakeningRules.Recover(account,catalog,now)};
        account=account with {Selected=character,Characters=[character]};
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]);var executor=new AutomaticProjectionExecutor(catalog,now);
        await using var session=new GameSession(8,executor);
        await session.SubmitAsync(new AutomaticProjectionBootstrap(account,assets));
        var frames=new List<WirePacket>();
        ValueTask Send(byte[] bytes,CancellationToken token)
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,64);
        var handler=LocalPremiumModule.Routes([new(key,new AutomaticActivationHandler())],()=>now).Single().Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,64,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,context,default);
        var saved=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay;
        Check.Equal(1,executor.Recoveries);Check.Equal((byte)5,saved.Skills.Single().Level);
        Check.Equal((byte)5,saved.SkillStyles!.Other.Skills.Single().Level);Check.Equal((byte)4,saved.DuelSkills!.Skills.Single().Level);
        Check.Equal((ushort)99,saved.Progression.Sp);Check.Equal((ushort)17,saved.SkillStyles.Other.Sp);
        Check.Equal(2,frames.Count);Check.Equal((ushort)66,frames[0].Opcode);Check.Equal((ushort)19,frames[1].Opcode);
        Check.Equal((byte)27,frames[0].Body[2]);
        await handler.HandleAsync(packet,context,default);Check.Equal(1,executor.Recoveries);Check.Equal(2,frames.Count);
    }
    private sealed class AutomaticContractCatalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==LocalPremiumRules.SkillMasterCommodity
            ?new(commodity,LocalPremiumRules.SkillMasterTemplateId,1,0){Gold=LocalPremiumRules.SkillMasterGold,
                Premium=new(27,LocalPremiumRules.Duration,LocalPremiumRules.SkillMasterSourceHash)}:throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
    }
    private sealed class AutomaticEmptyItems:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class AutomaticCashHandler:IFrameHandler
    {
        public List<LocalCommerceStatus> Results {get;}=[];
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await context.Session.SubmitAsync(new LocalCashBuyCommand(packet.Sequence,LocalPremiumRules.SkillMasterCommodity)
                {Selections=[new(LocalPremiumRules.SkillMasterCommodity,0,255,255)]},token);
            var outcome=(LocalCommerceOutcome)result.Outcome!;Results.Add(outcome.Result);
            Check.True(outcome.Result is LocalCommerceStatus.CashBought or LocalCommerceStatus.Replayed,outcome.Reason??"Cash purchase rejected");
            return new("SyntheticCash"+outcome.Result);
        }
    }
    private static async Task AutomaticAwakeningPurchaseReplay()
    {
        await using var fixture=await QuestCinematicTests.Fixture.Create("automatic-contract-replay");
        var now=new DateTimeOffset(2026,11,12,12,0,0,TimeSpan.Zero);var catalog=new AutomaticAwakeningCatalog();
        var profile=AutomaticProfile() with {Skills=[new(238,4,7)]};
        await fixture.Save(fixture.Account.Selected! with {Level=100,Gameplay=profile});
        var funded=LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],[],new(Gold:20_000_000-fixture.Assets.Gold));
        using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,funded,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var tail=new AutomaticProjectionExecutor(catalog,now);
        var commerce=new LocalCommerceExecutor(fixture.AssetsStore,new AutomaticContractCatalog(),new AutomaticEmptyItems(),tail,clock:()=>now,skills:catalog);
        var skills=new LocalSkillsExecutor(fixture.AssetsStore,catalog,new ProgressionCatalog(),commerce,()=>now);
        await using var session=new GameSession(8,skills);await fixture.Reconnect(session.Id);
        await session.SubmitAsync(new AutomaticProjectionBootstrap(fixture.Account,fixture.Assets));
        var frames=new List<WirePacket>();ValueTask Send(byte[] bytes,CancellationToken token)
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask);var cash=new AutomaticCashHandler();
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,64);
        var handler=LocalPremiumModule.Routes([new(key,cash)],()=>now).Single().Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,64,77,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,context,default);
        var after=session.Snapshot.Get<LocalAccountSnapshot>()!;var afterAssets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((byte)5,after.Selected!.Gameplay.Skills.Single().Level);Check.Equal(16_000_000L,afterAssets.Gold);
        Check.Equal(now.AddSeconds(LocalPremiumRules.Duration).ToUnixTimeSeconds(),after.Premium.SkillMasterExpiresAt);
        var replay=session.Snapshot.Get<LocalCommerceReplay>()!;Check.Equal(afterAssets.Revision,replay.Revision);
        Check.True(LocalCommerceReplay.AfterAutomaticAwakening(replay with {Revision=replay.Revision-1},after,afterAssets,after,afterAssets) is null);
        await handler.HandleAsync(packet,context,default);
        Check.True(cash.Results.SequenceEqual(new[]{LocalCommerceStatus.CashBought,LocalCommerceStatus.Replayed}));
        var repeated=session.Snapshot.Get<LocalAccountSnapshot>()!;var repeatedAssets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(after.Premium,repeated.Premium);Check.Equal(16_000_000L,repeatedAssets.Gold);Check.Equal(afterAssets.Revision,repeatedAssets.Revision);
        Check.Equal((byte)5,repeated.Selected!.Gameplay.Skills.Single().Level);
        fixture.Account=repeated;fixture.Assets=repeatedAssets;await fixture.Reconnect(Guid.NewGuid());
        Check.Equal(16_000_000L,fixture.Assets.Gold);Check.Equal(after.Premium,fixture.Account.Premium);
        Check.Equal((byte)5,fixture.Account.Selected!.Gameplay.Skills.Single().Level);
    }
}
