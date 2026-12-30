using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDungeonDropReward(uint Gold,LocalItemTemplate? Template=null,uint QualitySeed=0,ushort Durability=0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalSpecialTemplate? Artifact {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte Reinforcement {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte AmplificationType {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ushort AmplificationValue {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangGroundReward? Weiyang {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsGold=>Template is null&&Artifact is null&&Weiyang is null;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMythologyState? Mythology {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEpic110OptionState? Epic110Options {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? ExpiresAt {get;init;}
    // Zero retains the original one-item receipt grammar. Explicit counts are
    // validated against the item template so PVF-native stack quantities are
    // preserved without a server-owned quantity range.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint StackCount {get;init;}
    // A PVF [dungeon] / [dungeon item difficulty] stackable row is a Boss
    // ground reward. Keep its qualification explicit so it cannot be
    // confused with the separate Oculus weekly material policy or ordinary
    // monster-card quantities. Equipment rows use the ordinary one-item
    // ground shape because they need a quality seed and durability.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PvfDungeonReward {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public uint ItemCount=>StackCount==0?1:StackCount;
}
public interface ILocalDungeonDropCatalog
{
    string Hash { get; }
    ILocalDungeonLuckPolicy? LuckPolicy=>null;
    ILocalDungeonFirstHuntPolicy? FirstHuntPolicy=>null;
    ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster);
    LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character)
        =>new(Roll(run,actor,monster));
    LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character,LocalDungeonFirstHuntProof? firstHunt)
        =>Plan(run,actor,monster,character);
}
// Additional item-producing ground sources share the prepared monster's
// restriction. This does not govern quest grants or clear/card entitlements.
public interface ILocalDungeonItemDropRestrictionCatalog
{
    bool RestrictsItems(LocalDungeonMonster monster);
}
/// <summary>PVF object-drop channel.  It is separate from monster drops so a
/// passive-object report cannot be mistaken for a generated monster actor.
/// Implementations must return an empty array when the frozen room has no
/// native object source.</summary>
public interface ILocalDungeonObjectDropCatalog
{
    string Hash { get; }
    bool SupportsObject(LocalDungeonState run,LocalDungeonRoom room,uint objectCode)=>false;
    ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run,LocalDungeonRoom room,uint objectCode);
}
// A ground object is a frozen reward qualification. Inventory UID allocation belongs to the pickup transaction.
public sealed record LocalDungeonGroundDrop(uint ObjectKey,byte RoomX,byte RoomY,ushort MonsterActor,
    ushort OwnerActorKey,string DeathKey,LocalDungeonDropReward Reward)
{
    public ushort SceneSlot { get; init; }
}
public sealed record LocalDungeonPickupCommand(uint ObjectKey,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonPickupBatchCommand(ImmutableArray<LocalDungeonPickupCommand> Items) : SessionCommand;
public enum LocalDungeonPickupStatus { Accepted,Replay,Rejected }
public sealed record LocalDungeonPickupOutcome(LocalDungeonPickupStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,LocalDungeonGroundDrop? Drop=null,
    LocalAssetGrantResult? Granted=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<LocalAssetGrantResult> GrantedRows {get;init;}=[];
    public LocalSpecialAsset? SpecialGranted {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets,Run]:[];
}
// DeathInput/DeathResult are the original JSON in v1 and lowercase SHA-256 digests in v2.
public sealed record LocalDungeonPickupReceiptInput(string Version,string Account,Guid OwnerGuid,long Epoch,
    ushort Character,Guid RunId,uint Dungeon,byte Maze,uint MapId,LocalDungeonGroundDrop Drop,
    string DropRuleHash,string DeathInput,string DeathResult,string Body);
public sealed record LocalDungeonPickupReceiptResult(LocalDungeonGroundDrop Drop,ushort DestinationSlot);
public sealed record LocalDungeonPickupBatchOutcome(ImmutableArray<LocalDungeonPickupOutcome> Items,
    LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,LocalDungeonState Run,bool Apply=false) : IModuleOutcome
{
    public string Status=>Items.All(item=>item.Result==LocalDungeonPickupStatus.Rejected)?"Rejected":"PickupBatch";
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets,Run]:[];
}

public static class LocalDungeonDropRules
{
    public const int MaximumDropsPerDeath=16;
    public const string PickupVersion="local100-ground-pickup/v2";
    public const string LegacyPickupVersion="local100-ground-pickup/v1";
    public static uint ObjectKey(ushort actor,int index)
    {
        if(actor is <402 or ushort.MaxValue || index is <0 or >=MaximumDropsPerDeath)
            throw new InvalidDataException("Ground object identity is outside the generated actor space");
        return ((uint)actor<<16)|checked((uint)(index+1));
    }
    private static uint ObjectKey(LocalDungeonState run,ushort actor,int index)
    {
        uint key=ObjectKey(actor,index);
        // C43 echoes only this 32-bit key. Reserve a separate range in the low word for each
        // frozen party slot, retaining the actor in the high word for durable receipt lookup.
        return LocalOperationHopeAdmission.IsWeiyangPartyRun(run)
            ?key+(uint)(LocalOperationHopeAdmission.CardMember(run)*MaximumDropsPerDeath):key;
    }
    public static void ValidateReward(LocalDungeonDropReward reward)
    {
        if(reward is null)throw new InvalidDataException("Ground reward is absent");
        if(reward.Weiyang is not null||reward.Template is {} dedicated&&LocalWeiyangAssetRules.IsWeiyang(dedicated))
        {LocalWeiyangGroundRewards.ToGrant(reward);return;}
        if(!LocalItemAmplificationRules.Complete(reward.AmplificationType,reward.AmplificationValue)
            ||reward.AmplificationType!=0&&(reward.Reinforcement!=0||reward.Artifact is not null
                ||reward.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)))
            throw new InvalidDataException("Ground amplification requires a complete ordinary equipment result without random reinforcement");
        if(reward.Epic110Options is {} epicOpt && (reward.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            || (epicOpt.TransferredMask & ~0x3F) != 0))
            throw new InvalidDataException("Ground 110CN epic options require ordinary equipment and a valid transfer mask");
        if(reward.Reinforcement>31||reward.Reinforcement!=0&&(reward.Artifact is not null
            ||reward.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)))
            throw new InvalidDataException("Ground reinforcement requires a supported ordinary equipment core");
        if(reward.Artifact is {} artifact)
        {
            if(artifact.Kind!=LocalSpecialItemKind.PetArtifact||!LocalSpecialAssetsRules.ValidTemplate(artifact)
                ||artifact.ResourceExpiration is not null||artifact.RelativeLifetimeSeconds!=0||artifact.DailyDeletion||artifact.WeeklyDeletionDay is not null
                ||reward.Template is not null||reward.Gold!=0||reward.StackCount!=0||reward.PvfDungeonReward
                ||reward.Mythology is not null||reward.ExpiresAt is not null||reward.Durability!=artifact.MaximumDurability
                ||reward.QualitySeed is 0 or >=999999999)
                throw new InvalidDataException("Ground artifact lacks its complete permanent acquisition shape");
            return;
        }
        if(reward.Template is {} timed&&HasLifetime(timed)&&!TimedSource(reward))
            throw new InvalidDataException("Timed ground item requires the complete supported acquisition policy");
        if(reward.ExpiresAt is {} expiry&&(expiry is <=0 or >int.MaxValue
            ||!TimedSource(reward)||reward.Template!.ResourceExpiration is {} end&&expiry>end))
            throw new InvalidDataException("Ground expiration lacks its complete timed stackable source");
        if(reward.PvfDungeonReward)
        {
            if(reward.Gold!=0||reward.QualitySeed!=0||reward.Durability!=0||reward.Mythology is not null
                ||reward.StackCount==0||reward.Template is not {Kind:LocalItemKind.Stackable} pvfTemplate
                ||!LocalItemRules.ValidTemplate(pvfTemplate)||reward.StackCount>pvfTemplate.StackLimit)
                throw new InvalidDataException("PVF dungeon reward has an invalid stack or template");
            return;
        }
        if(reward.StackCount!=0)
        {
            if(reward.Gold!=0||reward.QualitySeed!=0||reward.Durability!=0||reward.Mythology is not null
                ||reward.Template is not {Kind:LocalItemKind.Stackable} stackable
                ||!LocalItemRules.ValidTemplate(stackable)||stackable.CashPackage||stackable.CashPackageReward
                ||stackable.PvfGiftItem||stackable.FateCollection
                ||reward.StackCount>stackable.StackLimit)
                throw new InvalidDataException("Explicit stack quantity lacks a supported ground policy");
            return;
        }
        if(reward.Template is null)
        {
            if(reward.Gold==0 || reward.QualitySeed!=0 || reward.Durability!=0)
                throw new InvalidDataException("Ground gold qualification is invalid");
            return;
        }
        var template=reward.Template;
        // A zero stack field is the native one-item grammar.  The old local
        // validator special-cased two awakening-material IDs here, which
        // rejected every other PVF stackable using the same wire shape.
        if(template.Kind==LocalItemKind.Stackable)
        {
            if(reward.Gold!=0||reward.QualitySeed!=0||reward.Durability!=0||reward.Mythology is not null
                ||!LocalItemRules.ValidTemplate(template)||template.CashPackage||template.CashPackageReward
                ||template.PvfGiftItem||template.FateCollection)
                throw new InvalidDataException("Stackable ground item has an invalid native shape");
            return;
        }
        if(reward.Gold!=0 || !LocalItemRules.ValidTemplate(template)||!LocalMythologyRules.Valid(template,reward.Mythology)
            || template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            || reward.Durability>template.MaximumDurability
            || reward.QualitySeed is 0 or >=999999999)
            throw new InvalidDataException("Ground item requires a complete supported ordinary reward");
    }
    public static bool HasLifetime(LocalItemTemplate template)=>template.ResourceExpiration is not null
        ||template.RelativeLifetimeSeconds>0||template.DailyDeletion||template.WeeklyDeletionDay is not null
        ||template.FatigueTimeMonthlyDeletion;
    private static bool TimedSource(LocalDungeonDropReward reward)=>reward.PvfDungeonReward
        &&reward.Template is {Kind:LocalItemKind.Stackable,PvfGiftItem:true} template&&HasLifetime(template)
        &&(!template.AccountCommonInventory||template is {TemplateId:490020105,WeeklyDeletionDay:4,
            ResourceExpiration:null,RelativeLifetimeSeconds:0,DailyDeletion:false,FatigueTimeMonthlyDeletion:false})
        &&!template.AccountAfterFirstTrade&&!template.CashPackage
        &&!template.CashPackageReward&&!template.FateCollection&&!template.PetConsumable;

    public static ImmutableArray<LocalDungeonGroundDrop> Freeze(LocalDungeonState run,LocalDungeonRoom room,
        ushort actor,ushort ownerActorKey,ImmutableArray<LocalDungeonDropReward> rewards,DateTimeOffset? now=null,bool passive=false,
        ILocalClient110GrowthCatalog? growth110=null,int monsterId=0,bool arbitratorBalancePity=false)
    {
        if(rewards.IsDefault || rewards.Length>MaximumDropsPerDeath || ownerActorKey is 0 or ushort.MaxValue)
            throw new InvalidDataException("Ground reward owner or capacity is invalid");
        var when=now??DateTimeOffset.UtcNow;
        var selected=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var candidate in rewards)
        {
            ValidateReward(candidate);var reward=candidate;
            if(TimedSource(reward))
            {
                // Freeze the acquisition deadline once with the death fact.
                // An expired selection is empty; never reroll its weight or
                // extend a stored deadline during pickup/replay/reconnect.
                if((reward.ExpiresAt??reward.Template!.ResourceExpiration) is {} expiry&&expiry<=when.ToUnixTimeSeconds())continue;
                reward=reward with {ExpiresAt=reward.ExpiresAt??LocalGiftBoxRules.Grant(reward.Template!,reward.ItemCount,when).Attributes.ExpiresAt};
            }
            selected.Add(reward);
        }
        if(run.NextGroundSlot<1 || (long)run.NextGroundSlot+selected.Count>ushort.MaxValue)
            throw new InvalidDataException("This run has exhausted its ground scene slots");
        string deathKey=passive?LocalDungeonCombatRules.PassiveKey(run,room,actor):LocalDungeonCombatRules.DeathKey(run,room,actor);
        return selected.Select((reward,index)=>
        {
            if(run.Definition?.Id==LocalWisdomRules.Dungeon&&reward.Template is {TemplateId:490020105,WeeklyDeletionDay:4} template)
                reward=reward with {ExpiresAt=reward.ExpiresAt??LocalGiftBoxRules.Grant(template,reward.ItemCount,now??DateTimeOffset.UtcNow).Attributes.ExpiresAt};
            if(growth110 is not null && reward.Epic110Options is null && run.Definition is {} dungeonDef
                && reward.Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} equipTpl)
            {
                bool isSeon110=equipTpl.MinimumLevel>=110;
                ulong RollDeterministic(ulong bound)
                {
                    if(bound<=1)return 0;
                    Span<byte> hash=stackalloc byte[32];
                    SHA256.HashData(Encoding.UTF8.GetBytes($"drop-opt110:{run.RunId:N}:{actor}:{index}:{equipTpl.TemplateId}:{reward.QualitySeed}"),hash);
                    return BinaryPrimitives.ReadUInt64LittleEndian(hash)%bound;
                }
                int rarityCode=growth110.InspectEquipmentRarity(equipTpl.TemplateId)??4;
                if(growth110.RollDungeonOptionLevel((int)dungeonDef.Id,dungeonDef.Difficulty,isSeon110,monsterId,rarityCode,arbitratorBalancePity,RollDeterministic) is {} rolledLv
                    && LocalClient110GrowthRules.BuildSeededOptions(equipTpl,growth110,rolledLv) is {} seeded)
                {
                    reward=reward with {Epic110Options=seeded};
                }
            }
            ValidateReward(reward);
            return new LocalDungeonGroundDrop(ObjectKey(run,actor,index),room.X,room.Y,actor,ownerActorKey,deathKey,reward)
                {SceneSlot=checked((ushort)(run.NextGroundSlot+index))};
        }).ToImmutableArray();
    }
    public static void ValidateDrops(LocalDungeonState run,LocalDungeonRoom room,ushort actor,ushort ownerActorKey,
        ImmutableArray<LocalDungeonGroundDrop> drops,bool passive=false)
    {
        if(drops.IsDefault || drops.Length>MaximumDropsPerDeath || ownerActorKey is 0 or ushort.MaxValue)
            throw new InvalidDataException("Committed ground reward collection is unavailable");
        string deathKey=passive?LocalDungeonCombatRules.PassiveKey(run,room,actor):LocalDungeonCombatRules.DeathKey(run,room,actor);
        var slots=new HashSet<ushort>();
        for(int i=0;i<drops.Length;i++)
        {
            var drop=drops[i];
            if(drop is null || drop.ObjectKey!=ObjectKey(run,actor,i) || drop.RoomX!=room.X || drop.RoomY!=room.Y
                || drop.MonsterActor!=actor || drop.OwnerActorKey!=ownerActorKey || drop.DeathKey!=deathKey
                || drop.SceneSlot is 0 or ushort.MaxValue || !slots.Add(drop.SceneSlot))
                throw new InvalidDataException("Committed ground object differs from its generated death qualification");
            ValidateReward(drop.Reward);
            if(TimedSource(drop.Reward)&&drop.Reward.ExpiresAt is null)
                throw new InvalidDataException("Committed timed ground item lacks its frozen deadline");
        }
    }
    internal sealed record GroundOrigin(ImmutableArray<LocalDungeonGroundDrop> Drops,string DropRuleHash,LocalRewardReceipt Receipt,
        int? GrandineBreaks=null);
    internal static bool ContainsGroundActor(LocalDungeonState run,LocalDungeonRoom room,ushort actor)
    {
        if(!room.PassiveObjectCodes.IsDefault&&room.PassiveObjectCodes.Contains((uint)actor))return true;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int index=actor-first;
        return index>=0&&index<room.Monsters.Length;
    }
    internal static LocalDungeonRoom ResolveGroundRoom(LocalDungeonState run,ushort actor)
    {
        var current=LocalDungeonStoryLayers.Room(run);
        var baseRoom=run.Room??run.Definition!.Start;
        if(baseRoom.CinematicLayer is not {} layer||!run.InitializedLayers.Contains((baseRoom.X,baseRoom.Y)))
            return current;
        if(ContainsGroundActor(run,current,actor))return current;
        var alternate=ReferenceEquals(current,layer)?baseRoom:layer;
        return ContainsGroundActor(run,alternate,actor)?alternate:current;
    }
    internal static GroundOrigin ReadCommittedGroundOrigin(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor)
    {
        if(!room.PassiveObjectCodes.IsDefault&&room.PassiveObjectCodes.Contains((uint)actor))
        {
            if(LocalGrandineStone.Applies(run,room,actor)&&LocalDungeonCombatRules.RepeatedQuestPassive(run,room,actor))
            {
                string key=LocalDungeonCombatRules.PassiveKey(run,room,actor);
                var reports=LocalDungeonReceiptHistory.ForPassive(assets.Receipts,key);
                if(reports.Count==0||reports.Count>room.PassiveObjectCodes.Count(code=>code==actor))
                    throw new InvalidDataException("No matching Grandine break history");
                GroundOrigin? origin=null;
                long previous=0;
                foreach(var receipt in reports.Values.OrderBy(r=>r.Revision))
                {
                    var fact=LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,actor,receipt.Key);
                    if(fact?.ProvenanceVersion!=LocalDungeonCombatRules.GrandineGroundVersion||receipt.Revision<=previous)
                        throw new InvalidDataException("Invalid Grandine break history");
                    previous=receipt.Revision;
                    origin??=new(fact.Drops,fact.DropRuleHash,receipt,reports.Count);
                }
                return origin!;
            }
            // The passive reader independently validates the complete source,
            // unique frozen room identity, version and any quest grants. Old
            // v1 drop keys were aliases; the actual authority is this receipt.
            var passive=LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,actor)
                ??throw new InvalidDataException("A committed passive ground source is missing");
            return new(passive.Drops,passive.DropRuleHash,assets.Receipts[LocalDungeonCombatRules.PassiveKey(run,room,actor)]);
        }
        var monster=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
        return new(monster.Drops,monster.DropRuleHash,assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)]);
    }
    public static bool BodyMatches(LocalDungeonPickupCommand command)=>!command.CompleteBody.IsDefault
        && command.CompleteBody.Length==20 && command.CompleteBody[4]==0
        && BinaryPrimitives.ReadUInt32LittleEndian(command.CompleteBody.AsSpan())==command.ObjectKey;
    public static string PickupKey(LocalDungeonState run,LocalDungeonRoom room,uint objectKey)
        =>$"dungeon-pickup:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}:{objectKey}";
    public static string PickupInput(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonGroundDrop drop,string dropRuleHash,LocalRewardReceipt deathReceipt,
        LocalDungeonPickupCommand command)=>JsonSerializer.Serialize(new LocalDungeonPickupReceiptInput(PickupVersion,
            account.Account,run.FactOwner,run.FactEpoch,account.Selected!.Id,run.RunId,run.Definition!.Id,
            run.Definition.MazeIndex,room.MapId,drop,dropRuleHash,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(deathReceipt.Input))),
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(deathReceipt.Result))),
            Convert.ToBase64String(command.CompleteBody.AsSpan())));
    public static string PickupInputLegacy(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonGroundDrop drop,string dropRuleHash,LocalRewardReceipt deathReceipt,
        LocalDungeonPickupCommand command)=>JsonSerializer.Serialize(new LocalDungeonPickupReceiptInput(LegacyPickupVersion,
            account.Account,run.FactOwner,run.FactEpoch,account.Selected!.Id,run.RunId,run.Definition!.Id,
            run.Definition.MazeIndex,room.MapId,drop,dropRuleHash,deathReceipt.Input,deathReceipt.Result,
            Convert.ToBase64String(command.CompleteBody.AsSpan())));
    public static string PickupReplayInput(LocalRewardReceipt prior,LocalAccountSnapshot account,LocalDungeonState run,
        LocalDungeonRoom room,LocalDungeonGroundDrop drop,string dropRuleHash,LocalRewardReceipt deathReceipt,
        LocalDungeonPickupCommand command)
    {
        string current=PickupInput(account,run,room,drop,dropRuleHash,deathReceipt,command);
        if(prior.Input==current)return current;
        string legacy=PickupInputLegacy(account,run,room,drop,dropRuleHash,deathReceipt,command);
        if(prior.Input==legacy)return legacy;
        throw new InvalidDataException("Pickup conflicts with its permanent complete-input receipt");
    }
    internal static LocalAssetGrantResult? ReadPickupReceipt(LocalRewardReceipt receipt,string key,string input,
        LocalDungeonGroundDrop drop,long revision)
    {
        if(receipt.Key!=key || receipt.Input!=input || receipt.Revision<=0 || receipt.Revision>revision)
            throw new InvalidDataException("Pickup conflicts with its permanent complete-input receipt");
        LocalDungeonPickupReceiptResult result;
        try{result=JsonSerializer.Deserialize<LocalDungeonPickupReceiptResult>(receipt.Result)
            ??throw new InvalidDataException("Pickup receipt result is absent");}
        catch(JsonException error){throw new InvalidDataException("Pickup receipt result is malformed",error);}
        if(result.Drop!=drop || receipt.Result!=JsonSerializer.Serialize(result) || receipt.Grants.IsDefault)
            throw new InvalidDataException("Pickup receipt differs from the frozen ground reward");
        if(drop.Reward.Artifact is {} artifact)
        {
            if(!receipt.Grants.IsEmpty||receipt.SpecialGrants.IsDefault||receipt.SpecialGrants.Length!=1)
                throw new InvalidDataException("Artifact pickup receipt lacks its special grant");
            var actual=receipt.SpecialGrants[0];
            LocalSpecialAssetsRules.Validate(new(receipt.SpecialGrants));
            var expected=LocalGiftSpecialRewards.Artifact(artifact,DateTimeOffset.UnixEpoch,drop.Reward.QualitySeed);
            var pending=new LocalSpecialAsset(Guid.Empty,artifact,7,result.DestinationSlot,expected.Attributes,
                expected.Core153,Artifact:expected.Artifact);
            if(actual.Template!=artifact||actual.Location!=7||actual.Slot!=result.DestinationSlot
                ||actual.Slot is <160 or >215||actual.Attributes.QualitySeed!=drop.Reward.QualitySeed
                ||actual.Attributes.Durability!=drop.Reward.Durability||actual.Attributes.ExpiresAt is not null
                ||actual.Attributes.Binding!=(artifact.InitialSealed?1:0)||!LocalSpecialReceiptRules.Matches([pending],receipt.SpecialGrants))
                throw new InvalidDataException("Artifact pickup receipt differs from its frozen ground source");
            return null;
        }
        if(!receipt.SpecialGrants.IsDefault)throw new InvalidDataException("Ordinary pickup contains a special grant");
        if(drop.Reward.Template is null)
        {
            if(result.DestinationSlot!=0 || !receipt.Grants.IsEmpty)
                throw new InvalidDataException("Gold pickup receipt contains an item grant");
            return null;
        }
        if(receipt.Grants.IsEmpty || receipt.Grants[0] is not {} granted || granted.Slot!=result.DestinationSlot
            ||receipt.Grants.Any(row=>row.InstanceId==Guid.Empty||row.TemplateId!=drop.Reward.Template.TemplateId
                ||row.Granted==0||!PickupDestination(drop.Reward.Template,row.Location,row.Slot,drop.Reward.Weiyang is not null))
            ||receipt.Grants.Select(row=>row.InstanceId).Distinct().Count()!=receipt.Grants.Length
            ||receipt.Grants.Select(row=>row.Slot).Distinct().Count()!=receipt.Grants.Length
            ||receipt.Grants.Aggregate(0UL,(sum,row)=>sum+row.Granted)!=drop.Reward.ItemCount)
            throw new InvalidDataException("Pickup receipt lacks its actual committed inventory identity");
        return granted;
    }
    // A common-inventory template also has an ordinary material range in the PVF.
    // That range cannot prove delivery into the account's actual inventory.
    private static bool PickupDestination(LocalItemTemplate template,byte location,ushort slot,bool weiyang)
        =>template.AccountCommonInventory
            ?location==LocalItemRules.CommonInventoryLocation&&slot<LocalItemRules.CommonInventorySlotCount
            :LocalMedalInventory.GrantDestination(template,location,slot)
                ||weiyang&&LocalWeiyangGroundRewards.GrantDestination(template,location,slot);
    // A death can pre-grant quest items (honey, quest receipts) in the same
    // transaction that freezes ordinary ground drops. Those grant rows only
    // fence the quest-item owner; an ordinary ground reward is still pickup
    // owned unless the exact ground template was already granted. Both source
    // readers validate the actual receipt key first, including the legacy
    // passive v1 alias whose drop row keeps the monster-style death key.
    public static bool DeathQualificationInvalid(LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonGroundDrop drop,LocalRewardReceipt deathReceipt,long assetsRevision)
        => deathReceipt.Revision>assetsRevision
            ||deathReceipt.Key!=drop.DeathKey
                &&deathReceipt.Key!=LocalDungeonCombatRules.PassiveKey(run,room,drop.MonsterActor)
            ||drop.Reward.Template is {} template&&!deathReceipt.Grants.IsDefault
                &&deathReceipt.Grants.Any(grant=>grant.TemplateId==template.TemplateId);
}
/// <summary>Consumes a committed ground qualification once through the same owner and actual asset transaction.</summary>
internal sealed class LocalWeiyangDungeonPickupExecutor(ILocalAssetsStore store,ICommandExecutor inner,TimeProvider? time=null,
    LocalWeiyangGroundRules? weiyang=null) : ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonPickupCommand pickup)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason)=>new("LocalDungeonPickup",
            new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Rejected,account,assets,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId) || !run.Current(account) || run.Phase!=LocalDungeonPhase.Ready
            || run.RunId==Guid.Empty || run.Death is not null || account.Selected is not {Gameplay.Initialized:true} character
            || character.Gameplay.Progression.Hp==0 || !LocalDungeonDropRules.BodyMatches(pickup))
            return Reject("Pickup requires a living current loaded player and complete native input");
        var room=LocalDungeonStoryLayers.Room(run);
        if(!run.InitializedRooms.Contains((room.X,room.Y)))return Reject("The pickup room was not confirmed loaded");
        try
        {
            string key=LocalDungeonDropRules.PickupKey(run,room,pickup.ObjectKey);
            // A first pickup may plan from the current owner's immutable
            // snapshot. PrepareDungeonPickup revalidates the durable owner,
            // revision, receipt and complete affected assets before granting anything. Replays
            // and absent objects still read the actual committed state first.
            if(assets is null||!assets.Current(account)||!run.GroundDrops.ContainsKey(pickup.ObjectKey)||assets.Receipts.ContainsKey(key))
                assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            LocalDungeonDropRules.GroundOrigin source;
            LocalDungeonGroundDrop? drop;
            LocalDungeonRoom originRoom;
            run.GroundDrops.TryGetValue(pickup.ObjectKey,out var boxDrop);
            if(boxDrop is null&&LocalNativeSpecialObjectDrops.Enabled(run.Definition)&&assets.Receipts.TryGetValue(key,out var claimedBox))
                boxDrop=LocalNativeSpecialObjectDrops.ReadClaimed(run,room,pickup.ObjectKey,claimedBox);
            if(boxDrop is not null&&LocalLostLandObjectDrops.IsBoxDrop(boxDrop))
            {
                if(LocalNativeSpecialObjectDrops.IsDrop(boxDrop))LocalNativeSpecialObjectDrops.ValidatePublished(run,room,boxDrop);
                if(boxDrop.RoomX!=room.X||boxDrop.RoomY!=room.Y)
                    return Reject("The object is not a reward of this room's committed ground source");
                if(run.Definition?.LostLandDropHash is not {Length:64} boxHash||!boxHash.All(Uri.IsHexDigit))
                    return Reject("The ground reward lacks frozen rule provenance");
                originRoom=room;
                source=new([boxDrop],boxHash,new(boxDrop.DeathKey,"lostland-box","planned",assets.Revision));
                drop=boxDrop;
            }
            else
            {
                ushort actor=checked((ushort)(pickup.ObjectKey>>16));
                originRoom=LocalDungeonDropRules.ResolveGroundRoom(run,actor);
                source=LocalDungeonDropRules.ReadCommittedGroundOrigin(account,assets,run,originRoom,actor);
                drop=source.Drops.SingleOrDefault(row=>row.ObjectKey==pickup.ObjectKey);
            }
            if(source.DropRuleHash is not {Length:64} || !source.DropRuleHash.All(Uri.IsHexDigit))
                return Reject("The ground reward lacks frozen rule provenance");
            if(drop is null)return Reject("The object is not a reward of this room's committed ground source");
            // Both source readers validate their actual permanent receipt and
            // quest-grant proof. Such prior grants do not consume ground loot;
            // only an untrusted revision or the same already-granted template
            // fences this ordinary ground reward.
            if(LocalDungeonDropRules.DeathQualificationInvalid(run,originRoom,drop,source.Receipt,assets.Revision))
                return Reject("The death reward qualification has an invalid committed revision or grant");
            string input=LocalDungeonDropRules.PickupInput(account,run,originRoom,drop,source.DropRuleHash,source.Receipt,pickup);
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                input=LocalDungeonDropRules.PickupReplayInput(prior,account,run,originRoom,drop,source.DropRuleHash,source.Receipt,pickup);
                var granted=LocalDungeonDropRules.ReadPickupReceipt(prior,key,input,drop,assets.Revision);
                if(run.GroundDrops.TryGetValue(pickup.ObjectKey,out var remaining) && remaining!=drop)
                    return Reject("The published ground object conflicts with its committed source");
                // Historical grants only describe the original result; publish no old snapshot or new asset increment.
                return new("LocalDungeonPickup",new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Replay,
                    account,assets,run,drop,granted){GrantedRows=prior.Grants,
                        SpecialGranted=prior.SpecialGrants.IsDefault?null:prior.SpecialGrants.Single()});
            }
            if(!run.GroundDrops.TryGetValue(pickup.ObjectKey,out var current) || current!=drop)
                return Reject("The current ground object is absent or differs from its permanent death receipt");
            var raw=LocalMythologyRules.Raw(drop.Reward.Mythology);
            if(drop.Reward.ExpiresAt is {} expiry)
            {
                if(expiry<=_time.GetUtcNow().ToUnixTimeSeconds())return Reject("The frozen ground item has expired");
                raw=raw.IsDefault?new byte[119].ToImmutableArray():raw;
                var core=raw.ToArray();BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)expiry));raw=core.ToImmutableArray();
            }
            if(drop.Reward.Template?.InitialSealed==true)
                raw=(raw.IsDefault?ImmutableArray.CreateRange(new byte[119]):raw).SetItem(13,1);
            if(drop.Reward.Reinforcement!=0)
                raw=(raw.IsDefault?ImmutableArray.CreateRange(new byte[119]):raw).SetItem(10,drop.Reward.Reinforcement);
            if(drop.Reward.AmplificationType!=0)
            {
                var core=raw.IsDefault?new byte[119]:raw.ToArray();
                core[19]=LocalItemAmplificationRules.VisibleType(drop.Reward.AmplificationType);
                BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(20),LocalItemAmplificationRules.VisibleValue(
                    drop.Reward.AmplificationType,drop.Reward.AmplificationValue));raw=core.ToImmutableArray();
            }
            ImmutableArray<LocalAssetGrant> grants=drop.Reward.Template is {} template
                ?[new(template,drop.Reward.ItemCount,new(drop.Reward.QualitySeed,drop.Reward.Durability,Reinforcement:drop.Reward.Reinforcement,
                    AmplificationType:drop.Reward.AmplificationType,AmplificationValue:drop.Reward.AmplificationValue,
                    Binding:template.InitialSealed?(byte)1:(byte)0,ExpiresAt:drop.Reward.ExpiresAt){Mythology=drop.Reward.Mythology,Epic110Options=drop.Reward.Epic110Options,InitialAmplification=drop.Reward.AmplificationType!=0},
                    raw)]:[];
            if(drop.Reward.Weiyang is not null)grants=[LocalWeiyangGroundRewards.ToGrant(drop.Reward)];
            var next=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:drop.Reward.Gold),preferQuickSlots:false);
            ushort slot=grants.IsEmpty?(ushort)0:LocalAssetMutations.Granted(assets,next)[0].Slot;
            ImmutableArray<LocalSpecialAsset> special=default;
            var nextCharacter=character;
            if(drop.Reward.Artifact is {} artifact)
            {
                var gift=LocalGiftSpecialRewards.Artifact(artifact,_time.GetUtcNow(),drop.Reward.QualitySeed);
                var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[gift]);
                special=profile.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
                if(special.Length!=1)throw new InvalidDataException("Artifact pickup must create exactly one complete instance");
                slot=special[0].Slot;nextCharacter=character with {Gameplay=profile};
            }
            string result=JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(drop,slot));
            next=LocalAssetMutations.PlanChange(account,next,[],[],new(),new LocalRewardReceipt(key,input,result){SpecialGrants=special});
            var nextRun=run with {GroundDrops=run.GroundDrops.Remove(pickup.ObjectKey)};
            nextCharacter=LocalDungeonCheckpoint.Capture(nextCharacter,nextRun);
            var write=drop.Reward.Weiyang is null
                ?await store.PrepareDungeonPickupAsync(account,assets,nextCharacter,next,token)
                :await store.PrepareWeiyangPickupAsync(account,assets,nextCharacter,next,new(run,pickup),
                    weiyang??throw new InvalidDataException("Weiyang pickup validation service is unavailable"),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,next);
                var granted=LocalDungeonDropRules.ReadPickupReceipt(write.ProposedAssets.Receipts[key],key,input,drop,write.ProposedAssets.Revision);
                var success=new CommandEffect("LocalDungeonPickup",new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Accepted,
                    write.ProposedAccount,write.ProposedAssets,nextRun,drop,granted,true)
                    {GrantedRows=write.ProposedAssets.Receipts[key].Grants,
                        SpecialGranted=write.ProposedAssets.Receipts[key].SpecialGrants.IsDefault?null:write.ProposedAssets.Receipts[key].SpecialGrants.Single()});
                return new("LocalDungeonPickup",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Pickup commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Pickup account owner or revision is stale");}
        catch(LocalEntryPersistenceException error){return Reject("Pickup persistence rolled back: "+error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(OverflowException){return Reject("Pickup wallet or quantity exceeds its capacity");}
    }
}
