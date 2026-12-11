using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalWeiyangRunEntry(LocalWeiyangRunPlan RunPlan,LocalItemAsset Compass,int VirtualOddPower,
    DateTimeOffset EnteredAt,string ReceiptKey)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalTownPoint? ChannelEntrance {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangPartyProof? Party {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool RelaxedClient110Admission {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long FundingGoldDelta {get;init;}
}
public sealed record LocalWeiyangAdmissionReceipt(string Policy,string Account,Guid OwnerGuid,long Epoch,ushort Character,
    Guid RunId,uint Dungeon,byte Floor,string RunPlanHash,string DungeonHash,LocalItemAsset Compass,int VirtualOddPower,
    string Body,DateTimeOffset PlannedAt,LocalProgressionState BeforeProgress,LocalProgressionState AfterProgress)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalTownPoint? ChannelEntrance {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangPartyProof? Party {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool RelaxedClient110Admission {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long FundingGoldDelta {get;init;}
}
public sealed record LocalWeiyangAdmissionPlan(LocalWeiyangRunEntry Entry,LocalCharacter Character,LocalAssetsSnapshot Assets,
    ImmutableArray<byte> Body,LocalRewardReceipt Receipt,DateTimeOffset PlannedAt);

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangAdmissionPlan plan,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangRuntimeCatalog runtime,
        ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,CancellationToken token)
        =>throw new NotSupportedException("Weiyang admission requires its complete atomic ticket and fatigue proof");
}

public static class LocalWeiyangEntryRules
{
    public const string Admitted="admitted";
    public static string Key(Guid run)=>$"weiyang-entry:{run:N}";
    public static LocalItemAsset Compass(LocalAccountSnapshot account,LocalAssetsSnapshot before,int slot,ILocalWeiyangAssetCatalog templates)
    {
        LocalAssetsRules.Validate(before,account);
        if(slot is <0 or >=LocalWeiyangAssetRules.CompassCapacity)
            throw new InvalidDataException("Compass inventory slot is invalid");
        var row=before.Items.SingleOrDefault(r=>r.Location==LocalWeiyangAssetRules.CompassInventory&&r.Slot==slot)
            ??throw new InvalidDataException("Selected compass is absent");
        if(row.Template.Kind!=LocalItemKind.WeiyangCompass||row.Count!=1||row.Attributes.Locked
            ||LocalFixedExpirationPolicy.EffectiveExpiry(row) is not null||row.Attributes.WeiyangCompass is null
            ||templates.Get(row.Template.TemplateId)!=row.Template||!LocalWeiyangAssetRules.SupportedNew(row))
            throw new InvalidDataException("Selected compass lacks its supported complete source or is locked");
        return row;
    }
    public static int VirtualOddPower(LocalAssetsSnapshot assets,ILocalWeiyangOddCatalog catalog)
    {
        int total=0;
        foreach(var row in assets.Items.Where(r=>LocalWeiyangAssetRules.Worn(r)&&r.Slot!=LocalWeiyangAssetRules.RealWear))
        {
            LocalWeiyangAssetRules.ValidateState(row);
            foreach(var option in row.Attributes.WeiyangOdd!.EnumerateOptions())
            {
                if(!LocalWeiyangOddNativeTypes.TryGetKey(option.TypeId,out string key))
                    throw new InvalidDataException("Worn virtual odd option is unknown");
                string slot=option.MountingId switch{1=>"[virtual_red]",2=>"[virtual_blue]",3=>"[virtual_green]",_=>throw new InvalidDataException("Worn virtual odd mounting is invalid")};
                var definition=catalog.GetOption(key,slot)??throw new InvalidDataException("Worn virtual odd option has no prepared definition");
                total=checked(total+LocalWeiyangOddNativeTypes.GetVirtualOddPower(definition,option.Value));
            }
        }
        return total;
    }
    public static LocalWeiyangAdmissionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,int compassSlot,
        ImmutableArray<byte> body,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangRuntimeCatalog runtime,
        ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,Guid runId,uint seed,DateTimeOffset now,Func<int,int> random,
        LocalTownPoint? channelEntrance=null,bool relaxedClient110Admission=false)
    {
        var compass=Compass(account,before,compassSlot,templates);
        var run=LocalWeiyangRunPlanner.Production(dungeons,compass.Template.TemplateId,runId,seed,random,runtime.GetStaticProjection,runtime.IsKnownMonster,compass.Attributes.WeiyangCompass);
        return Freeze(account,before,compass,body,run,dungeons,odd,now,channelEntrance,relaxedClient110Admission:relaxedClient110Admission);
    }
    internal static LocalWeiyangAdmissionPlan Freeze(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalItemAsset compass,
        ImmutableArray<byte> body,LocalWeiyangRunPlan run,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangOddCatalog odd,DateTimeOffset now,
        LocalTownPoint? channelEntrance,LocalWeiyangPartyProof? party=null,bool relaxedClient110Admission=false,long fundingGoldDelta=0)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();
        bool scene=channelEntrance is null
            ?account.Phase==LocalEntryPhase.TownReady&&character.Town==125&&character.Area<=1
            :account.Phase==LocalEntryPhase.Selected&&LocalWeiyangEntryScene.ChannelEntrance(channelEntrance);
        bool questQualified=relaxedClient110Admission
            ||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8718)>0;
        if(!scene||character.Level<100||!character.Gameplay.Initialized
            ||character.Gameplay.Progression.Hp==0
            ||!questQualified||body.IsDefault||body.Length!=18)
            throw new InvalidDataException("Weiyang admission requires its living qualified town character and complete native request");
        if(fundingGoldDelta!=0&&party is null)
            throw new InvalidDataException("Weiyang compass funding gold transfer requires a party admission");
        if(fundingGoldDelta!=0&&party is not null&&(party.Leader==character.Id?fundingGoldDelta<0:fundingGoldDelta>0))
            throw new InvalidDataException("Weiyang compass funding direction conflicts with party leader role");
        if(body[13]!=2||BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(14,4))!=compass.Slot)
            throw new InvalidDataException("Weiyang admission does not match the native entry operation and selected slot");
        if(run.Compass.ItemId!=compass.Template.TemplateId||run.RunId==Guid.Empty||compass.Attributes.WeiyangCompass is not {} state
            ||run.Policy!=LocalWeiyangRunPlanner.ProductionPolicy(state)
            ||state.BuffIds().Any(id=>dungeons.GetBuff(id) is null))
            throw new InvalidDataException("Compass instance and frozen dungeon differ");
        int normal=run.Resources.Dungeon.MonsterCounts.GetValueOrDefault("common");
        if(state.Native10>0&&LocalWeiyangRunPlanner.HasFixedTrialLayout(run.Compass,run.Resources.Dungeon))
            normal=LocalWeiyangRunPlanner.FusedNormalMonsterCount(run.Resources.Floor,normal,state.Native10);
        if(state.NormalMonsterCount!=normal)throw new InvalidDataException("Compass instance and frozen dungeon differ");
        int power=VirtualOddPower(before,odd);
        if(power<run.Resources.Floor.OddPowerRequired)throw new InvalidDataException("Equipped virtual odd power is below the compass floor requirement");
        // 110CN private server policy: Weiyang admission is fatigue-free. The saved
        // fatigue is still rolled over to the current daily boundary, but no entry
        // cost is charged and the MinimumFatigue admission gate is not applied.
        // The dungeon's MinimumFatigue/EntryFatigue resources remain read-only facts.
        var progress=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
        progress=LocalProgressionRules.ChargeFatigue(progress,now,entry:true,cost:0);
        var nextCharacter=character with {Gameplay=character.Gameplay with {Progression=progress}};
        string key=Key(run.RunId);
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Weiyang admission identity was already committed");
        var input=new LocalWeiyangAdmissionReceipt(LocalWeiyangSampling.Policy,account.Account,account.OwnerGuid,account.Epoch,
            character.Id,run.RunId,run.Definition.Id,run.Compass.Floor,run.Hash,run.Definition.ResourceHash,compass,power,
            Convert.ToHexString(body.AsSpan()),now,character.Gameplay.Progression,progress)
        {
            ChannelEntrance=channelEntrance,
            Party=party,
            RelaxedClient110Admission=relaxedClient110Admission,
            FundingGoldDelta=fundingGoldDelta
        };
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(input),Admitted);
        ImmutableArray<LocalAssetDebit> debits=party is null||party.Leader==character.Id?[new(compass.InstanceId,1,compass)]:[];
        var wallet=fundingGoldDelta==0?new LocalWalletChange():new LocalWalletChange(Gold:fundingGoldDelta);
        var next=LocalAssetMutations.PlanChange(account,before,debits,[],wallet,receipt,nextCharacter);
        return new(new(run,compass,power,now,key)
        {
            ChannelEntrance=channelEntrance,
            Party=party,
            RelaxedClient110Admission=relaxedClient110Admission,
            FundingGoldDelta=fundingGoldDelta
        },nextCharacter,next,body,receipt,now);
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangAdmissionPlan plan,
        ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangRuntimeCatalog runtime,ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates)
    {
        if(plan.Entry.Party is not null)throw new InvalidDataException("Party admission requires the complete roster transaction");
        var source=Compass(account,before,plan.Entry.Compass.Slot,templates);
        if(!LocalItemRules.Same(source,plan.Entry.Compass))throw new InvalidDataException("Weiyang admission source changed");
        var run=LocalWeiyangRunPlanner.Validate(plan.Entry.RunPlan,dungeons,runtime.GetStaticProjection,runtime.IsKnownMonster,source.Attributes.WeiyangCompass);
        var expected=Freeze(account,before,source,plan.Body,run,dungeons,odd,plan.PlannedAt,plan.Entry.ChannelEntrance,relaxedClient110Admission:plan.Entry.RelaxedClient110Admission);
        RequireSamePlan(account,expected,plan);
    }
    internal static void RequireSamePlan(LocalAccountSnapshot account,LocalWeiyangAdmissionPlan expected,LocalWeiyangAdmissionPlan plan)
    {
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!LocalItemRules.SameReceipt(expected.Receipt,plan.Receipt)||expected.Entry.VirtualOddPower!=plan.Entry.VirtualOddPower
            ||expected.Entry.EnteredAt!=plan.Entry.EnteredAt||expected.Entry.ReceiptKey!=plan.Entry.ReceiptKey)
            throw new InvalidDataException("Weiyang admission differs from its complete frozen ticket fatigue and resource proof");
    }
    public static LocalWeiyangAdmissionReceipt RequireCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!assets.Current(account)||!run.Current(account)||run.WeiyangEntry is not {} entry
            ||entry.RunPlan.RunId!=run.RunId||entry.RunPlan.Seed!=run.Seed||run.Definition is null||entry.ReceiptKey!=Key(run.RunId)
            ||!assets.Receipts.TryGetValue(entry.ReceiptKey,out var receipt)||receipt.Result!=Admitted
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Weiyang run has no matching committed admission");
        if(!LocalWeiyangGroundRewards.SameJson(entry.RunPlan.Definition,run.Definition))
            throw new InvalidDataException("Weiyang current definition differs from its complete frozen admission");
        LocalWeiyangAdmissionReceipt input;
        try{input=JsonSerializer.Deserialize<LocalWeiyangAdmissionReceipt>(receipt.Input)??throw new InvalidDataException("Weiyang admission input is absent");}
        catch(JsonException error){throw new InvalidDataException("Weiyang admission input is invalid",error);}
        if(input.Policy!=LocalWeiyangSampling.Policy||input.Account!=account.Account||input.OwnerGuid!=account.OwnerGuid
            ||input.Epoch!=account.Epoch||input.Character!=account.Selected!.Id||input.RunId!=run.RunId
            ||input.Dungeon!=run.Definition!.Id||input.Floor!=entry.RunPlan.Compass.Floor||input.RunPlanHash!=entry.RunPlan.Hash
            ||input.DungeonHash!=run.Definition.ResourceHash||!LocalItemRules.Same(input.Compass,entry.Compass)
            ||!LocalWeiyangPartyProof.Matches(input.Party,entry.Party,run,account.Selected.Id)
            ||input.VirtualOddPower!=entry.VirtualOddPower||input.PlannedAt!=entry.EnteredAt||input.ChannelEntrance!=entry.ChannelEntrance
            ||input.RelaxedClient110Admission!=entry.RelaxedClient110Admission
            ||input.FundingGoldDelta!=entry.FundingGoldDelta
            ||input.Body.Length!=36||!input.Body.All(Uri.IsHexDigit))
            throw new InvalidDataException("Weiyang committed admission differs from its owner and full frozen run input");
        var body=Convert.FromHexString(input.Body);
        // Admission receipts frozen before the fatigue-free policy carry a charged
        // AfterProgress; both the legacy charge and the current zero cost are
        // accepted so an in-flight run can still settle after the policy change.
        var charged=LocalProgressionRules.ChargeFatigue(input.BeforeProgress,input.PlannedAt,true,cost:entry.RunPlan.Resources.Dungeon.EntryFatigue);
        var waived=LocalProgressionRules.ChargeFatigue(input.BeforeProgress,input.PlannedAt,true,cost:0);
        if(body[13]!=2||BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(14,4))!=input.Compass.Slot
            ||(input.AfterProgress!=waived&&input.AfterProgress!=charged))
            throw new InvalidDataException("Weiyang committed admission has a conflicting request or fatigue proof");
        return input;
    }
}
