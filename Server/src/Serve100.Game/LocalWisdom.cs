using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Serve100.Game;

// Base trigger rates remain an explicit compatibility policy. Neither the
// support-drop 20/50 pair nor the item weights prove original server rates.
public sealed record LocalWisdomReward(string Policy,string Hash,uint Outcome,byte Pool,LocalDungeonDropReward? Reward)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PillarRewards {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonDropReward? ExtraEpic {get;init;}
    public ImmutableArray<LocalDungeonDropReward> NormalMaterials {get;init;}=[];
    public ImmutableArray<LocalDungeonDropReward> AdventureMaterials {get;init;}=[];
}
public interface ILocalWisdomEquipmentCatalog
{
    string Hash {get;}
    LocalWisdomReward Plan(uint seed);
    LocalWisdomReward Plan(uint seed,bool potionBoost);
    LocalWisdomReward PlanForMember(uint seed,ushort characterId);
}
public sealed record LocalWisdomMaterial(uint Item,string ResourceHash);
public sealed record LocalWisdomEntryInput(string Policy,Guid Owner,long Epoch,ushort Character,Guid Run,uint Dungeon,
    string ResourceHash,uint Variant,byte Difficulty,uint TicketCount,uint Seed,LocalWisdomReward Reward,ImmutableArray<LocalAssetDebit> Debits)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalWisdomMaterial> Materials {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWisdomBuffPotionDebit? Potion {get;init;}
}
public sealed record LocalWisdomPass(uint Item,uint Count);
public static partial class LocalWisdomRules
{
    public const uint Dungeon=100000151,Ticket=10312874;
    public const int Gate=182;
    public const int Client110Gate=350;
    public static bool SupportedGate(int gate)=>gate is Gate or Client110Gate;
    public const string Policy="Wisdom/explicit-replica-equipment-and-material-reference;not-native-probability/v1";
    public const string LegacyBoostedPolicy="Wisdom/guaranteed-epic-plus-half-mythic/v2";
    public const string BoostedPolicy="Wisdom/epic30-mythic1/v3";
    public const string PotionPolicy="Wisdom/epic60-mythic1;buff1301/v4";
    public const uint BonusMythic=10_000,CurrentEpic=300_000;
    public static byte BoostedPool(uint outcome)=>outcome>=Denominator?throw new InvalidDataException("Wisdom draw exceeds its bound"):
        outcome<BonusMythic?(byte)3:outcome<BonusMythic+CurrentEpic?(byte)2:(byte)0;
    public static byte PotionPool(uint outcome)=>outcome>=Denominator?throw new InvalidDataException("Wisdom draw exceeds its bound"):
        outcome<BonusMythic?(byte)3:outcome<BonusMythic+CurrentEpic*2?(byte)2:(byte)0;
    private static byte LegacyBoostedPool(uint outcome)=>outcome>=Denominator?throw new InvalidDataException("Wisdom draw exceeds its bound"):outcome<500_000?(byte)3:(byte)2;
    public const string RewardsUnavailable="智慧引导掉落资源不可用，当前禁止入场，不会扣除门票和疲劳。";
    public const uint Denominator=1_000_000,Mythic=600,Epic=100_000,Product=1_000;
    public static byte Pool(uint outcome)=>outcome>=Denominator?throw new InvalidDataException("Wisdom draw exceeds its bound"):
        outcome<Mythic?(byte)3:outcome<Mythic+Epic?(byte)2:outcome<Mythic+Epic+Product?(byte)1:(byte)0;
    public static bool Same(LocalWisdomReward a,LocalWisdomReward b)=>a.Policy==b.Policy&&a.Hash==b.Hash&&a.Outcome==b.Outcome
        &&a.Pool==b.Pool&&a.Reward==b.Reward&&a.ExtraEpic==b.ExtraEpic&&a.PillarRewards==b.PillarRewards&&a.NormalMaterials.SequenceEqual(b.NormalMaterials)&&a.AdventureMaterials.SequenceEqual(b.AdventureMaterials);
    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||run.Definition?.Id!=Dungeon||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared
            ||run.Death is not null&&!LocalGuildPartyDungeonCombatRules.DefeatedMember(account,assets,run)
            ||run.Room is not {} room||!LocalDungeonCombatRules.RoomCleared(run,room))throw new InvalidDataException("Wisdom has no committed clear");
        RequireEntry(assets,run);
        ushort first=LocalDungeonNavigation.ActorBase(run),boss=0;bool clear=false;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            ushort actor=checked((ushort)(first+i));
            clear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).DungeonCleared;
            if(room.Monsters[i].HellPhase==3)boss=actor;
        }
        if(!clear||boss==0)throw new InvalidDataException("Wisdom clear is absent from its retained pillar death receipts");
        return boss;
    }
    public static string EntryKey(Guid run)=>$"wisdom-entry:{run:N}";

    // The memo owns its parsed input. Still compare it to the current run and
    // definition on every use. An old receipt cannot authorize a different run,
    // and an old definition does not keep the parsed receipt alive.
    private sealed record EntryPayload(LocalRewardReceipt Receipt,LocalWisdomEntryInput Input);
    private static readonly ConditionalWeakTable<LocalDungeonDefinition,EntryPayload> EntryPayloads=new();

    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!assets.Receipts.TryGetValue(EntryKey(run.RunId),out var receipt)||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Wisdom has no committed admission");
        _=ReadEntry(receipt,run,retainPayload:true);
    }

    private static LocalWisdomEntryInput ReadEntry(LocalRewardReceipt receipt,LocalDungeonState run,bool retainPayload=false)
    {
        if(run.Definition is not {Id:Dungeon,WisdomReward:{} reward} definition||receipt.Key!=EntryKey(run.RunId)||receipt.Result!="admitted")
            throw new InvalidDataException("Wisdom admission does not match the run");
        var payload=retainPayload&&EntryPayloads.TryGetValue(definition,out var retained)&&ReferenceEquals(retained.Receipt,receipt)?retained:null;
        var input=payload?.Input??JsonSerializer.Deserialize<LocalWisdomEntryInput>(receipt.Input)
            ??throw new InvalidDataException("Wisdom admission input is absent");
        ValidateMaterials(definition.WisdomMaterials);
        if(input.Policy!=reward.Policy||input.Owner!=run.Owner||input.Epoch!=run.Epoch||input.Character!=run.CharacterId||input.Run!=run.RunId
            ||input.Dungeon!=Dungeon||input.ResourceHash!=definition.ResourceHash||input.Variant!=definition.ResourceVariant
            ||input.Difficulty!=definition.Difficulty||input.TicketCount!=definition.EntryTicketCount||input.Seed!=run.Seed
            ||JsonSerializer.Serialize(input.Reward)!=JsonSerializer.Serialize(reward)||input.Debits.IsDefaultOrEmpty
            ||input.Debits.Select(row=>row.InstanceId).Distinct().Count()!=input.Debits.Length
            ||!(input.Materials.IsDefault?ImmutableArray<LocalWisdomMaterial>.Empty:input.Materials)
                .SequenceEqual(definition.WisdomMaterials.IsDefault?ImmutableArray<LocalWisdomMaterial>.Empty:definition.WisdomMaterials)
            ||input.Debits.Any(row=>row.Count==0||row.Expected is not {} item||row.InstanceId==Guid.Empty||row.InstanceId!=item.InstanceId
                ||item.Location!=0||item.Template.Kind!=LocalItemKind.Stackable||item.Attributes.Locked||row.Count>item.Count))
            throw new InvalidDataException("Wisdom admission differs from its retained run and ticket cost");
        uint itemId=input.Debits[0].Expected!.Template.TemplateId;
        bool stones=input.Debits.All(row=>Stone(row.Expected!.Template.TemplateId,definition.WisdomMaterials,definition.ExtraWisdomMaterialIds));
        uint count=stones?input.TicketCount:definition.WisdomPasses.SingleOrDefault(pass=>pass.Item==itemId)?.Count??0;
        if(count==0||!stones&&input.Debits.Any(row=>row.Expected!.Template.TemplateId!=itemId)||input.Debits.Sum(row=>(long)row.Count)!=count)
            throw new InvalidDataException("Wisdom admission has an unsupported stone or native pass debit");
        if(reward.Policy==PotionPolicy)
        {
            if(run.PartyMemberCount!=1||run.SharedPartyGeneration!=Guid.Empty
                ||input.Potion is not {Before:>=1 and <=LocalWisdomBuffPotionRules.Entries} potion
                ||potion.After!=potion.Before-1||!LocalWisdomBuffPotionRules.ValidDeadline(potion.SourceTemplate,potion.ResetAt))
                throw new InvalidDataException("Wisdom buff reward lacks its committed entry debit");
        }
        else if(input.Potion is not null)throw new InvalidDataException("Unboosted Wisdom cannot consume a buff entry");
        if(retainPayload&&payload is null)EntryPayloads.AddOrUpdate(definition,new(receipt,input));
        return input;
    }
    public static void Validate(LocalWisdomReward reward)
    {
        // Old admissions retain their original threshold and complete rewards;
        // changing the current selector must never reinterpret a saved v2 draw.
        if(reward.Policy is not (Policy or LegacyBoostedPolicy or BoostedPolicy or PotionPolicy)||reward.Hash.Length!=64||!reward.Hash.All(Uri.IsHexDigit)
            ||reward.Pool!=(reward.Policy==PotionPolicy?PotionPool(reward.Outcome):reward.Policy==BoostedPolicy?BoostedPool(reward.Outcome):reward.Policy==LegacyBoostedPolicy?LegacyBoostedPool(reward.Outcome):Pool(reward.Outcome))
            ||(reward.Pool==0)!=(reward.Reward is null))throw new InvalidDataException("Wisdom reward lacks its frozen probability source");
        if(reward.Reward is {} item)
        {
            LocalDungeonDropRules.ValidateReward(item);
            if(item.Gold!=0||item.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||(reward.Pool==3)!=(item.Mythology is not null))throw new InvalidDataException("Wisdom equipment pool and rarity differ");
        }
        if((reward.Policy==LegacyBoostedPolicy&&reward.Pool==3)!=(reward.ExtraEpic is not null))
            throw new InvalidDataException("Wisdom guaranteed epic is missing or unexpected");
        if(reward.ExtraEpic is {} epic)
        {
            LocalDungeonDropRules.ValidateReward(epic);
            if(epic.Gold!=0||epic.Mythology is not null||epic.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                throw new InvalidDataException("Wisdom extra epic is invalid");
        }
        if(reward.NormalMaterials.IsDefault||reward.AdventureMaterials.IsDefault||reward.NormalMaterials.Length>6||reward.AdventureMaterials.Length>6)
            throw new InvalidDataException("Wisdom material plan is incomplete");
        foreach(var material in reward.NormalMaterials.Concat(reward.AdventureMaterials))LocalDungeonDropRules.ValidateReward(material);
    }
    public static ImmutableArray<LocalAssetDebit> EntryDebits(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes=default,
        ImmutableArray<LocalWisdomMaterial> materials=default,ImmutableArray<uint> extraMaterials=default)
        =>TryEntryDebits(assets,count,passes,out var debits,materials,extraMaterials)?debits:throw new InvalidDataException("Not enough time guide stones for Wisdom entry");
    public static bool TryEntryDebits(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes,out ImmutableArray<LocalAssetDebit> debits,
        ImmutableArray<LocalWisdomMaterial> materials=default,ImmutableArray<uint> extraMaterials=default)
        =>TryEntryDebitsAt(assets,count,passes,out debits,materials,extraMaterials,DateTimeOffset.UtcNow);
    internal static bool TryEntryDebitsAt(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes,out ImmutableArray<LocalAssetDebit> debits,
        ImmutableArray<LocalWisdomMaterial> materials,ImmutableArray<uint> extraMaterials,DateTimeOffset when)
    {
        if(count==0)throw new InvalidDataException("Wisdom ticket cost is absent");
        ValidateMaterials(materials);
        long now=when.ToUnixTimeSeconds();
        var rows=LocalItemRules.All(assets);
        if(!passes.IsDefaultOrEmpty)
        {
            LocalItemAsset? bestPass=null;uint bestCount=0;
            (int HasExp,long ExpAt,int PassIdx,ushort Slot) bestKey=default;
            for(int idx=0;idx<passes.Length;idx++)
            {
                var pass=passes[idx];
                foreach(var item in rows)
                {
                    if(item.Template.TemplateId!=pass.Item||item.Count<pass.Count||!Usable(item))continue;
                    var deadline=LocalFixedExpirationPolicy.EffectiveDeadline(item);
                    var key=(deadline.HasValue?0:1,deadline??long.MaxValue,idx,item.Slot);
                    if(bestPass is null||key.CompareTo(bestKey)<0)
                    {
                        bestPass=item;bestCount=pass.Count;bestKey=key;
                    }
                }
            }
            if(bestPass is not null){debits=[new(bestPass.InstanceId,bestCount,bestPass)];return true;}
        }
        var result=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=count;
        foreach(var item in rows.Where(item=>Stone(item.Template.TemplateId,materials,extraMaterials)&&Usable(item))
            .OrderBy(item=>LocalFixedExpirationPolicy.EffectiveDeadline(item)??long.MaxValue)
            .ThenBy(item=>item.Template.TemplateId==Ticket?1:0)
            .ThenBy(item=>item.Slot))
        {
            uint take=Math.Min(remaining,item.Count);if(take==0)break;
            result.Add(new(item.InstanceId,take,item));remaining-=take;
        }
        debits=remaining==0?result.ToImmutable():[];
        return remaining==0;

        bool Usable(LocalItemAsset item)=>item.Template.Kind==LocalItemKind.Stackable&&item.Count>0
            &&LocalItemQuickSlots.OpenInventory(item,assets)&&!LocalFixedExpirationPolicy.IsExpired(item,now)
            &&!item.Raw119.IsDefault&&!item.Detail.IsDefault&&LocalItemRules.OrdinaryUsable(item);
    }
    private static bool Stone(uint item,ImmutableArray<LocalWisdomMaterial> materials,ImmutableArray<uint> extraMaterials=default)
        =>item==Ticket||!materials.IsDefaultOrEmpty&&materials.Any(source=>source.Item==item)
            ||!extraMaterials.IsDefaultOrEmpty&&extraMaterials.Contains(item);
    private static void ValidateMaterials(ImmutableArray<LocalWisdomMaterial> materials)
    {
        if(materials.IsDefaultOrEmpty)return; // Historical ordinary-stone/pass definitions retain their original grammar.
        if(materials.Length>3||materials.Select(source=>source.Item).Distinct().Count()!=materials.Length
            ||!materials.Any(source=>source.Item==Ticket)
            ||materials.Any(source=>source.Item is not (Ticket or 490018956 or 490705624)
                ||source.ResourceHash is not {Length:64}||!source.ResourceHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Wisdom entry materials lack their prepared exact source qualifications");
    }
}
