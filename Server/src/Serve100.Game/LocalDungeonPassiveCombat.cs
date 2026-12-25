using System.Buffers.Binary;
using System.Collections.Immutable;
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

public static partial class LocalDungeonCombatRules
{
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
    // The altar's native death follows the last monster and settlement entry.
    // This exception records only its task fact; combat and settlement stay frozen.
    public static bool IsSettlementAltar(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>code==69268&&SupportedWidePassive(run,room,code);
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
            ||!frozen.PassiveObjectCodes.SequenceEqual(room.PassiveObjectCodes))return false;
        // Passive template identities share the native U16 notice field with
        // generated monster actors. Ambiguous keys cannot mint either fact.
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        return code<first||(ulong)code>=(ulong)first+(uint)(room.Monsters.Length+room.Companions.Length);
    }
    public static string PassiveInput(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathCommand report,bool nativeObject=false)=>JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptInput(
            Source,PassiveSourceVersion(report.ActorKey,nativeObject),account.Account,run.FactOwner,run.FactEpoch,account.Selected!.Id,run.RunId,
            run.Definition!.Id,run.Definition.MazeIndex,room.X,room.Y,room.MapId,room.PassiveObjectCodes.IndexOf(report.ActorKey),
            report.ActorKey,run.Definition.ResourceHash,1,39,Convert.ToBase64String(report.CompleteBody.AsSpan())));
    public static LocalDungeonCombatOutcome? ReadCommittedPassiveDeath(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,uint code)
    {
        bool repeated=RepeatedQuestPassive(run,room,code);
        string baseKey=PassiveKey(run,room,code);
        // 同码多实例（3519 根特外围铁笼、3455 蚂蚁窝）每次放置各自提交一条事件，
        // 收据 key 带实例摘要后缀；读取时按前缀匹配到那一条。
        string? key=repeated
            ?LocalDungeonReceiptHistory.ForPassive(assets.Receipts,baseKey).Keys.FirstOrDefault()
            :baseKey;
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
            bool nativeObject=input.Version==PassiveDropVersion;
            if(nativeObject&&(code>=ushort.MaxValue||result.DropRuleHash.Length!=64))
                throw new InvalidDataException("Native passive drop version lacks its frozen source");
            if(report.ActorKey!=code||!PassiveBodyMatches(report)||PassiveInput(account,run,room,report,nativeObject)!=receipt.Input
                ||result.Actor!=code||result.ExperienceAward!=0||!result.QuestChanged&&result.QuestDrop is null
                    &&result.Drops.IsEmpty&&result.DropRuleHash.Length==0
                ||result.Drops.IsDefault||result.DropRuleHash.Length!=0&&(result.DropRuleHash.Length!=64||!result.DropRuleHash.All(Uri.IsHexDigit))
                ||!result.Drops.IsEmpty&&result.DropRuleHash.Length!=64
                ||run.Definition!.ResourceHash.Length!=64||!run.Definition.ResourceHash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Committed passive input/result differs from the frozen room");
            if(!result.Drops.IsEmpty&&code>=ushort.MaxValue)
                throw new InvalidDataException("Wide passive object cannot carry a U16 ground reward identity");
            if(!result.Drops.IsEmpty)
            {
                LocalDungeonDropRules.ValidateDrops(run,room,checked((ushort)code),account.Selected!.Id,result.Drops,passive:nativeObject);
            }
            LocalQuestDrops.ValidateReceipt(result.QuestDrop,receipt,run,key,code,3);
            return new(LocalDungeonCombatStatus.Replay,account,assets,run,code<ushort.MaxValue?(ushort)code:(ushort)0)
                {ProvenanceVersion=input.Version,PassiveObjectCode=code,QuestItemsChanged=!receipt.Grants.IsEmpty,
                    Drops=result.Drops,DropRuleHash=result.DropRuleHash};
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Committed passive receipt is malformed",error);}
    }
}

// A template code is not a connection-unique monster actor. This narrowly
// delegated event requires a unique current-room PVF object and an active
// matching task. It neither clears rooms nor awards monster experience/drops.
internal static class LocalDungeonPassiveCombat
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,ILocalQuestCatalog quests,
        LocalDungeonDeathCommand report,LocalAccountSnapshot account,LocalAssetsSnapshot? assets,
        LocalDungeonState run,LocalDungeonRoom room,CancellationToken token,Func<uint,LocalItemTemplate?>? questItems=null,
        bool enableServerQuestDropRolls=true,ILocalDungeonObjectDropCatalog? objectDrops=null,ILocalClient110GrowthCatalog? growth110=null)
    {
        bool duplicateHunt=room.PassiveObjectCodes.Count(code=>code==report.ActorKey)>1
            &&LocalQuestsRules.IsActiveHuntPassiveTarget(account,quests,run,report.ActorKey);
        // U32 宽被动任务目标（5947 全蚀市场奴隶）同一房间可能有多个放置：仍要求宽被动
        // 白名单与冻结房间，但不再强制唯一；重复放置走带正文摘要的独立收据逐只计数。
        if(report.ActorKey>=ushort.MaxValue&&(!LocalDungeonCombatRules.SupportedWidePassive(run,room,report.ActorKey)
            ||room.PassiveObjectCodes.Count(code=>code==report.ActorKey)!=1&&!duplicateHunt))
            return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,assets,run,
                Reason:"Wide passive object has no supported unique scene source"));
        if(room.PassiveObjectCodes.Count(code=>code==report.ActorKey)>1&&!duplicateHunt)
            return await LocalDungeonPassiveQuestDrops.ExecuteAsync(store,quests,report,account,assets,run,room,token,questItems,
                enableServerQuestDropRolls);
        ushort actor=report.ActorKey<ushort.MaxValue?(ushort)report.ActorKey:(ushort)0;
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",new LocalDungeonCombatOutcome(
            LocalDungeonCombatStatus.Rejected,account,assets,run,actor,Reason:reason)
            {ProvenanceVersion=LocalDungeonCombatRules.PassiveVersion});
        // 同码多实例的任务目标（如 3455 蚂蚁窝两个 18568）用重复行形状校验，
        // 仍然要求冻结房间完全一致；其它重复实例继续走房间模板掉落路径。
        bool frozenUnique=duplicateHunt?LocalDungeonCombatRules.RepeatedQuestPassive(run,room,report.ActorKey)
            :LocalDungeonCombatRules.UniquePassive(run,room,report.ActorKey);
        if(!LocalDungeonCombatRules.PassiveBodyMatches(report)||!frozenUnique
            ||run.Definition!.ResourceHash.Length!=64||!run.Definition.ResourceHash.All(Uri.IsHexDigit))
            return Reject("Passive identity, attribution or frozen room provenance is invalid");
        assets=await store.ReadAssetsAsync(account,assets,token);
        string baseKey=LocalDungeonCombatRules.PassiveKey(run,room,report.ActorKey);
        int placements=room.PassiveObjectCodes.Count(code=>code==report.ActorKey);
        // 同码多实例（3519 铁笼、3455 蚂蚁窝）在 actor 码上无法区分，但原生报告正文
        // 带唯一实例尾巴；用它的摘要做 key 后缀，让每个放置各提交一条持久事件。
        string key=duplicateHunt
            ?baseKey+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(report.CompleteBody.AsSpan()))
            :baseKey;
        if(assets.Receipts.TryGetValue(key,out var prior))
        {
            try
            {
                var replay=LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,report.ActorKey);
                if(replay is null)return Reject("Committed passive event is absent");
                string repeated=LocalDungeonCombatRules.PassiveInput(account,run,room,report,
                    replay.ProvenanceVersion==LocalDungeonCombatRules.PassiveDropVersion);
                return prior.Input!=repeated?Reject("Passive report conflicts with its complete permanent input"):new("LocalDungeonCombat",replay);
            }
            catch(InvalidDataException error){return Reject(error.Message);}
        }
        // 同码多实例按房间放置数封顶：每个放置一条收据，到顶即视为消耗完。
        bool consumed=duplicateHunt
            ?LocalDungeonReceiptHistory.ForPassive(assets.Receipts,baseKey).Count>=placements
            :run.DeadPassiveObjects.Contains((room.X,room.Y,report.ActorKey));
        if(run.DungeonCleared&&!LocalDungeonCombatRules.IsSettlementAltar(run,room,report.ActorKey)||consumed)
            return Reject("The passive event is already consumed or the run is complete");
        var character=account.Selected!;
        bool managedMaterial=LocalNativeSpecialObjectDrops.Owns(run,room,report.ActorKey);
        bool lostLand=run.Definition!.Id==4000&&LocalLostLandObjectDrops.Owns(room,report.ActorKey);
        bool nativeObject=lostLand||!managedMaterial&&objectDrops?.SupportsObject(run,room,report.ActorKey)==true;
        string input=LocalDungeonCombatRules.PassiveInput(account,run,room,report,nativeObject);
        // 遗忘之地宝箱使用副本自己的晶石表。它和普通物件的金币/装备通道不是同一次抽取。
        ImmutableArray<LocalDungeonDropReward> objectRewards=lostLand
            ?LocalLostLandObjectDrops.Roll(run,room,report.ActorKey,questItems)
            :nativeObject?objectDrops!.RollObject(run,room,report.ActorKey):[];
        bool questQualifying=LocalQuestDrops.HasSource(character,quests,run.Definition.Id,report.ActorKey,3,run.Definition.Difficulty);
        bool qualifying=nativeObject||questQualifying;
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
                        questQualifying=qualifying=true;
            }
            catch(InvalidDataException){return Reject("Active passive task differs from its frozen resource objective");}
        }
        if(!qualifying)return Reject("The current task maze has no active matching passive objective or native object drop source");
        var nextCharacter=questQualifying
            ?LocalQuestsRules.AdvanceDungeon(character,assets,new(key,checked((int)run.Definition.Id),
                LocalQuestDungeonEventKind.MonsterKilled,checked((int)report.ActorKey),3,room.MapId,run.Definition.Difficulty),quests)
            :character;
        LocalQuestDropPlan questDrop;LocalAssetsSnapshot nextAssets;ImmutableArray<LocalDungeonGroundDrop> ground=[];LocalDungeonState nextRun;string dropHash="";
        try
        {
            questDrop=enableServerQuestDropRolls&&questQualifying
                ?LocalQuestDrops.Plan(account,assets,run,key,report.ActorKey,3,quests,questItems)
                :new([],null);
            bool changed=!LocalItemRules.SameProfile(character.Gameplay,nextCharacter.Gameplay)||!questDrop.Grants.IsEmpty;
            if(!objectRewards.IsEmpty)
                ground=LocalDungeonDropRules.Freeze(run,room,checked((ushort)report.ActorKey),character.Id,objectRewards,passive:true,growth110:growth110);
            if(!changed&&ground.IsEmpty&&questDrop.Receipt is null&&!nativeObject)return Reject("The passive event cannot advance an active objective");
            dropHash=lostLand?run.Definition.LostLandDropHash:nativeObject?objectDrops?.Hash??"":ground.IsEmpty?"":objectDrops?.Hash??"";
            if((nativeObject||!ground.IsEmpty)&&(dropHash.Length!=64||!dropHash.All(Uri.IsHexDigit)))return Reject("Native object reward lacks frozen rule provenance");
            bool terminal=report.ActorKey==LocalDungeonCombatRules.PassiveTerminalCode(run);
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            uint? elapsed=terminal?(run.StartedAtTimestamp<=0||now<run.StartedAtTimestamp?0:
                (uint)Math.Min(uint.MaxValue,(now-run.StartedAtTimestamp)*1000d/System.Diagnostics.Stopwatch.Frequency)):null;
            nextAssets=LocalAssetMutations.PlanChange(account,assets,[],questDrop.Grants,new(),new(key,input,
                JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptResult(report.ActorKey,0,changed)
                {QuestDrop=questDrop.Receipt,Drops=ground,DropRuleHash=dropHash,ClearElapsedMilliseconds=elapsed})),nextCharacter);
            nextRun=run with {DeadPassiveObjects=run.DeadPassiveObjects.Add((room.X,room.Y,report.ActorKey)),
                GroundDrops=run.GroundDrops.AddRange(ground.Select(drop=>new KeyValuePair<uint,LocalDungeonGroundDrop>(drop.ObjectKey,drop))),
                NextGroundSlot=checked(run.NextGroundSlot+ground.Length)};
            if(terminal)nextRun=nextRun with {DungeonCleared=true,ClearElapsedMilliseconds=elapsed!.Value,
                ClearedRooms=nextRun.ClearedRooms.Add((room.X,room.Y))};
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
                {ProvenanceVersion=LocalDungeonCombatRules.PassiveSourceVersion(report.ActorKey,nativeObject),PassiveObjectCode=report.ActorKey,
                    QuestItemsChanged=!questDrop.Grants.IsEmpty,Drops=ground,DropRuleHash=dropHash});
            return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,Reject("Passive commit rolled back")));
        }
        catch(InvalidDataException error){write.Dispose();return Reject(error.Message);}
        catch{write.Dispose();throw;}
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
