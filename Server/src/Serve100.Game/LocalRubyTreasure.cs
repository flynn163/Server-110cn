using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalRubyTreasureCommand(ImmutableArray<int> Slots,ImmutableArray<byte> Body,bool AutoProjectView=false) : SessionCommand;
public sealed record LocalRubyTreasureClaim(string Policy,long Week,string Body,ImmutableArray<int> Slots,ImmutableArray<uint> Items,string Hash)
{
    // Omit the absent field so published v1/v2 proofs retain their exact JSON.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRubyTreasury? View {get;init;}
}
public sealed record LocalRubyTreasury(long Week,ImmutableArray<uint> Boxes,byte Claimed);
public enum LocalRubyTreasureStatus { Projected,Claimed,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalRubyTreasureOutcome(LocalRubyTreasureStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,LocalRubyTreasury? Treasury=null,string? Receipt=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets,Run]:[];
}
public static class LocalRubyTreasure
{
    public const string LegacyPolicy="LocalRubyTreasureSelection/v1";
    public const string PreviousPolicy="LocalRubyTreasureSelection/v2";
    public const string Policy="LocalRubyTreasureSelection/v3";
    public static readonly ImmutableArray<uint> BoxIds=[10312271,10312272,10312273,10312274,10319996];
    // Published v2 history only. New claims require the frozen source view.
    public static string ClaimKey(long week,ImmutableArray<byte> body)=>$"ruby-treasure-v2:{week}:{Convert.ToHexString(SHA256.HashData(body.AsSpan()))}";
    public static string ClaimKey(LocalRubyTreasury view,ImmutableArray<byte> body)=>$"ruby-treasure-v3:{view.Week}:"+
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{View=view,Body=Convert.ToBase64String(body.AsSpan())})));
    public static bool SameView(LocalRubyTreasury? left,LocalRubyTreasury right)=>left is not null
        &&left.Week==right.Week&&left.Claimed==right.Claimed&&!left.Boxes.IsDefault&&!right.Boxes.IsDefault&&left.Boxes.SequenceEqual(right.Boxes);
    public static bool Body(ImmutableArray<byte> body,ImmutableArray<int> slots)
    {
        if(body.IsDefault||body.Length!=20||slots.IsDefault||slots.Length>5||slots.Any(slot=>slot is <0 or >=100)||slots.Distinct().Count()!=slots.Length)return false;
        var active=new List<int>();
        for(int i=0;i<5;i++)
        {
            int value=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan().Slice(i*4));
            if(value is < -1 or >=100)return false;
            if(value>=0)active.Add(value);
        }
        return active.SequenceEqual(slots);
    }
    private static bool LegacyBody(ImmutableArray<byte> body,ImmutableArray<int> slots)
    {
        if(body.IsDefault||body.Length!=24||slots.IsDefault||slots.Length>5||slots.Distinct().Count()!=slots.Length
            ||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan())!=slots.Length)return false;
        for(int i=0;i<5;i++)
            if(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan().Slice(4+4*i))!=(i<slots.Length?slots[i]:-1))return false;
        return true;
    }
    public static ImmutableArray<int> VisibleSlots(IEnumerable<uint> boxes)=>[..boxes.Select((id,index)=>(id,index)).Where(row=>row.id!=uint.MaxValue).Select(row=>row.index)];
    public static LocalRubyTreasury Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var progress=LocalRubyCurse.Progress(assets,now);var slots=new List<uint>();int claimed=0;
        var compounds=assets.Receipts.Values.Where(row=>row.Key.StartsWith($"ruby-compound:{progress.Week}:",StringComparison.Ordinal));
        var awards=LocalRubyCurse.Clears(assets).Where(row=>row.Week==progress.Week&&row.Advance is not null)
            .Select(row=>(Revision:assets.Receipts[LocalRubyRoutes.Hidden(row.Dungeon)?$"ruby-hidden-clear:{row.Week}:{row.Floor}":LocalRubyCurse.ClearKey(row.Week,row.Floor)].Revision,
                Boxes:row.Advance!.Boxes,Claim:(LocalRewardReceipt?)null));
        var claims=assets.Receipts.Values.Where(row=>row.Key.StartsWith($"ruby-treasure:{progress.Week}:",StringComparison.Ordinal)
                ||row.Key.StartsWith($"ruby-treasure-v2:{progress.Week}:",StringComparison.Ordinal)||row.Key.StartsWith($"ruby-treasure-v3:{progress.Week}:",StringComparison.Ordinal))
            .Select(row=>(Revision:row.Revision,Boxes:ImmutableArray<uint>.Empty,Claim:(LocalRewardReceipt?)row));
        var compositions=compounds.Select(row=>(Revision:row.Revision,Boxes:ImmutableArray<uint>.Empty,Claim:(LocalRewardReceipt?)row));
        var composed=new HashSet<string>(StringComparer.Ordinal);
        foreach(var operation in awards.Concat(claims).Concat(compositions).OrderBy(row=>row.Revision))
        {
            if(operation.Claim is not {} receipt)
            {
                if(operation.Boxes.Any(id=>!BoxIds.Contains(id))||slots.Count+operation.Boxes.Length>100)
                    throw new InvalidDataException("Ruby treasure source exceeds its native list");
                slots.AddRange(operation.Boxes);continue;
            }
            if(receipt.Key.StartsWith("ruby-compound:",StringComparison.Ordinal))
            {
                LocalRubyCompound.Replay(assets,progress.Week,receipt,slots,composed);continue;
            }
            var proof=JsonSerializer.Deserialize<LocalRubyTreasureClaim>(receipt.Input)??throw new InvalidDataException("Ruby claim proof is absent");
            byte[] body=Convert.FromBase64String(proof.Body);
            bool legacy=proof.Policy==LegacyPolicy,current=proof.Policy==Policy;
            var visible=VisibleSlots(slots);
            var selected=legacy?proof.Slots:proof.Slots.Select(slot=>slot>=0&&slot<visible.Length?visible[slot]:-1).ToImmutableArray();
            string expectedKey=legacy?$"ruby-treasure:{proof.Week}:{Convert.ToHexString(SHA256.HashData(body))}":current
                ?proof.View is {} view?ClaimKey(view,[..body]):"":ClaimKey(proof.Week,[..body]);
            bool validView=current?SameView(proof.View,new(progress.Week,[..slots],checked((byte)claimed))):proof.View is null;
            if(!legacy&&!current&&proof.Policy!=PreviousPolicy||!validView||proof.Week!=progress.Week||receipt.Key!=expectedKey||receipt.Input!=JsonSerializer.Serialize(proof)
                ||receipt.Result!="claimed"||receipt.Revision<=0||receipt.Revision>assets.Revision||proof.Slots.IsDefaultOrEmpty||proof.Slots.Length>5
                ||proof.Slots.Distinct().Count()!=proof.Slots.Length||proof.Items.Length!=proof.Slots.Length||claimed+proof.Slots.Length>5
                ||proof.Hash is not {Length:64}||!proof.Hash.All(Uri.IsHexDigit)||!(legacy?LegacyBody([..body],proof.Slots):Body([..body],proof.Slots))||selected.Any(slot=>slot<0||slot>=slots.Count||slots[slot]==uint.MaxValue)
                ||!selected.Select(slot=>slots[slot]).SequenceEqual(proof.Items))throw new InvalidDataException("Ruby claim differs from its earned boxes");
            var expected=proof.Items.GroupBy(id=>id).ToDictionary(group=>group.Key,group=>(uint)group.Count());
            if(receipt.Grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Location!=0)||receipt.Grants.GroupBy(grant=>grant.TemplateId)
                .Any(group=>!expected.TryGetValue(group.Key,out uint count)||group.Sum(grant=>(long)grant.Granted)!=count)
                ||expected.Keys.Any(id=>!receipt.Grants.Any(grant=>grant.TemplateId==id)))throw new InvalidDataException("Ruby claim lacks complete committed grants");
            foreach(int slot in selected)slots[slot]=uint.MaxValue;
            claimed+=proof.Slots.Length;
        }
        return new(progress.Week,[..slots],(byte)claimed);
    }
}
public sealed class LocalRubyTreasureExecutor(ILocalAssetsStore store,ILocalDungeonCatalog catalog,ILocalItemTemplates templates,
    ILocalTownRoutes towns,ICommandExecutor next) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalRubyCompoundCommand)
            return await new LocalRubyCompoundExecutor(store,next).ExecuteAsync(command,context,token);
        if(command is not LocalRubyTreasureCommand claim)return await next.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Fail(LocalRubyTreasureStatus status,string reason)=>new("LocalRubyTreasure",new LocalRubyTreasureOutcome(status,account,null,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Fail(LocalRubyTreasureStatus.LeaseLost,"Ruby owner is retired");
        if(!LocalRubyCurse.Allowed(account.Selected!)||catalog.RubyResources is not {} resources||towns.DungeonGate(account.Selected!.Town,account.Selected.Area)!=LocalRubyCurse.Gate
            ||run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||run.Phase==LocalDungeonPhase.Selecting&&(!run.Current(account)||run.Gate!=LocalRubyCurse.Gate))
            return Fail(LocalRubyTreasureStatus.Rejected,"Ruby treasure requires its ready town entrance");
        if(!LocalRubyTreasure.Body(claim.Body,claim.Slots))
            return Fail(LocalRubyTreasureStatus.Rejected,"Ruby selection shape is invalid");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);var treasury=LocalRubyTreasure.Read(before,DateTimeOffset.UtcNow);
            if(claim.Slots.IsEmpty)return new("LocalRubyTreasure",new LocalRubyTreasureOutcome(LocalRubyTreasureStatus.Projected,account,before,
                run with {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,RubyViewWeek=treasury.Week,RubyTreasureView=treasury},treasury,Apply:true));
            LocalRubyTreasury frozen;
            if(claim.AutoProjectView)
            {
                frozen=treasury;
            }
            else
            {
                if(run.Owner!=account.OwnerGuid||run.Epoch!=account.Epoch||run.CharacterId!=account.Selected!.Id
                    ||run.RubyViewWeek!=treasury.Week||run.RubyTreasureView is not {} existing||existing.Week!=treasury.Week)
                    return Fail(LocalRubyTreasureStatus.Rejected,"Ruby treasure view expired; reopen its entrance");
                frozen=existing;
            }
            string key=LocalRubyTreasure.ClaimKey(frozen,claim.Body),body=Convert.ToBase64String(claim.Body.AsSpan());
            if(before.Receipts.TryGetValue(key,out var previous))
            {
                var saved=JsonSerializer.Deserialize<LocalRubyTreasureClaim>(previous.Input);
                if(saved?.Policy!=LocalRubyTreasure.Policy||saved.Body!=body||!saved.Slots.SequenceEqual(claim.Slots)||!LocalRubyTreasure.SameView(saved.View,frozen))
                    return Fail(LocalRubyTreasureStatus.Rejected,"Ruby selection replay changed");
                return new("LocalRubyTreasure",new LocalRubyTreasureOutcome(LocalRubyTreasureStatus.Replay,account,before,run,treasury,key));
            }
            // Keep the shown source mapping through a claim and its retransmits.
            // Only an explicit query/selector opening establishes a fresh view;
            // the compacted result list is not a new business operation by itself.
            if(!LocalRubyTreasure.SameView(frozen,treasury))return Fail(LocalRubyTreasureStatus.Rejected,"Ruby treasure sources changed; query the current list again");
            var visible=LocalRubyTreasure.VisibleSlots(treasury.Boxes);
            if(treasury.Claimed+claim.Slots.Length>5||claim.Slots.Any(slot=>slot<0||slot>=visible.Length))
                return Fail(LocalRubyTreasureStatus.Rejected,"Ruby selection exceeds earned boxes or weekly five-box allowance");
            var products=claim.Slots.Select(slot=>treasury.Boxes[visible[slot]]).ToImmutableArray();
            var grants=products.GroupBy(id=>id).Select(group=>
            {
                var template=templates.Get(group.Key)??throw new InvalidDataException("Ruby box template is not prepared");
                if(template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Ruby box is not an intact ordinary stack");
                return new LocalAssetGrant(template,(uint)group.Count(),new(0,0));
            }).ToImmutableArray();
            var proof=new LocalRubyTreasureClaim(LocalRubyTreasure.Policy,treasury.Week,body,claim.Slots,products,resources.Hash){View=frozen};
            var planned=LocalAssetMutations.PlanChange(account,before,[],grants,new(),new(key,JsonSerializer.Serialize(proof),"claimed"));
            var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,planned);
                // Proposed includes actual allocated UIDs, but its receipt revision is
                // installed only after COMMIT by the common prepared-write contract.
                var accepted=new LocalRubyTreasureOutcome(LocalRubyTreasureStatus.Claimed,write.ProposedAccount,write.ProposedAssets,run,
                    Receipt:key,Apply:true);
                return new("LocalRubyTreasure",Prepared:new LocalDungeonPreparedEffect(write,new("LocalRubyTreasure",accepted),
                    Fail(LocalRubyTreasureStatus.PersistenceFailure,"Ruby claim COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalRubyTreasureStatus.LeaseLost,"Ruby durable owner changed");}
        catch(LocalEntryPersistenceException error){return Fail(LocalRubyTreasureStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Fail(LocalRubyTreasureStatus.Rejected,error.Message);}
    }
}
