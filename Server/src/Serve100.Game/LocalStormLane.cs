using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalStormLaneCleanupRule(byte Index,ImmutableArray<byte> Prerequisites,string Hash);
public sealed record LocalStormLaneArrivalRule(byte Boss,ImmutableArray<byte> Targets,string Hash);
public sealed record LocalStormLaneCleanupProof(byte Index,ImmutableArray<ushort> Prerequisites,string Hash)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Arrival {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlayerAttributed {get;init;}
}
public sealed record LocalStormLaneEntryInput(string Policy,ushort Character,Guid RunId,uint Requested,uint Dungeon,uint Seed,string ResourceHash);

public static class LocalStormLaneRules
{
    public const int Gate=182,Client110Gate=350,RecentCount=7,HiddenRouteRate=10;
    public static bool SupportedGate(int gate)=>gate is Gate or Client110Gate;
    public const uint RewardMultiplier=50;
    public const string RewardPolicy="LocalStormLaneRewards/item-chance50-gold-amount50/v1";
    public const string Policy="LocalStormLaneRoutes/v2",LegacyPolicy="LocalStormLaneNormalRoutes/v1",
        CleanupVersion="TrustedLocalClientStormLaneCleanup/v1",ArrivalVersion="TrustedLocalClientStormLaneArrival/v1",
        AttributedCleanupVersion="TrustedLocalClientStormLaneAttributedCleanup/v1";
    public static readonly ImmutableArray<uint> NormalIds=[100000003,..Enumerable.Range(100000008,131).Select(id=>(uint)id)];
    public static readonly ImmutableArray<uint> HiddenIds=[..Enumerable.Range(100000139,12).Select(id=>(uint)id)];
    public static readonly ImmutableArray<uint> AllIds=[..NormalIds,..HiddenIds];
    public static bool Hidden(uint id)=>id is >=100000139 and <=100000150;
    public static bool Supported(uint id)=>id==100000003||id is >=100000008 and <=100000150;
    public static bool Allowed(LocalCharacter character,bool isClient110=false)=>character.Gameplay.Initialized&&character.Level>=96
        &&(isClient110
            ||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12172)!=0
            // Legacy level100 saves can have the completed Wisdom guide but
            // no Storm Lane tutorial. This is a local compatibility unlock;
            // the two PVF quest chains are independent.
            ||character.Level>=100&&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12177)!=0);
    public static uint ItemMultiplier(LocalDungeonState run)=>Supported(run.Definition?.Id??0)?RewardMultiplier:1;
    public static ulong ItemChance(LocalDungeonState run,ulong chance,ulong denominator)
        =>ItemMultiplier(run)==1?chance:Math.Min(denominator,checked(chance*RewardMultiplier));
    public static ImmutableArray<LocalDungeonDropReward> GoldRewards(LocalDungeonState run,ImmutableArray<LocalDungeonDropReward> rewards)
    {
        if(!Supported(run.Definition?.Id??0)||!rewards.Any(reward=>reward.IsGold&&reward.Gold>0))return rewards;
        return rewards.Select(reward=>
        {
            if(!reward.IsGold||reward.Gold==0)return reward;
            if(reward.Gold>uint.MaxValue/RewardMultiplier)
                throw new InvalidDataException("Storm Lane gold reward exceeds its supported amount");
            return reward with {Gold=reward.Gold*RewardMultiplier};
        }).ToImmutableArray();
    }
    public static string EntryKey(Guid run)=>$"storm-lane-entry:{run:N}";
    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var expected=new LocalStormLaneEntryInput(Policy,run.CharacterId,run.RunId,run.RequestedDungeon,run.Definition!.Id,run.Seed,run.Definition.ResourceHash);
        if(!assets.Receipts.TryGetValue(EntryKey(run.RunId),out var receipt)||receipt.Key!=EntryKey(run.RunId)
            ||receipt.Input!=JsonSerializer.Serialize(expected)||receipt.Result!="admitted"||!receipt.Grants.IsEmpty
            ||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Storm Lane admission is not durably committed");
    }
    public static ImmutableArray<uint> Recent(LocalAssetsSnapshot assets)
        =>assets.Receipts.Values.Where(receipt=>receipt.Key.StartsWith("storm-lane-entry:",StringComparison.Ordinal))
            .OrderByDescending(receipt=>receipt.Revision).Take(RecentCount).Select(receipt=>
            {
                var input=JsonSerializer.Deserialize<LocalStormLaneEntryInput>(receipt.Input)
                    ??throw new InvalidDataException("Storm Lane entry history is incomplete");
                if(receipt.Key!=EntryKey(input.RunId)||input.RunId==Guid.Empty||input.Policy is not (Policy or LegacyPolicy)||input.Character!=assets.CharacterId
                    ||!Supported(input.Requested)||!Supported(input.Dungeon)||!Hash(input.ResourceHash)||receipt.Result!="admitted"
                    ||input.Policy==LegacyPolicy&&(Hidden(input.Requested)||Hidden(input.Dungeon))
                    ||!receipt.Grants.IsEmpty||receipt.Revision<=0||receipt.Revision>assets.Revision)
                    throw new InvalidDataException("Storm Lane entry history differs from its admission receipt");
                return input.Dungeon;
            }).ToImmutableArray();
    public static uint Choose(ImmutableArray<uint> permitted,LocalAssetsSnapshot assets,uint seed)
        =>ChooseExcluding(permitted,Recent(assets),seed);
    public static uint ChooseExcluding(ImmutableArray<uint> permitted,IEnumerable<uint> recent,uint seed)
    {
        var blocked=recent.ToHashSet();
        uint[] candidates=permitted.Where(Supported).Where(id=>!blocked.Contains(id)).Distinct().Order().ToArray();
        if(candidates.Length==0)throw new InvalidDataException("Storm Lane has no qualified route outside its recent history");
        uint[] ordinary=candidates.Where(id=>!Hidden(id)).ToArray(),hidden=candidates.Where(Hidden).ToArray();
        if(hidden.Length==0)return ordinary[seed%(uint)ordinary.Length];
        if(ordinary.Length==0)return hidden[seed%(uint)hidden.Length];
        var family=seed%100<HiddenRouteRate?hidden:ordinary;
        return family[(seed/100)%(uint)family.Length];
    }
    public static bool Matches(LocalDungeonDeathCommand report)=>!report.GmAuthorized&&LocalDungeonCombatRules.BodyMatches(report)
        &&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74&&report.CompleteBody[68] is 0 or 7;
    public static bool MatchesCleanup(LocalDungeonDeathCommand report,LocalDungeonState run)
    {
        var members=run.Gate==Gate&&Supported(run.Definition?.Id??0)&&LocalOperationHopeAdmission.IsSharedCombatRun(run)
            ?run.PartyCombatMembers:ImmutableArray<ushort>.Empty;
        ushort player=members.Contains(report.ReportedOwnerKey)?report.ReportedOwnerKey:run.CharacterId;
        return MatchesCleanup(report,player,members);
    }
    public static bool MatchesCleanup(LocalDungeonDeathCommand report,ushort player)=>MatchesCleanup(report,player,[]);
    private static bool MatchesCleanup(LocalDungeonDeathCommand report,ushort player,ImmutableArray<ushort> members)
    {
        if(Matches(report))return true;
        if(report.GmAuthorized||player is 0 or ushort.MaxValue||report.ReportedOwnerKey!=player
            ||!LocalDungeonCombatRules.BodyMatches(report))return false;
        var body=report.CompleteBody.AsSpan();
        if(body[30]==0||body[68+14*body[30]]!=0)return false;
        // Party C39 can include the target dummy's own 0211 row and several
        // players' 0111 rows. The reported killer must still appear as a player.
        bool ownerParticipated=false;
        for(int i=0;i<body[30];i++)
        {
            var row=body.Slice(31+14*i,14);
            ushort kind=BinaryPrimitives.ReadUInt16LittleEndian(row),actor=BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            if(BinaryPrimitives.ReadUInt64LittleEndian(row[4..])==0||BinaryPrimitives.ReadUInt16LittleEndian(row[12..])==0)return false;
            if(kind==0x0211&&!members.IsEmpty&&actor==report.ActorKey)continue;
            if(kind!=0x0111||(actor!=player&&!members.Contains(actor)))return false;
            ownerParticipated|=actor==player;
        }
        return ownerParticipated;
    }
    public static string SourceVersion(LocalStormLaneCleanupProof proof)=>proof.Arrival?ArrivalVersion:
        proof.PlayerAttributed?AttributedCleanupVersion:CleanupVersion;
    public static bool IsArrival(LocalDungeonState run,LocalDungeonRoom room,int index,LocalDungeonDeathCommand report)
        =>Hidden(run.Definition!.Id)&&room.StormArrival?.Targets.Contains(checked((byte)index))==true
            &&Matches(report)&&report.CompleteBody[68]==0;
    public static LocalStormLaneCleanupProof Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report)
    {
        int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(IsArrival(run,room,index,report))
        {
            var arrival=room.StormArrival!;ValidateArrival(run,room,arrival);
            if(!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null
                ||account.Selected is not {Gameplay.Initialized:true} player||player.Gameplay.Progression.Hp==0
                ||!run.InitializedRooms.Contains((room.X,room.Y))||report.ActorKey!=actor)
                throw new InvalidDataException("Prion arrival cleanup requires its loaded living owner");
            return new(checked((byte)index),[],arrival.Hash){Arrival=true};
        }
        var rule=room.StormCleanup??throw new InvalidDataException("Storm Lane has no bound cleanup action");
        ValidateRule(run,room,rule);
        ushort first=LocalDungeonNavigation.ActorBase(run);
        if(!Supported(run.Definition!.Id)||actor!=first+rule.Index||!MatchesCleanup(report,run)||report.ActorKey!=actor
            ||!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||!run.InitializedRooms.Contains((room.X,room.Y))
            ||room.Monsters[rule.Index] is not {Dummy:true,Type:3})
            throw new InvalidDataException("Storm Lane cleanup does not name its loaded dummy actor");
        var dependencies=rule.Prerequisites.Select(index=>checked((ushort)(first+index))).ToImmutableArray();
        foreach(ushort dependency in dependencies)
        {
            if(!run.DeadActors.Contains(dependency))throw new LocalCinematicAwaitingBossException();
            _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,false);
        }
        return new(rule.Index,dependencies,rule.Hash){PlayerAttributed=report.ReportedOwnerKey!=ushort.MaxValue};
    }
    public static void ValidateCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt)
    {
        var proof=input.StormCleanup??throw new InvalidDataException("Storm Lane cleanup proof is absent");
        if(proof.Arrival)
        {
            var arrival=room.StormArrival??throw new InvalidDataException("Prion arrival binding is absent");
            ValidateArrival(run,room,arrival);
            ushort firstArrival=LocalDungeonNavigation.ActorBase(run with {Room=room});
            var report=new LocalDungeonDeathCommand(input.Actor,ushort.MaxValue,Convert.FromBase64String(input.Body).ToImmutableArray());
            if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=ArrivalVersion||input.Class!=1||input.Opcode!=39
                ||proof.PlayerAttributed||proof.Hash!=arrival.Hash||proof.Index!=input.Actor-firstArrival||!arrival.Targets.Contains(proof.Index)
                ||proof.Prerequisites.IsDefault||!proof.Prerequisites.IsEmpty||!IsArrival(run,room,proof.Index,report)
                ||input.Dummy||input.Type!=0||input.AiScriptIndex is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
                ||input.ScriptTerminal is not null||input.SummonedActor is not null||input.ExperienceAward!=0||result.ExperienceAward!=0
                ||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null||result.MaterialPolicy is not null||!receipt.Grants.IsEmpty)
                throw new InvalidDataException("Prion arrival cleanup differs from its zero-reward bound SET HP action");
            return;
        }
        var rule=room.StormCleanup??throw new InvalidDataException("Storm Lane cleanup binding is absent");
        ValidateRule(run,room,rule);
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        byte[] body=Convert.FromBase64String(input.Body);
        ushort owner=body.Length>=6?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)):(ushort)0;
        if(!Supported(input.Dungeon)||input.Source!=LocalDungeonCombatRules.Source||input.Version!=SourceVersion(proof)||input.Class!=1||input.Opcode!=39
            ||proof.PlayerAttributed!=(owner!=ushort.MaxValue)
            ||proof.Index!=rule.Index||proof.Hash!=rule.Hash||!Hash(proof.Hash)||input.Actor!=first+rule.Index
            ||proof.Prerequisites.IsDefault||!proof.Prerequisites.SequenceEqual(rule.Prerequisites.Select(index=>checked((ushort)(first+index))))
            ||!input.Dummy||input.Type!=3||input.AiScriptIndex is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ScriptTerminal is not null||input.SummonedActor is not null||input.ExperienceAward!=0||result.ExperienceAward!=0
            ||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null||result.MaterialPolicy is not null||!receipt.Grants.IsEmpty
            ||!MatchesCleanup(new(input.Actor,owner,body.ToImmutableArray()),run))
            throw new InvalidDataException("Storm Lane cleanup differs from its zero-reward resource binding");
        foreach(ushort dependency in proof.Prerequisites)
        {
            _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,false);
            var before=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,dependency)];
            if(before.Revision>=receipt.Revision)throw new InvalidDataException("Storm Lane cleanup precedes its room dependencies");
        }
    }
    private static void ValidateArrival(LocalDungeonState run,LocalDungeonRoom room,LocalStormLaneArrivalRule rule)
    {
        if(run.Definition is not {Difficulty:4,EntryFatigueCost:8,RoomFatigueCost:0} definition||!Hidden(definition.Id)
            ||room.MapId!=100000218||room.X!=definition.BossX||room.Y!=definition.BossY||rule.Boss>=room.Monsters.Length
            ||room.Monsters[rule.Boss] is not {Code:109010261,Type:3,Dummy:false,AiScriptIndex:null}
            ||!Hash(rule.Hash)||rule.Targets.IsDefault||rule.Targets.Length!=6
            ||!rule.Targets.SequenceEqual(Enumerable.Range(0,room.Monsters.Length).Where(index=>index!=rule.Boss).Select(index=>checked((byte)index)))
            ||rule.Targets.Any(index=>room.Monsters[index] is not {Code:63035 or 63036,Type:0,Dummy:false,AiScriptIndex:null}))
            throw new InvalidDataException("Prion arrival binding differs from its generated native room");
    }
    private static void ValidateRule(LocalDungeonState run,LocalDungeonRoom room,LocalStormLaneCleanupRule rule)
    {
        if(run.Definition is not {Difficulty:4,EntryFatigueCost:8,RoomFatigueCost:0} definition||!Supported(definition.Id)
            ||rule.Index>=room.Monsters.Length||room.Monsters[rule.Index] is not {Dummy:true,Type:3}
            ||!Hash(rule.Hash)||rule.Prerequisites.IsDefault
            ||!rule.Prerequisites.SequenceEqual(Enumerable.Range(0,room.Monsters.Length).Where(index=>index!=rule.Index).Select(index=>checked((byte)index))))
            throw new InvalidDataException("Storm Lane cleanup binding has an invalid generated actor shape");
    }
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
