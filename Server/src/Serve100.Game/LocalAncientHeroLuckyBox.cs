using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAncientHeroLuckyBoxOpenCommand(ushort Sequence,byte Mode,ushort SourceSlot,uint SourceTemplateId,int SelectedBoxIndex):SessionCommand
{
    // Only the authenticated launcher adapter can attach this binding. Native modes stay 1/10.
    public DanjinBatch? Batch { get; init; }
    public int OpenCount => Batch?.Count ?? (Mode==0?1:10);
}

public sealed record DanjinBatch(Guid Operation, int Count, Guid Owner, long Epoch, ushort Character,
    long Revision, long AccountRevision, Guid Instance, uint Available)
{
    public const int Maximum = 1000;
    public static bool Supports(uint template) => template is 490711263 or 490712403;
}
public sealed record LocalAncientHeroLuckyBoxResult(byte BoxType,byte ResultGrade,uint TemplateId,uint Count,uint LimitedTemplateId,uint LimitedCount);
public sealed record LocalAncientHeroLuckyBoxPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalAncientHeroLuckyBoxOpenCommand Request,
    LocalAncientHeroLuckyBoxDefinition Definition,ImmutableArray<LocalAncientHeroLuckyBoxResult> Results,ImmutableArray<LocalAssetDebit> Debits,
    DateTimeOffset Now,LocalContractGrantProof? ContractGrant=null,LocalChannelTownScene? TownScene=null);
public enum LocalAncientHeroLuckyBoxStatus { Opened,Replay,Rejected,LeaseLost,PersistenceFailure }
public enum LocalLuckyBoxSourceIssue { Missing, Changed, Unavailable, Locked, Expired, Ineligible, InsufficientQuantity }
public sealed record LocalLuckyBoxSourceRejection(LocalLuckyBoxSourceIssue Issue, uint? AvailableCount);
public sealed record LocalAncientHeroLuckyBoxReplay(Guid Owner,long Epoch,int Character,LocalAncientHeroLuckyBoxOpenCommand Request,
    long Revision,long AccountRevision):IModuleState;
public sealed record LocalAncientHeroLuckyBoxOutcome(LocalAncientHeroLuckyBoxStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalAncientHeroLuckyBoxResult> Results=default,string? Reason=null,LocalAncientHeroLuckyBoxReplay? Replay=null):IModuleOutcome
{
    public ImmutableDictionary<uint,string> RewardNames { get; init; } = ImmutableDictionary<uint,string>.Empty;
    public LocalAssetDestinationCapacity? DestinationCapacity { get; init; }
    public LocalLuckyBoxSourceRejection? SourceRejection { get; init; }
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAncientHeroLuckyBoxStatus.Opened&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}

public static class LocalAncientHeroLuckyBoxRules
{
    private const long ProbabilityScale=100000;
    public static LocalAncientHeroLuckyBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxOpenCommand request,
        ILocalAncientHeroLuckyBoxCatalog catalog,ILocalTownRoutes towns,DateTimeOffset now,Func<long,long>? random=null,LocalChannelTownScene? townScene=null)
    {
        var definition=catalog.FindLuckyBox(request.SourceTemplateId)??throw new InvalidDataException("Complete lucky-box resources are unavailable");
        var source=RequireSource(account,before,request,definition,towns,now,townScene);
        random??=Random.Shared.NextInt64;
        long Draw(long maximum)
        {long value=random(maximum);if(value<0||value>=maximum)throw new InvalidDataException("Lucky-box random result is outside its requested range");return value;}
        (byte Type,byte Grade,LocalLuckyBoxReward Reward) Ordinary()
        {
            byte type=Pick(definition.Types,x=>x.Weight,Draw(ProbabilityScale)).Value;
            byte grade=Pick(definition.Grades[type],x=>x.Weight,Draw(ProbabilityScale)).Value;
            return(type,grade,Pick(definition.Rewards[grade],x=>x.Weight,Draw(ProbabilityScale)));
        }
        int count=request.OpenCount;
        var normal=Enumerable.Range(0,count).Select(_=>Ordinary()).ToArray();
        if(count==10&&!definition.IsClient110DanjinJar&&normal.All(x=>x.Grade<2))
        {
            // Implement the user's minimum-grade requirement using the PVF joint distribution
            // on grade A or better, replacing only one uniformly selected ordinary result.
            // 110CN Danjin jar strictly follows native PVF probabilities (98.1% B / 1.5% A / 0.4% S) without forced A/S guarantee.
            var eligible=definition.Types.SelectMany(type=>definition.Grades[type.Value]
                .Where(grade=>grade.Value>=2&&grade.Weight>0&&type.Weight>0)
                .Select(grade=>(Type:type.Value,Grade:grade.Value,Weight:checked((long)type.Weight*grade.Weight)))).ToArray();
            long total=eligible.Sum(x=>x.Weight);if(total<=0)throw new InvalidDataException("Lucky-box ten-open guarantee has no PVF candidate");
            int index=checked((int)Draw(10));var choice=Pick(eligible,x=>x.Weight,Draw(total));
            normal[index]=(choice.Type,choice.Grade,Pick(definition.Rewards[choice.Grade],x=>x.Weight,Draw(ProbabilityScale)));
        }
        uint gauge=before.TreasureGauge;var results=ImmutableArray.CreateBuilder<LocalAncientHeroLuckyBoxResult>();
        long limitedTotal=definition.LimitedRewards.Sum(x=>(long)x.Weight);
        for(int i=0;i<count;i++)
        {
            var value=normal[i];LocalLuckyBoxReward? limited=null;
            if(definition.IsClient110DanjinJar)
            {
                limited=Pick(definition.LimitedRewards,x=>x.Weight,Draw(limitedTotal));
            }
            else
            {
                long roll=Draw(gauge==definition.TreasureGaugeMaximum?limitedTotal:ProbabilityScale);
                if(roll<limitedTotal)limited=Pick(definition.LimitedRewards,x=>x.Weight,roll);
                gauge=limited is not null?0:checked((uint)Math.Min(definition.TreasureGaugeMaximum,(ulong)gauge+definition.TreasureGaugeIncrements[value.Grade]));
            }
            uint multiplier=definition.IsClient110DanjinJar?1u:(request.Mode==1&&request.SelectedBoxIndex==i?definition.MultiOpenMultiplier:1u);
            results.Add(new(value.Type,value.Grade,value.Reward.Template.TemplateId,checked(value.Reward.Count*multiplier),limited?.Template.TemplateId??0,limited?.Count??0));
        }
        var frozen=results.ToImmutable();var debits=ImmutableArray.Create(new LocalAssetDebit(source.InstanceId,(uint)count,source));
        var (next,contractGrant)=BuildAssets(account,before,request,definition,frozen,debits,now);
        var plan=new LocalAncientHeroLuckyBoxPlan(account.Selected!,next,request,definition,frozen,debits,now,contractGrant,townScene);
        ValidatePlan(account,before,plan,towns);return plan;
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns)
    {
        var source=RequireSource(account,before,plan.Request,plan.Definition,towns,plan.Now,plan.TownScene);
        uint count=checked((uint)plan.Request.OpenCount);
        if(!LocalAssetsRules.SameAccountFacts(account,account with {Selected=plan.Character})
            ||plan.Debits.Length!=1||plan.Debits[0].InstanceId!=source.InstanceId
            ||plan.Debits[0].Count!=count||plan.Debits[0].Expected is not {} debitSource||!LocalItemRules.Same(debitSource,source))
            throw new InvalidDataException("Lucky-box plan changed its character or exact source debit");
        var (expected,expectedContract)=BuildAssets(account,before,plan.Request,plan.Definition,plan.Results,plan.Debits,plan.Now);
        if(expected.Owner!=plan.Assets.Owner||expected.Epoch!=plan.Assets.Epoch||expected.CharacterId!=plan.Assets.CharacterId
            ||expected.Revision!=plan.Assets.Revision||expected.AccountRevision!=plan.Assets.AccountRevision
            ||expected.LastMove!=plan.Assets.LastMove||expected.TreasureGauge!=plan.Assets.TreasureGauge
            ||expected.Premium!=plan.Assets.Premium||!LocalItemRules.SameAssets(expected,plan.Assets)
            ||(expectedContract is null)!=(plan.ContractGrant is null)
            ||(expectedContract is not null&&plan.ContractGrant is not null&&(expectedContract.Premium!=plan.ContractGrant.Premium||expectedContract.Contracts!=plan.ContractGrant.Contracts)))
            throw new InvalidDataException("Lucky-box plan differs from its frozen complete rewards or account gauge");
    }

    private static LocalItemAsset RequireSource(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxOpenCommand request,
        LocalAncientHeroLuckyBoxDefinition definition,ILocalTownRoutes towns,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account,townScene);var character=account.Selected!;
        if(townScene is not {IsClient110Scene:true}
            &&((!definition.AllowTown&&!towns.IsRoom(character.Town,character.Area))||!towns.AllowsPosition(character,LocalTownRules.Point(character))))
            throw new InvalidDataException("Lucky-box opening requires Seria's resource-backed room");
        if(request.Mode>1||request.Mode==0&&request.SelectedBoxIndex!=0||request.Mode==1&&request.SelectedBoxIndex is <0 or >=10
            ||request.SourceTemplateId!=definition.Source.TemplateId||definition.Source.Kind!=LocalItemKind.Stackable
            ||definition.Source.AccountCommonInventory||definition.Source.PetConsumable||definition.Source.FirstBagSlot!=65
            ||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Lucky-box source, mode or selected index is invalid");
        ValidateDefinition(definition);
        if(before.TreasureGauge>definition.TreasureGaugeMaximum)throw new InvalidDataException("Lucky-box account gauge exceeds the PVF maximum");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw SourceRejected(LocalLuckyBoxSourceIssue.Missing,0,"Lucky-box source is absent");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source))
            throw SourceRejected(LocalLuckyBoxSourceIssue.Changed,null,"Lucky-box source template changed");
        if(!LocalItemRules.OrdinaryUsable(source)||!LocalItemRules.Position(source,before)||!LocalItemQuickSlots.OpenInventory(source,before))
            throw SourceRejected(LocalLuckyBoxSourceIssue.Unavailable,source.Count,"Lucky-box source slot or state is unavailable");
        if(source.Attributes.Locked)
            throw SourceRejected(LocalLuckyBoxSourceIssue.Locked,source.Count,"Lucky-box source is locked");
        long seconds=now.ToUnixTimeSeconds();
        if(LocalFixedExpirationPolicy.IsExpired(source,seconds)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(definition.Source) is {} end&&end<=seconds)
            throw SourceRejected(LocalLuckyBoxSourceIssue.Expired,source.Count,"Lucky-box source has expired");
        if(character.Level<source.Template.MinimumLevel
            ||!(character.Job<16?(source.Template.UsableJobs&(1<<character.Job))!=0:character.Job==16&&source.Template.UsableJobs==ushort.MaxValue))
            throw SourceRejected(LocalLuckyBoxSourceIssue.Ineligible,source.Count,"Lucky-box source character is ineligible");
        if(request.Batch is {} batch)
        {
            if(!definition.IsClient110DanjinJar || !DanjinBatch.Supports(request.SourceTemplateId) ||
                request.Mode!=0 || batch.Operation==Guid.Empty || batch.Count is <1 or >DanjinBatch.Maximum)
                throw new InvalidDataException("Invalid Danjin batch");
            if(batch.Owner!=account.OwnerGuid || batch.Epoch!=account.Epoch || batch.Character!=character.Id ||
                batch.Revision!=before.Revision || batch.AccountRevision!=before.AccountRevision ||
                batch.Instance!=source.InstanceId || batch.Available!=source.Count)
                throw SourceRejected(LocalLuckyBoxSourceIssue.Changed,source.Count,"Stale Danjin preview");
        }
        if(source.Count<request.OpenCount)
            throw SourceRejected(LocalLuckyBoxSourceIssue.InsufficientQuantity,source.Count,"Lucky-box source quantity is below requested count");
        return source;
    }

    private static InvalidDataException SourceRejected(LocalLuckyBoxSourceIssue issue,uint? count,string message)
    {
        var error=new InvalidDataException(message);
        error.Data[typeof(LocalLuckyBoxSourceRejection)]=new LocalLuckyBoxSourceRejection(issue,count);
        return error;
    }
    private static void ValidateDefinition(LocalAncientHeroLuckyBoxDefinition definition)
    {
        if(definition.IsClient110DanjinJar)
        {
            if(definition.Types.IsDefaultOrEmpty||definition.Types.Length!=1||definition.Types[0].Value!=1||definition.Types[0].Weight!=ProbabilityScale
                ||!definition.Grades.TryGetValue(1,out var danjinGrades)||danjinGrades.IsDefaultOrEmpty
                ||!danjinGrades.Select(x=>x.Value).Order().SequenceEqual(new byte[]{1,2,3})||danjinGrades.Sum(x=>(long)x.Weight)!=ProbabilityScale
                ||definition.Rewards.Count!=3||definition.LimitedRewards.IsDefaultOrEmpty
                ||definition.LimitedRewards.Sum(x=>(long)x.Weight)!=ProbabilityScale
                ||definition.TreasureGaugeMaximum is 0 or >int.MaxValue||definition.MultiOpenMultiplier is 0 or >int.MaxValue)
                throw new InvalidDataException("Danjin jar probability tables are incomplete");
            foreach(byte grade in new byte[]{1,2,3})
            {
                if(!definition.Rewards.TryGetValue(grade,out var rewards)||rewards.IsDefaultOrEmpty||rewards.Sum(x=>(long)x.Weight)!=ProbabilityScale)
                    throw new InvalidDataException("Danjin jar grade reward pool is invalid");
            }
            var danjinAll=definition.Rewards.Values.SelectMany(x=>x).Concat(definition.LimitedRewards);
            if(danjinAll.Any(x=>x.Count==0||x.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(x.Template)||x.Flag>1))
                throw new InvalidDataException("Danjin jar reward template is invalid");
            return;
        }
        if(definition.Types.IsDefaultOrEmpty||definition.Grades.Count!=4||definition.Rewards.Count!=4
            ||definition.TreasureGaugeMaximum is 0 or >int.MaxValue||definition.MultiOpenMultiplier is 0 or >int.MaxValue
            ||definition.LimitedRewards.IsDefaultOrEmpty||definition.TreasureGaugeIncrements.Count!=4
            ||definition.Types.Sum(x=>(long)x.Weight)!=ProbabilityScale
            ||!definition.Types.Select(x=>x.Value).Order().SequenceEqual(new byte[]{1,2,3,4}))
            throw new InvalidDataException("Lucky-box probability tables or gauge configuration are incomplete");
        foreach(byte type in new byte[]{1,2,3,4})
        {
            if(!definition.Grades.TryGetValue(type,out var grades)||grades.IsDefaultOrEmpty
                ||!grades.Select(x=>x.Value).Order().SequenceEqual(new byte[]{1,2,3,4})||grades.Sum(x=>(long)x.Weight)!=ProbabilityScale
                ||!definition.Rewards.TryGetValue(type,out var rewards)||rewards.IsDefaultOrEmpty||rewards.Sum(x=>(long)x.Weight)!=ProbabilityScale
                ||!definition.TreasureGaugeIncrements.TryGetValue(type,out uint increment)||increment>definition.TreasureGaugeMaximum)
                throw new InvalidDataException("Lucky-box complete grade tables are invalid");
        }
        var all=definition.Rewards.Values.SelectMany(x=>x).Concat(definition.LimitedRewards);
        if(all.Any(x=>x.Count==0||x.Template.TemplateId==definition.Source.TemplateId||x.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.ValidTemplate(x.Template)||x.Flag>1)||definition.LimitedRewards.Sum(x=>(long)x.Weight) is <=0 or >ProbabilityScale)
            throw new InvalidDataException("Lucky-box complete reward acquisition or limited probability is invalid");
    }
    private static (LocalAssetsSnapshot Assets,LocalContractGrantProof? ContractGrant) BuildAssets(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxOpenCommand request,
        LocalAncientHeroLuckyBoxDefinition definition,ImmutableArray<LocalAncientHeroLuckyBoxResult> results,ImmutableArray<LocalAssetDebit> debits,DateTimeOffset now)
    {
        int count=request.OpenCount;
        if(results.IsDefault||results.Length!=count||(count==10&&!definition.IsClient110DanjinJar&&!results.Any(x=>x.ResultGrade>=2)))
            throw new InvalidDataException("Lucky-box result count or ten-open minimum grade is invalid");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();uint gauge=before.TreasureGauge;
        ImmutableHashSet<uint>.Builder? upgradedBeads=null;
        var premium=before.Premium;
        int contracts=0;
        void AddGrant(LocalAssetGrant grant)
        {
            // Danjin contracts are activated in this transaction. Their
            // transient items must not compete with durable prizes for slots.
            var template=grant.Template;
            if(definition.IsClient110DanjinJar&&!template.AccountCommonInventory
                &&LocalItemRules.BagLocation(template)==0
                &&!LocalSharedMaterialRules.TrySlot(template.TemplateId,out _)
                &&LocalContractRegistry.TryGet(template.TemplateId,out var contract))
            {
                var sample=new LocalItemAsset(Guid.Empty,template,1,0,LocalItemRules.BagFirstSlot(template),
                    grant.Attributes,grant.Raw119,grant.Detail.IsDefault?[]:grant.Detail);
                LocalItemRules.Validate(sample,before,pending:true);
                if(!LocalItemRules.OrdinaryNew(sample))
                    throw new InvalidDataException("Danjin contract reward is not an ordinary item");
                premium=LocalContractActivation.Extend(premium,contract,grant.Count,now);
                contracts=checked(contracts+(int)grant.Count);
                return;
            }
            grants.Add(grant);
        }
        for(int i=0;i<count;i++)
        {
            var result=results[i];uint multiplier=definition.IsClient110DanjinJar?1u:(request.Mode==1&&request.SelectedBoxIndex==i?definition.MultiOpenMultiplier:1u);
            if(!definition.Types.Any(x=>x.Value==result.BoxType&&x.Weight>0)||!definition.Grades[result.BoxType].Any(x=>x.Value==result.ResultGrade&&x.Weight>0)
                ||!definition.Rewards.TryGetValue(result.ResultGrade,out var pool))
                throw new InvalidDataException("Lucky-box result is outside the original type/grade distribution");
            var ordinary=pool.FirstOrDefault(x=>x.Weight>0&&x.Template.TemplateId==result.TemplateId&&(ulong)x.Count*multiplier==result.Count)
                ??throw new InvalidDataException("Lucky-box ordinary reward or selected-box multiplier differs from PVF");
            var ordinaryGrant=LocalGiftBoxRules.Grant(ordinary.Template,result.Count,now);
            if(ordinary.EnchantUpgradeCount>0)
            {
                var raw=ordinaryGrant.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):ordinaryGrant.Raw119;
                ordinaryGrant=ordinaryGrant with
                {
                    Attributes=ordinaryGrant.Attributes with {EnchantUpgradeCount=ordinary.EnchantUpgradeCount},
                    Raw119=raw.SetItem(18,ordinary.EnchantUpgradeCount)
                };
                (upgradedBeads??=ImmutableHashSet.CreateBuilder<uint>()).Add(ordinary.Template.TemplateId);
            }
            AddGrant(ordinaryGrant);
            if(definition.IsClient110DanjinJar)
            {
                var goods=definition.LimitedRewards.FirstOrDefault(x=>x.Weight>0&&x.Template.TemplateId==result.LimitedTemplateId&&x.Count==result.LimitedCount)
                    ??throw new InvalidDataException("Danjin jar goods pool reward differs from PVF");
                AddGrant(LocalGiftBoxRules.Grant(goods.Template,result.LimitedCount,now));
            }
            else if(result.LimitedTemplateId==0)
            {
                if(result.LimitedCount!=0||gauge==definition.TreasureGaugeMaximum||definition.LimitedRewards.Sum(x=>(long)x.Weight)==ProbabilityScale)
                    throw new InvalidDataException("Lucky-box full gauge must grant a separate limited reward on the next box");
                gauge=checked((uint)Math.Min(definition.TreasureGaugeMaximum,(ulong)gauge+definition.TreasureGaugeIncrements[result.ResultGrade]));
            }
            else
            {
                var limited=definition.LimitedRewards.FirstOrDefault(x=>x.Weight>0&&x.Template.TemplateId==result.LimitedTemplateId&&x.Count==result.LimitedCount)
                    ??throw new InvalidDataException("Lucky-box limited reward must retain its undoubled PVF quantity");
                grants.Add(LocalGiftBoxRules.Grant(limited.Template,result.LimitedCount,now));gauge=0;
            }
        }
        var planned=LocalAssetMutations.PlanChange(account,before,debits,grants.ToImmutable(),new(),
            expertJobBeads:upgradedBeads?.ToImmutable()) with {TreasureGauge=gauge};
        if(definition.IsClient110DanjinJar)
            return (planned with {Premium=premium},contracts==0?null:new LocalContractGrantProof(premium,contracts));
        return LocalContractActivation.ActivateNewInventoryContracts(before,planned,now);
    }

    public static ImmutableHashSet<uint>? UpgradedBeadProducts(LocalAncientHeroLuckyBoxPlan plan)
    {
        ImmutableHashSet<uint>.Builder? beads=null;
        foreach(var result in plan.Results)
        {
            if(!plan.Definition.Rewards.TryGetValue(result.ResultGrade,out var pool))continue;
            var ordinary=pool.FirstOrDefault(x=>x.Weight>0&&x.Template.TemplateId==result.TemplateId);
            if(ordinary is {EnchantUpgradeCount:>0})
                (beads??=ImmutableHashSet.CreateBuilder<uint>()).Add(ordinary.Template.TemplateId);
        }
        return beads?.ToImmutable();
    }
    private static T Pick<T>(IEnumerable<T> values,Func<T,long> weight,long roll)
    {
        foreach(var value in values){long amount=weight(value);if(roll<amount)return value;roll-=amount;}
        throw new InvalidDataException("Lucky-box random weight is outside its complete pool");
    }
}

public sealed class LocalAncientHeroLuckyBoxExecutor(ILocalAssetsStore store,ILocalAncientHeroLuckyBoxCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,Func<long,long>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAncientHeroLuckyBoxOpenCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAncientHeroLuckyBoxStatus status,string? reason=null,LocalAssetDestinationCapacity? capacity=null,
            LocalLuckyBoxSourceRejection? source=null)
            =>new("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(status,account,assets,Reason:reason)
            {DestinationCapacity=capacity,SourceRejection=source});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAncientHeroLuckyBoxStatus.LeaseLost);
        try
        {
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            var candidate=assets?.BelongsTo(account)==true?assets:null;
            assets=await store.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();
            if(context.Snapshot.Get<LocalAncientHeroLuckyBoxReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                &&old.Character==account.Selected!.Id&&old.Request==request&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                return Reject(LocalAncientHeroLuckyBoxStatus.Replay);
            var plan=LocalAncientHeroLuckyBoxRules.Plan(account,assets,request,catalog,towns,(clock??(()=>DateTimeOffset.UtcNow))(),random,townScene);
            token.ThrowIfCancellationRequested();
            var write=await store.PrepareAncientHeroLuckyBoxAsync(account,assets,plan,towns,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var rows=write.ProposedAssets;
                var success=new CommandEffect("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(LocalAncientHeroLuckyBoxStatus.Opened,next,rows,plan.Results,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision)) { RewardNames=plan.Definition.RewardNames });
                return new("LocalAncientHeroLuckyBox",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAncientHeroLuckyBoxStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAncientHeroLuckyBoxStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAncientHeroLuckyBoxStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex)
        {
            return Reject(LocalAncientHeroLuckyBoxStatus.Rejected,ex.Message,
                ex.Data[typeof(LocalAssetDestinationCapacity)] as LocalAssetDestinationCapacity,
                ex.Data[typeof(LocalLuckyBoxSourceRejection)] as LocalLuckyBoxSourceRejection);
        }
        catch(OverflowException){return Reject(LocalAncientHeroLuckyBoxStatus.Rejected,"Lucky-box quantity overflow");}
    }
}
