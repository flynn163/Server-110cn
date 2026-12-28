using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
namespace Serve100.Game;
public sealed record LocalEmblemCompoundInput(ushort Slot,uint Template);
public sealed record LocalEmblemCompoundReward(uint Template,uint Count);
public sealed record LocalEmblemCompoundSource(LocalItemTemplate Template,int Grade);
public sealed record LocalEmblemCompoundNode(LocalItemTemplate? Leaf,ImmutableArray<LocalGiftBoxRandomPool> Pools);
public sealed record LocalEmblemCompoundDefinition(uint Root,ImmutableDictionary<uint,LocalEmblemCompoundNode> Nodes);
public interface ILocalEmblemCompoundCatalog
{
    LocalEmblemCompoundSource? Source(uint id);
    LocalEmblemCompoundDefinition? Recipe(int grade,int count);
}
public sealed record LocalEmblemCompoundCommand(ushort Sequence,ImmutableArray<LocalEmblemCompoundInput> Rows,int GuildEmblemBonusBasisPoints=0):SessionCommand;
public sealed record LocalEmblemCompoundPlan(LocalEmblemCompoundCommand Request,long Time,int Seed,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalEmblemCompoundCatalog Catalog,ImmutableArray<LocalEmblemCompoundReward> Rewards,
    LocalChannelTownScene? TownScene=null);
public sealed record LocalEmblemCompoundReplay(Guid Owner,long Epoch,int Character,LocalEmblemCompoundCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalEmblemCompoundOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalEmblemCompoundReplay? Replay=null,ImmutableArray<LocalEmblemCompoundReward> Rewards=default):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalEmblemCompoundRules
{
    public static bool SameRequest(LocalEmblemCompoundCommand a,LocalEmblemCompoundCommand b)=>a.Sequence==b.Sequence&&a.GuildEmblemBonusBasisPoints==b.GuildEmblemBonusBasisPoints&&a.Rows.SequenceEqual(b.Rows);
    public static LocalEmblemCompoundPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemCompoundCommand request,
        ILocalEmblemCompoundCatalog catalog,long time,int seed,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);var c=LocalEmblemRules.RequireTownCharacter(account,before,time,"Emblem compound",townScene);
        if(request.Rows.IsDefault||request.Rows.Length is <2 or >5)throw new InvalidDataException("Emblem compound requires two to five inputs");
        var inventory=LocalItemRules.All(before).ToArray();int? grade=null;var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        long? earliestInput=null;
        foreach(var group in request.Rows.GroupBy(r=>r.Slot))
        {
            var source=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==group.Key)??throw new InvalidDataException("Emblem source is no longer in its bag slot");
            LocalEmblemRules.RequireEmblemSource(source,time);
            if(source.Attributes.ExpiresAt is {} sourceEnd && (sourceEnd>int.MaxValue || BinaryPrimitives.ReadInt32LittleEndian(source.Raw119.AsSpan(56,4))!=sourceEnd))
                throw new InvalidDataException("Emblem source deadline does not match its native inventory core");
            var definition=catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Emblem compound resource is not prepared");
            // Existing ordinary and gift acquisitions differ in their creation-policy
            // marker. Compare all resource fields, retaining the saved instance marker.
            if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Template with {PvfGiftItem=source.Template.PvfGiftItem})
                ||group.Any(r=>r.Template!=source.Template.TemplateId)||source.Count<group.Count())
                throw new InvalidDataException("Emblem template, quantity or resource changed");
            // Local policy: mixed inputs use the lowest grade's existing CN recipe.
            // The recipe still owns its count limit and complete recursive reward weights.
            grade=grade is null?definition.Grade:Math.Min(grade.Value,definition.Grade);
            if(source.Attributes.ExpiresAt is {} end && (earliestInput is null || end<earliestInput))earliestInput=end;
            debits.Add(new(source.InstanceId,(uint)group.Count(),source));
        }
        var recipe=catalog.Recipe(grade!.Value,request.Rows.Length)??throw new InvalidDataException("This emblem grade/count has no supported PVF recipe");
        var random=new Random(seed);var rewards=new Dictionary<uint,uint>();int steps=0;
        void Draw(uint id,int depth)
        {
            if(depth>8||++steps>4096||!recipe.Nodes.TryGetValue(id,out var node))throw new InvalidDataException("Invalid emblem reward graph");
            if(node.Leaf is not null){rewards[id]=checked(rewards.GetValueOrDefault(id)+1);return;}
            var pools=node.Pools.Where(p=>p.PermitsJob(c.Job)&&c.Level>=p.MinimumLevel&&c.Level<=p.MaximumLevel
                &&(p.GrowType is null||p.GrowType==(c.Gameplay.Progression.GrowType&15))).ToArray();
            if(pools.Length==0)throw new InvalidDataException("Emblem reward pool does not match this character");
            int bonusBps=Math.Clamp(request.GuildEmblemBonusBasisPoints,0,1000);
            foreach(var pool in pools)
            {
                ulong[]? boostedWeights=bonusBps>0&&pool.Entries.Length>1?ComputeEmblemBoostedWeights(pool.Entries,catalog,grade!.Value,bonusBps):null;
                long totalWeight=boostedWeights is not null
                    ?checked((long)boostedWeights.Sum(w=>(decimal)w))
                    :checked((long)pool.Entries.Sum(e=>(decimal)e.Weight));
                for(int i=0;i<pool.DrawCount;i++)
                {
                    long roll=random.NextInt64(totalWeight);
                    LocalGiftBoxReward chosen;
                    if(boostedWeights is not null)
                    {
                        int chosenIdx=pool.Entries.Length-1;
                        for(int j=0;j<boostedWeights.Length;j++)
                        {
                            if((ulong)roll<boostedWeights[j]){chosenIdx=j;break;}
                            roll-=checked((long)boostedWeights[j]);
                        }
                        chosen=pool.Entries[chosenIdx].Reward;
                    }
                    else
                    {
                        chosen=pool.Entries.First(e=>{if((ulong)roll<e.Weight)return true;roll-=checked((long)e.Weight);return false;}).Reward;
                    }
                    for(uint n=0;n<chosen.Count;n++)Draw(chosen.TemplateId,depth+1);
                }
            }
        }
        static ulong[]? ComputeEmblemBoostedWeights(ImmutableArray<LocalGiftBoxRandomEntry> entries,ILocalEmblemCompoundCatalog catalog,int inputGrade,int bonusBps)
        {
            var isRare=new bool[entries.Length];
            int rareCount=0;
            for(int i=0;i<entries.Length;i++)
            {
                if(catalog.Source(entries[i].Reward.TemplateId) is {Grade:int g}&&g>inputGrade)
                {
                    isRare[i]=true;
                    rareCount++;
                }
            }
            if(rareCount==0)
            {
                ulong maxW=0;
                for(int i=0;i<entries.Length;i++)if(entries[i].Weight>maxW)maxW=entries[i].Weight;
                for(int i=0;i<entries.Length;i++)
                {
                    if(entries[i].Weight<maxW)
                    {
                        isRare[i]=true;
                        rareCount++;
                    }
                }
            }
            if(rareCount==0||rareCount==entries.Length)return null;
            var weights=new ulong[entries.Length];
            ulong rareSum=0,commonSum=0;
            int commonCount=entries.Length-rareCount;
            for(int i=0;i<entries.Length;i++)
            {
                weights[i]=entries[i].Weight;
                if(isRare[i])rareSum+=weights[i];
                else commonSum+=weights[i];
            }
            if(rareSum==0||commonSum<=(ulong)commonCount)return null;
            ulong total=rareSum+commonSum;
            ulong maxDeduct=commonSum-(ulong)commonCount;
            ulong desiredShift=(ulong)Math.Max(1m,Math.Round((decimal)total*bonusBps/10000m));
            ulong shift=Math.Min(maxDeduct,desiredShift);
            if(shift==0)return null;
            ulong remainingAdd=shift;
            int lastRare=-1;
            for(int i=0;i<entries.Length;i++)
            {
                if(!isRare[i])continue;
                lastRare=i;
                ulong share=(ulong)((decimal)shift*weights[i]/rareSum);
                weights[i]+=share;
                remainingAdd-=share;
            }
            if(remainingAdd>0&&lastRare>=0)weights[lastRare]+=remainingAdd;
            ulong remainingSub=shift;
            for(int i=0;i<entries.Length&&remainingSub>0;i++)
            {
                if(isRare[i]||weights[i]<=1)continue;
                ulong share=(ulong)((decimal)shift*weights[i]/commonSum);
                ulong deduct=Math.Min(remainingSub,Math.Min(weights[i]-1,Math.Max(1UL,share)));
                weights[i]-=deduct;
                remainingSub-=deduct;
            }
            for(int i=0;i<entries.Length&&remainingSub>0;i++)
            {
                if(isRare[i]||weights[i]<=1)continue;
                ulong deduct=Math.Min(remainingSub,weights[i]-1);
                weights[i]-=deduct;
                remainingSub-=deduct;
            }
            return weights;
        }
        Draw(recipe.Root,0);if(rewards.Count is <1 or >32)throw new InvalidDataException("Invalid emblem reward count");
        var acquired=DateTimeOffset.FromUnixTimeSeconds(time);
        LocalAssetGrant GrantReward(uint id,uint count)
        {
            var grant=LocalGiftBoxRules.Grant(recipe.Nodes[id].Leaf!,count,acquired);
            if(earliestInput is not {} inputEnd || !LocalEmblemRules.IsEmblem(grant.Template))return grant;
            if(grant.Attributes.ExpiresAt is {} ownEnd && ownEnd<=inputEnd)return grant;
            var raw=grant.Raw119.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)inputEnd));
            return grant with {Attributes=grant.Attributes with {ExpiresAt=inputEnd,CompoundEmblemDeadline=true},Raw119=raw.ToImmutableArray()};
        }
        var grants=rewards.OrderBy(x=>x.Key).Select(x=>GrantReward(x.Key,x.Value)).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants,new());
        return new(request,time,seed,c,next,catalog,rewards.OrderBy(x=>x.Key).Select(x=>new LocalEmblemCompoundReward(x.Key,x.Value)).ToImmutableArray(),townScene);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Seed,plan.TownScene);
        if(!expected.Rewards.SequenceEqual(plan.Rewards)||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Emblem compound changes its frozen inputs or rewards");
    }
}

public sealed class LocalEmblemCompoundExecutor(ILocalAssetsStore store,ILocalEmblemCompoundCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEmblemCompoundCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus s,string? reason=null)=>new("LocalEmblemCompound",new LocalEmblemCompoundOutcome(s,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))return Reject(LocalAvatarCompoundStatus.Rejected,"Compound requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalEmblemCompoundReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==account.Selected!.Id&&LocalEmblemCompoundRules.SameRequest(replay.Request,request)&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAvatarCompoundStatus.Replay);
            var plan=LocalEmblemCompoundRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),RandomNumberGenerator.GetInt32(int.MaxValue),townScene);
            var write=await store.PrepareEmblemCompoundAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var success=new CommandEffect("LocalEmblemCompound",new LocalEmblemCompoundOutcome(LocalAvatarCompoundStatus.Used,next,proposed,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,proposed.Revision,proposed.AccountRevision),Rewards:plan.Rewards));
                return new("LocalEmblemCompound",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Emblem compound exceeds native bounds");}
    }
}
