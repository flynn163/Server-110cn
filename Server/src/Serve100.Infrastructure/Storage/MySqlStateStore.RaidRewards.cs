using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using System.Data;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalRaidRewardStore,ILocalRaidRewardCountReader
{
    private ILocalRaidSourceRewardCatalog? _raidRewardCatalog;
    public void BindRaidRewardCatalog(ILocalRaidSourceRewardCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var prior=Interlocked.CompareExchange(ref _raidRewardCatalog,catalog,null);
        if(prior is not null&&!ReferenceEquals(prior,catalog))throw new InvalidOperationException("Raid reward source catalog already bound");
    }
    private LocalRaidRewardSource RewardSource(byte type,LocalRaidMode mode=LocalRaidMode.Normal)
    {
        var source=(_raidRewardCatalog??throw new InvalidDataException("Raid reward/count source catalog is not bound")).Get(type,mode);
        if(source.UnavailableReason is {} reason)throw new InvalidDataException(reason);return source;
    }
    // Called only by the existing shared-admission outer transaction, before any member debit.
    private async Task PrepareRaidAttempts(MySqlConnection db,MySqlTransaction tx,LocalRaidSharedAdmissionPlan plan,bool replay,CancellationToken token,bool verifyOnly=false)
    {
        var request=plan.Request;var source=RewardSource(request.Raid.RaidType,request.Raid.Mode);
        if(source.Source!=request.Program.Source)throw new InvalidDataException("Count policy differs from the exact admitted stage source");
        var buckets=LocalRaidRewardRules.Buckets(source.Reset,request.InitializationImage.ActivatedAtUtc);
        int found=0;LocalRaidRewardResetPolicy? replayPolicy=null;
        foreach(var member in request.Members)
        {
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT account,raid_type,source_identity,admission_manifest,policy_json,admitted_day_start,admitted_week_start,admission_receipt FROM local_raid_attempts WHERE raid_id=@raid AND character_id=@uid";
            RaidKey(read,request.Raid.RaidId,member.Identity.Uid);
            using var row=await read.ExecuteReaderAsync(token);
            if(!await row.ReadAsync(token))continue;
            found++;
            var savedPolicy=ReadRaidResetPolicy(row.GetString(4),source.Reset) with {EntryOnly=false};
            if(replayPolicy is not null&&replayPolicy!=savedPolicy)throw new InvalidDataException("Mixed all-member admission policies");
            replayPolicy=savedPolicy;
            if(StrictUtf8.GetString(row.GetFieldValue<byte[]>(0))!=member.Identity.Account||row.GetInt32(1)!=request.Raid.RaidType||row.GetString(2)!=source.Identity
                ||row.GetString(3)!=plan.Receipt.ManifestSha256
                ||row.GetInt64(5)!=buckets.Day||row.GetInt64(6)!=buckets.Week||row.GetString(7)!=plan.ReceiptInput)
                throw new InvalidDataException("Same raid identity conflicts with its durable attempt manifest");
        }
        if(found!=0&&found!=request.Members.Length||replay!=(found==request.Members.Length))
            throw new InvalidDataException("Ticket proof and all-member attempt ledger disagree");
        if(replay||verifyOnly)return;
        foreach(var member in request.Members)
        {
            bool accountFull=false;
            if(!source.Reset.UnlimitedChallenges&&source.DailyAccountEntryLimit is {} accountLimit)
            {
                if(accountLimit<=0)throw new InvalidDataException("Actual daily account entry limit is invalid");
                using var accountQuota=db.CreateCommand();accountQuota.Transaction=tx;
                accountQuota.CommandText="SELECT COUNT(DISTINCT character_id),COALESCE(MAX(CASE WHEN character_id=@uid THEN 1 ELSE 0 END),0) FROM local_raid_attempts WHERE account=@account AND raid_type=@type AND admitted_day_start=@day AND JSON_EXTRACT(policy_json,'$.EntryOnly') IS NULL";
                accountQuota.Parameters.AddWithValue("@account",member.Identity.Account);accountQuota.Parameters.AddWithValue("@uid",member.Identity.Uid);
                accountQuota.Parameters.AddWithValue("@type",request.Raid.RaidType);accountQuota.Parameters.AddWithValue("@day",buckets.Day);
                using var accounts=await accountQuota.ExecuteReaderAsync(token);
                if(!await accounts.ReadAsync(token))throw new InvalidDataException("Missing account raid quota");
                accountFull=accounts.GetInt64(1)==0&&accounts.GetInt64(0)>=accountLimit;
            }
            using var quota=db.CreateCommand();quota.Transaction=tx;
            quota.CommandText="""
                SELECT
                    COALESCE(SUM(CASE WHEN state=2 AND credited=1 AND day_start=@day THEN 1 ELSE 0 END),0),
                    COALESCE(SUM(CASE WHEN state=2 AND credited=1 AND week_start=@week THEN 1 ELSE 0 END),0),
                    COALESCE(SUM(CASE WHEN state=0 THEN 1 ELSE 0 END),0),
                    COALESCE(SUM(CASE WHEN state=1 AND day_start=@day THEN 1 ELSE 0 END),0)
                FROM local_raid_attempts WHERE character_id=@uid AND raid_type=@type;
                """;
            quota.Parameters.AddWithValue("@uid",member.Identity.Uid);quota.Parameters.AddWithValue("@type",request.Raid.RaidType);
            quota.Parameters.AddWithValue("@day",buckets.Day);quota.Parameters.AddWithValue("@week",buckets.Week);
            LocalRaidRewardResetPolicy policy;
            using(var counts=await quota.ExecuteReaderAsync(token))
            {
                if(!await counts.ReadAsync(token))throw new InvalidDataException("Missing character raid quota");
                policy=LocalRaidRewardRules.AdmissionPolicy(source.Reset,_allowRepeatRaidEntry,accountFull,
                    counts.GetInt64(0),counts.GetInt64(1),counts.GetInt64(2),counts.GetInt64(3));
            }
            using var insert=db.CreateCommand();insert.Transaction=tx;
            insert.CommandText="""
                INSERT INTO local_raid_attempts(raid_id,character_id,account,raid_type,source_identity,admission_manifest,admission_receipt,runtime_lease,retry_policy_json,retry_grant_json,policy_json,
                    admitted_day_start,admitted_week_start,day_start,week_start,state,credited,close_manifest)
                VALUES(@raid,@uid,@account,@type,@source,@admission,@receipt,@lease,@retryPolicy,@retryGrant,@policy,@day,@week,@day,@week,0,0,NULL);
                """;
            RaidKey(insert,request.Raid.RaidId,member.Identity.Uid);insert.Parameters.AddWithValue("@account",member.Identity.Account);
            insert.Parameters.AddWithValue("@type",request.Raid.RaidType);insert.Parameters.AddWithValue("@source",source.Identity);
            insert.Parameters.AddWithValue("@admission",plan.Receipt.ManifestSha256);insert.Parameters.AddWithValue("@policy",LocalRaidRewardRules.Freeze(policy));
            insert.Parameters.AddWithValue("@receipt",plan.ReceiptInput);insert.Parameters.AddWithValue("@lease",_raidRuntimeId.ToString("N"));
            insert.Parameters.AddWithValue("@retryPolicy",LocalRaidRewardRules.Freeze(new FrozenRaidRetryPolicy("SourceRewardV1",request.Program.Source.RuleEntrySha256,source.Retry)));
            LocalRaidFrozenReward? refund=null;
            if(source.Retry is {} retry)
            {
                var ticket=plan.Receipt.Members.Single(m=>m.Identity.Uid==member.Identity.Uid).TicketBefore;
                if(retry.Item!=ticket.Template.TemplateId||retry.Count==0)throw new InvalidDataException("Source retry differs from exact frozen admission ticket");
                refund=new([LocalGiftBoxRules.Grant(ticket.Template,retry.Count,request.InitializationImage.ActivatedAtUtc)],new(),[]);
            }
            insert.Parameters.AddWithValue("@retryGrant",refund is null?DBNull.Value:LocalRaidRewardRules.Freeze(refund));
            insert.Parameters.AddWithValue("@day",buckets.Day);insert.Parameters.AddWithValue("@week",buckets.Week);
            if(await insert.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Raid attempt was not inserted");
        }
    }
    private Task VerifyRaidAttemptReplay(MySqlConnection db,MySqlTransaction tx,LocalRaidSharedAdmissionPlan plan,bool committed,CancellationToken token)
        =>PrepareRaidAttempts(db,tx,plan,committed,token,verifyOnly:true);
    // Used by the historical durable receipt reader. No current player lease or asset copy is consulted here.
    internal Task VerifyCommittedSharedRaidAttempts(MySqlConnection db,MySqlTransaction tx,LocalRaidSharedAdmissionPlan plan,CancellationToken token)
        =>PrepareRaidAttempts(db,tx,plan,replay:true,token,verifyOnly:true);
    public async ValueTask<IPreparedLocalRaidRewardCompletion> PrepareSharedRaidCompletionAsync(LocalRaidRewardCompletionRequest request,CancellationToken token)
    {
        var source=RewardSource(request.Runtime.Reservation.Program.RaidType,request.Runtime.Reservation.Raid.Mode);
        var completion=LocalRaidRewardRules.Complete(request,_raidRewardCatalog!);
        LocalRaidRewardRules.Validate(completion);
        var leaseUse=PinRaidRuntime();
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,completion.Members.Select(m=>(m.Member.Account,m.Member.Uid)),token);
            var prior=await ReadRaidCompletion(db,tx,completion.RaidId,completion.StageIndex,token);
            if(prior is not null)
            {
                LocalRaidRewardRules.ValidatePrepared(request,_raidRewardCatalog!,prior);
                await VerifyCompletionEntitlements(db,tx,prior,token);
                return new RaidCompletionWrite(write,prior,true,leaseUse);
            }
            // A live attempt belongs to its frozen admission policy. Historical
            // replay can read either mode, but changing catalogs cannot rebind
            // an active scope or write eligibility/currency under a new policy.
            bool final=completion.StageIndex==source.Phases.Max(p=>p.StageIndex);
            var clearBuckets=LocalRaidRewardRules.Buckets(source.Reset,completion.CompletedAt);
            var frozen=completion.Members.ToBuilder();
            // Unlimited attempts use the permanent per-raid completion and
            // entitlement keys; calendar phase credits remain legacy-only.
            for(int index=0;index<frozen.Count;index++)
            {
                var member=frozen[index];
                var attempt=await RequireRewardAttempt(db,tx,completion,member.Member,source,token);
                if(!member.Eligible||attempt.UnlimitedChallenges)continue;
                if(attempt.EntryOnly)
                {
                    frozen[index]=member with {DailyRewardAlreadyEarned=true};
                    continue;
                }
                using var credit=db.CreateCommand();credit.Transaction=tx;
                credit.CommandText="SELECT raid_id FROM local_raid_phase_reward_credits WHERE character_id=@uid AND raid_type=@type AND stage_index=@phase AND day_start=@day";
                credit.Parameters.AddWithValue("@uid",member.Member.Uid);credit.Parameters.AddWithValue("@type",completion.RaidType);
                credit.Parameters.AddWithValue("@phase",completion.StageIndex);credit.Parameters.AddWithValue("@day",clearBuckets.Day);
                if(await credit.ExecuteScalarAsync(token) is string previous)
                {
                    if(previous==completion.RaidId.ToString("N"))throw new InvalidDataException("Phase credit exists without its complete all-member completion");
                    frozen[index]=member with {DailyRewardAlreadyEarned=true};continue;
                }
                using var insert=db.CreateCommand();insert.Transaction=tx;
                insert.CommandText="INSERT INTO local_raid_phase_reward_credits(character_id,raid_type,stage_index,day_start,raid_id) VALUES(@uid,@type,@phase,@day,@raid)";
                RaidKey(insert,completion.RaidId,member.Member.Uid);insert.Parameters.AddWithValue("@type",completion.RaidType);
                insert.Parameters.AddWithValue("@phase",completion.StageIndex);insert.Parameters.AddWithValue("@day",clearBuckets.Day);
                await insert.ExecuteNonQueryAsync(token);
            }
            var capped=await AllocateSharedRaidCurrency(db,tx,completion,frozen.ToImmutable(),token);
            completion=completion with {Members=capped,Manifest=""};completion=completion with {Manifest=LocalRaidRewardRules.Freeze(completion)};
            foreach(var member in completion.Members)
            {
                var entitlement=await ReadEntitlement(db,tx,completion.RaidId,member.Member.Uid,token)
                    ??new(completion.RaidId,member.Member.Account,member.Member.Uid,[],[]);
                if(entitlement.Account!=member.Member.Account||entitlement.Completions.Any(c=>c.StageIndex==completion.StageIndex))
                    throw new InvalidDataException("Reward entitlement conflicts with its original actual character");
                entitlement=entitlement with {Completions=entitlement.Completions.Add(completion)};
                using var save=db.CreateCommand();save.Transaction=tx;
                save.CommandText="""
                    INSERT INTO local_raid_reward_entitlements(raid_id,character_id,account,pending,entitlement_json) VALUES(@raid,@uid,@account,@pending,@json)
                    ON DUPLICATE KEY UPDATE pending=VALUES(pending),entitlement_json=VALUES(entitlement_json);
                    """;
                RaidKey(save,completion.RaidId,member.Member.Uid);save.Parameters.AddWithValue("@account",member.Member.Account);
                save.Parameters.AddWithValue("@pending",LocalRaidRewardRules.HasPending(entitlement)?1:0);
                save.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(entitlement));await save.ExecuteNonQueryAsync(token);
                if(final)
                {
                    using var close=db.CreateCommand();close.Transaction=tx;
                    close.CommandText="UPDATE local_raid_attempts SET state=2,credited=@credit,close_manifest=@manifest,day_start=@day,week_start=@week WHERE raid_id=@raid AND character_id=@uid AND state=0";
                    RaidKey(close,completion.RaidId,member.Member.Uid);close.Parameters.AddWithValue("@credit",member.Eligible&&!member.DailyRewardAlreadyEarned||source.Reset.ConsumeClearWithoutEntitlement?1:0);
                    close.Parameters.AddWithValue("@manifest",completion.Manifest);
                    close.Parameters.AddWithValue("@day",clearBuckets.Day);close.Parameters.AddWithValue("@week",clearBuckets.Week);
                    if(await close.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Raid attempt completion is absent or already closed");
                    if(member.Eligible && completion is { RaidType: 6, Mode: LocalRaidMode.Hard }
                        && _client110WeeklyMissions is { HardSirocoEnabled: true })
                        await RecordWeeklyClearAsync(write,member.Member.Account,member.Member.Uid,null,
                            new(0,Client110ChnWeeklyMissionOperation.RecordDungeonClear,ExplicitDungeonType:"siroco",
                                RaidModeKind:Client110ChnWeeklyMissionRules.RaidModeHard),completion.CompletedAt,token);
                }
            }
            using(var save=db.CreateCommand())
            {
                save.Transaction=tx;save.CommandText="INSERT INTO local_raid_completions(raid_id,stage_index,manifest) VALUES(@raid,@stage,@manifest)";
                save.Parameters.AddWithValue("@raid",completion.RaidId.ToString("N"));save.Parameters.AddWithValue("@stage",completion.StageIndex);
                save.Parameters.AddWithValue("@manifest",LocalRaidRewardRules.Freeze(completion));await save.ExecuteNonQueryAsync(token);
            }
            await FreezeFinalBidding(db,tx,request,completion,token);
            await VerifyCompletionEntitlements(db,tx,completion,token);token.ThrowIfCancellationRequested();
            return new RaidCompletionWrite(write,completion,false,leaseUse);
        }
        catch(Exception error)
        {try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidCompletionPrepare",error);throw;}
    }
    public async Task<LocalRaidRewardCompletion?> ReadSharedRaidCompletionAsync(Guid raidId,byte stageIndex,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var result=await ReadRaidCompletion(db,tx,raidId,stageIndex,token);
            if(result is not null)await VerifyCompletionEntitlements(db,tx,result,token);
            token.ThrowIfCancellationRequested();tx.Commit();return result;
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("RaidCompletionRead",error);}
    }
    internal const string RaidRewardCountQuery="""
        SELECT r.raid_type,COUNT(CASE WHEN r.day_start=@day THEN 1 END),COUNT(r.raid_type)
        FROM local_entry_accounts a
        LEFT JOIN local_raid_attempts r ON r.character_id=a.selected_id AND r.account=a.account
            AND r.raid_type IN (0,1,2,3,6,7) AND r.state=2 AND r.credited=1
            AND r.week_start=@week
        WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch
            AND a.selected_id=@uid AND a.phase=@phase
        GROUP BY a.selected_id,r.raid_type
        """;
    public async Task<LocalRaidRewardCounts> ReadRaidRewardCountsAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
    {
        if(account.OwnerGuid==Guid.Empty||account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady)
            throw new LocalEntryLeaseException();
        var catalog=_raidRewardCatalog??throw new InvalidOperationException("Missing raid count catalog");
        // All six SourceRewardV1 raids reset together. Limits still belong to each raid.
        var buckets=LocalRaidRewardRules.Buckets(catalog.Get(6).Reset,now);
        // Same character-wide final credits and completion buckets as PrepareRaidAttempts.
        // Anchor on the current lease so zero credits and a stale owner are distinct.
        try
        {
            using var db=await _factory.OpenAsync(token);
            using var read=db.CreateCommand();
            read.CommandText=RaidRewardCountQuery;
            read.Parameters.AddWithValue("@account",account.Account);
            read.Parameters.AddWithValue("@owner",OwnerBytes(account.OwnerGuid));
            read.Parameters.AddWithValue("@epoch",account.Epoch);
            read.Parameters.AddWithValue("@uid",character.Id);
            read.Parameters.AddWithValue("@phase",(int)LocalEntryPhase.TownReady);
            read.Parameters.AddWithValue("@day",buckets.Day);read.Parameters.AddWithValue("@week",buckets.Week);
            using var row=await read.ExecuteReaderAsync(token);
            if(!await row.ReadAsync(token))throw new LocalEntryLeaseException();
            var used=new LocalRaidRewardUsage[8];
            do
            {
                if(row.IsDBNull(0))continue; // Valid owner with no credited clears.
                byte type=row.GetByte(0);
                used[type]=LocalRaidRewardUsage.FromCredits(catalog.Get(type).Reset,row.GetUInt32(1),row.GetUInt32(2));
            }while(await row.ReadAsync(token));
            return new(used[6],used[7],DateTimeOffset.FromUnixTimeSeconds(buckets.Day).AddDays(1),
                used[2],used[3],used[0],used[1]);
        }
        catch(MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("RaidRewardCounts",error);
        }
    }

    public Task<bool> HasPendingRaidRewardAsync(LocalAccountSnapshot account,CancellationToken token)
        =>HasPendingRaidEntitlementAsync(account,
            "SELECT 1 FROM local_raid_reward_entitlements WHERE account=a.account AND character_id=a.selected_id AND pending=1",
            "RaidRewardProbe",token);

    private async Task<bool> HasPendingRaidEntitlementAsync(LocalAccountSnapshot account,string pendingQuery,string operation,CancellationToken token)
    {
        if(account.OwnerGuid==Guid.Empty||account.Selected is not {} character)throw new LocalEntryLeaseException();
        try
        {
            using var db=await _factory.OpenAsync(token);
            using var read=db.CreateCommand();
            read.CommandText=$"""
                SELECT EXISTS ({pendingQuery}) FROM local_entry_accounts a
                WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch
                  AND a.selected_id=@uid AND a.phase=@phase
                """;
            read.Parameters.AddWithValue("@account",account.Account);
            read.Parameters.AddWithValue("@owner",OwnerBytes(account.OwnerGuid));
            read.Parameters.AddWithValue("@epoch",account.Epoch);
            read.Parameters.AddWithValue("@uid",character.Id);
            read.Parameters.AddWithValue("@phase",(int)LocalEntryPhase.TownReady);
            var pending=await read.ExecuteScalarAsync(token);
            token.ThrowIfCancellationRequested();
            if(pending is null)throw new LocalEntryLeaseException();
            return Convert.ToBoolean(pending);
        }
        catch(MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException(operation,error);
        }
    }

    public Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>ReadSharedRaidRewardsPageAsync(expected,null,token);
    public async Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsPageAsync(LocalAccountSnapshot expected,
        Guid? afterRaidId,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var current=await ReadLocalSnapshot(db,tx,token,expected.Account);FenceAssets(current,expected);
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT raid_id,entitlement_json FROM local_raid_reward_entitlements WHERE account=@account AND character_id=@uid AND pending=1"
                +(afterRaidId is null?"":" AND raid_id>@after")+" ORDER BY raid_id LIMIT 64";
            read.Parameters.AddWithValue("@account",expected.Account);read.Parameters.AddWithValue("@uid",expected.Selected!.Id);
            if(afterRaidId is {} after)read.Parameters.AddWithValue("@after",after.ToString("N"));
            var all=ImmutableArray.CreateBuilder<LocalRaidRewardEntitlement>();
            using(var rows=await read.ExecuteReaderAsync(token))
            {
                while(await rows.ReadAsync(token))
                {
                    var entitlement=DecodeEntitlement(rows.GetString(1));
                    if(entitlement.RaidId.ToString("N")!=rows.GetString(0)||entitlement.Account!=expected.Account||entitlement.Uid!=expected.Selected.Id)
                        throw new InvalidDataException("Entitlement raid or owner differs from durable key");
                    all.Add(entitlement);
                }
            }
            token.ThrowIfCancellationRequested();tx.Commit();return all.ToImmutable();
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("RaidRewardRead",error);}
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSharedRaidRewardClaimAsync(LocalRaidRewardClaim claim,CancellationToken token)
    {
        var leaseUse=PinRaidRuntime();
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,[(claim.Account.Account,claim.Entitlement.Uid)],token);
            var saved=await ReadEntitlement(db,tx,claim.Entitlement.RaidId,claim.Entitlement.Uid,token)
                ??throw new InvalidDataException("No durable raid reward entitlement exists");
            var verified=LocalRaidRewardRules.Claim(claim.Account,claim.Before,saved,claim.StageIndex,_raidRewardCatalog);
            if(claim.ReceiptKey!=verified.ReceiptKey||!LocalItemRules.SameAssets(claim.Assets,verified.Assets))
                throw new InvalidDataException("Raid reward claim differs from its exact saved result");
            var joined=await PrepareGameplayChangeCore(claim.Account,claim.Before,claim.Account.Selected!,verified.Assets,null,token,
                sharedWrite:write);
            var next=claim.StageIndex==byte.MaxValue?saved with {RetryClaimed=true}
                :saved with {ClaimedPhases=saved.ClaimedPhases.Add(claim.StageIndex)};
            using var mark=db.CreateCommand();mark.Transaction=tx;
            mark.CommandText="UPDATE local_raid_reward_entitlements SET pending=@pending,entitlement_json=@next WHERE raid_id=@raid AND character_id=@uid AND account=@account AND entitlement_json=@before";
            RaidKey(mark,saved.RaidId,saved.Uid);mark.Parameters.AddWithValue("@account",saved.Account);
            mark.Parameters.AddWithValue("@next",LocalRaidRewardRules.Freeze(next));mark.Parameters.AddWithValue("@before",LocalRaidRewardRules.Freeze(saved));
            mark.Parameters.AddWithValue("@pending",LocalRaidRewardRules.HasPending(next)?1:0);
            if(await mark.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Raid entitlement changed during claim");
            token.ThrowIfCancellationRequested();return new RaidLeasedAssetsWrite(joined,leaseUse);
        }
        catch(Exception error)
        {try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidRewardClaimPrepare",error);throw;}
    }
    public async ValueTask<IPreparedLocalRaidAttemptClose> PrepareSharedRaidFailureAsync(LocalRaidSharedRuntime runtime,CancellationToken token)
    {
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.Ended||runtime.Admission is null
            ||runtime.Stage.Cleared&&runtime.Stage.Scope.StageIndex==runtime.Reservation.Program.Stages.Max(p=>p.WireIndex))
            throw new InvalidDataException("Only an admitted terminal failed raid can release its retry gate");
        var source=RewardSource(runtime.Reservation.Program.RaidType,runtime.Reservation.Raid.Mode);
        string manifest=LocalRaidRewardRules.FailureManifest(runtime);
        var leaseUse=PinRaidRuntime();
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            await LockRaidMembersAsync(write,runtime.Reservation.Raid.Members.Select(m=>(m.Identity.Account,m.Identity.Uid)),token);int replay=0;
            foreach(var member in runtime.Reservation.Raid.Members)
            {
                using var update=db.CreateCommand();update.Transaction=tx;
                update.CommandText="UPDATE local_raid_attempts SET state=1,close_manifest=@manifest WHERE raid_id=@raid AND character_id=@uid AND account=@account AND source_identity=@source AND admission_manifest=@admission AND state=0";
                RaidKey(update,runtime.RaidId,member.Identity.Uid);update.Parameters.AddWithValue("@account",member.Identity.Account);
                update.Parameters.AddWithValue("@manifest",manifest);update.Parameters.AddWithValue("@source",source.Identity);
                update.Parameters.AddWithValue("@admission",runtime.Admission.ManifestSha256);
                if(await update.ExecuteNonQueryAsync(token)==1)continue;
                using var verify=db.CreateCommand();verify.Transaction=tx;
                verify.CommandText="SELECT close_manifest FROM local_raid_attempts WHERE raid_id=@raid AND character_id=@uid AND state=1";
                RaidKey(verify,runtime.RaidId,member.Identity.Uid);
                if(await verify.ExecuteScalarAsync(token) as string!=manifest)throw new InvalidDataException("Retry gate lacks its exact failure close proof");replay++;
            }
            if(replay!=0&&replay!=runtime.Reservation.Raid.Members.Length)throw new InvalidDataException("Partial raid failure close facts");
            if(source.Retry is {} retry)
            {
                if(retry.Item==0||retry.Count==0)throw new InvalidDataException("Actual source retry ticket is unavailable");
                foreach(var member in runtime.Reservation.Raid.Members)
                {
                    var ticket=runtime.Admission.Members.Single(receipt=>receipt.Identity.Uid==member.Identity.Uid).TicketBefore;
                    if(ticket.Template.TemplateId!=retry.Item)throw new InvalidDataException("Retry item differs from the frozen actual source ticket");
                    var refund=new LocalRaidFrozenReward([LocalGiftBoxRules.Grant(ticket.Template,retry.Count,
                        runtime.Reservation.InitializationImage.ActivatedAtUtc)],new(),[]);
                    var entitlement=await ReadEntitlement(db,tx,runtime.RaidId,member.Identity.Uid,token)
                        ??new(runtime.RaidId,member.Identity.Account,member.Identity.Uid,[],[]);
                    if(entitlement.Retry is not null&&(entitlement.RetryManifest!=manifest
                        ||LocalRaidRewardRules.Freeze(entitlement.Retry)!=LocalRaidRewardRules.Freeze(refund)))
                        throw new InvalidDataException("Failure retry result differs from its original frozen source refund");
                    entitlement=entitlement with {Retry=refund,RetryManifest=manifest};
                    using var save=db.CreateCommand();save.Transaction=tx;
                    save.CommandText="""
                        INSERT INTO local_raid_reward_entitlements(raid_id,character_id,account,pending,entitlement_json) VALUES(@raid,@uid,@account,@pending,@json)
                        ON DUPLICATE KEY UPDATE pending=VALUES(pending),entitlement_json=VALUES(entitlement_json);
                        """;
                    RaidKey(save,runtime.RaidId,member.Identity.Uid);save.Parameters.AddWithValue("@account",member.Identity.Account);
                    save.Parameters.AddWithValue("@pending",LocalRaidRewardRules.HasPending(entitlement)?1:0);
                    save.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(entitlement));await save.ExecuteNonQueryAsync(token);
                }
            }
            token.ThrowIfCancellationRequested();return new RaidAttemptCloseWrite(write,runtime.RaidId,manifest,replay!=0,leaseUse);
        }
        catch(Exception error)
        {try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}if(error is MySqlException)throw new LocalEntryPersistenceException("RaidFailurePrepare",error);throw;}
    }
    public async Task<string?> ReadSharedRaidFailureAsync(LocalRaidSharedRuntime runtime,CancellationToken token)
    {
        string expected=LocalRaidRewardRules.FailureManifest(runtime);int found=0;var source=RewardSource(runtime.Reservation.Program.RaidType,runtime.Reservation.Raid.Mode);
        try
        {
            using var db=await _factory.OpenAsync(token);using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            foreach(var member in runtime.Reservation.Raid.Members)
            {
                using var read=db.CreateCommand();read.Transaction=tx;
                read.CommandText="SELECT account,admission_manifest,state,close_manifest,source_identity,policy_json FROM local_raid_attempts WHERE raid_id=@raid AND character_id=@uid";
                RaidKey(read,runtime.RaidId,member.Identity.Uid);using var row=await read.ExecuteReaderAsync(token);
                if(!await row.ReadAsync(token))throw new InvalidDataException("Admitted failed raid has no durable attempt");
                _=ReadRaidResetPolicy(row.GetString(5),source.Reset);
                if(StrictUtf8.GetString(row.GetFieldValue<byte[]>(0))!=member.Identity.Account||row.GetString(1)!=runtime.Admission!.ManifestSha256
                    ||row.GetString(4)!=source.Identity)
                    throw new InvalidDataException("Failed attempt differs from exact original admission");
                int state=row.GetInt32(2);
                if(state==0)continue;
                if(state!=1||row.IsDBNull(3)||row.GetString(3)!=expected)throw new InvalidDataException("Different terminal attempt fact");found++;
            }
            if(found!=0&&found!=runtime.Reservation.Raid.Members.Length)throw new InvalidDataException("Partial durable all-member failure close");
            if(found!=0&&source.Retry is {} retry)
                foreach(var member in runtime.Reservation.Raid.Members)
                {
                    var entitlement=await ReadEntitlement(db,tx,runtime.RaidId,member.Identity.Uid,token);
                    var ticket=runtime.Admission!.Members.Single(receipt=>receipt.Identity.Uid==member.Identity.Uid).TicketBefore;
                    var grant=LocalGiftBoxRules.Grant(ticket.Template,retry.Count,runtime.Reservation.InitializationImage.ActivatedAtUtc);
                    grant=grant with {Raw119=grant.Raw119.IsDefault?[]:grant.Raw119,Detail=grant.Detail.IsDefault?[]:grant.Detail};
                    if(entitlement?.Retry is not {} refund||entitlement.Account!=member.Identity.Account||entitlement.RetryManifest!=expected
                        ||refund.Grants.Length!=1||LocalRaidRewardRules.Freeze(refund.Grants[0])!=LocalRaidRewardRules.Freeze(grant)
                        ||refund.Wallet!=new LocalWalletChange())throw new InvalidDataException("Incomplete all-member durable source retry entitlements");
                }
            token.ThrowIfCancellationRequested();tx.Commit();return found==0?null:expected;
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("RaidFailureRead",error);}
    }
    private static async Task<LocalRaidRewardResetPolicy> RequireRewardAttempt(MySqlConnection db,MySqlTransaction tx,LocalRaidRewardCompletion completion,
        LocalRaidRewardMember member,LocalRaidRewardSource source,CancellationToken token)
    {
        using var read=db.CreateCommand();read.Transaction=tx;
        read.CommandText="SELECT account,source_identity,admission_manifest,policy_json,state FROM local_raid_attempts WHERE raid_id=@raid AND character_id=@uid";
        RaidKey(read,completion.RaidId,member.Uid);using var row=await read.ExecuteReaderAsync(token);
        if(!await row.ReadAsync(token)||StrictUtf8.GetString(row.GetFieldValue<byte[]>(0))!=member.Account||row.GetString(1)!=completion.SourceIdentity
            ||row.GetString(2)!=completion.AdmissionManifest
            ||completion.StageIndex==source.Phases.Max(p=>p.StageIndex)&&row.GetInt32(4)!=0)
            throw new InvalidDataException("Phase completion lacks its original active durable admission attempt");
        var policy=ReadRaidResetPolicy(row.GetString(3),source.Reset);
        if(policy.UnlimitedChallenges!=source.Reset.UnlimitedChallenges)
            throw new InvalidDataException("Active raid reward mode changed after admission");
        return policy;
    }
    private static async Task<LocalRaidRewardCompletion?> ReadRaidCompletion(MySqlConnection db,MySqlTransaction tx,Guid raid,byte phase,CancellationToken token)
    {
        using var read=db.CreateCommand();read.Transaction=tx;
        read.CommandText="SELECT manifest FROM local_raid_completions WHERE raid_id=@raid AND stage_index=@phase";
        read.Parameters.AddWithValue("@raid",raid.ToString("N"));read.Parameters.AddWithValue("@phase",phase);
        if(await read.ExecuteScalarAsync(token) is not string json)return null;
        var result=JsonSerializer.Deserialize<LocalRaidRewardCompletion>(json)??throw new InvalidDataException("Reward completion is absent");
        LocalRaidRewardRules.Validate(result);
        if(result.RaidId!=raid||result.StageIndex!=phase)throw new InvalidDataException("Reward completion differs from its durable key");return result;
    }
    private static async Task<LocalRaidRewardEntitlement?> ReadEntitlement(MySqlConnection db,MySqlTransaction tx,Guid raid,ushort uid,CancellationToken token)
    {
        using var read=db.CreateCommand();read.Transaction=tx;
        read.CommandText="SELECT entitlement_json FROM local_raid_reward_entitlements WHERE raid_id=@raid AND character_id=@uid";
        RaidKey(read,raid,uid);if(await read.ExecuteScalarAsync(token) is not string json)return null;
        var value=DecodeEntitlement(json);
        if(value.RaidId!=raid||value.Uid!=uid)throw new InvalidDataException("Entitlement differs from its durable key");return value;
    }
    private static LocalRaidRewardEntitlement DecodeEntitlement(string json)
    {
        var value=JsonSerializer.Deserialize<LocalRaidRewardEntitlement>(json)??throw new InvalidDataException("Saved reward entitlement is absent");
        if(value.Completions.IsDefault||value.Completions.IsEmpty&&value.Retry is null
            ||value.Completions.Select(c=>c.StageIndex).Distinct().Count()!=value.Completions.Length
            ||value.ClaimedPhases.Any(phase=>!value.Completions.Any(c=>c.StageIndex==phase)))throw new InvalidDataException("Saved entitlement phase set is invalid");
        foreach(var completion in value.Completions)LocalRaidRewardRules.Validate(completion);return value;
    }
    private async Task VerifyCompletionEntitlements(MySqlConnection db,MySqlTransaction tx,LocalRaidRewardCompletion completion,CancellationToken token)
    {
        await VerifySharedRaidCurrency(db,tx,completion,token);
        var source=RewardSource(completion.RaidType,completion.Mode);
        if(source.Identity!=completion.SourceIdentity)throw new InvalidDataException("Durable reward completion has another source policy");
        bool final=completion.StageIndex==source.Phases.Max(phase=>phase.StageIndex);
        LocalRaidRewardResetPolicy? savedPolicy=null;
        var entryOnly=new HashSet<ushort>();
        foreach(var member in completion.Members)
        {
            var entitlement=await ReadEntitlement(db,tx,completion.RaidId,member.Member.Uid,token);
            if(entitlement?.Account!=member.Member.Account||entitlement.Completions.SingleOrDefault(c=>c.StageIndex==completion.StageIndex)?.Manifest!=completion.Manifest)
                throw new InvalidDataException("Complete all-member entitlement set is missing or differs from its saved result");
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT account,admission_manifest,source_identity,state,credited,close_manifest,day_start,week_start,policy_json FROM local_raid_attempts WHERE raid_id=@raid AND character_id=@uid";
            RaidKey(read,completion.RaidId,member.Member.Uid);using var row=await read.ExecuteReaderAsync(token);
            if(!await row.ReadAsync(token))throw new InvalidDataException("Missing durable reward attempt");
            var policy=ReadRaidResetPolicy(row.GetString(8),source.Reset);
            if(policy.EntryOnly)
            {
                if(member.Eligible!=member.DailyRewardAlreadyEarned)
                    throw new InvalidDataException("Entry-only member cannot claim a phase reward");
                entryOnly.Add(member.Member.Uid);
                policy=policy with {EntryOnly=false};
            }
            if(savedPolicy is not null&&savedPolicy!=policy)throw new InvalidDataException("Mixed all-member admission policies");
            savedPolicy=policy;var clearBuckets=LocalRaidRewardRules.Buckets(policy,completion.CompletedAt);
            if(StrictUtf8.GetString(row.GetFieldValue<byte[]>(0))!=member.Member.Account||row.GetString(1)!=completion.AdmissionManifest
                ||row.GetString(2)!=completion.SourceIdentity||final&&(row.GetInt32(3)!=2
                    ||row.GetInt32(4)!=(member.Eligible&&!member.DailyRewardAlreadyEarned||policy.ConsumeClearWithoutEntitlement?1:0)
                    ||row.IsDBNull(5)||row.GetString(5)!=completion.Manifest||row.GetInt64(6)!=clearBuckets.Day||row.GetInt64(7)!=clearBuckets.Week))
                throw new InvalidDataException("Complete durable reward quota facts are missing or inconsistent");
        }
        if(savedPolicy!.UnlimitedChallenges)
        {
            if(completion.Members.Any(member=>member.DailyRewardAlreadyEarned))
                throw new InvalidDataException("Unlimited completion cannot suppress a daily reward entitlement");
            return;
        }
        var buckets=LocalRaidRewardRules.Buckets(savedPolicy,completion.CompletedAt);
        foreach(var member in completion.Members.Where(member=>member.Eligible&&!entryOnly.Contains(member.Member.Uid)))
        {
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT raid_id FROM local_raid_phase_reward_credits WHERE character_id=@uid AND raid_type=@type AND stage_index=@phase AND day_start=@day";
            read.Parameters.AddWithValue("@uid",member.Member.Uid);read.Parameters.AddWithValue("@type",completion.RaidType);
            read.Parameters.AddWithValue("@phase",completion.StageIndex);read.Parameters.AddWithValue("@day",buckets.Day);
            string? credited=await read.ExecuteScalarAsync(token) as string;
            if(credited is null||member.DailyRewardAlreadyEarned==(credited==completion.RaidId.ToString("N")))
                throw new InvalidDataException("Durable phase credit is missing or differs from the frozen daily reward eligibility");
        }
    }
    private static LocalRaidRewardResetPolicy ParseRaidResetPolicy(string json)
    {
        var saved=JsonSerializer.Deserialize<LocalRaidRewardResetPolicy>(json)
            ??throw new InvalidDataException("Missing frozen raid admission policy");
        if(LocalRaidRewardRules.Freeze(saved)!=json||saved.EntryOnly&&saved.UnlimitedChallenges)
            throw new InvalidDataException("Invalid frozen raid admission policy");
        return saved;
    }
    private static LocalRaidRewardResetPolicy ReadRaidResetPolicy(string json,LocalRaidRewardResetPolicy current)
    {
        var saved=ParseRaidResetPolicy(json);
        // Accept only the same reviewed source policy and exact canonical bytes.
        // The persisted attempt's original mode, not today's option, owns its
        // historical phase credits, refunds and completion verification.
        if(saved with {UnlimitedChallenges=current.UnlimitedChallenges,EntryOnly=false}!=current)
            throw new InvalidDataException("Frozen raid admission policy differs from its reviewed source");
        return saved;
    }
    private static void RaidKey(MySqlCommand command,Guid raid,ushort uid)
    {command.Parameters.AddWithValue("@raid",raid.ToString("N"));command.Parameters.AddWithValue("@uid",uid);}
    private abstract class RaidWrite(MySqlWriteTransaction write,IDisposable leaseUse):IDisposable
    {
        private int _disposed;
        public void Commit()=>write.Commit(); // Preserve the exact uncertain COMMIT exception.
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;try{write.Dispose();}finally{leaseUse.Dispose();}}
    }
    private sealed class RaidCompletionWrite(MySqlWriteTransaction write,LocalRaidRewardCompletion completion,bool replay,IDisposable leaseUse)
        :RaidWrite(write,leaseUse),IPreparedLocalRaidRewardCompletion
    {public LocalRaidRewardCompletion Completion=>completion;public bool Replay=>replay;}
    private sealed class RaidAttemptCloseWrite(MySqlWriteTransaction write,Guid raidId,string manifest,bool replay,IDisposable leaseUse)
        :RaidWrite(write,leaseUse),IPreparedLocalRaidAttemptClose
    {public Guid RaidId=>raidId;public string Manifest=>manifest;public bool Replay=>replay;}
}
