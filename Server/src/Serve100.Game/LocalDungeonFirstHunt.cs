using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalDungeonHuntKind : byte { None, Boss, Named }
public enum LocalDungeonHuntHistory : byte { NotApplicable, First, Seen, Unknown }
public sealed record LocalDungeonFirstHuntProof(string Version,string Hash,uint Code,byte Difficulty,
    LocalDungeonHuntKind Kind,bool Named,LocalDungeonHuntHistory History,uint Multiplier,
    string? PreviousKey=null,string? PreviousDigest=null);

public interface ILocalDungeonFirstHuntPolicy
{
    string Hash {get;}
    uint BossMultiplier {get;}
    uint NamedMultiplier {get;}
    bool IsNamed(uint code);
    bool Matches(LocalDungeonDefinition definition);
    bool TryHistoricalDifficulty(LocalDungeonDeathReceiptInput input,out byte difficulty);
}

// Death receipts own the facts. The small per-kind/code/difficulty index is
// only a checked reference to an already committed death, not another counter.
public static class LocalDungeonFirstHuntRules
{
    public const string Version="OrdinarySoloFirstHunt/v1;native-mon-classification;character-difficulty-history;unknown-history-no-extra";
    private const string IndexVersion="OrdinarySoloFirstHuntIndex/v1";
    private sealed record IndexInput(string Version,string Account,ushort Character,uint Code,
        LocalDungeonHuntKind Kind,byte Difficulty,string DeathKey,string Digest);
    private sealed record Fact(LocalRewardReceipt Receipt,LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result);
    public static bool LegacyNamed(uint code)=>code is >=50000 and <=51000 or >=56000 and <=60000;
    public static string IndexKey(LocalDungeonHuntKind kind,uint code,byte difficulty)
        =>$"dungeon-first-hunt:v1:{(byte)kind}:{code}:{difficulty}";
    private static string DeathKey(LocalDungeonDeathReceiptInput input)
        =>$"dungeon-death:{input.RunId:N}:{input.MazeIndex}:{input.RoomX}:{input.RoomY}:{input.Actor}";
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static string Digest(LocalRewardReceipt receipt)=>Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(receipt.Key+"\n"+receipt.Input+"\n"+receipt.Result)));

    public static LocalDungeonFirstHuntProof? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,bool credited,
        ILocalDungeonFirstHuntPolicy? policy)
    {
        if(!credited||policy is null||run.Definition is not {} definition||run.PartyMemberCount!=1
            ||definition.Difficulty>4||!definition.UsesOrdinaryMonsterDrops
            ||!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null
            ||monster.HellPhase!=0||!policy.Matches(definition))return null;
        if(!assets.Current(account)||!run.Current(account)||run.RunId==Guid.Empty||run.CharacterId!=assets.CharacterId||!Hash(policy.Hash))
            throw new InvalidDataException("First-hunt owner or prepared source is invalid");
        int offset=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(offset<0||offset>=room.Monsters.Length||room.Monsters[offset]!=monster)
            throw new InvalidDataException("First-hunt actor differs from the generated source");
        bool named=policy.IsNamed(monster.Code);
        var kind=monster.Type==3?LocalDungeonHuntKind.Boss:named?LocalDungeonHuntKind.Named:LocalDungeonHuntKind.None;
        var proof=new LocalDungeonFirstHuntProof(Version,policy.Hash,monster.Code,definition.Difficulty,kind,named,
            LocalDungeonHuntHistory.NotApplicable,1);
        if(kind==LocalDungeonHuntKind.None)return proof;
        string indexKey=IndexKey(kind,monster.Code,definition.Difficulty);
        if(assets.Receipts.TryGetValue(indexKey,out var index))
        {
            var prior=ReadIndex(assets,account.Account,assets.CharacterId,index,kind,monster.Code,definition.Difficulty);
            return proof with {History=LocalDungeonHuntHistory.Seen,PreviousKey=prior.Receipt.Key,PreviousDigest=Digest(prior.Receipt)};
        }
        Fact? seen=null,unknown=null;
        foreach(var historical in LocalDungeonReceiptHistory.ForCode(assets.Receipts,monster.Code))
        {
            var receipt=historical.Receipt;var input=historical.Input;
            var fact=ReadFact(assets,account.Account,assets.CharacterId,receipt,input);
            if(!Credited(input))continue;
            if(fact.Result.FirstHunt is {} previous)
            {
                ValidateCommitted(assets,input,fact.Result,receipt);
                if(previous.Kind==kind&&previous.Difficulty==definition.Difficulty)Pick(ref seen,fact);
                continue;
            }
            if((kind==LocalDungeonHuntKind.Boss)!=(input.Type==3))continue;
            bool knownDifficulty=policy.TryHistoricalDifficulty(input,out byte difficulty);
            if(knownDifficulty&&difficulty!=definition.Difficulty)continue;
            // The old result did not freeze modern named status. Old numeric
            // ranges and Boss role are known; other matching history is unknown.
            if(knownDifficulty&&(kind==LocalDungeonHuntKind.Boss||LegacyNamed(monster.Code)))Pick(ref seen,fact);
            else Pick(ref unknown,fact);
        }
        if(seen is not null)return proof with {History=LocalDungeonHuntHistory.Seen,
            PreviousKey=seen.Receipt.Key,PreviousDigest=Digest(seen.Receipt)};
        if(unknown is not null)return proof with {History=LocalDungeonHuntHistory.Unknown,
            PreviousKey=unknown.Receipt.Key,PreviousDigest=Digest(unknown.Receipt)};
        return proof with {History=LocalDungeonHuntHistory.First,
            Multiplier=kind==LocalDungeonHuntKind.Boss?policy.BossMultiplier:policy.NamedMultiplier};
    }
    private static void Pick(ref Fact? target,Fact value)
    {if(target is null||string.CompareOrdinal(value.Receipt.Key,target.Receipt.Key)<0)target=value;}

    public static void ValidatePlan(ILocalDungeonFirstHuntPolicy policy,LocalDungeonState run,
        LocalDungeonMonster monster,LocalDungeonFirstHuntProof? proof)
    {
        if(proof is null)return;
        bool reference=proof.History is LocalDungeonHuntHistory.Seen or LocalDungeonHuntHistory.Unknown;
        if(reference?(string.IsNullOrWhiteSpace(proof.PreviousKey)||!Hash(proof.PreviousDigest??""))
            :proof.PreviousKey is not null||proof.PreviousDigest is not null)
            throw new InvalidDataException("First-hunt plan has invalid historical provenance");
        if(run.Definition is not {} definition||run.PartyMemberCount!=1||definition.Difficulty>4
            ||!definition.UsesOrdinaryMonsterDrops
            ||!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null||monster.HellPhase!=0
            ||!Enum.IsDefined(proof.Kind)||!Enum.IsDefined(proof.History)
            ||proof.Kind==LocalDungeonHuntKind.None&&proof.History!=LocalDungeonHuntHistory.NotApplicable
            ||proof.Kind!=LocalDungeonHuntKind.None&&proof.History==LocalDungeonHuntHistory.NotApplicable
            ||!policy.Matches(definition)||proof.Version!=Version
            ||proof.Hash!=policy.Hash||proof.Code!=monster.Code||proof.Difficulty!=definition.Difficulty
            ||proof.Named!=policy.IsNamed(monster.Code)||proof.Kind!=(monster.Type==3?LocalDungeonHuntKind.Boss:
                proof.Named?LocalDungeonHuntKind.Named:LocalDungeonHuntKind.None)
            ||proof.Multiplier!=(proof.History==LocalDungeonHuntHistory.First
                ?proof.Kind==LocalDungeonHuntKind.Boss?policy.BossMultiplier:policy.NamedMultiplier:1U))
            throw new InvalidDataException("First-hunt plan differs from the prepared source");
    }
    public static void ValidateShape(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        if(result.FirstHunt is not {} proof)return;
        if(proof.Version!=Version||!Hash(proof.Hash)||proof.Code!=input.Code||proof.Difficulty>4
            ||!Enum.IsDefined(proof.Kind)||!Enum.IsDefined(proof.History)||!Credited(input)
            ||proof.Kind!=(input.Type==3?LocalDungeonHuntKind.Boss:proof.Named?LocalDungeonHuntKind.Named:LocalDungeonHuntKind.None)
            ||LegacyNamed(input.Code)&&!proof.Named
            ||proof.Kind==LocalDungeonHuntKind.None&&(proof.History!=LocalDungeonHuntHistory.NotApplicable||proof.Multiplier!=1)
            ||proof.Kind!=LocalDungeonHuntKind.None&&proof.History==LocalDungeonHuntHistory.NotApplicable
            ||proof.History!=LocalDungeonHuntHistory.First&&proof.Multiplier!=1)
            throw new InvalidDataException("First-hunt proof has an invalid credited MON shape");
        bool reference=proof.History is LocalDungeonHuntHistory.Seen or LocalDungeonHuntHistory.Unknown;
        if(reference?(string.IsNullOrWhiteSpace(proof.PreviousKey)||proof.PreviousKey.Length>256
                ||proof.PreviousKey==DeathKey(input)||!Hash(proof.PreviousDigest??""))
            :proof.PreviousKey is not null||proof.PreviousDigest is not null)
            throw new InvalidDataException("First-hunt proof has invalid historical provenance");
    }

    public static LocalAssetsSnapshot Attach(LocalAssetsSnapshot assets,string deathKey,LocalDungeonFirstHuntProof? proof)
    {
        if(proof is null||proof.Kind==LocalDungeonHuntKind.None)return assets;
        string key=IndexKey(proof.Kind,proof.Code,proof.Difficulty);
        if(assets.Receipts.ContainsKey(key))return assets;
        var death=assets.Receipts[deathKey];var input=ReadInput(death);
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result)
            ??throw new InvalidDataException("First-hunt index cannot attach to an absent death result");
        if(result.FirstHunt!=proof)throw new InvalidDataException("First-hunt index differs from its death observation");
        ValidateShape(input,result);
        var reference=new IndexInput(IndexVersion,input.Account,input.Character,proof.Code,proof.Kind,proof.Difficulty,deathKey,Digest(death));
        return LocalReceiptChanges.Add(assets,new(key,JsonSerializer.Serialize(reference),"observed"));
    }
    public static void ValidateCommitted(LocalAssetsSnapshot assets,LocalDungeonDeathReceiptInput input,
        LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt)
    {
        ValidateShape(input,result);
        if(result.FirstHunt is not {} proof||proof.Kind==LocalDungeonHuntKind.None)return;
        string key=IndexKey(proof.Kind,proof.Code,proof.Difficulty);
        if(!assets.Receipts.TryGetValue(key,out var index))throw new InvalidDataException("First-hunt committed index is absent");
        var observed=ReadIndex(assets,input.Account,input.Character,index,proof.Kind,proof.Code,proof.Difficulty);
        if(observed.Receipt.Revision>receipt.Revision||proof.History==LocalDungeonHuntHistory.First&&observed.Receipt.Key!=receipt.Key)
            throw new InvalidDataException("First-hunt committed index conflicts with its death");
        if(observed.Receipt.Key!=receipt.Key&&(proof.History!=LocalDungeonHuntHistory.Seen||proof.PreviousKey!=observed.Receipt.Key))
            throw new InvalidDataException("First-hunt subsequent death differs from the established historical index");
        ValidateDependency(assets,input,result,receipt);
    }
    private static void ValidateDependency(LocalAssetsSnapshot assets,LocalDungeonDeathReceiptInput input,
        LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt,bool legacyOnly=false)
    {
        var proof=result.FirstHunt!;
        if(proof.PreviousKey is null)return;
        if(!assets.Receipts.TryGetValue(proof.PreviousKey,out var previous)||Digest(previous)!=proof.PreviousDigest
            ||previous.Revision<=0||previous.Revision>=receipt.Revision)
            throw new InvalidDataException("First-hunt historical dependency is absent or changed");
        var fact=ReadFact(assets,input.Account,input.Character,previous,ReadInput(previous));
        if(!Credited(fact.Input)||fact.Input.Code!=proof.Code||(proof.Kind==LocalDungeonHuntKind.Boss)!=(fact.Input.Type==3)
            ||proof.History==LocalDungeonHuntHistory.Seen&&fact.Result.FirstHunt is {} known
                &&(known.Kind!=proof.Kind||known.Difficulty!=proof.Difficulty)
            ||(legacyOnly||proof.History==LocalDungeonHuntHistory.Unknown)&&fact.Result.FirstHunt is not null)
            throw new InvalidDataException("First-hunt historical dependency has another source kind");
    }
    private static Fact ReadIndex(LocalAssetsSnapshot assets,string account,ushort character,LocalRewardReceipt receipt,
        LocalDungeonHuntKind kind,uint code,byte difficulty)
    {
        IndexInput index;
        try{index=JsonSerializer.Deserialize<IndexInput>(receipt.Input)??throw new InvalidDataException("First-hunt index input is absent");}
        catch(JsonException e){throw new InvalidDataException("First-hunt index input is malformed",e);}
        if(receipt.Key!=IndexKey(kind,code,difficulty)||receipt.Revision<=0||receipt.Revision>assets.Revision
            ||receipt.Result!="observed"||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty
            ||index.Version!=IndexVersion||index.Account!=account||index.Character!=character||index.Code!=code
            ||index.Kind!=kind||index.Difficulty!=difficulty||JsonSerializer.Serialize(index)!=receipt.Input
            ||string.IsNullOrWhiteSpace(index.DeathKey)||index.DeathKey.Length>256||!Hash(index.Digest??"")
            ||!assets.Receipts.TryGetValue(index.DeathKey,out var death)||death.Key!=index.DeathKey
            ||death.Revision!=receipt.Revision||Digest(death)!=index.Digest)
            throw new InvalidDataException("First-hunt index does not reference its committed death");
        var fact=ReadFact(assets,account,character,death,ReadInput(death));
        if(!Credited(fact.Input)||fact.Result.FirstHunt is not {} proof||proof.Code!=code||proof.Kind!=kind||proof.Difficulty!=difficulty)
            throw new InvalidDataException("First-hunt index has no matching typed observation");
        ValidateDependency(assets,fact.Input,fact.Result,death,legacyOnly:true);
        return fact;
    }
    private static LocalDungeonDeathReceiptInput ReadInput(LocalRewardReceipt receipt)
    {
        try{return JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)
            ??throw new InvalidDataException("First-hunt historical death input is absent");}
        catch(JsonException e){throw new InvalidDataException("First-hunt historical death input is malformed",e);}
    }
    private static bool Credited(LocalDungeonDeathReceiptInput input)=>LocalDungeonCombatRules.SupportedDeathSource(input)
        &&input.BlocksRoom&&!input.Dummy&&input.AiScriptIndex is null&&input.CleanupBossActor==0
        &&input.ScriptTerminal is null&&input.Version!=LocalDungeonCombatRules.UnattributedVersion;
    // Shared combat stores the party's killing blow in each member's history.
    // Only an already committed personal settlement can corroborate a peer kill.
    // This path never authorizes a live report or a solo first-hunt proof.
    private static bool SettledPartyBoss(LocalAssetsSnapshot assets,LocalRewardReceipt death,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalDungeonDeathCommand report)
    {
        if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=LocalDungeonCombatRules.Version
            ||input.Type!=3||result.FirstHunt is not null||!result.DungeonCleared||!result.RoomCleared
            ||report.ReportedOwnerKey is 0 or ushort.MaxValue)return false;
        string key=LocalDungeonSettlementRules.EntryKey(input.OwnerGuid,input.Epoch,input.Character,input.RunId);
        if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<death.Revision
            ||receipt.Revision>assets.Revision||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)return false;
        var entry=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input);
        if(entry is null||entry.Version!=LocalDungeonSettlementRules.Version||entry.Owner!=input.OwnerGuid
            ||entry.Epoch!=input.Epoch||entry.CharacterId!=input.Character||entry.RunId!=input.RunId
            ||entry.Dungeon!=input.Dungeon||entry.Maze!=input.MazeIndex||entry.BossMap!=input.MapId
            ||entry.BossActor!=input.Actor||entry.ResourceHash!=input.ResourceHash
            ||entry.ElapsedMilliseconds!=result.ClearElapsedMilliseconds||entry.MonsterExperienceTotals.IsDefault
            ||!entry.MonsterExperienceTotals.SequenceEqual(result.Totals)||string.IsNullOrEmpty(entry.Body)
            ||receipt.Input!=JsonSerializer.Serialize(entry)
            ||receipt.Result!=JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(entry.ElapsedMilliseconds,0,entry.MonsterExperienceTotals)))
            return false;
        var body=report.CompleteBody.AsSpan();
        for(int i=0;i<body[30];i++)
        {
            var row=body.Slice(31+14*i,14);
            if(BinaryPrimitives.ReadUInt16LittleEndian(row)==0x0111
                &&BinaryPrimitives.ReadUInt16LittleEndian(row[2..])==report.ReportedOwnerKey
                &&BinaryPrimitives.ReadUInt64LittleEndian(row[4..])>0&&BinaryPrimitives.ReadUInt16LittleEndian(row[12..])>0)
                return true;
        }
        return false;
    }
    private static Fact ReadFact(LocalAssetsSnapshot assets,string account,ushort character,
        LocalRewardReceipt receipt,LocalDungeonDeathReceiptInput input)
    {
        try
        {
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)
                ??throw new InvalidDataException("First-hunt historical death result is absent");
            if(receipt.Key!=DeathKey(input)||receipt.Revision<=0||receipt.Revision>assets.Revision
                ||input.Account!=account||input.Character!=character||input.RunId==Guid.Empty||input.OwnerGuid==Guid.Empty
                ||input.Epoch<=0||input.Code==0||input.Actor is <402 or ushort.MaxValue||input.Level==0||input.Type>3
                ||!Hash(input.ResourceHash)||!Hash(input.ExperienceHash)||input.Maps.IsDefaultOrEmpty||string.IsNullOrWhiteSpace(input.Body)
                ||!LocalDungeonCombatRules.SupportedDeathSource(input)||JsonSerializer.Serialize(input)!=receipt.Input
                ||result.Actor!=input.Actor||result.ExperienceAward>input.ExperienceAward
                ||result.Maps.IsDefault||!result.Maps.SequenceEqual(input.Maps)||result.Totals.IsDefault||result.Totals.Length!=4)
                throw new InvalidDataException("First-hunt historical death is not a matching permanent fact");
            var body=Convert.FromBase64String(input.Body).ToImmutableArray();
            if(body.Length<74)throw new InvalidDataException("First-hunt historical death body is incomplete");
            var report=new LocalDungeonDeathCommand(input.Actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
            if(!LocalDungeonCombatRules.BodyMatches(report)||Credited(input)&&input.CompanionActor==0&&input.SummonedActor is null
                    &&report.ReportedOwnerKey!=character
                    &&!(input.Version==LocalDungeonCombatRules.Version
                        &&LocalDungeonCombatRules.PlayerAssistedKill(report,input.Type,input.Dummy,character))
                    &&!SettledPartyBoss(assets,receipt,input,result,report)
                ||input.CompanionActor!=0&&!LocalDungeonCombatRules.HasCompanionParticipation(report,input.CompanionActor))
                throw new InvalidDataException("First-hunt historical death attribution is invalid");
            if(input.SummonedActor is not null)LocalDungeonSummonRules.ValidateCommitted(input,assets,receipt.Revision);
            ValidateShape(input,result);
            return new(receipt,input,result);
        }
        catch(Exception e) when(e is JsonException or FormatException)
        {throw new InvalidDataException("First-hunt historical death cannot be decoded",e);}
    }
}
