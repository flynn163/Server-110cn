using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonPassiveDeathReceiptInput(string Source,string Version,string Account,Guid OwnerGuid,
    long Epoch,ushort Character,Guid RunId,uint Dungeon,byte MazeIndex,byte RoomX,byte RoomY,uint MapId,
    int PassiveOrdinal,uint Code,string ResourceHash,byte Class,ushort Opcode,string Body);
public sealed record LocalDungeonPassiveDeathReceiptResult(uint Actor,uint ExperienceAward,bool QuestChanged)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public uint? ClearElapsedMilliseconds {get;init;}
    public ImmutableArray<LocalDungeonGroundDrop> Drops {get;init;}=[];
    public string DropRuleHash {get;init;}="";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestDropReceipt? QuestDrop {get;init;}
}

internal static class LocalGrandineStone
{
    internal const uint Item=3341;
    internal static bool Applies(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>run.Definition is {Id:104 or 7136 or 7137,DisableDrops:false}
            &&room.GrandineStonePer10000 is >0 and <=10000&&LocalDungeonCombatRules.IsGrandineStoneCode(code);

    // N29 reserves the whole template group on the first C39. Only a manual
    // C43 can identify an individual released slot before the last break.
    internal static bool CanSweep(LocalDungeonState run,LocalDungeonRoom room,uint code,LocalAssetsSnapshot? assets)
    {
        if(!run.DeadPassiveObjects.Contains((room.X,room.Y,code))||room.GrandineStones.IsDefaultOrEmpty)return false;
        int count=room.PassiveObjectCodes.Count(value=>value==code);
        if(count==0||room.GrandineStones.Count(row=>row.Code==code)!=count)return false;
        return count==1||assets is not null&&LocalDungeonReceiptHistory.ForPassive(assets.Receipts,
            LocalDungeonCombatRules.PassiveKey(run,room,code)).Count==count;
    }

    // Use the frozen per-template placement ordinal, independent of break order.
    internal static bool Won(LocalDungeonState run,LocalDungeonRoom room,uint code,int ordinal)
    {
        string key=LocalDungeonCombatRules.PassiveKey(run,room,code);
        for(int salt=0;salt<32;salt++)
        {
            byte[] digest=SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"grandine-3341/v1|{run.Seed}|{key}|{ordinal}|{salt}")));
            uint value=BinaryPrimitives.ReadUInt32LittleEndian(digest);
            if(value<4294960000U)return value%10000<room.GrandineStonePer10000;
        }
        throw new InvalidDataException("Grandine building draw exhausted its rejection budget");
    }

    internal static int FirstMonsterSlot(LocalDungeonDefinition definition)
    {
        int count=LocalDungeonNavigation.OrderedRooms(definition).Sum(r=>r.GrandineStones.IsDefault?0:r.GrandineStones.Length);
        if(count>=ushort.MaxValue)throw new InvalidDataException("Grandine reservations exceed scene slots");
        return count+1;
    }

    // Slots are unique across rooms, including missed rolls. A cached room keeps
    // its original bindings. C43 echoes this slot even when identical rocks break
    // in a different order from the map declaration.
    internal static IEnumerable<(byte Association,ushort Slot,uint Code)> Plan(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(room.GrandineStones.IsDefaultOrEmpty||!Applies(run,room,10673))yield break;
        int slot=0;
        foreach(var other in LocalDungeonNavigation.OrderedRooms(run.Definition!))
        {
            if(other.X==room.X&&other.Y==room.Y)break;
            if(!other.GrandineStones.IsDefault)slot+=other.GrandineStones.Length;
        }
        var ordinals=new Dictionary<uint,int>();
        foreach(var stone in room.GrandineStones)
        {
            if(++slot>=run.NextGroundSlot||slot>=ushort.MaxValue)
                throw new InvalidDataException("Missing Grandine ground slot reservation");
            int ordinal=ordinals.GetValueOrDefault(stone.Code);
            ordinals[stone.Code]=ordinal+1;
            if(Won(run,room,stone.Code,ordinal))
                yield return (stone.Association,(ushort)slot,stone.Code);
        }
    }

    internal static ImmutableArray<LocalDungeonGroundDrop> Freeze(LocalDungeonState run,LocalDungeonRoom room,
        ushort actor,string key,LocalItemTemplate? item)
    {
        var drops=ImmutableArray.CreateBuilder<LocalDungeonGroundDrop>();
        foreach(var row in Plan(run,room))
        {
            if(row.Code!=actor)continue;
            if(item is not {TemplateId:Item,Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176}
                ||!LocalItemRules.ValidTemplate(item)||LocalDungeonDropRules.HasLifetime(item))
                throw new InvalidDataException("Grandine stone material template is unavailable");
            var reward=new LocalDungeonDropReward(0,item){StackCount=1};
            LocalDungeonDropRules.ValidateReward(reward);
            drops.Add(new(((uint)actor<<16)|row.Slot,room.X,room.Y,actor,run.CharacterId,key,reward){SceneSlot=row.Slot});
        }
        return drops.ToImmutable();
    }

    internal static LocalRewardReceipt Validate(LocalRewardReceipt receipt,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathCommand report,LocalDungeonPassiveDeathReceiptResult result,LocalAssetsSnapshot assets,bool ground)
    {
        string key=LocalDungeonCombatRules.PassiveKey(run,room,report.ActorKey);
        int placements=room.PassiveObjectCodes.Count(c=>c==report.ActorKey);
        int ordinal=0;
        if(placements>1)
        {
            var entries=LocalDungeonReceiptHistory.ForPassive(assets.Receipts,key);
            if(entries.Count>placements)throw new InvalidDataException("Grandine building count exceeds placements");
            ordinal=entries.Values.Count(entry=>entry.Revision<receipt.Revision);
            key+=":"+Convert.ToHexString(SHA256.HashData(report.CompleteBody.AsSpan()));
        }
        var grants=receipt.Grants.Where(row=>row.TemplateId==Item).ToArray();
        if(ground)
        {
            var expected=ordinal==0?Freeze(run,room,checked((ushort)report.ActorKey),key,
                result.Drops.FirstOrDefault()?.Reward?.Template):ImmutableArray<LocalDungeonGroundDrop>.Empty;
            if(receipt.Key!=key||result.DropRuleHash!=run.Definition!.ResourceHash||grants.Length!=0
                ||!expected.SequenceEqual(result.Drops))
                throw new InvalidDataException("Grandine ground reservations differ from the frozen room");
            return receipt;
        }
        // Historical direct-grant receipts must never yield a second ground item.
        if(receipt.Key!=key||result.DropRuleHash!=run.Definition!.ResourceHash||!result.Drops.IsEmpty
            ||grants.Length!=(Won(run,room,report.ActorKey,ordinal)?1:0)
            ||grants.Any(grant=>grant.Granted!=1||grant.Location!=0||grant.Slot is <121 or >176||grant.InstanceId==Guid.Empty))
            throw new InvalidDataException("Grandine building receipt differs from the frozen roll");
        return grants.Length==0?receipt:receipt with {Grants=receipt.Grants.Remove(grants[0])};
    }
}

public static partial class LocalDungeonCombatRules
{
    // Extra codes reference the same two objects. C39 identifies a template, not a placement.
    public static bool IsGrandineStoneCode(uint code) => code is 10673 or 10674 or >=20151 and <=20162;

    public const string GrandineGroundVersion="TrustedLocalClientGrandineGround/v1";
    public static IEnumerable<(byte Association,ushort Slot,uint Item)> GrandineRoomItems(LocalDungeonState run,LocalDungeonRoom room)
        =>LocalGrandineStone.Plan(run,room).Select(row=>(row.Association,row.Slot,LocalGrandineStone.Item));
    public const string PassiveVersion="TrustedLocalClientPassiveObjectDeath/v1";
    public const string PassiveDropVersion="TrustedLocalClientPassiveObjectDropDeath/v2";
    public const string WidePassiveVersion="TrustedLocalClientQuest3205PassiveDeath/v2";
    public const string Quest3210PassiveVersion="TrustedLocalClientQuest3210PassiveDeath/v1";
    // 水晶矿脉146 map53627 的仪式宽被动 80454 是任务3446 的唯一房间目标：它的移除
    // 收据带独立来源版本，结算要等它推进完任务再合成（I-0145）。
    public const string Quest3446PassiveVersion="TrustedLocalClientQuest3446PassiveDeath/v1";
    public static string PassiveSourceVersion(uint code,bool nativeObject=false)=>nativeObject&&code<ushort.MaxValue?PassiveDropVersion:code switch {80458=>WidePassiveVersion,80456=>Quest3210PassiveVersion,80454=>Quest3446PassiveVersion,_=>PassiveVersion};
    // U32 模板码的宽被动对象没有 U16 实例 actor，不能投影 N38 死亡通知（会把无关
    // actor 删掉并让客户端断线）。Host 用它决定是否跳过 N38；109034854 是 I-0130
    // 全蚀市场任务5947 的奴隶。
    public static bool IsWidePassiveWire(LocalDungeonCombatOutcome outcome)
        =>outcome.PassiveObjectCode is {} code
            &&(code>=ushort.MaxValue||code is 80458 or 80456 or 69268 or 80454)
            &&outcome.ProvenanceVersion==PassiveSourceVersion(code);
    // I-0052 109001851 poison bog destroy-3 wide passive -> quest3425
    // I-0062 80454 crystal vein purification altar -> quest3446
    // I-0096 109000551 spirit spring A -> quest3682 (child of 3627, see WidePassiveParentQuest)
    // I-0130 109034854 全蚀市场 slaves (10 saves, maps 292105331..292105339) -> quest5947
    public static ushort WidePassiveQuest(uint code,uint dungeon,uint map)=>(code,dungeon,map) switch
        {(80458,25,53493)=>3205,(80456,27,53508)=>3210,(69268,152,70092)=>3258,
         (109001851,61,76331)=>3425,(80454,146,53627)=>3446,(109000551,516,91734)=>3682,
         (109034854,291100293,_)=>5947,(109022849,291100308,_)=>5964,_=>0};
    // Some wide passthrough objectives live on a subtype-2 parent's child. The maze only
    // declares the parent in QuestConnections, so the gate has to accept that hop too.
    public static ushort WidePassiveParentQuest(uint quest)=>quest switch {3682=>3627,_=>(ushort)0};
    // These 110CN tasks name their dungeon in the quest script. The frozen
    // normal maze has no [quest connect] entry for them.
    internal static ushort QuestForPassiveSource(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>(run.Definition?.Id,run.Definition?.MazeIndex,room.MapId,code) switch
        {
            (100002473,0,100003239,109079575)=>12476,
            (4000,0,11211,37080)=>13602,
            (5097,0,74195,53764)=>2942,
            _=>0
        };
    // The altar and attached rocks can break after the last monster. Keep the
    // regular passive body, frozen source and receipt checks for both.
    public static bool IsSettlementPassive(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>code==69268&&SupportedWidePassive(run,room,code)
            ||!run.InCinematicLayer&&LocalGrandineStone.Applies(run,room,code)
                &&!room.GrandineStones.IsDefaultOrEmpty&&room.GrandineStones.Any(row=>row.Code==code)
                &&room.PassiveObjectCodes.Contains(code);
    public static bool SupportedWidePassive(LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        if(run.Definition is not {} definition)return false;
        if(QuestForPassiveSource(run,room,code)==12476)return true;
        ushort quest=WidePassiveQuest(code,definition.Id,room.MapId);
        if(quest==0)return false;
        if(definition.QuestConnections.Contains(quest))return true;
        ushort parent=WidePassiveParentQuest(quest);
        return parent!=0&&definition.QuestConnections.Contains(parent);
    }
    public static bool PassiveQuestTerminal(LocalDungeonState run)=>PassiveTerminalCode(run)!=0;
    public static uint PassiveTerminalCode(LocalDungeonState run)
    {
        if(run.Definition is not {} definition||run.Room is not {} room
            ||room.X!=definition.BossX||room.Y!=definition.BossY)return 0;
        uint code=(definition.Id,definition.MazeIndex,room.MapId,room.X,room.Y) switch
        {
            (25,2,53493,0,0) when definition.QuestConnections.SetEquals([3205])&&room.Monsters.IsEmpty=>80458,
            (27,1,53508,2,2) when definition.QuestConnections.SetEquals([3210])&&room.Monsters.Length==1
                &&room.Monsters[0] is {Code:107004013,Type:0,BlocksRoom:false}=>80456,
            _=>0
        };
        return code!=0&&room.PassiveObjectCodes.Count(candidate=>candidate==code)==1?code:0;
    }
    public static string PassiveKey(LocalDungeonState run,LocalDungeonRoom room,uint code)=>
        $"dungeon-passive-death:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}:{code}";
    public static bool PassiveBodyMatches(LocalDungeonDeathCommand report)=>BodyMatches(report)
        &&(report.ActorKey is >0 and <ushort.MaxValue or 80458 or 80456 or 69268
            or 109001851 or 80454 or 109000551 or 109034854 or 109022849 or 109079575)&&report.ReportedOwnerKey==ushort.MaxValue
        &&report.CompleteBody.Length==74&&report.CompleteBody[30]==0
        &&report.CompleteBody.AsSpan(6,24).IndexOfAnyExcept((byte)0)<0;
    public static bool UniquePassive(LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        if(run.Definition is not {} definition||code>=ushort.MaxValue&&!SupportedWidePassive(run,room,code)||room.PassiveObjectCodes.IsDefault
            ||room.PassiveObjectCodes.Count(c=>c==code)!=1)return false;
        var frozen=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X&&r.Y==room.Y);
        if(frozen is null||frozen.MapId!=room.MapId||frozen.Gates!=room.Gates
            ||!frozen.Monsters.SequenceEqual(room.Monsters)||!frozen.Companions.SequenceEqual(room.Companions)||!frozen.MapAliases.SetEquals(room.MapAliases)
            ||frozen.GrandineStonePer10000!=room.GrandineStonePer10000
            ||!frozen.GrandineStones.AsSpan().SequenceEqual(room.GrandineStones.AsSpan())
            ||!frozen.PassiveObjectCodes.SequenceEqual(room.PassiveObjectCodes))return false;
        // Passive template identities share the native U16 notice field with
        // generated monster actors. Ambiguous keys cannot mint either fact.
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        return code<first||(ulong)code>=(ulong)first+(uint)(room.Monsters.Length+room.Companions.Length);
    }
    public static string PassiveInput(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathCommand report,bool nativeObject=false,bool stoneGround=false)=>JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptInput(
            Source,stoneGround?GrandineGroundVersion:PassiveSourceVersion(report.ActorKey,nativeObject),account.Account,run.FactOwner,run.FactEpoch,account.Selected!.Id,run.RunId,
            run.Definition!.Id,run.Definition.MazeIndex,room.X,room.Y,room.MapId,room.PassiveObjectCodes.IndexOf(report.ActorKey),
            report.ActorKey,run.Definition.ResourceHash,1,39,Convert.ToBase64String(report.CompleteBody.AsSpan())));
    public static LocalDungeonCombatOutcome? ReadCommittedPassiveDeath(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,uint code,string? repeatedKey=null)
    {
        bool repeated=RepeatedQuestPassive(run,room,code);
        string baseKey=PassiveKey(run,room,code);
        // 同码多实例（3519 根特外围铁笼、3455 蚂蚁窝）每次放置各自提交一条事件，
        // 收据 key 带实例摘要后缀；读取时按前缀匹配到那一条。
        string? key=baseKey;
        if(repeated)
        {
            var bucket=LocalDungeonReceiptHistory.ForPassive(assets.Receipts,baseKey);
            key=repeatedKey??bucket.Keys.FirstOrDefault();
            if(key is null||!bucket.ContainsKey(key))return null;
        }
        if(key is null||!assets.Receipts.TryGetValue(key,out var receipt))return null;
        if(!run.Current(account)||!assets.Current(account)||run.RunId==Guid.Empty||!UniquePassive(run,room,code)&&!repeated
            ||!run.DeadPassiveObjects.Contains((room.X,room.Y,code))||receipt.Key!=key
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||receipt.Grants.IsDefault)
            throw new InvalidDataException("Committed passive object qualification is invalid");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input)
                ??throw new InvalidDataException("Passive input is absent");
            var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)
                ??throw new InvalidDataException("Passive result is absent");
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            if(body.Length!=74)throw new InvalidDataException("Passive report is incomplete");
            var report=new LocalDungeonDeathCommand(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan()),
                BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
            bool stoneGround=input.Version==GrandineGroundVersion;
            if(stoneGround&&!LocalGrandineStone.Applies(run,room,code))throw new InvalidDataException("Unexpected Grandine source");
            bool nativeObject=stoneGround||input.Version==PassiveDropVersion;
            if(nativeObject&&(code>=ushort.MaxValue||result.DropRuleHash.Length!=64))
                throw new InvalidDataException("Native passive drop version lacks its frozen source");
            if(report.ActorKey!=code||!PassiveBodyMatches(report)||PassiveInput(account,run,room,report,nativeObject,stoneGround)!=receipt.Input
                ||result.Actor!=code||result.ExperienceAward!=0||!result.QuestChanged&&result.QuestDrop is null
                    &&result.Drops.IsEmpty&&result.DropRuleHash.Length==0
                ||result.Drops.IsDefault||result.DropRuleHash.Length!=0&&(result.DropRuleHash.Length!=64||!result.DropRuleHash.All(Uri.IsHexDigit))
                ||!result.Drops.IsEmpty&&result.DropRuleHash.Length!=64
                ||run.Definition!.ResourceHash.Length!=64||!run.Definition.ResourceHash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Committed passive input/result differs from the frozen room");
            if(!result.Drops.IsEmpty&&code>=ushort.MaxValue)
                throw new InvalidDataException("Wide passive object cannot carry a U16 ground reward identity");
            if(!result.Drops.IsEmpty&&!stoneGround)
            {
                LocalDungeonDropRules.ValidateDrops(run,room,checked((ushort)code),account.Selected!.Id,result.Drops,passive:nativeObject);
            }
            var questReceipt=receipt;
            if(LocalGrandineStone.Applies(run,room,code))
            {
                if(!nativeObject)throw new InvalidDataException("Grandine building receipt lacks object provenance");
                questReceipt=LocalGrandineStone.Validate(receipt,run,room,report,result,assets,stoneGround);
            }
            LocalQuestDrops.ValidateReceipt(result.QuestDrop,questReceipt,run,key,code,3);
            return new(LocalDungeonCombatStatus.Replay,account,assets,run,code<ushort.MaxValue?(ushort)code:(ushort)0)
                {ProvenanceVersion=input.Version,PassiveObjectCode=code,QuestItemsChanged=!receipt.Grants.IsEmpty,
                    Drops=result.Drops,DropRuleHash=result.DropRuleHash};
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Committed passive receipt is malformed",error);}
    }
}

// Passive codes are template IDs. Only frozen room placements attached to
// a quest or an object reward may advance. Never generate monster EXP.
internal static class LocalDungeonPassiveCombat
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,ILocalQuestCatalog quests,
        LocalDungeonDeathCommand report,LocalAccountSnapshot account,LocalAssetsSnapshot? assets,
        LocalDungeonState run,LocalDungeonRoom room,CancellationToken token,Func<uint,LocalItemTemplate?>? questItems=null,
        bool enableServerQuestDropRolls=true,ILocalDungeonObjectDropCatalog? objectDrops=null,ILocalClient110GrowthCatalog? growth110=null)
    {
        bool stone=LocalGrandineStone.Applies(run,room,report.ActorKey);
        bool repeatedPlacement=room.PassiveObjectCodes.Count(code=>code==report.ActorKey)>1
            &&(stone||LocalQuestsRules.IsActiveHuntPassiveTarget(account,quests,run,report.ActorKey));
        // U32 宽被动任务目标（5947 全蚀市场奴隶）同一房间可能有多个放置：仍要求宽被动
        // 白名单与冻结房间，但不再强制唯一；重复放置走带正文摘要的独立收据逐只计数。
        if(report.ActorKey>=ushort.MaxValue&&(!LocalDungeonCombatRules.SupportedWidePassive(run,room,report.ActorKey)
            ||room.PassiveObjectCodes.Count(code=>code==report.ActorKey)!=1&&!repeatedPlacement))
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,assets,run,
                Reason:"Wide passive object has no supported unique scene source"));
        if(room.PassiveObjectCodes.Count(code=>code==report.ActorKey)>1&&!repeatedPlacement)
            return await LocalDungeonPassiveQuestDrops.ExecuteAsync(store,quests,report,account,assets,run,room,token,questItems,
                enableServerQuestDropRolls);
        ushort actor=report.ActorKey<ushort.MaxValue?(ushort)report.ActorKey:(ushort)0;
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",new LocalDungeonCombatOutcome(
            LocalDungeonCombatStatus.Rejected,account,assets,run,actor,Reason:reason)
            {ProvenanceVersion=LocalDungeonCombatRules.PassiveVersion});
        // 同码多实例的任务目标（如 3455 蚂蚁窝两个 18568）用重复行形状校验，
        // 仍然要求冻结房间完全一致；其它重复实例继续走房间模板掉落路径。
        bool frozenUnique=repeatedPlacement?LocalDungeonCombatRules.RepeatedQuestPassive(run,room,report.ActorKey)
            :LocalDungeonCombatRules.UniquePassive(run,room,report.ActorKey);
        if(!LocalDungeonCombatRules.PassiveBodyMatches(report)||!frozenUnique
            ||run.Definition!.ResourceHash.Length!=64||!run.Definition.ResourceHash.All(Uri.IsHexDigit))
            return Reject("Passive identity, attribution or frozen room provenance is invalid");
        assets=await store.ReadAssetsAsync(account,assets,token);
        string baseKey=LocalDungeonCombatRules.PassiveKey(run,room,report.ActorKey);
        int placements=room.PassiveObjectCodes.Count(code=>code==report.ActorKey);
        // 同码多实例（3519 铁笼、3455 蚂蚁窝）在 actor 码上无法区分，但原生报告正文
        // 带唯一实例尾巴；用它的摘要做 key 后缀，让每个放置各提交一条持久事件。
        string key=repeatedPlacement
            ?baseKey+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(report.CompleteBody.AsSpan()))
            :baseKey;
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            try
            {
                var replay=LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,report.ActorKey,key);
                if(replay is null)return Reject("Committed passive event is absent");
                string repeated=LocalDungeonCombatRules.PassiveInput(account,run,room,report,
                    replay.ProvenanceVersion==LocalDungeonCombatRules.PassiveDropVersion,
                    replay.ProvenanceVersion==LocalDungeonCombatRules.GrandineGroundVersion);
                return prior.Input!=repeated?Reject("Passive report conflicts with its complete permanent input"):new("LocalDungeonCombat",replay);
            }
            catch(InvalidDataException error){return Reject(error.Message);}
        }
        // 同码多实例按房间放置数封顶：每个放置一条收据，到顶即视为消耗完。
        int ordinal=repeatedPlacement?LocalDungeonReceiptHistory.ForPassive(assets.Receipts,baseKey).Count:0;
        bool consumed=repeatedPlacement
            ?ordinal>=placements
            :run.DeadPassiveObjects.Contains((room.X,room.Y,report.ActorKey));
        if(run.DungeonCleared&&!LocalDungeonCombatRules.IsSettlementPassive(run,room,report.ActorKey)||consumed)
            return Reject("The passive event is already consumed or the run is complete");
        var character=account.Selected!;
        bool managedMaterial=LocalNativeSpecialObjectDrops.Owns(run,room,report.ActorKey);
        bool lostLand=run.Definition!.Id==4000&&LocalLostLandObjectDrops.Owns(room,report.ActorKey);
        bool nativeObject=stone||lostLand||!managedMaterial&&objectDrops?.SupportsObject(run,room,report.ActorKey)==true;
        string input=LocalDungeonCombatRules.PassiveInput(account,run,room,report,nativeObject,stone);
        // 遗忘之地宝箱使用副本自己的晶石表。它和普通物件的金币/装备通道不是同一次抽取。
        ImmutableArray<LocalDungeonDropReward> objectRewards=lostLand
            ?LocalLostLandObjectDrops.Roll(run,room,report.ActorKey,questItems)
            :nativeObject&&!stone
            ?objectDrops!.RollObject(run,room,report.ActorKey):[];
        bool questQualifying;
        try{questQualifying=HasObjective(character,assets,run,room,report,quests);}
        catch(InvalidDataException error){return Reject(error.Message);}
        if(!nativeObject&&!questQualifying)return Reject("The current task maze has no active matching passive objective or native object drop source");
        var nextCharacter=questQualifying
            ?LocalQuestsRules.AdvanceDungeon(character,assets,new(key,checked((int)run.Definition.Id),
                LocalQuestDungeonEventKind.MonsterKilled,checked((int)report.ActorKey),3,room.MapId,run.Definition.Difficulty),quests)
            :character;
        LocalQuestDropPlan questDrop;ImmutableArray<LocalAssetGrant> grants;LocalAssetsSnapshot nextAssets;ImmutableArray<LocalDungeonGroundDrop> ground=[];LocalDungeonState nextRun;string dropHash="";
        try
        {
            questDrop=enableServerQuestDropRolls&&questQualifying
                ?LocalQuestDrops.Plan(account,assets,run,key,report.ActorKey,3,quests,questItems)
                :new([],null);
            grants=questDrop.Grants;
            // C39 carries the template, not its position. The first report binds
            // the N29 reservations. Each distinct break authorizes at most one C43.
            if(stone&&ordinal==0)
                ground=LocalGrandineStone.Freeze(run,room,actor,key,questItems?.Invoke(LocalGrandineStone.Item));
            bool changed=!LocalItemRules.SameProfile(character.Gameplay,nextCharacter.Gameplay)||!questDrop.Grants.IsEmpty;
            if(!objectRewards.IsEmpty)
                ground=LocalDungeonDropRules.Freeze(run,room,checked((ushort)report.ActorKey),character.Id,objectRewards,passive:true,growth110:growth110);
            if(!changed&&ground.IsEmpty&&questDrop.Receipt is null&&!nativeObject)return Reject("The passive event cannot advance an active objective");
            dropHash=stone?run.Definition.ResourceHash:lostLand?run.Definition.LostLandDropHash:nativeObject?objectDrops?.Hash??"":"";
            if((nativeObject||!ground.IsEmpty)&&(dropHash.Length!=64||!dropHash.All(Uri.IsHexDigit)))return Reject("Native object reward lacks frozen rule provenance");
            (nextAssets,nextRun)=PlanEvent(account,assets,nextCharacter,run,room,report,key,input,questDrop,changed,ground,dropHash,stone);
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        IPreparedLocalAssetsWrite write;
        nextCharacter=LocalDungeonCheckpoint.Capture(nextCharacter,nextRun);
        try{write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);}
        catch(LocalEntryPersistenceException){return Reject("Passive preparation rolled back");}
        catch(InvalidDataException error){return Reject(error.Message);}
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
            var accepted=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                write.ProposedAccount,write.ProposedAssets,nextRun,actor,
                QuestChanged:!LocalItemRules.SameProfile(character.Gameplay,nextCharacter.Gameplay)||!questDrop.Grants.IsEmpty,Apply:true)
                {ProvenanceVersion=stone?LocalDungeonCombatRules.GrandineGroundVersion:LocalDungeonCombatRules.PassiveSourceVersion(report.ActorKey,nativeObject),PassiveObjectCode=report.ActorKey,
                    QuestItemsChanged=!grants.IsEmpty,Drops=stone?[]:ground,DropRuleHash=dropHash});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,Reject("Passive commit rolled back")));
        }
        catch(InvalidDataException error){write.Dispose();return Reject(error.Message);}
        catch{write.Dispose();throw;}
    }

    // Only merge new one-to-one attachments. Legacy same-code placements order their
    // receipts by revision, so two of those can never share a commit.
    internal static (LocalAssetsSnapshot Assets,LocalDungeonState Run)? TryPlanGrandineBreak(
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathCommand report,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?>? questItems)
    {
        uint code=report.ActorKey;
        if(report.GmAuthorized||report.EvildomParty is not null||run.DungeonCleared
            ||!LocalGrandineStone.Applies(run,room,code)||room.GrandineStones.IsDefaultOrEmpty
            ||room.GrandineStones.Count(row=>row.Code==code)!=1||!LocalDungeonCombatRules.UniquePassive(run,room,code)
            ||!LocalDungeonCombatRules.PassiveBodyMatches(report)||!run.Definition!.ResourceHash.All(Uri.IsHexDigit)
            ||LocalDungeonCombatRules.IsStoryCompanionRemoval(run,room,report)
            ||code==LocalDungeonCombatRules.PassiveTerminalCode(run)||run.DeadPassiveObjects.Contains((room.X,room.Y,code)))
            return null;
        string key=LocalDungeonCombatRules.PassiveKey(run,room,code);
        if(assets.Receipts.ContainsKey(key))return null;
        try
        {
            // Defer before rolling a quest reward or advancing any objective.
            var character=account.Selected!;
            if(HasObjective(character,assets,run,room,report,quests))return null;
            string input=LocalDungeonCombatRules.PassiveInput(account,run,room,report,nativeObject:true,stoneGround:true);
            var ground=LocalGrandineStone.Freeze(run,room,(ushort)code,key,questItems?.Invoke(LocalGrandineStone.Item));
            return PlanEvent(account,assets,character,run,room,report,key,input,new([],null),false,ground,
                run.Definition.ResourceHash,stone:true);
        }
        catch(InvalidDataException){return null;}
    }

    private static bool HasObjective(LocalCharacter character,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,LocalDungeonDeathCommand report,ILocalQuestCatalog quests)
    {
        bool questQualifying=LocalQuestDrops.HasSource(character,quests,run.Definition!.Id,report.ActorKey,3,run.Definition.Difficulty);
        ushort sourceQuest=LocalDungeonCombatRules.QuestForPassiveSource(run,room,report.ActorKey);
        foreach(ushort id in character.Gameplay.Quests.Active.Keys)
        {
            var quest=quests.Get(id);
            if(quest is not {Kind:LocalQuestKind.HuntEnemy}||quest.UnsupportedReason is not null
                ||!quest.DestinationDungeons.Contains(checked((int)run.Definition.Id)))continue;
            bool declaredQuest=quest.Client110Verified&&quest.Parent==0&&id==sourceQuest
                &&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests);
            bool standalone=declaredQuest||(LocalQuestsRules.IsStandalonePassiveObjective(quest)||LocalQuestsRules.IsDungeonStandaloneHuntPassive(quest))
                &&run.Definition.QuestConnections.Contains(quest.Id);
            var parent=quest.Parent==0?null:quests.Get(quest.Parent);
            if(!standalone&&(parent is not {Kind:LocalQuestKind.QuestClear,Subtype:2}
                ||!run.Definition.QuestConnections.Contains(quest.Parent)||!parent.Children.Contains(id)
                ||!character.Gameplay.Quests.Active.ContainsKey(parent.Id)))continue;
            try
            {
                if(!standalone)LocalQuestsRules.Remaining(character,assets,parent!,quests);
                LocalQuestsRules.Remaining(character,assets,quest,quests);
                var active=character.Gameplay.Quests.Active[id];
                for(int i=0;i<quest.Data.Length/5;i++)
                    if((quest.Data[5*i]==run.Definition.Id||declaredQuest&&quest.Data[5*i]==-1)
                        &&(quest.Data[5*i+1]==-1||quest.Data[5*i+1]==run.Definition.Difficulty)
                        &&quest.Data[5*i+2]==report.ActorKey&&quest.Data[5*i+3]==3&&active.Remaining[i]>0)
                        questQualifying=true;
            }
            catch(InvalidDataException){throw new InvalidDataException("Active passive task differs from its frozen resource objective");}
        }
        return questQualifying;
    }

    private static (LocalAssetsSnapshot Assets,LocalDungeonState Run) PlanEvent(LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalCharacter nextCharacter,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathCommand report,string key,string input,LocalQuestDropPlan questDrop,bool changed,
        ImmutableArray<LocalDungeonGroundDrop> ground,string dropHash,bool stone)
    {
        bool terminal=report.ActorKey==LocalDungeonCombatRules.PassiveTerminalCode(run);
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        uint? elapsed=terminal?(run.StartedAtTimestamp<=0||now<run.StartedAtTimestamp?0:
            (uint)Math.Min(uint.MaxValue,(now-run.StartedAtTimestamp)*1000d/System.Diagnostics.Stopwatch.Frequency)):null;
        var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],questDrop.Grants,new(),new(key,input,
            JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptResult(report.ActorKey,0,changed)
            {QuestDrop=questDrop.Receipt,Drops=ground,DropRuleHash=dropHash,ClearElapsedMilliseconds=elapsed})),nextCharacter);
        var nextRun=run with {DeadPassiveObjects=run.DeadPassiveObjects.Add((room.X,room.Y,report.ActorKey)),
            GroundDrops=run.GroundDrops.AddRange(ground.Select(drop=>new KeyValuePair<uint,LocalDungeonGroundDrop>(drop.ObjectKey,drop))),
            NextGroundSlot=stone?run.NextGroundSlot:checked(run.NextGroundSlot+ground.Length)};
        if(terminal)nextRun=nextRun with {DungeonCleared=true,ClearElapsedMilliseconds=elapsed!.Value,
            ClearedRooms=nextRun.ClearedRooms.Add((room.X,room.Y))};
        return (nextAssets,nextRun);
    }

    public static async ValueTask<CommandEffect> GrantLostLandBoxAsync(ILocalAssetsStore store,
        LocalDungeonDeathCommand report,LocalAccountSnapshot account,LocalAssetsSnapshot? assets,
        LocalDungeonState run,LocalDungeonRoom room,CancellationToken token,Func<uint,LocalItemTemplate?>? questItems,
        ILocalClient110GrowthCatalog? growth110)
    {
        ushort actor=checked((ushort)report.ActorKey);
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,
            account,assets,run,actor,Reason:reason));
        if(account.Selected is not {} character)return Reject("Lost Land box has no selected character");
        if(run.Definition is not {LostLandDropHash:var dropHash}||dropHash.Length!=64||!dropHash.All(Uri.IsHexDigit))
            return Reject("Lost Land box lacks frozen rule provenance");
        assets=await store.ReadAssetsAsync(account,assets,token);
        string key=LocalDungeonCombatRules.PassiveKey(run,room,actor);
        string input=LocalDungeonCombatRules.PassiveInput(account,run,room,report,true);
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            if(prior.Input!=input)return Reject("Lost Land box report conflicts with its committed input");
            var saved=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(prior.Result)
                ??throw new InvalidDataException("Committed Lost Land box receipt is absent");
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,account,assets,run,actor)
                {ProvenanceVersion=LocalDungeonCombatRules.PassiveDropVersion,PassiveObjectCode=actor,Drops=saved.Drops,DropRuleHash=saved.DropRuleHash});
        }
        var rewards=LocalLostLandObjectDrops.RollTables(run,room,actor,LocalLostLandObjectDrops.BoxTables(room),questItems);
        var ground=rewards.IsEmpty?[]:LocalDungeonDropRules.Freeze(run,room,actor,character.Id,rewards,passive:true,growth110:growth110);
        var result=new LocalDungeonPassiveDeathReceiptResult(actor,0,false){Drops=ground,DropRuleHash=dropHash};
        var nextRun=run with {DeadPassiveObjects=run.DeadPassiveObjects.Add((room.X,room.Y,actor)),
            GroundDrops=run.GroundDrops.AddRange(ground.Select(drop=>new KeyValuePair<uint,LocalDungeonGroundDrop>(drop.ObjectKey,drop))),
            NextGroundSlot=checked(run.NextGroundSlot+ground.Length)};
        var nextCharacter=LocalDungeonCheckpoint.Capture(character,nextRun);
        var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,input,JsonSerializer.Serialize(result)),nextCharacter);
        IPreparedLocalAssetsWrite write;
        try{write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);}
        catch(LocalEntryPersistenceException){return Reject("Lost Land box preparation rolled back");}
        catch(InvalidDataException error){return Reject(error.Message);}
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
            var accepted=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                write.ProposedAccount,write.ProposedAssets,nextRun,actor,Apply:true)
                {ProvenanceVersion=LocalDungeonCombatRules.PassiveDropVersion,PassiveObjectCode=actor,Drops=ground,DropRuleHash=dropHash});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,Reject("Lost Land box commit rolled back")));
        }
        catch(InvalidDataException error){write.Dispose();return Reject(error.Message);}
        catch{write.Dispose();throw;}
    }
}
