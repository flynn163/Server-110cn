using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalRaidRewardCountScope { CurrentPhase,Cumulative }
public enum LocalRaidRewardAudience { EveryEligibleMember,OneEligibleMember }
public enum LocalRaidAttemptState { Active,Failed,Completed }
// No implicit unlimited/reset/retry defaults. The resource adapter must supply every field and evidence.
public sealed record LocalRaidRewardResetPolicy(string Identity,string Evidence,int DailyClearLimit,uint WeeklyClearLimit,
    byte HourUtc8,DayOfWeek WeeklyDay,bool RetryAfterFailure,bool ConsumeClearWithoutEntitlement)
{
    // Frozen per admitted attempt. Omit the default to retain every legacy
    // canonical policy byte; resource limits remain available for bounded mode.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnlimitedChallenges {get;init;}
    // Per member, fixed by the admission transaction. A helper can join the
    // run without taking a reward or a phase credit from the next reset.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EntryOnly {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool GuaranteedGoldCards {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint MaterialMultiplier {get;init;}
}
public sealed record LocalRaidRewardRow(int Ordinal,string Channel,int Selector,ulong Weight,uint BoosterId,
    ImmutableArray<int> PresentationRaw,string SourceIdentity);
public sealed record LocalRaidRewardPool(string Identity,LocalRaidRewardAudience Audience,
    ImmutableArray<LocalRaidRewardRow> Rows);
public sealed record LocalRaidRewardPhase(byte StageIndex,int MinimumClears,LocalRaidRewardCountScope CountScope,
    ImmutableArray<StageRawRow> Ranks,ImmutableArray<StageRawRow> RawRewards,
    ImmutableArray<LocalRaidRewardPool> Pools,string SemanticsEvidence)
{public bool HasRewards {get;init;}=true;}
public sealed record LocalRaidRewardRetrySource(uint Item,uint Count);
public sealed record LocalRaidRewardSource(byte RaidType,StageResourceIdentity Source,string Identity,
    LocalRaidRewardResetPolicy Reset,ImmutableArray<LocalRaidRewardPhase> Phases,string? UnavailableReason)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
    public LocalRaidRewardRetrySource? Retry {get;init;}
    public int? DailyAccountEntryLimit {get;init;}
}
public sealed record LocalRaidRewardMember(string Account,ushort Uid,byte Job,byte Level,byte GrowType);
public sealed record LocalRaidFrozenReward(ImmutableArray<LocalAssetGrant> Grants,LocalWalletChange Wallet,
    ImmutableArray<uint> SourceBoosters)
{
    // Rebuilt from the frozen entropy and verified source on settlement recovery.
    // UI provenance is outside the permanent manifest and asset receipt.
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<string> GrantChannels {get;init;}
    // Existing acquisition grants permit absent native payloads. Permanent raid
    // manifests use explicit empty arrays so their exact JSON is replayable.
    public ImmutableArray<LocalAssetGrant> Grants {get;init;}=Grants.Select(grant=>grant with
        {Raw119=grant.Raw119.IsDefault?[]:grant.Raw119,Detail=grant.Detail.IsDefault?[]:grant.Detail}).ToImmutableArray();
}
public sealed record LocalRaidRewardMemberResult(LocalRaidRewardMember Member,uint ClearCount,uint DeathCount,
    bool Eligible,LocalRaidFrozenReward Reward)
{
    public int? SourceRankV1 {get;init;} public bool DailyRewardAlreadyEarned {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRaidSharedCurrencyClip? CurrencyClip {get;init;}
}
public sealed record LocalRaidRewardCompletion(Guid RaidId,byte RaidType,byte StageIndex,long RuntimeGeneration,long PhaseGeneration,
    long RuntimeVersion,string SourceIdentity,string AdmissionManifest,string CounterManifest,string EntropyHex,
    DateTimeOffset CompletedAt,ImmutableArray<LocalRaidRewardMemberResult> Members,string Manifest)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
}
public sealed record LocalRaidRewardEntitlement(Guid RaidId,string Account,ushort Uid,
    ImmutableArray<LocalRaidRewardCompletion> Completions,ImmutableHashSet<byte> ClaimedPhases)
{
    public LocalRaidFrozenReward? Retry {get;init;}
    public string? RetryManifest {get;init;}
    public bool RetryClaimed {get;init;}
}
public sealed record LocalRaidRewardClaim(LocalAccountSnapshot Account,LocalAssetsSnapshot Before,
    LocalRaidRewardEntitlement Entitlement,byte StageIndex,LocalAssetsSnapshot Assets,string ReceiptKey);
public sealed record LocalRaidSharedPhaseCompletion(StageExecutionState Stage,LocalRaidSharedParticipation Participation,
    long RuntimeVersion,string EntropyHex,DateTimeOffset CompletedAt);
public sealed record LocalRaidRewardCompletionRequest(LocalRaidSharedRuntime Runtime,byte StageIndex);
public interface ILocalRaidSourceRewardCatalog
{
    LocalRaidSharedCurrencyPolicy? SharedCurrencyPolicy=>null;
    LocalRaidRewardSource Get(byte raidType);
    LocalRaidRewardSource Get(byte raidType,LocalRaidMode mode)=>mode==LocalRaidMode.Normal?Get(raidType)
        :throw new InvalidDataException("This raid reward catalog does not support the requested mode");
    LocalGiftBoxDefinition GetBooster(uint template);
    // Old catalogs retain the exact frozen grant. Actual resource catalogs may
    // add a proven acquisition capability to a copy at claim time.
    LocalAssetGrant PrepareClaimGrant(LocalAssetGrant grant)=>grant;
}
public interface IPreparedLocalRaidRewardCompletion:IDisposable
{
    LocalRaidRewardCompletion Completion {get;}
    bool Replay {get;}
    void Commit();
}
// Display only. The admission transaction remains authoritative for entry and reward eligibility.
public readonly record struct LocalRaidRewardUsage(uint Daily,uint Weekly)
{
    public static LocalRaidRewardUsage FromCredits(LocalRaidRewardResetPolicy reset,uint day,uint week)
        =>reset.UnlimitedChallenges?default:new(Math.Min(day,checked((uint)reset.DailyClearLimit)),Math.Min(week,reset.WeeklyClearLimit));
}
public sealed record LocalRaidRewardCounts(LocalRaidRewardUsage Siroco,LocalRaidRewardUsage Ozma,DateTimeOffset NextReset,
    LocalRaidRewardUsage Fiendwar=default,LocalRaidRewardUsage Prey=default,
    LocalRaidRewardUsage Anton=default,LocalRaidRewardUsage Luke=default);
public interface ILocalRaidRewardCountReader
{
    Task<LocalRaidRewardCounts> ReadRaidRewardCountsAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token);
}
public interface ILocalRaidRewardStore
{
    ValueTask<IPreparedLocalRaidRewardCompletion> PrepareSharedRaidCompletionAsync(LocalRaidRewardCompletionRequest request,CancellationToken token);
    Task<LocalRaidRewardCompletion?> ReadSharedRaidCompletionAsync(Guid raidId,byte stageIndex,CancellationToken token);
    // Stores without a cheap fenced existence probe keep the full claim path.
    Task<bool> HasPendingRaidRewardAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(true);
    Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsAsync(LocalAccountSnapshot expected,CancellationToken token);
    // Compatibility for existing stores. The production store overrides this
    // with a fenced, bounded SQL page ordered by the persisted N-format raid ID.
    async Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsPageAsync(LocalAccountSnapshot expected,
        Guid? afterRaidId,CancellationToken token)
    {
        var rows=await ReadSharedRaidRewardsAsync(expected,token);string? after=afterRaidId?.ToString("N");
        if(rows.IsDefaultOrEmpty)return [];
        return rows.Where(row=>after is null||string.CompareOrdinal(row.RaidId.ToString("N"),after)>0)
            .OrderBy(row=>row.RaidId.ToString("N"),StringComparer.Ordinal).Take(64).ToImmutableArray();
    }
    ValueTask<IPreparedLocalAssetsWrite> PrepareSharedRaidRewardClaimAsync(LocalRaidRewardClaim claim,CancellationToken token);
    ValueTask<IPreparedLocalRaidAttemptClose> PrepareSharedRaidFailureAsync(LocalRaidSharedRuntime runtime,CancellationToken token);
    Task<string?> ReadSharedRaidFailureAsync(LocalRaidSharedRuntime runtime,CancellationToken token);
}
public interface IPreparedLocalRaidAttemptClose:IDisposable
{
    Guid RaidId {get;}
    string Manifest {get;}
    bool Replay {get;}
    void Commit();
}
public sealed class LocalRaidRewardCapacityException:Exception
{internal LocalRaidRewardCapacityException(string message,Exception cause):base(message,cause){}}

public static partial class LocalRaidRewardRules
{
    public static LocalRaidRewardCountScope SourceCountScope(byte type)
        =>type is 2 or 3 or 7?LocalRaidRewardCountScope.Cumulative:LocalRaidRewardCountScope.CurrentPhase;

    public static bool HasPending(LocalRaidRewardEntitlement entitlement)=>entitlement.Retry is not null&&!entitlement.RetryClaimed
        ||entitlement.Completions.Any(completion=>!entitlement.ClaimedPhases.Contains(completion.StageIndex)
            &&completion.Members.Any(member=>member.Member.Account==entitlement.Account&&member.Member.Uid==entitlement.Uid
                &&member.Eligible&&!member.DailyRewardAlreadyEarned));
    public static IEnumerable<byte> PendingPhases(LocalRaidRewardEntitlement entitlement)
    {
        foreach(var completion in entitlement.Completions.OrderBy(completion=>completion.StageIndex))
            if(!entitlement.ClaimedPhases.Contains(completion.StageIndex)
                &&completion.Members.Any(member=>member.Member.Account==entitlement.Account&&member.Member.Uid==entitlement.Uid
                    &&member.Eligible&&!member.DailyRewardAlreadyEarned))yield return completion.StageIndex;
        if(entitlement.Retry is not null&&!entitlement.RetryClaimed)yield return byte.MaxValue;
    }
    public static string FailureManifest(LocalRaidSharedRuntime runtime)
    {
        if(runtime.Admission is null||runtime.Phase!=LocalRaidSharedRuntimePhase.Ended
            ||runtime.CompletedPhases.ContainsKey(runtime.Reservation.Program.Stages.Max(p=>p.WireIndex)))
            throw new InvalidDataException("Only an admitted exact failed terminal raid can release retry eligibility");
        return Freeze(new {runtime.RaidId,runtime.Generation,runtime.Stage.Scope,
            Admission=runtime.Admission.ManifestSha256,State="failed"});
    }
    public static LocalRaidRewardResetPolicy AdmissionPolicy(LocalRaidRewardResetPolicy reset, bool allowRepeat,
        bool accountFull, long daily, long weekly, long active, long failed)
    {
        if(active!=0||reset.EntryOnly)throw new InvalidDataException("Unresolved raid attempt or invalid source policy");
        if(reset.UnlimitedChallenges||(!accountFull&&daily<reset.DailyClearLimit&&weekly<reset.WeeklyClearLimit
            &&(reset.RetryAfterFailure||failed==0)))return reset;
        if(!allowRepeat)throw new InvalidDataException("Member or account raid quota is exhausted");
        return reset with {EntryOnly=true};
    }

    public static (long Day,long Week) Buckets(LocalRaidRewardResetPolicy policy,DateTimeOffset at)
    {
        if(string.IsNullOrWhiteSpace(policy.Identity)||string.IsNullOrWhiteSpace(policy.Evidence)||policy.DailyClearLimit<=0
            ||policy.WeeklyClearLimit==0||policy.HourUtc8>23||!Enum.IsDefined(policy.WeeklyDay))
            throw new InvalidDataException("Raid reset/count policy is unproven or incomplete");
        var local=at.ToOffset(TimeSpan.FromHours(8));
        var day=new DateTimeOffset(local.Year,local.Month,local.Day,policy.HourUtc8,0,0,local.Offset);
        if(day>local)day=day.AddDays(-1);
        var week=day.AddDays(-((7+(int)day.DayOfWeek-(int)policy.WeeklyDay)%7));
        return(day.ToUnixTimeSeconds(),week.ToUnixTimeSeconds());
    }
    internal static bool IsGoldReward(LocalGiftBoxReward reward,LocalGiftBoxDefinition definition)
        =>reward.Template is {} template
            &&(template.Kind!=LocalItemKind.Stackable
                ||template.TemplateId is 490021380 or 490022791 or 10316033 or (>=490018410 and <=490018471)
                ||template.MonsterCard
                ||template.MythologyHash is not null
                ||definition.SetEpicExchangeInstanceType);
    private static bool HasGoldReward(LocalRaidRewardMember member,LocalGiftBoxDefinition definition)
        =>definition.RandomPools.Any(p=>LocalItemRules.PermitsJob(p.UsableJobs,member.Job)
            &&member.Level>=p.MinimumLevel&&member.Level<=p.MaximumLevel
            &&(p.GrowType is null||p.GrowType==(member.GrowType&15))
            &&p.Entries.Any(e=>e.Weight>0&&IsGoldReward(e.Reward,definition)));
    public static LocalRaidRewardCompletion Complete(LocalRaidRewardCompletionRequest request,ILocalRaidSourceRewardCatalog catalog)
    {
        var runtime=request.Runtime;
        if(runtime.Admission is null||runtime.Phase==LocalRaidSharedRuntimePhase.DebitPending
            ||!runtime.CompletedPhases.TryGetValue(request.StageIndex,out var captured)||!captured.Stage.Cleared)
            throw new InvalidDataException("Only an admitted actual source-cleared phase can settle rewards");
        var stage=captured.Stage;var counters=captured.Participation;string entropyHex=captured.EntropyHex;var at=captured.CompletedAt;
        var source=catalog.Get(runtime.Reservation.Program.RaidType,runtime.Reservation.Raid.Mode);
        if(source.UnavailableReason is {} reason)throw new InvalidDataException(reason);
        if(source.Mode!=runtime.Reservation.Raid.Mode||source.Mode!=runtime.Reservation.Program.Mode||source.Source!=runtime.Reservation.Program.Source||entropyHex.Length!=64||!entropyHex.All(Uri.IsHexDigit))
            throw new InvalidDataException("Reward source or server entropy differs from the admitted runtime");
        var phase=source.Phases.Single(p=>p.StageIndex==stage.Scope.StageIndex);
        if(phase.MinimumClears<0||string.IsNullOrWhiteSpace(phase.SemanticsEvidence)||phase.HasRewards&&phase.Pools.IsDefaultOrEmpty)
            throw new InvalidDataException("Reward phase semantics are unavailable");
        var members=runtime.Reservation.Raid.Members.Select(m=>new LocalRaidRewardMember(m.Identity.Account,m.Identity.Uid,
            m.Job,m.Level,m.GrowType)).ToArray();
        if(members.Any(m=>m.Level==0))throw new InvalidDataException("Actual admitted reward character level is absent");
        var results=members.Select(m=>new LocalRaidRewardMemberResult(m,
            counters.Clears(m.Uid,phase.StageIndex,phase.CountScope==LocalRaidRewardCountScope.Cumulative),
            counters.DeathCounts.GetValueOrDefault(m.Uid),false,new([],new(),[]))).ToArray();
        for(int i=0;i<results.Length;i++)results[i]=results[i] with {Eligible=phase.HasRewards&&results[i].ClearCount>=phase.MinimumClears,
            SourceRankV1=RankV1(phase.Ranks,results[i].DeathCount)};
        var random=new FrozenRandom(entropyHex);var now=at;
        int hardCount=source is {RaidType:7,Mode:LocalRaidMode.Normal}?stage.Symbols.GetValueOrDefault(201):0;
        foreach(var pool in phase.Pools)
        {
            bool ozmaHardPartyCard=source is {RaidType:7,Mode:LocalRaidMode.Normal}&&phase.StageIndex==1
                &&pool.Rows.Any(row=>row.Channel=="party_card"&&row.Selector==3);
            if(pool.Rows.IsDefaultOrEmpty||pool.Rows.Any(row=>row.Weight==0
                ||row.Selector!=-1&&!(ozmaHardPartyCard&&row.Channel=="party_card"&&row.Selector==3)))
                throw new InvalidDataException("Reward pool has an unsupported rank/selector binding");
            var baseRows=ozmaHardPartyCard
                ?pool.Rows.Where(row=>row.Selector==(hardCount>=3?3:-1)).ToImmutableArray()
                :pool.Rows;
            if(baseRows.IsDefaultOrEmpty)throw new InvalidDataException("Reward pool has no matching selector rows");
            var eligible=Enumerable.Range(0,results.Length).Where(i=>results[i].Eligible).ToArray();
            if(eligible.Length==0)continue;
            IEnumerable<int> recipients=pool.Audience==LocalRaidRewardAudience.OneEligibleMember
                ?[eligible[checked((int)random.Next((ulong)eligible.Length))]]:eligible;
            bool guaranteedGold=source.Reset.GuaranteedGoldCards;
            uint materialMultiplier=source.Reset.MaterialMultiplier>1?source.Reset.MaterialMultiplier:1u;
            foreach(int index in recipients)
            {
                var candidateRows=baseRows;
                if(guaranteedGold)
                {
                    var goldRows=baseRows.Where(candidate=>HasGoldReward(results[index].Member,catalog.GetBooster(candidate.BoosterId))).ToImmutableArray();
                    if(!goldRows.IsEmpty)candidateRows=goldRows;
                }
                var row=Pick(candidateRows,random.Next);var definition=catalog.GetBooster(row.BoosterId);
                var selected=LocalGiftBoxRules.DrawRaidRewards(results[index].Member,definition,now,random.Next,preferGold:guaranteedGold);
                var grants=results[index].Reward.Grants.ToBuilder();var wallet=results[index].Reward.Wallet;
                var channels=results[index].Reward.GrantChannels;
                int firstGrant=grants.Count;
                foreach(var reward in selected)
                {
                    if(reward.UnavailableReason is {} unavailable)throw new InvalidDataException(unavailable);
                    if(reward.Template is {} template&&reward.SpecialProduct is null&&reward.Wallet is null)
                    {
                        // Completion manifests remain in their historical form.
                        // Film initialization belongs to the new asset claim,
                        // never to the saved draw or its replay comparison.
                        if(template.OzmaFilmVariants is not null)template=template with {OzmaFilmVariants=null};
                        if(template.Kind==LocalItemKind.Stackable)
                        {
                            bool isMaterial=!template.MonsterCard&&template.TemplateId is not (490021380 or 490022791 or 490023186 or 490021199
                                or 10316033 or 10316275 or 10316276 or 10316277 or (>=490018410 and <=490018471));
                            ulong remaining=isMaterial?checked((ulong)reward.Count*materialMultiplier):reward.Count;
                            uint stackCap=Math.Max(1u,template.StackLimit);
                            while(remaining>0)
                            {
                                uint chunk=(uint)Math.Min(remaining,stackCap);
                                grants.Add(LocalGiftBoxRules.Grant(template,chunk,now,0u));
                                remaining-=chunk;
                            }
                        }
                        else
                        {
                            for(uint n=0;n<reward.Count;n++)
                            {
                                var grant=LocalGiftBoxRules.Grant(template,1,now,checked((uint)random.Next(999999998)+1));
                                if(definition.SetEpicExchangeInstanceType)
                                    grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true}};
                                grants.Add(grant);
                            }
                        }
                    }
                    else if(reward.Wallet is {} balance&&reward.SpecialProduct is null&&balance.Cera==0)
                        wallet=wallet with {Gold=checked(wallet.Gold+balance.Gold),Coin=checked(wallet.Coin+balance.Coin)};
                    else throw new InvalidDataException("Raid reward special acquisition requires its exact native consumer");
                }
                if(source is {RaidType:6,Mode:LocalRaidMode.Guide or LocalRaidMode.Normal or LocalRaidMode.Hard}
                    ||source is {RaidType:7,Mode:LocalRaidMode.Guide or LocalRaidMode.Normal})
                    channels=(channels.IsDefault?ImmutableArray<string>.Empty:channels).AddRange(Enumerable.Repeat(row.Channel,grants.Count-firstGrant));
                results[index]=results[index] with {Reward=new(grants.ToImmutable(),wallet,results[index].Reward.SourceBoosters.Add(row.BoosterId))
                    {GrantChannels=channels}};
            }
        }
        string counterManifest=Freeze(new {counters.PhaseClears,counters.DeathCounts,
            ClearedRuns=counters.ClearedRuns.OrderBy(k=>k.PhaseGeneration).ThenBy(k=>k.RunId),
            Evidence=counters.ClearEvidence.OrderBy(pair=>pair.Key.PhaseGeneration).ThenBy(pair=>pair.Key.RunId).Select(pair=>pair.Value)});
        var completion=new LocalRaidRewardCompletion(runtime.RaidId,source.RaidType,phase.StageIndex,runtime.Generation,
            stage.Scope.PhaseGeneration,captured.RuntimeVersion,source.Identity,runtime.Admission.ManifestSha256,counterManifest,
            entropyHex.ToUpperInvariant(),at,results.ToImmutableArray(),""){Mode=source.Mode};
        return completion with {Manifest=Freeze(completion)};
    }
    public static void Validate(LocalRaidRewardCompletion completion)
    {
        if(!LocalRaidModeRules.Supported(completion.RaidType,completion.Mode)||completion.RaidId==Guid.Empty||completion.RuntimeGeneration<=0||completion.PhaseGeneration<=0||completion.RuntimeVersion<=0
            ||completion.Members.IsDefaultOrEmpty||completion.Members.Length>64||completion.Members.Select(m=>m.Member.Uid).Distinct().Count()!=completion.Members.Length
            ||completion.Members.Any(m=>m.Member.Uid==0||!m.Eligible&&(!m.Reward.Grants.IsEmpty||m.Reward.Wallet!=new LocalWalletChange()))
            ||completion.Manifest!=Freeze(completion with {Manifest=""}))throw new InvalidDataException("Invalid frozen all-member reward manifest");
        ValidateCurrencyManifest(completion);
    }
    public static void ValidatePrepared(LocalRaidRewardCompletionRequest request,ILocalRaidSourceRewardCatalog catalog,LocalRaidRewardCompletion completion)
        =>VerifiedCompletion(request,catalog,completion);
    internal static LocalRaidRewardCompletion VerifiedCompletion(LocalRaidRewardCompletionRequest request,ILocalRaidSourceRewardCatalog catalog,LocalRaidRewardCompletion completion)
    {
        Validate(completion);var baseline=Complete(request,catalog);
        var expected=ValidateCurrencyPrepared(completion,baseline,catalog.SharedCurrencyPolicy);
        if(Freeze(expected)!=Freeze(completion)||completion.Members.Any(member=>member.DailyRewardAlreadyEarned&&!member.Eligible))
            throw new InvalidDataException("Prepared completion changes its frozen source draw or actual participation; only durable daily quota exclusion is permitted");
        return expected;
    }
    public static LocalRaidRewardClaim Claim(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalRaidRewardEntitlement entitlement,byte phase,ILocalRaidSourceRewardCatalog? catalog=null)
    {
        if(!assets.Current(account)||account.Selected?.Id!=entitlement.Uid||account.Account!=entitlement.Account)
            throw new LocalEntryLeaseException();
        if(phase==byte.MaxValue)
        {
            var refund=entitlement.Retry??throw new InvalidDataException("No source retry ticket entitlement exists");
            if(string.IsNullOrWhiteSpace(entitlement.RetryManifest))throw new InvalidDataException("Retry entitlement lacks its terminal close manifest");
            string retryKey=$"raid-retry:v1:{entitlement.RaidId:N}";
            if(entitlement.RetryClaimed&&!assets.Receipts.ContainsKey(retryKey))throw new InvalidDataException("Retry ledger lacks its permanent asset receipt");
            var nextRetry=PlanClaimGrant(account,assets,refund.Grants,refund.Wallet,
                new(retryKey,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entitlement.RetryManifest))),"claimed"),catalog);
            return new(account,assets,entitlement,phase,nextRetry,retryKey);
        }
        var completion=entitlement.Completions.Single(c=>c.StageIndex==phase);Validate(completion);
        var result=completion.Members.Single(m=>m.Member.Uid==entitlement.Uid&&m.Member.Account==entitlement.Account);
        if(!result.Eligible||result.DailyRewardAlreadyEarned)throw new InvalidDataException("This actual member did not meet the source minimum or already earned this phase reward today");
        string key=$"raid-reward:v1:{entitlement.RaidId:N}:{phase}";
        if(entitlement.ClaimedPhases.Contains(phase)&&!assets.Receipts.ContainsKey(key))
            throw new InvalidDataException("Claim ledger lacks its matching permanent asset receipt");
        var next=PlanClaimGrant(account,assets,result.Reward.Grants,result.Reward.Wallet,
            new(key,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(completion.Manifest))),"claimed"),catalog);
        return new(account,assets,entitlement,phase,next,key);
    }
    private static LocalAssetsSnapshot PlanClaimGrant(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,LocalRewardReceipt receipt,ILocalRaidSourceRewardCatalog? catalog)
    {
        if(catalog is not null)grants=grants.Select(catalog.PrepareClaimGrant).ToImmutableArray();
        try{return LocalAssetMutations.PlanChange(account,assets,[],grants,wallet,receipt);}
        catch(InvalidDataException error) when(error.Message==LocalAssetMutations.DestinationFullReason
            ||error.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind)
        {throw new LocalRaidRewardCapacityException(error.Message,error);}
    }
    public static string Freeze<T>(T value)=>JsonSerializer.Serialize(value);
    // Named local display policy: actual individual cumulative deaths against exact source intervals.
    // Missing/out-of-range rank is retained as unknown and never changes source grant probabilities.
    private static int? RankV1(ImmutableArray<StageRawRow> rows,uint deaths)
    {
        var ranks=new List<int>();
        foreach(var row in rows)
        {
            if(row.Tag!="DEAD COUNT"||row.Atoms.Length!=3||row.Atoms.Any(atom=>atom is not StageRawInteger))
                throw new InvalidDataException("Unknown actual rank grammar");
            var values=row.Atoms.Cast<StageRawInteger>().Select(atom=>atom.Value).ToArray();
            if(values[0]<0||values[1]<values[0]||values[2]<0)throw new InvalidDataException("Invalid actual rank interval");
            if(deaths>=values[0]&&deaths<=values[1])ranks.Add(values[2]);
        }
        return ranks.Count switch {0=>null,1=>ranks[0],_=>throw new InvalidDataException("Ambiguous actual rank intervals")};
    }
    private static LocalRaidRewardRow Pick(ImmutableArray<LocalRaidRewardRow> rows,Func<ulong,ulong> random)
    {
        ulong total=0;foreach(var row in rows)total=checked(total+row.Weight);
        if(total==0)throw new InvalidDataException("Empty source reward pool");ulong pick=random(total);
        foreach(var row in rows){if(pick<row.Weight)return row;pick-=row.Weight;}
        throw new InvalidDataException("Source reward draw exceeded its frozen pool");
    }
    private sealed class FrozenRandom(string hex)
    {
        private readonly byte[] _seed=Convert.FromHexString(hex);private ulong _ordinal;
        public ulong Next(ulong maximum)
        {
            if(maximum==0)throw new InvalidDataException("Random reward bound is zero");
            ulong threshold=unchecked(0UL-maximum)%maximum;
            while(true)
            {
                byte[] input=new byte[40];_seed.CopyTo(input,0);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(32),_ordinal++);
                ulong value=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
                if(value>=threshold)return value%maximum;
            }
        }
    }
}
