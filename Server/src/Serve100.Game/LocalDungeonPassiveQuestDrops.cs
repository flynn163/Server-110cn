using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// This is an explicit conservative local policy, not a native per-instance death claim.
// The source freezes all matching map row ordinals and the full dungeon resource hash.
public sealed record LocalDungeonPassiveQuestDropInput(LocalDungeonPassiveDeathReceiptInput Event,ImmutableArray<int> Ordinals);
public static partial class LocalDungeonCombatRules
{
    public const string PassiveQuestDropVersion="LocalRoomTemplateQuestDrop/v2";
    public const string PassiveQuestDropSource="LocalConservativePassiveQuestDrop";
    public static string PassiveQuestDropKey(LocalDungeonState run,LocalDungeonRoom room,uint code)=>
        $"dungeon-passive-quest-drop:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}:{code}";
    public static bool RepeatedQuestPassive(LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        if(run.Definition is not {} definition||room.PassiveObjectCodes.IsDefault||room.PassiveObjectCodes.Count(c=>c==code)<=1)return false;
        var frozen=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X&&r.Y==room.Y);
        if(frozen is null||frozen.MapId!=room.MapId||frozen.Gates!=room.Gates||!frozen.Monsters.SequenceEqual(room.Monsters)
            ||!frozen.Companions.SequenceEqual(room.Companions)||!frozen.MapAliases.SetEquals(room.MapAliases)
            ||frozen.GrandineStonePer10000!=room.GrandineStonePer10000
            ||!frozen.GrandineStones.AsSpan().SequenceEqual(room.GrandineStones.AsSpan())
            ||!frozen.PassiveObjectCodes.SequenceEqual(room.PassiveObjectCodes))return false;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        return code<first||(ulong)code>=(ulong)first+(uint)(room.Monsters.Length+room.Companions.Length);
    }
    public static string PassiveQuestDropInput(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,LocalDungeonDeathCommand report)
    {
        var ordinals=room.PassiveObjectCodes.Select((code,index)=>(code,index)).Where(row=>row.code==report.ActorKey).Select(row=>row.index).ToImmutableArray();
        return JsonSerializer.Serialize(new LocalDungeonPassiveQuestDropInput(new(PassiveQuestDropSource,PassiveQuestDropVersion,
            account.Account,account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,run.Definition!.Id,run.Definition.MazeIndex,
            room.X,room.Y,room.MapId,ordinals[0],report.ActorKey,run.Definition.ResourceHash,1,39,Convert.ToBase64String(report.CompleteBody.AsSpan())),ordinals));
    }
    public static LocalDungeonCombatOutcome ReadCommittedPassiveQuestDrop(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        string key=PassiveQuestDropKey(run,room,code);
        if(!run.Current(account)||!assets.Current(account)||run.RunId==Guid.Empty||!RepeatedQuestPassive(run,room,code)
            ||!run.DeadPassiveObjects.Contains((room.X,room.Y,code))||!assets.Receipts.TryGetValue(key,out var receipt)
            ||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision||receipt.Grants.IsDefault)
            throw new InvalidDataException("Repeated passive quest drop has no frozen committed room source");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonPassiveQuestDropInput>(receipt.Input)??throw new InvalidDataException("Repeated passive source is absent");
            var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)??throw new InvalidDataException("Repeated passive result is absent");
            if(input.Event is null||input.Ordinals.IsDefaultOrEmpty)throw new InvalidDataException("Repeated passive source rows are absent");
            var body=Convert.FromBase64String(input.Event.Body).ToImmutableArray();
            if(body.Length!=74)throw new InvalidDataException("Repeated passive report is incomplete");
            var report=new LocalDungeonDeathCommand(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan()),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
            if(report.ActorKey!=code||!PassiveBodyMatches(report)||PassiveQuestDropInput(account,run,room,report)!=receipt.Input
                ||result.Actor!=code||result.ExperienceAward!=0||result.QuestChanged!=!receipt.Grants.IsEmpty||result.QuestDrop is null||result.QuestDrop.Rolls.IsDefaultOrEmpty
                ||result.QuestDrop.Rolls.Any(row=>row.Quest is not (3545 or 3735))
                ||run.Definition!.ResourceHash.Length!=64||!run.Definition.ResourceHash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Repeated passive source differs from its room or supported quest policy");
            LocalQuestDrops.ValidateReceipt(result.QuestDrop,receipt,run,key,code,3);
            return new(LocalDungeonCombatStatus.Replay,account,assets,run,checked((ushort)result.Actor))
                {ProvenanceVersion=PassiveQuestDropVersion,QuestItemsChanged=!receipt.Grants.IsEmpty};
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Repeated passive quest drop receipt is malformed",error);}
    }
}
internal static class LocalDungeonPassiveQuestDrops
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,ILocalQuestCatalog quests,LocalDungeonDeathCommand report,
        LocalAccountSnapshot account,LocalAssetsSnapshot? assets,LocalDungeonState run,LocalDungeonRoom room,CancellationToken token,
        Func<uint,LocalItemTemplate?>? items,bool enableServerQuestDropRolls=true)
    {
        ushort actor=checked((ushort)report.ActorKey);
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,assets,run,actor,Reason:reason)
            {ProvenanceVersion=LocalDungeonCombatRules.PassiveQuestDropVersion});
        if(!LocalDungeonCombatRules.PassiveBodyMatches(report)||!LocalDungeonCombatRules.RepeatedQuestPassive(run,room,report.ActorKey)
            ||run.Definition!.ResourceHash.Length!=64||!run.Definition.ResourceHash.All(Uri.IsHexDigit))return Reject("Repeated passive room source is invalid");
        assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);string key=LocalDungeonCombatRules.PassiveQuestDropKey(run,room,report.ActorKey);
        string input=LocalDungeonCombatRules.PassiveQuestDropInput(account,run,room,report);
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            try
            {
                if(prior.Input!=input)return Reject("Repeated passive report conflicts with its frozen template source");
                return new("LocalDungeonCombat",LocalDungeonCombatRules.ReadCommittedPassiveQuestDrop(account,assets,run,room,report.ActorKey));
            }
            catch(InvalidDataException error){return Reject(error.Message);}
        }
        if(run.DungeonCleared||run.DeadPassiveObjects.Contains((room.X,room.Y,report.ActorKey)))return Reject("The room template opportunity is already consumed");
        LocalQuestDropPlan drop;LocalAssetsSnapshot next;
        try
        {
            drop=enableServerQuestDropRolls
                ?LocalQuestDrops.Plan(account,assets,run,key,report.ActorKey,3,quests,items,repeatedPassive:true)
                :new([],null);
            if(drop.Receipt is null)
            {
                // Storm Lane's castle room places three breakable long pots. C39 reports their
                // common PVF template, so it has no individual actor for a death notice.
                // 110CN 剧情/重制副本（如 87 夺回西部线 10198/10199 等重复场景可破坏物件）同理，
                // 无归属收集任务时按无副作用 Observed 吸收，不回 ACK39 拒绝码。
                if(run.Definition.Client110RelaxedStory
                    || run.Definition.Id==100000083 && room.MapId==100000123 && report.ActorKey==779)
                    return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Observed,account,assets,run)
                        {PassiveObjectCode=report.ActorKey,ProvenanceVersion=LocalDungeonCombatRules.PassiveQuestDropVersion});
                return Reject("No current supported collection quest owns this room template");
            }
            next=LocalAssetMutations.PlanChange(account,assets,[],drop.Grants,new(),new(key,input,
                JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptResult(actor,0,!drop.Grants.IsEmpty){QuestDrop=drop.Receipt})),account.Selected!);
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        // Deliberately do not AdvanceDungeon: repeated template reports prove no individual hunt death.
        var nextRun=run with {DeadPassiveObjects=run.DeadPassiveObjects.Add((room.X,room.Y,report.ActorKey))};
        IPreparedLocalAssetsWrite write;
        try{write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,token);}
        catch(LocalEntryPersistenceException){return Reject("Repeated passive quest drop preparation rolled back");}
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,next);
            var success=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,write.ProposedAccount,write.ProposedAssets,nextRun,actor,
                QuestChanged:!drop.Grants.IsEmpty,Apply:true){ProvenanceVersion=LocalDungeonCombatRules.PassiveQuestDropVersion,QuestItemsChanged=!drop.Grants.IsEmpty});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Repeated passive quest drop commit rolled back")));
        }
        catch{write.Dispose();throw;}
    }
}
