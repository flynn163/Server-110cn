using System.Collections.Immutable;
using System.Reflection;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
namespace Serve100.Tests;
internal static partial class MySqlRaidTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Siroco quest8746 MySQL Loading accept and durable two-stage settlements daily claim",SirocoQuest);
        yield return("MySQL raid bidding escrow refunds settlement and permanent claim are one atomic transaction",BiddingEscrow);
        yield return("MySQL raid bidding uncertain bid resolves original intention and survives writer restart",BiddingUnknown);
        yield return("MySQL raid bidding frozen lots and final all-member completion commit together",BiddingAtomicCreation);
        yield return("MySQL raid bidding requires two qualified real members under either explicit dividend policy",BiddingMinimumMembers);
        yield return("MySQL raid commits four and sixteen members once with durable replay",Admission);
        yield return("MySQL raid cancellation abandonment and late SQL failure roll back all member costs and ledgers",Rollback);
        yield return("MySQL raid uncertain COMMIT retains original and historical facts survive owner takeover",UnknownCommit);
        yield return("MySQL 110CN hard Siroco weekly mission commits with final entitlement and survives replay",HardSirocoWeekly);
        yield return("MySQL raid all-member completion rollback and exact offline claim preserve allocated UID receipts",CompletionAndClaim);
        yield return("MySQL Ozma film legacy frozen raid manifest replays and claims through its bound source without redrawing",OzmaFilmLegacyClaims);
        yield return("MySQL raid startup recovery binds actual writer generation and opens gate only after complete proofs",()=>Recovery(false));
        yield return("MySQL raid startup recovery preserves the weekly retry ticket",()=>Recovery(true));
        yield return("MySQL raid incomplete permanent admission receipts keep startup gate closed",BrokenRecovery);
        yield return("MySQL raid account entry quotas include alternate characters and exact reset boundary",AccountQuota);
        yield return("MySQL raid concurrent offline completions serialize shared account and character weekly currency caps",CurrencyConcurrency);
        yield return("MySQL raid completion uncertain COMMIT resolves exact frozen entitlements without reroll",UnknownCompletion);
        yield return("MySQL raid pending entitlement SQL pages stay bounded and retain current owner fence",PendingPages);
        yield return("MySQL unlimited raid repeats paid completions with full rewards beyond daily weekly and currency quotas",UnlimitedCompletions);
        yield return("MySQL unlimited raid keeps unresolved attempts costs rollback and unique retry receipts",UnlimitedBoundaries);
        yield return("MySQL unlimited raid preserves legacy canonical policies admission proofs and reward entitlements",UnlimitedLegacy);
        yield return("MySQL unlimited raid currency grants remain whole after original account and character caps",UnlimitedCurrency);
        yield return("MySQL unlimited raid catalog change rejects active legacy policy before settlement writes",UnlimitedLegacyActive);
    }
    internal sealed class RewardCatalog(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        internal static LocalItemTemplate RewardTemplate(uint id)=>Fixture.Ticket with {TemplateId=id};
        public LocalRaidRewardSource Get(byte type)=>new(type,program.Source,new('E',64),
            new("synthetic explicit policy","synthetic source evidence",1,2,6,DayOfWeek.Saturday,true,false),
            [new(0,1,LocalRaidRewardCountScope.Cumulative,[],[],
                [new("synthetic normal",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"squad_item",-1,1,999,[],"synthetic")])],"synthetic evidence")],null)
            {Retry=new(501,1)};
        public LocalRaidRewardSource Get(byte type,LocalRaidMode mode)
        {
            if (mode == LocalRaidMode.Normal) return Get(type);
            if (mode != LocalRaidMode.Hard || mode != program.Mode || program.Stages.Length != 2)
                throw new InvalidDataException("Synthetic raid mode mismatch");
            var source = Get(type);
            return source with { Mode=mode, Phases=[source.Phases[0], source.Phases[0] with { StageIndex=1 }] };
        }
        public LocalGiftBoxDefinition GetBooster(uint id)=>new(RewardTemplate(id),-1,[])
        {RandomUse=true,RandomPools=[new(1,[new(1,new(502,2,RewardTemplate(502))),new(1,new(503,3,RewardTemplate(503)))])]};
    }
    private static async Task<LocalRaidSharedRuntime> CommittedRewardRuntime(Fixture f,bool clear=true)
    {
        LocalRaidSharedAdmissionReceipt receipt;using(var admitted=await f.Store.PrepareSharedRaidAdmissionAsync(f.Request,default))
        {receipt=admitted.Receipt;admitted.Commit();}
        var r=f.Request;var image=r.InitializationImage;
        var stage=new StageExecutionState(image.Scope,2,10,clear,ImmutableDictionary<int,int>.Empty,
            ImmutableDictionary<StageDungeonId,StageDungeonState>.Empty,ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty,[],0);
        var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),r.Raid,r.Parties,r.Lobby,r.Program,image,
            stage with {Cleared=false},image.Mechanics);
        var counts=LocalRaidSharedParticipation.Empty with {PhaseClears=ImmutableDictionary<byte,ImmutableDictionary<ushort,uint>>.Empty
            .Add(0,r.Members.ToImmutableDictionary(m=>m.Identity.Uid,_=>1u))};
        var runtime=new LocalRaidSharedRuntime(r.Raid.RaidId,1,2,LocalRaidSharedRuntimePhase.Ended,reservation,stage,image.Mechanics,
            new(image.TimestampFrequency,image.ClockTick,image.ActivatedAtUtc,image.OwnerSeed),receipt,
            ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,[],[new(1,LocalRaidSharedRuntimeEventKind.Activation,null,null,null,[])],2)
            {Participation=counts};
        return clear?runtime with {CompletedPhases=ImmutableDictionary<byte,LocalRaidSharedPhaseCompletion>.Empty
            .Add(0,new(stage,counts,2,new('A',64),image.ActivatedAtUtc.AddMinutes(1)))}:runtime;
    }
    private sealed class Idle:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Idle"));}
    private sealed class Fixture:IAsyncDisposable
    {
        public required MySqlStateStore Store;public required MySqlTestDatabase Database;public required LocalRaidSharedAdmissionRequest Request;
        public required MySqlWriteLease Lease;public required ILocalRaidSourceRewardCatalog Rewards;
        private readonly List<GameSession> _sessions=[];
        public static LocalItemTemplate Ticket=>new(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        public static async Task<Fixture> Create(int count,Func<StageProgram,ILocalRaidSourceRewardCatalog>? rewardFactory=null,bool weeklyTicket=false,bool twoStages=false,bool hardSiroco=false)
        {
            var started=weeklyTicket?DateTimeOffset.UtcNow:new DateTimeOffset(2026,11,13,0,0,0,TimeSpan.Zero);
            var database=await MySqlTestDatabase.CreateAsync();
            var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
            var weekly=hardSiroco?Client110ChnWeeklyMissionTests.RaidCatalog():null;
            if(weekly is not null)store.BindClient110WeeklyMissions(weekly);
            var members=ImmutableArray.CreateBuilder<LocalRaidSharedAdmissionMember>();var sessions=new List<GameSession>();
            for(int index=1;index<=count;index++)
            {
                var session=new GameSession(8,new Idle());sessions.Add(session);LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(session.Id,"cloud:"+index,default)){login.Commit();account=login.Proposed;}
                using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
                var profile=new LocalGameplayProfile([],new(0,0,0,1,156,156,0,100,100),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true);
                var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000).Add("hp_max",100).Add("mp_max",100));
                using(var create=await store.PrepareCreateAsync(account,"JOINT"+(char)('A'+index),new(2,stats,new('A',64)){Gameplay=profile},1,default)){create.Commit();account=create.Proposed;}
                await MySqlCounterTests.ExecuteAsync(database.Factory,"UPDATE local_entry_characters SET level=100 WHERE id="+account.Characters[0].Id,default);
                account=await store.ReadLocalEntryAsync(session.Id,account.Epoch,default);
                using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){select.Commit();account=select.Proposed;}
                var assets=await store.ReadAssetsAsync(account,default);
                var ticket=weeklyTicket?LocalGiftBoxRules.Grant(Ticket with {PvfGiftItem=true,WeeklyDeletionDay=6},3,started):new LocalAssetGrant(Ticket,3,new(0,0));
                var grant=LocalAssetsRules.PlanGrant(account,assets,ticket);
                using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,grant,default)){write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
                if(weekly is not null)
                {
                    var selection=Client110ChnWeeklyMissionRules.Plan(new(1,Client110ChnWeeklyMissionOperation.SelectMissions,
                        Category:5,MissionIds:[26,36,34,35]),account,assets,Client110ChnWeeklyMissionState.Empty,weekly,null,started).Plan!;
                    using var write=await store.PrepareClient110ChnWeeklyMissionAsync(account,assets,selection,default);
                    write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
                }
                var identity=new LocalPlayerIdentity(session,account.Account,session.Id,account.Epoch,account.Selected!.Id,1,67,67,1);
                members.Add(new(identity,account,assets,new(LocalChannelKind.Siroco,true,new(83,2,900,260,5)){SelectionGeneration=1}));
            }
            var inputs=members.ToImmutable();Guid raidId=Guid.NewGuid();var lobby=new LocalRaidLobbyDefinition(6,67,95,8935,new(83,1,820,200,5),new(83,2,900,260,5),767,768,1,16,false,false,new('D',64)){MaximumParties=8,NormalEntryCosts=[new(501,1)]};
            var raid=new LocalSharedRaid(raidId,1,67,67,6,LocalRaidPhase.Recruiting,[65],7,lobby.SourceHash,10,inputs[0].Identity,
                inputs.Select((member,index)=>new LocalSharedRaidMember(member.Identity,member.ExpectedAccount.Selected!.Name,2,1,100,(byte)(index/4+1),0,Guid.Empty,member.BeforeAssets.Revision)).ToImmutableArray());
            var parties=inputs.Chunk(4).Select((group,ordinal)=>new LocalSharedRaidParty(Guid.NewGuid(),(ushort)(ordinal+1),raidId,67,(byte)(ordinal+1),group[0].Identity,group.Select((member,index)=>new LocalSharedRaidPartyMember(member.Identity,(byte)index)).ToImmutableArray(),[80,97,114,116,121,32,58,32,49],uint.MaxValue,5,lobby.SourceHash,10)).ToImmutableArray();
            var at=new StageSourceSpan("synthetic.etc",1,2,new('E',64));var hp=new StageSymbol(2,"fixture HP");
            var dungeon=new StageDungeonDefinition(new(101),null,new(hp,9999),StageDungeonState.Open,1,null,null,null,null,at);
            var stage=new StageDefinition(0,"synthetic",new("fixture.img",0),null,[dungeon],[],[],[],[],[],[],at);
            var source=new StageResourceIdentity("synthetic.etc",new('1',64),new('2',64),"synthetic.etc.symbol",new('3',64),new('4',64)){Archive=new(new('5',64),12345)};
            var program=new StageProgram(6,source,ImmutableDictionary<string,StageSymbol>.Empty.Add(hp.Name,hp),new(twoStages?2:1,[1800,1200],null,300,3,[0,0,0,0],null,16,8,1,[83,2],300,[]),new(null,[],[],[],[],[]),twoStages?[stage,stage with {WireIndex=1,Name="second"}]:[stage],[]);
            if(hardSiroco)
            {
                raid=raid with {Mode=LocalRaidMode.Hard};
                lobby=lobby with {HardEntryCosts=lobby.NormalEntryCosts};
                program=program with {Mode=LocalRaidMode.Hard,ModeEntryCosts=lobby.HardEntryCosts};
            }
            var rewards=rewardFactory?.Invoke(program)??new RewardCatalog(program);store.BindRaidRewardCatalog(rewards);
            await store.RecoverSharedRaidAttemptsAsync(default);
            var scope=new StageExecutionScope(Guid.NewGuid(),1,raidId,6,0,1,StageRuntimeKernel.SourceIdentity(program));
            var image=LocalRaidInitialization.Prepare(program,scope,inputs.Select(member=>member.Identity.Uid).ToImmutableArray(),Guid.NewGuid(),0,started,1,123).Image;
            var fixture=new Fixture{Store=store,Database=database,Lease=lease,Rewards=rewards,Request=new(raid,parties,lobby,program,image,inputs)};fixture._sessions.AddRange(sessions);return fixture;
        }
        public void Sql(string sql){using var db=Database.Factory.OpenAsync(default).GetAwaiter().GetResult();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        public long Scalar(string sql){using var db=Database.Factory.OpenAsync(default).GetAwaiter().GetResult();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
        public async Task AssertUnchanged()
        {
            foreach(var member in Request.Members)
            {var account=await Store.ReadLocalEntryAsync(member.Identity.OwnerGuid,member.Identity.Epoch,default);Check.Equal(member.ExpectedAccount.Selected!.Revision,account.Selected!.Revision);Check.True(LocalItemRules.SameAssets(member.BeforeAssets,await Store.ReadAssetsAsync(account,default)));}
        }
        public async ValueTask DisposeAsync(){try{foreach(var session in _sessions)await session.DisposeAsync();}finally{await Lease.DisposeAsync();await Database.DisposeAsync();}}
    }
}
