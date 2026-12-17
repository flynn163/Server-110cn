using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalMidsummer2021State(uint ClaimedMask=0,byte Chance=0,bool CompleteClaimed=false,byte ResetCount=0)
{
    public static LocalMidsummer2021State Empty {get;}=new();
}
public sealed partial record LocalAccountSnapshot
{public LocalMidsummer2021State Summer2021 {get;init;}=LocalMidsummer2021State.Empty;}
public sealed partial record LocalAssetsSnapshot
{public LocalMidsummer2021State Summer2021 {get;init;}=LocalMidsummer2021State.Empty;}

public sealed record LocalMidsummer2021Command(ushort Seq,int Action):LocalCommerceCommand(Seq)
{
    // Only set by a future negotiated 2023 client route. The legacy packet never supplies it.
    public Guid? StageOperationId {get;init;}
}
public sealed record LocalStage2023Operation(int Action,int ResultIndex);
public sealed record LocalMidsummer2021Reward(byte Index,byte Type,LocalItemTemplate Template,uint Count);
public sealed record LocalMidsummer2021CompleteReward(LocalItemTemplate Template,uint Count);
public sealed record LocalMidsummer2021Definition(string ResourceHash,LocalItemTemplate Ticket,uint TicketCount,
    uint OrdinaryWeight,uint SpecialWeight,byte GainChanceType,byte ChanceRewardType,byte ChanceLimit,
    ImmutableArray<LocalMidsummer2021Reward> Rewards,LocalItemTemplate CompleteReward,uint CompleteCount)
{
    public bool IsClient110Event2024 {get;init;}
    public bool IsClient110Stage2023 {get;init;}
    public ImmutableDictionary<byte,uint> CategoryWeights {get;init;}=ImmutableDictionary<byte,uint>.Empty;
    public ImmutableDictionary<byte,byte> ChancePointGains {get;init;}=ImmutableDictionary<byte,byte>.Empty;
    public ImmutableArray<LocalMidsummer2021CompleteReward> CompleteRewards {get;init;}=[];
    public byte ResetLimit {get;init;}
}
public interface ILocalMidsummer2021Catalog
{LocalMidsummer2021Definition Get();}
public sealed record LocalMidsummer2021Plan(LocalMidsummer2021Command Request,long UsedAtMilliseconds,
    uint TypeRoll,uint SlotRoll,int ResultIndex,LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalMidsummer2021Catalog Catalog)
{
    public bool MailDelivered {get;init;}
}
public interface ILocalMidsummer2021Store
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareMidsummer2021Async(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalMidsummer2021Plan plan,CancellationToken token);
}

public static class LocalMidsummer2021Rules
{
    public const uint FullMask=0x1FFFE,Event2024FullMask=0x1FFFFE,TicketId=490709161,CompleteRewardId=490709232;
    public const string Event2024ReceiptPrefix="client110:purchasepackage2024:";

    public const string Stage2023ReceiptPrefix="client110:summerstage2023:";
    public const uint Stage2023Ticket=490713355,Stage2023Complete=490713459;
    public static string Stage2023RequestProof(LocalAccountSnapshot account,LocalMidsummer2021Command request)
        =>request.StageOperationId is {} operation
            ?FormattableString.Invariant($"operation={operation:N};action={request.Action}")
            :FormattableString.Invariant($"owner={account.OwnerGuid:N};epoch={account.Epoch};seq={request.Seq};action={request.Action}");

    private static bool ValidStageResult(int action,int resultIndex)
        => action==0?resultIndex is >=1 and <=16:action==1&&resultIndex==-1;

    private static bool ParseStageOperation(string proof, out Guid operation, out int action)
    {
        operation=Guid.Empty;action=-1;
        return proof.Length==51 && proof.StartsWith("operation=",StringComparison.Ordinal)
            &&proof.AsSpan(42,8).SequenceEqual(";action=")
            &&Guid.TryParseExact(proof.AsSpan(10,32),"N",out operation)
            &&operation!=Guid.Empty&&(proof[50] is '0' or '1')&&(action=proof[50]-'0')>=0;
    }

    public static bool TryReadStage2023Replay(LocalAssetsSnapshot assets,LocalAccountSnapshot account,
        LocalMidsummer2021Command request,out int resultIndex)
    {
        resultIndex=-1;
        if(request.StageOperationId is {} operation)
        {
            if(operation==Guid.Empty)throw new InvalidDataException("Summer stage operation ID is empty");
            if(account.Adventure.SummerStage2023Operations?.TryGetValue(operation,out var previous)!=true)return false;
            if(previous is null||previous.Action!=request.Action||!ValidStageResult(previous.Action,previous.ResultIndex))
                throw new InvalidDataException("Summer stage operation ID conflicts with a committed operation");
            resultIndex=previous.ResultIndex;
            return true;
        }
        string proof=Stage2023RequestProof(account,request);
        foreach(var kv in assets.Receipts)
        {
            if(!kv.Key.StartsWith(Stage2023ReceiptPrefix,StringComparison.Ordinal)||kv.Value.Input!=proof)continue;
            var tail=kv.Value.Result.AsSpan(kv.Value.Result.LastIndexOf(',')+1);
            return int.TryParse(tail,System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,out resultIndex)
                &&(request.Action==0 ? resultIndex is >=1 and <=16 : resultIndex == -1);
        }
        return false;
    }

    public static LocalMidsummer2021State ReadClient110State(LocalAssetsSnapshot? assets,LocalAccountSnapshot? account=null,bool stage2023=false)
    {
        if(stage2023)return account?.Adventure.SummerStage2023??LocalMidsummer2021State.Empty;
        string prefix=Event2024ReceiptPrefix;
        if(assets is not null&&!assets.Receipts.IsEmpty)
        {
            LocalRewardReceipt? latest=null;
            long latestSeq=-1;
            foreach(var kv in assets.Receipts)
            {
                if(!kv.Key.StartsWith(prefix,StringComparison.Ordinal))continue;
                long seq=kv.Value.Revision;
                if(long.TryParse(kv.Key.AsSpan(prefix.Length),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long parsedSeq)&&parsedSeq>seq)
                    seq=parsedSeq;
                if(latest is null||seq>latestSeq||(seq==latestSeq&&kv.Value.Revision>latest.Revision))
                {
                    latest=kv.Value;
                    latestSeq=seq;
                }
            }
            if(latest is not null&&TryParseClient110State(latest.Result,false,out var parsed))
                return parsed;
        }
        return assets?.Summer2021??account?.Summer2021??LocalMidsummer2021State.Empty;
    }

    public static bool HasNewStage2023Receipt(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
        =>next.Receipts.Count!=before.Receipts.Count && next.Receipts.Keys.Any(k=>k.StartsWith(Stage2023ReceiptPrefix,StringComparison.Ordinal)
            &&!before.Receipts.ContainsKey(k));

    public static LocalAdventureState ApplyStage2023(LocalAdventureState adventure,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(!HasNewStage2023Receipt(before,next))return adventure;
        var receipt=LocalReceiptChanges.NewReceipts(before,next).Single(r=>r.Key.StartsWith(Stage2023ReceiptPrefix,StringComparison.Ordinal));
        if(!TryParseClient110State(receipt.Result,true,out var stage))
            throw new InvalidDataException("Invalid 2023 summer stage receipt projection");
        ValidateState(stage);
        if(!receipt.Input.StartsWith("operation=",StringComparison.Ordinal))
            return adventure with {SummerStage2023=stage};
        if(!ParseStageOperation(receipt.Input,out Guid operation,out int action)
            ||!int.TryParse(receipt.Result.AsSpan(receipt.Result.LastIndexOf(',')+1),
                System.Globalization.NumberStyles.AllowLeadingSign,System.Globalization.CultureInfo.InvariantCulture,out int index)
            ||!ValidStageResult(action,index))
            throw new InvalidDataException("Invalid 2023 summer stage durable receipt");
        var operations=adventure.SummerStage2023Operations??ImmutableDictionary<Guid,LocalStage2023Operation>.Empty;
        if(operations.Count>=17||operations.ContainsKey(operation))
            throw new InvalidDataException("2023 summer stage duplicate operation or receipt limit exceeded");
        return adventure with {SummerStage2023=stage,SummerStage2023Operations=operations.Add(operation,new(action,index))};
    }

    private static bool TryParseClient110State(string text,bool stage2023,out LocalMidsummer2021State state)
    {
        state=LocalMidsummer2021State.Empty;
        string[] parts=text.Split(',');
        if(parts.Length!=(stage2023?5:4)
            ||!uint.TryParse(parts[0],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out uint mask)
            ||!byte.TryParse(parts[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte chance)
            ||!byte.TryParse(parts[2],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte claimed)
            ||!byte.TryParse(parts[3],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out byte reset))
            return false;
        if(stage2023
            ? (mask&~FullMask)!=0||chance>4||claimed>1||claimed==1&&mask!=FullMask||reset!=0
            : (mask&~Event2024FullMask)!=0||chance>100||claimed>1||reset>10)return false;
        state=new(mask,chance,claimed==1,reset);
        return true;
    }

    private static string FormatState2024(LocalMidsummer2021State state)
        =>$"{state.ClaimedMask},{state.Chance},{(state.CompleteClaimed?1:0)},{state.ResetCount}";

    public static void ValidateState(LocalMidsummer2021State state)
    {
        if(state is null||(state.ClaimedMask&~FullMask)!=0||state.Chance>4||state.CompleteClaimed&&state.ClaimedMask!=FullMask||state.ResetCount!=0)
            throw new InvalidDataException("Midsummer account collection state is invalid");
    }

    public static void ValidateState2024(LocalMidsummer2021State state,LocalMidsummer2021Definition definition)
    {
        uint fullMask=FullMaskFor(definition.Rewards.Length);
        if(state is null||(state.ClaimedMask&~fullMask)!=0||state.Chance>definition.ChanceLimit
            ||(state.CompleteClaimed&&state.ClaimedMask!=fullMask)||state.ResetCount>definition.ResetLimit)
            throw new InvalidDataException("Client110 festival lottery state is invalid");
    }

    public static uint FullMaskFor(int slotCount)
    {
        uint mask=0;
        for(int i=1;i<=slotCount;i++)mask|=1u<<i;
        return mask;
    }

    public static void ValidateDefinition(LocalMidsummer2021Definition definition)
    {
        if(definition is null||definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Midsummer requires a valid resource hash");
        if(definition.IsClient110Stage2023 &&
            (definition.IsClient110Event2024||definition.Ticket.TemplateId!=Stage2023Ticket||definition.TicketCount!=1
                ||definition.Rewards.Length!=16||definition.ChanceLimit!=4||definition.ChanceRewardType!=1
                ||definition.CategoryWeights.Count!=2||definition.CategoryWeights.GetValueOrDefault((byte)0)!=9000u
                ||definition.CategoryWeights.GetValueOrDefault((byte)1)!=1000u||definition.ChancePointGains.Count!=1
                ||definition.ChancePointGains.GetValueOrDefault((byte)0)!=(byte)1
                ||definition.Rewards.Any(r=>r.Type>1)||!definition.Rewards.Any(r=>r.Type==0)||!definition.Rewards.Any(r=>r.Type==1)
                ||definition.CompleteRewards.Length!=1||definition.CompleteReward.TemplateId!=Stage2023Complete
                ||definition.CompleteCount!=1||definition.ResetLimit!=0))
            throw new InvalidDataException("2023 summer stage resource differs from the matched PVF");
        if(definition.IsClient110Event2024||definition.IsClient110Stage2023)
        {
            if(definition.Ticket.TemplateId==0||!definition.Ticket.AccountCommonInventory||definition.TicketCount==0
                ||definition.CategoryWeights.IsEmpty||definition.CategoryWeights.Values.Any(w=>w==0)
                ||definition.ChanceLimit==0||definition.Rewards.IsDefaultOrEmpty||definition.Rewards.Length>30
                ||!definition.Rewards.Select(row=>(int)row.Index).Order().SequenceEqual(Enumerable.Range(1,definition.Rewards.Length))
                ||definition.Rewards.Any(row=>row.Count==0||row.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(row.Template))
                ||definition.CompleteRewards.IsDefaultOrEmpty
                ||definition.CompleteRewards.Any(r=>r.Count==0||r.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(r.Template)))
                throw new InvalidDataException("Client110 2024 festival lottery resource definition is incomplete");
            return;
        }
        if(definition.Ticket.TemplateId!=TicketId||!definition.Ticket.AccountCommonInventory||definition.TicketCount!=1
            ||definition.OrdinaryWeight!=9000||definition.SpecialWeight!=1000||definition.GainChanceType!=0
            ||definition.ChanceRewardType!=1||definition.ChanceLimit!=4||definition.Rewards.IsDefault||definition.Rewards.Length!=16
            ||!definition.Rewards.Select(row=>(int)row.Index).Order().SequenceEqual(Enumerable.Range(1,16))
            ||definition.Rewards.Any(row=>row.Type>1||row.Count==0||row.Template.Kind!=LocalItemKind.Stackable
                ||!LocalItemRules.ValidTemplate(row.Template))
            ||!definition.Rewards.Any(row=>row.Type==0)||!definition.Rewards.Any(row=>row.Type==1)
            ||definition.CompleteReward.TemplateId!=CompleteRewardId||definition.CompleteReward.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.ValidTemplate(definition.CompleteReward)||definition.CompleteCount!=1)
            throw new InvalidDataException("Midsummer requires its complete matched sixteen-slot resource definition");
    }

    public static LocalMidsummer2021Plan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMidsummer2021Command request,ILocalMidsummer2021Catalog catalog,long usedAtMilliseconds,Func<uint,uint>? random=null)
    {
        LocalAssetsRules.Validate(before,account);ValidateState(before.Summer2021);
        if(before.Summer2021!=account.Summer2021)throw new InvalidDataException("Midsummer shared account snapshot differs");
        LocalEquipmentCraftRules.RequireTown(account);
        var definition=catalog.Get();ValidateDefinition(definition);
        if(request.StageOperationId is {} operation)
        {
            if(!definition.IsClient110Stage2023||operation==Guid.Empty)
                throw new InvalidDataException("Operation ID is only valid for the 2023 summer stage");
            if(TryReadStage2023Replay(before,account,request,out _))
                throw new InvalidDataException("Summer stage operation has a committed result; replay it instead");
        }
        if(definition.IsClient110Event2024||definition.IsClient110Stage2023)
            return PlanClient110Event(account,before,request,definition,catalog,usedAtMilliseconds,random);

        if(request.Action is not (0 or 1)||usedAtMilliseconds<=0)
            throw new InvalidDataException("Midsummer action is unavailable");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(usedAtMilliseconds);
        var state=before.Summer2021;uint typeRoll=0,slotRoll=0;int resultIndex=-1;
        ImmutableArray<LocalAssetDebit> debits=[];LocalItemTemplate rewardTemplate;uint rewardCount;
        if(request.Action==1)
        {
            if(state.ClaimedMask!=FullMask||state.CompleteClaimed)
                throw new InvalidDataException("Midsummer completion reward requires all sixteen collected slots and an unclaimed account");
            rewardTemplate=definition.CompleteReward;rewardCount=definition.CompleteCount;
            state=state with {CompleteClaimed=true};
        }
        else
        {
            if(state.ClaimedMask==FullMask)throw new InvalidDataException("Midsummer collection is already complete");
            var sources=LocalItemRules.All(before).Where(row=>row.Location==LocalItemRules.CommonInventoryLocation
                &&row.Template.TemplateId==TicketId&&row.Count>0&&!row.Attributes.Locked
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now.ToUnixTimeSeconds())
                &&LocalItemRules.SameBoxSourceTemplate(row.Template,definition.Ticket)).OrderBy(row=>row.Slot).ToArray();
            var source=sources.FirstOrDefault()??throw new InvalidDataException("Midsummer requires an unlocked unexpired account-common ticket");
            debits=[new(source.InstanceId,1,source)];
            uint Pick(uint bound)
            {uint value=(random??(maximum=>(uint)RandomNumberGenerator.GetInt32(checked((int)maximum))))(bound);if(value>=bound)throw new InvalidDataException("Midsummer random proof is outside its frozen range");return value;}
            typeRoll=Pick(checked(definition.OrdinaryWeight+definition.SpecialWeight));
            byte type=state.Chance>=definition.ChanceLimit?definition.ChanceRewardType:typeRoll<definition.OrdinaryWeight?(byte)0:(byte)1;
            var remaining=definition.Rewards.Where(row=>(state.ClaimedMask&(1u<<row.Index))==0).OrderBy(row=>row.Index).ToArray();
            var pool=remaining.Where(row=>row.Type==type).ToArray();
            if(pool.Length==0)pool=remaining.Where(row=>row.Type!=type).ToArray();
            if(pool.Length==0)throw new InvalidDataException("Midsummer has no remaining reward slot");
            slotRoll=Pick((uint)pool.Length);var reward=pool[checked((int)slotRoll)];resultIndex=reward.Index;
            rewardTemplate=reward.Template;rewardCount=reward.Count;
            state=state with {ClaimedMask=state.ClaimedMask|(1u<<reward.Index),
                Chance=reward.Type==definition.ChanceRewardType?(byte)0:checked((byte)Math.Min(definition.ChanceLimit,state.Chance+1))};
        }
        var grant=LocalGiftBoxRules.Grant(rewardTemplate,rewardCount,now);
        var next=LocalAssetMutations.PlanChange(account,before,debits,[grant],new()) with {Summer2021=state};
        ValidateState(state);
        return new(request,usedAtMilliseconds,typeRoll,slotRoll,resultIndex,account.Selected!,next,catalog);
    }

    private static LocalMidsummer2021Plan PlanClient110Event(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMidsummer2021Command request,LocalMidsummer2021Definition definition,ILocalMidsummer2021Catalog catalog,
        long usedAtMilliseconds,Func<uint,uint>? random)
    {
        bool stage2023=definition.IsClient110Stage2023;
        if(request.Action is not (0 or 1 or 2)||usedAtMilliseconds<=0||stage2023&&request.Action==2)
            throw new InvalidDataException("Client110 festival lottery action is unavailable");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(usedAtMilliseconds);
        var state=ReadClient110State(before,account,stage2023);
        ValidateState2024(state,definition);
        uint fullMask=FullMaskFor(definition.Rewards.Length);
        uint typeRoll=0,slotRoll=0;int resultIndex=-1;
        ImmutableArray<LocalAssetDebit> debits=[];
        ImmutableArray<LocalAssetGrant> grants=[];

        if(request.Action==2)
        {
            if(state.ClaimedMask!=fullMask||!state.CompleteClaimed||state.ResetCount>=definition.ResetLimit)
                throw new InvalidDataException("Client110 2024 festival lottery reset requires completed round and remaining resets");
            state=new(0,0,false,checked((byte)(state.ResetCount+1)));
        }
        else if(request.Action==1)
        {
            if(state.ClaimedMask!=fullMask||state.CompleteClaimed)
                throw new InvalidDataException("Client110 2024 festival lottery completion requires all slots claimed");
            int roundIdx=Math.Min(state.ResetCount,definition.CompleteRewards.Length-1);
            var complete=definition.CompleteRewards[roundIdx];
            grants=[LocalGiftBoxRules.Grant(complete.Template,complete.Count,now)];
            state=state with {CompleteClaimed=true};
        }
        else
        {
            if(state.ClaimedMask==fullMask)
                throw new InvalidDataException("Client110 2024 festival lottery round is already complete");
            long nowSec=now.ToUnixTimeSeconds();
            var allRows=LocalItemRules.All(before);
            var source=allRows.Where(row=>row.Location==LocalItemRules.CommonInventoryLocation
                    &&row.Template.TemplateId==definition.Ticket.TemplateId&&row.Count>=definition.TicketCount&&!row.Attributes.Locked
                    &&!LocalFixedExpirationPolicy.IsExpired(row,nowSec))
                .OrderBy(row=>row.Slot).FirstOrDefault()
                ??(stage2023?null:allRows.Where(row=>row.Location==0
                    &&row.Template.TemplateId==definition.Ticket.TemplateId&&row.Count>=definition.TicketCount&&!row.Attributes.Locked
                    &&!LocalFixedExpirationPolicy.IsExpired(row,nowSec))
                .OrderBy(row=>row.Slot).FirstOrDefault())
                ??throw new InvalidDataException(stage2023?"2023 summer stage requires an unlocked unexpired common-inventory ticket":"Client110 2024 festival lottery requires an unlocked ticket");
            debits=[new(source.InstanceId,definition.TicketCount,source)];

            uint Pick(uint bound)
            {uint value=(random??(maximum=>(uint)RandomNumberGenerator.GetInt32(checked((int)maximum))))(bound);if(value>=bound)throw new InvalidDataException("Client110 lottery random proof out of range");return value;}

            var orderedCategories=definition.CategoryWeights.OrderBy(kv=>kv.Key).ToArray();
            uint totalWeight=0;
            foreach(var kv in orderedCategories)totalWeight=checked(totalWeight+kv.Value);
            typeRoll=Pick(totalWeight);
            byte pickedType=orderedCategories[^1].Key;
            if(state.Chance>=definition.ChanceLimit)
            {
                pickedType=definition.ChanceRewardType;
            }
            else
            {
                uint cursor=typeRoll;
                foreach(var kv in orderedCategories)
                {
                    if(cursor<kv.Value){pickedType=kv.Key;break;}
                    cursor-=kv.Value;
                }
            }

            var remaining=definition.Rewards.Where(row=>(state.ClaimedMask&(1u<<row.Index))==0).OrderBy(row=>row.Index).ToArray();
            var pool=remaining.Where(row=>row.Type==pickedType).ToArray();
            if(pool.Length==0)pool=remaining;
            if(pool.Length==0)throw new InvalidDataException("Client110 2024 festival lottery has no remaining reward slot");
            slotRoll=Pick((uint)pool.Length);
            var reward=pool[checked((int)slotRoll)];
            resultIndex=reward.Index;
            grants=[LocalGiftBoxRules.Grant(reward.Template,reward.Count,now)];

            byte nextChance=reward.Type==definition.ChanceRewardType
                ?(byte)0
                :checked((byte)Math.Min(definition.ChanceLimit,state.Chance+definition.ChancePointGains.GetValueOrDefault(reward.Type,(byte)0)));
            state=state with {ClaimedMask=state.ClaimedMask|(1u<<reward.Index),Chance=nextChance};
        }

        ValidateState2024(state,definition);
        string prefix=stage2023?Stage2023ReceiptPrefix:Event2024ReceiptPrefix;
        long maxSeq=before.Revision;
        foreach(var kv in before.Receipts)
        {
            if(!kv.Key.StartsWith(prefix,StringComparison.Ordinal))continue;
            if(kv.Value.Revision>maxSeq)maxSeq=kv.Value.Revision;
            if(long.TryParse(kv.Key.AsSpan(prefix.Length),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long keySeq)&&keySeq>maxSeq)
                maxSeq=keySeq;
        }
        long nextSeq=checked(maxSeq+1);
        var receipt=new LocalRewardReceipt(prefix+nextSeq,
            stage2023?Stage2023RequestProof(account,request):$"action={request.Action}",
            stage2023?$"{FormatState2024(state)},{resultIndex}":FormatState2024(state))
        {
            NoAssetGrants=grants.IsEmpty
        };
        var nextCharacter=account.Selected!;
        bool mailDelivered=false;
        LocalAssetsSnapshot next;
        try
        {
            next=LocalAssetMutations.PlanChange(account,before,debits,grants,new(),receipt:receipt,debitTime:stage2023?now:null);
        }
        catch(InvalidDataException ex) when(!grants.IsEmpty&&ex.Message==LocalAssetMutations.DestinationFullReason)
        {
            // 背包空间不足时自动降级发送系统邮件，避免消耗抽卡券却无端卡死。
            var draft=new LocalSystemMailDraft("活动管理员","活动奖励邮件","因背包空间不足，您的抽奖奖励已发送至邮箱，请及时查收。",0,grants);
            var delivery=LocalMailboxRules.Deliver(nextCharacter.Id,nextCharacter.Gameplay.Mailbox,receipt.Key,draft,checked((uint)(usedAtMilliseconds/1000)));
            nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {Mailbox=delivery.Next}};
            mailDelivered=delivery.Created;
            var mailReceipt=receipt with {NoAssetGrants=true};
            next=LocalAssetMutations.PlanChange(account,before,debits,[],new(),receipt:mailReceipt,nextCharacter:nextCharacter,debitTime:stage2023?now:null);
        }
        return new(request,usedAtMilliseconds,typeRoll,slotRoll,resultIndex,nextCharacter,next,catalog){MailDelivered=mailDelivered};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMidsummer2021Plan plan)
    {
        var rolls=new Queue<uint>([plan.TypeRoll,plan.SlotRoll]);
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAtMilliseconds,_=>rolls.Dequeue());
        if(expected.ResultIndex!=plan.ResultIndex||expected.TypeRoll!=plan.TypeRoll||expected.SlotRoll!=plan.SlotRoll
            ||expected.Assets.Summer2021!=plan.Assets.Summer2021||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(
                account with {Characters=[expected.Character],Selected=expected.Character},
                account with {Characters=[plan.Character],Selected=plan.Character}))
            throw new InvalidDataException("Midsummer prepared proof differs from its exact frozen draw or completion grant");
    }
}
