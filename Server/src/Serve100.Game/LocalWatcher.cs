using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWatcherReward(string Policy,string Hash,string ResourceHash,uint Outcome,
    LocalWatcherIntruder? Intruder,LocalOculusBossEquipmentPlan? Equipment)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PrionBoost {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusBossEquipmentPlan? Guaranteed {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWatcherRaidReward? Raid {get;init;}
}
public interface ILocalWatcherEquipmentCatalog
{
    string Hash {get;}
    string SourceHash(LocalWatcherResources source)=>Hash;
    LocalWatcherReward Plan(LocalWatcherResources resources,uint seed);
    LocalWatcherReward Plan(LocalWatcherResources resources,uint seed,bool prionBoost)
        =>prionBoost?throw new InvalidDataException("Watcher catalog does not support Prion potion rewards"):Plan(resources,seed);
}
public sealed record LocalWatcherEntryInput(string Policy,Guid Owner,long Epoch,ushort Character,Guid Run,
    uint Dungeon,string ResourceHash,string RulesHash,byte Maze,uint Seed,long AdmittedAt,
    LocalWatcherReward Reward,LocalWatcherTicketSelection Tickets)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWatcherGaugeDebit? Gauge {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalPrionPotionDebit? Prion {get;init;}
}

public static partial class LocalWatcherRules
{
    public const uint Dungeon=100002511,Story=100002576,Ticket=10312874,Terminal=109013272;
    public const ushort Quest=12483;
    public const int Gate=182;
    public const uint Denominator=1000000,EpicWeight=150000,MythicWeight=5500;
    public const string Policy="Watcher/PVF-maze-and-invasion-1e6;epic-common78;mythic120;explicit-local-rules/v1";
    private static readonly JsonSerializerOptions Json=new(){IncludeFields=true,MaxDepth=128};
    public static string EntryKey(Guid run)=>$"watcher-entry:{run:N}";
    public static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);

    public static void Validate(LocalWatcherResources source,LocalWatcherReward plan)
    {
        if(source.EndGuide){ValidateEndGuide(source,plan);return;}
        if(plan.Guaranteed is not null||plan.Raid is not null)throw new InvalidDataException("Ordinary Watcher carries terminal rewards");
        if(!Hash(source.Hash)||source.RequiredGauge!=100000||source.MaximumGauge!=300000||source.Tickets.Count!=27
            ||source.Intruders.IsDefault||source.Intruders.Length!=2
            ||source.Intruders[0]!=new LocalWatcherIntruder(109013261,0,EpicWeight)
            ||source.Intruders[1]!=new LocalWatcherIntruder(109013271,0,MythicWeight)
            ||plan.Policy!=Policy||!Hash(plan.Hash)||plan.ResourceHash!=source.Hash||plan.Outcome>=Denominator)
            throw new InvalidDataException("Watcher plan differs from its approved resource and sampling contract");
        uint epic=EpicWeight*(plan.PrionBoost?2u:1u);
        var expected=plan.Outcome<epic?source.Intruders[0]:plan.Outcome<epic+MythicWeight?source.Intruders[1]:null;
        if(plan.Intruder!=expected||(expected is null)!=(plan.Equipment is null))
            throw new InvalidDataException("Watcher intrusion differs from its frozen interval");
        if(plan.Equipment is {} equipment)
        {
            LocalOculusBossEquipmentRules.Validate(equipment);
            if(equipment.Pool!=(expected!.Code==109013271?3:2)||equipment.Reward is not {} reward)
                throw new InvalidDataException("Watcher selected equipment is unavailable or in the wrong rarity pool");
            LocalDungeonDropRules.ValidateReward(reward);
        }
    }

    public static LocalDungeonDefinition Freeze(LocalDungeonDefinition definition,LocalWatcherReward plan)
    {
        if(!Supported(definition.Id)||definition.Watcher is not {} source||source.EndGuide!=(definition.Id==EndGuide)||definition.WatcherReward is not null
            ||definition.Rooms.SelectMany(r=>r.Monsters).Any(m=>m.WatcherIntruder))
            throw new InvalidDataException("Watcher runtime must start from an unplanned prepared definition");
        Validate(source,plan);
        var rooms=definition.Rooms;
        if(plan.Intruder is {} intrusion)
            rooms=rooms.Select(room=>room.X==definition.BossX&&room.Y==definition.BossY
                ?room with {Monsters=room.Monsters.Add(new(intrusion.Code,135,intrusion.Kind){WatcherIntruder=true})}:room).ToImmutableArray();
        return definition with {Rooms=rooms,WatcherReward=plan};
    }

    public static bool MatchesPrepared(LocalDungeonDefinition prepared,LocalDungeonDefinition candidate)
    {
        if(!Supported(prepared.Id)||prepared.Watcher is null||candidate.Watcher is null||candidate.WatcherReward is not {} reward)return false;
        try{Validate(candidate.Watcher,reward);}catch(InvalidDataException){return false;}
        var additions=candidate.Rooms.SelectMany(room=>room.Monsters.Where(m=>m.WatcherIntruder).Select(m=>(room,m))).ToArray();
        if(additions.Length!=(reward.Intruder is null?0:1)||additions.Any(a=>a.room.X!=candidate.BossX||a.room.Y!=candidate.BossY
            ||a.m!=new LocalDungeonMonster(reward.Intruder!.Code,135,reward.Intruder.Kind){WatcherIntruder=true}
            ||a.room.Monsters[^1]!=a.m))return false;
        var normalized=candidate with {WatcherReward=null,Rooms=candidate.Rooms.Select(room=>room with
            {Monsters=room.Monsters.Where(m=>!m.WatcherIntruder).ToImmutableArray()}).ToImmutableArray()};
        // Compare the entire prepared graph. Only the validated runtime plan
        // and its one native2088 spawn are excluded, not arbitrary room fields.
        return JsonElement.DeepEquals(JsonSerializer.SerializeToElement(prepared,Json),JsonSerializer.SerializeToElement(normalized,Json));
    }

    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.Definition is not {Watcher:{} source,WatcherReward:{} plan} definition||!Supported(definition.Id)||source.EndGuide!=(definition.Id==EndGuide)||run.RunId==Guid.Empty
            ||!assets.Receipts.TryGetValue(EntryKey(run.RunId),out var receipt)||receipt.Key!=EntryKey(run.RunId)
            ||receipt.Result!="admitted"||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Watcher has no committed admission");
        Validate(source,plan);
        var input=JsonSerializer.Deserialize<LocalWatcherEntryInput>(receipt.Input)??throw new InvalidDataException("Watcher entry input is absent");
        if(input.Policy!=(source.EndGuide?EndGuidePolicy:Policy)||input.Owner!=run.Owner||input.Epoch!=run.Epoch||input.Character!=run.CharacterId||input.Run!=run.RunId
            ||input.Dungeon!=definition.Id||input.ResourceHash!=definition.ResourceHash||input.RulesHash!=source.Hash||input.Maze!=definition.MazeIndex
            ||input.Seed!=run.Seed||input.AdmittedAt<=0||JsonSerializer.Serialize(input.Reward)!=JsonSerializer.Serialize(plan))
            throw new InvalidDataException("Watcher admission differs from its retained runtime");
        if(source.EndGuide)
        {
            if(input.Gauge is not {} gauge||gauge.Before is <100000 or >300000||gauge.Debit!=100000||gauge.After!=gauge.Before-gauge.Debit)
                throw new InvalidDataException("Terminal Guide lacks its atomic gauge debit");
        }
        else if(input.Gauge is not null)throw new InvalidDataException("Ordinary Watcher cannot consume gauge");
        if(plan.PrionBoost)
        {
            if(source.EndGuide||run.PartyMemberCount!=1||run.SharedPartyGeneration!=Guid.Empty
                ||input.Prion is not {} prion||prion.Before is <1 or >LocalPrionPotionRules.Entries
                ||prion.After!=prion.Before-1||prion.ResetAt<=input.AdmittedAt)
                throw new InvalidDataException("Watcher Prion boost lacks its solo committed entry debit");
        }
        else if(input.Prion is not null)throw new InvalidDataException("Unboosted Watcher cannot consume a Prion potion entry");
        ValidateTickets(source.Tickets,input.Tickets,input.AdmittedAt,assets);
    }

    private static void ValidateTickets(LocalWatcherTickets policy,LocalWatcherTicketSelection selection,long when,LocalAssetsSnapshot assets)
    {
        if(selection.Debits.IsDefault)throw new InvalidDataException("Watcher ticket proof is incomplete");
        if(selection.ReusablePass is {} reusable)
        {
            if(!selection.Debits.IsEmpty||!policy.Passes.Any(p=>p.Reusable&&Source(reusable,p)))
                throw new InvalidDataException("Watcher reusable pass lacks its original qualified source");
            return;
        }
        if(selection.Debits.IsEmpty||selection.Debits.Select(d=>d.InstanceId).Distinct().Count()!=selection.Debits.Length
            ||selection.Debits.Any(d=>d.Expected is null||d.InstanceId!=d.Expected.InstanceId||d.Count==0||d.Count>d.Expected.Count))
            throw new InvalidDataException("Watcher ticket debits are incomplete or duplicated");
        if(selection.Debits.Length==1&&selection.Debits[0] is {Count:1,Expected:{} single}
            &&policy.Passes.Any(p=>!p.Reusable&&Source(single,p)))return;
        if(selection.Debits.Sum(d=>(long)d.Count)!=policy.Count
            ||selection.Debits.Any(d=>!Source(d.Expected!,policy.Stone)
                &&(policy.ExtraStones.IsDefaultOrEmpty||!policy.ExtraStones.Any(s=>Source(d.Expected!,s)))))
            throw new InvalidDataException("Watcher stone debit differs from its prepared cost");
        bool Source(LocalItemAsset item,LocalWatcherPass pass)=>item.InstanceId!=Guid.Empty&&item.Template.TemplateId==pass.Item
            &&item.Template.ResourceHash==pass.ResourceHash&&item.Template.Kind==LocalItemKind.Stackable&&LocalItemRules.OrdinaryUsable(item)
            &&LocalItemQuickSlots.OpenInventory(item,assets)&&!item.Attributes.Locked&&item.Count>0
            &&!LocalFixedExpirationPolicy.IsExpired(item,when);
    }

    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||run.Death is not null
            ||run.Room is not {} room||!LocalDungeonCombatRules.RoomCleared(run,room))
            throw new InvalidDataException("Watcher has no committed clear");
        RequireEntry(assets,run);
        ushort first=LocalDungeonNavigation.ActorBase(run),terminal=0;bool clear=false;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            ushort actor=checked((ushort)(first+i));
            clear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).DungeonCleared;
            if(room.Monsters[i].Code==TerminalCode(run.Definition!.Id))terminal=actor;
        }
        if(terminal==0||!clear)throw new InvalidDataException("Watcher clear is absent from its permanent death receipts");
        return terminal;
    }

    public static void RequireIntruderReady(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,LocalDungeonMonster monster)
    {
        if(!monster.WatcherIntruder)return;
        RequireEntry(assets,run);
        if(run.Definition!.WatcherReward!.Intruder is not {} expected||monster.Code!=expected.Code||monster.Type!=expected.Kind)
            throw new InvalidDataException("Watcher intruder differs from its admitted plan");
        ushort boss=LocalWatcherTerminalRules.Dependencies(run,room)[0];
        if(!run.DeadActors.Contains(boss))throw new InvalidDataException("Watcher intrusion awaits its combat boss death");
        LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,boss,allowScriptTerminal:false);
    }
}
