using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAbaddonEntry(string Policy,ushort Character,Guid Run,uint Dungeon,long Day,uint Seed,string Hash,ushort Fatigue);
public sealed record LocalAbaddonHistory(ushort Character,string Name,ImmutableDictionary<string,LocalRewardReceipt> Receipts);
public sealed record LocalAbaddonProgress(ushort Character,string Name,byte Floors,bool Registered,bool Charged,bool Cleared,bool Rewarded=false);
public sealed record LocalAbaddonFixedReward(string SourceHash,LocalItemTemplate Template,uint Count);
public sealed record LocalAbaddonRewardClaim(LocalAbaddonEntry Entry,string ResultKey,LocalAbaddonFixedReward Reward);
public sealed record LocalAbaddonViewCommand : SessionCommand;
public sealed record LocalAbaddonViewOutcome(ImmutableArray<LocalAbaddonProgress> Characters) : IModuleOutcome
{
    public string Status=>"AbaddonView";
    public ImmutableArray<IModuleState> StateChanges=>[];
}
public sealed record LocalDungeonWarp(byte SourceX,byte SourceY,byte DestinationX,byte DestinationY);

/// <summary>Admission and completion only. Native item selection remains outside this owner.</summary>
public static class LocalAbaddonRules
{
    public const int Gate=100;
    public const string Policy="LocalAbaddonAdmission/v1";
    public static readonly ImmutableArray<uint> Ids=[100000157,100000158,100000159,100000160,100000161];
    public static bool Supported(uint id)=>Ids.Contains(id);
    public static bool First(uint id)=>id is 100000157 or 100000158;
    public static bool Allowed(LocalCharacter character,uint id,bool isClient110=false)=>Supported(id)&&character.Gameplay.Initialized
        &&character.Level>=(First(id)?95:96)&&(isClient110||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6071)!=0);
    public static string EntryKey(Guid run)=>$"abaddon-entry:{run:N}";
    public static string RoomKey(Guid run,byte x,byte y)=>$"abaddon-room:{run:N}:{x}:{y}";
    public static string RewardKey(long day)=>$"abaddon-fixed:{day}";
    public static LocalAbaddonFixedReward? Reward(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        RequireEntry(assets,run);long day=run.AbaddonEntry!.Day;
        if(assets.Receipts.TryGetValue(RewardKey(day),out var prior))
        {ValidateClaim(new(assets.CharacterId,"",assets.Receipts),prior);return null;}
        return run.Definition!.AbaddonReward;
    }
    public static ImmutableArray<LocalAssetGrant> Grants(LocalAbaddonFixedReward reward)
    {
        ValidateReward(reward);return [new(reward.Template,reward.Count,new(0,0))];
    }
    private static void ValidateReward(LocalAbaddonFixedReward reward)
    {
        if(reward.SourceHash is not {Length:64}||!reward.SourceHash.All(Uri.IsHexDigit)||reward.Template.TemplateId!=10313060
            ||reward.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(reward.Template)||reward.Count==0||reward.Count>reward.Template.StackLimit)
            throw new InvalidDataException("Abaddon fixed material row is invalid");
    }
    public static void ValidateGrants(LocalAbaddonFixedReward reward,ImmutableArray<LocalAssetGrantResult> grants)
    {
        ValidateReward(reward);
        if(grants.IsDefaultOrEmpty||grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.TemplateId!=reward.Template.TemplateId
                ||grant.Granted==0||grant.Granted>reward.Template.StackLimit||grant.Location!=LocalItemRules.BagLocation(reward.Template)
                ||!LocalSharedMaterialRules.GrantSlot(reward.Template,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.Aggregate(0UL,(sum,grant)=>sum+grant.Granted)!=reward.Count)
            throw new InvalidDataException("Abaddon actual grants differ from its fixed material row");
    }
    public static LocalAssetsSnapshot AttachReward(LocalAssetsSnapshot assets,LocalDungeonState run,string resultKey,LocalAbaddonFixedReward reward,bool mailed=false)
    {
        var claim=new LocalAbaddonRewardClaim(run.AbaddonEntry!,resultKey,reward);string key=RewardKey(claim.Entry.Day);
        return LocalReceiptChanges.Add(assets,new(key,JsonSerializer.Serialize(claim),mailed?"mailed-fixed-material":"claimed-fixed-material"));
    }
    private static LocalAbaddonRewardClaim ValidateClaim(LocalAbaddonHistory history,LocalRewardReceipt receipt)
    {
        var claim=JsonSerializer.Deserialize<LocalAbaddonRewardClaim>(receipt.Input)??throw new InvalidDataException("Abaddon reward claim is absent");
        var entry=ReadEntry(history,claim.Entry.Run);
        if(receipt.Key!=RewardKey(entry.Day)||entry!=claim.Entry||First(entry.Dungeon)||receipt.Revision<=history.Receipts[EntryKey(entry.Run)].Revision
            ||receipt.Result is not ("claimed-fixed-material" or "mailed-fixed-material")||receipt.Input!=JsonSerializer.Serialize(claim)
            ||!history.Receipts.TryGetValue(claim.ResultKey,out var result)||result.Revision!=receipt.Revision||!receipt.Grants.SequenceEqual(result.Grants)
            ||JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(result.Input) is not {} input
            ||input.RunId!=entry.Run||input.CharacterId!=entry.Character||input.Dungeon!=entry.Dungeon||input.ResourceHash!=entry.Hash
            ||claim.ResultKey!=$"dungeon-settlement:v1:{input.Owner:N}:{input.Epoch}:{input.CharacterId}:{input.RunId:N}:result"
            ||JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(result.Result)?.AbaddonReward is not {} reward
            ||JsonSerializer.Serialize(reward)!=JsonSerializer.Serialize(claim.Reward))
            throw new InvalidDataException("Abaddon fixed claim differs from its permanent result");
        var settled=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(result.Result)!;
        if(receipt.Result=="claimed-fixed-material")
        {if(settled.AbaddonMail is not null)throw new InvalidDataException("Legacy Abaddon bag reward cannot acquire a second mail");ValidateGrants(claim.Reward,result.Grants);}
        else if(!result.Grants.IsEmpty||settled.AbaddonMail is not {} mail||mail.DeliveryKey!=LocalAbaddonMailRules.FinalKey(entry.Day)
            ||mail.MailId!=LocalMailboxRules.StableId($"mail:{entry.Character}:{mail.DeliveryKey}")||mail.Reward.Floor!=0
            ||JsonSerializer.Serialize(mail.Reward.Reward)!=JsonSerializer.Serialize(claim.Reward))
            throw new InvalidDataException("Abaddon mailed claim has no matching fixed settlement delivery");
        return claim;
    }
    public static void RequireReward(LocalAssetsSnapshot assets,LocalDungeonState run,LocalAbaddonFixedReward reward)
    {
        RequireEntry(assets,run);
        if(!assets.Receipts.TryGetValue(RewardKey(run.AbaddonEntry!.Day),out var receipt)
            ||ValidateClaim(new(assets.CharacterId,"",assets.Receipts),receipt).Entry.Run!=run.RunId
            ||JsonSerializer.Serialize(run.Definition!.AbaddonReward)!=JsonSerializer.Serialize(reward))
            throw new InvalidDataException("Abaddon settlement has no matching fixed material claim");
    }
    public static LocalAbaddonEntry ReadEntry(LocalAbaddonHistory history,Guid run)
    {
        string key=EntryKey(run);
        if(!history.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0||receipt.Result!="admitted"||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Abaddon admission has no permanent receipt");
        var entry=JsonSerializer.Deserialize<LocalAbaddonEntry>(receipt.Input)??throw new InvalidDataException("Abaddon admission is absent");
        if(entry.Policy!=Policy||entry.Character!=history.Character||entry.Run!=run||run==Guid.Empty||!Supported(entry.Dungeon)
            ||entry.Day<20000101||entry.Hash is not {Length:64}||!entry.Hash.All(Uri.IsHexDigit)
            ||entry.Fatigue is not (0 or 10)||First(entry.Dungeon)&&entry.Fatigue!=0||receipt.Input!=JsonSerializer.Serialize(entry))
            throw new InvalidDataException("Abaddon admission identity changed");
        return entry;
    }
    public static LocalAbaddonProgress Progress(LocalAbaddonHistory history,long day)
    {
        var entries=history.Receipts.Values.Where(row=>row.Key.StartsWith("abaddon-entry:",StringComparison.Ordinal))
            .Select(row=>JsonSerializer.Deserialize<LocalAbaddonEntry>(row.Input)??throw new InvalidDataException("Abaddon history is absent"))
            .Select(row=>ReadEntry(history,row.Run)).ToArray();
        day=Math.Max(day,entries.Select(row=>row.Day).DefaultIfEmpty(day).Max());
        var today=entries.Where(row=>row.Day==day).ToArray();var floors=new HashSet<byte>();bool cleared=false;
        foreach(var receipt in history.Receipts.Values.Where(row=>row.Key.StartsWith("abaddon-room:",StringComparison.Ordinal)))
        {
            var proof=JsonSerializer.Deserialize<LocalAbaddonRoom>(receipt.Input)??throw new InvalidDataException("Abaddon room proof is absent");
            var entry=ReadEntry(history,proof.Run);
            if(receipt.Key!=RoomKey(proof.Run,proof.X,proof.Y)||receipt.Revision<=history.Receipts[EntryKey(proof.Run)].Revision
                ||!receipt.Grants.IsEmpty||receipt.Result!="cleared;item-selection-paused"||receipt.Input!=JsonSerializer.Serialize(proof)
                ||!history.Receipts.TryGetValue(proof.Death,out var death)||death.Revision!=receipt.Revision
                ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input) is not {} source
                ||source.RunId!=entry.Run||source.Character!=entry.Character||source.Dungeon!=entry.Dungeon||source.ResourceHash!=entry.Hash
                ||source.RoomX!=proof.X||source.RoomY!=proof.Y||!LocalDungeonCombatRules.SupportedDeathSource(source)
                ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result) is not {RoomCleared:true} result||proof.Terminal!=result.DungeonCleared)
                throw new InvalidDataException("Abaddon room lacks its matching committed death");
            if(entry.Day!=day)continue;
            if(First(entry.Dungeon)&&proof.Y==0&&proof.X is >=1 and <=10)floors.Add(proof.X);
            if(!First(entry.Dungeon)&&proof.Terminal)cleared=true;
        }
        bool rewarded=false;
        foreach(var claim in history.Receipts.Values.Where(row=>row.Key.StartsWith("abaddon-fixed:",StringComparison.Ordinal)))
            if(ValidateClaim(history,claim).Entry.Day==day)rewarded=true;
        foreach(var claim in history.Receipts.Values.Where(row=>row.Key.StartsWith("abaddon-floor-mail:",StringComparison.Ordinal)))
            _=LocalAbaddonMailRules.ReadFloor(history,claim);
        return new(history.Character,history.Name,checked((byte)floors.Count),today.Any(row=>First(row.Dungeon)),today.Any(row=>row.Fatigue==10),cleared,rewarded);
    }
    public static long Day(IEnumerable<LocalAbaddonHistory> history,DateTimeOffset now)
    {
        long day=LocalOculusEntryRules.Periods(now).Day;
        foreach(var character in history)
            foreach(var receipt in character.Receipts.Values.Where(row=>row.Key.StartsWith("abaddon-entry:",StringComparison.Ordinal)))
            {
                var entry=JsonSerializer.Deserialize<LocalAbaddonEntry>(receipt.Input)??throw new InvalidDataException("Abaddon history is absent");
                day=Math.Max(day,ReadEntry(character,entry.Run).Day);
            }
        return day;
    }
    public static LocalAbaddonEntry Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        ImmutableArray<LocalAbaddonHistory> history,DateTimeOffset now)
    {
        if(!assets.Current(account)||!Allowed(account.Selected!,run.Definition!.Id)||run.Gate!=Gate||history.IsDefault
            ||history.Count(row=>row.Character==assets.CharacterId)!=1)throw new InvalidDataException("Abaddon admission qualification is absent");
        long day=Day(history,now);var profiles=history.Select(row=>Progress(row,day)).ToArray();var self=profiles.Single(row=>row.Character==assets.CharacterId);
        if(First(run.Definition.Id)&&!self.Registered&&profiles.Count(row=>row.Registered)>=3)
            throw new InvalidDataException("Abaddon first group already bound three characters today");
        ushort cost=First(run.Definition.Id)||self.Charged?(ushort)0:(ushort)10;
        if(cost!=0&&LocalProgressionRules.RefreshFatigue(account.Selected!.Gameplay.Progression,now).Fatigue<cost)
            throw new InvalidDataException("Abaddon first admission requires ten fatigue");
        return new(Policy,assets.CharacterId,run.RunId,run.Definition.Id,day,run.Seed,run.Definition.ResourceHash,cost);
    }
    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var entry=ReadEntry(new(assets.CharacterId,"",assets.Receipts),run.RunId);
        if(entry!=run.AbaddonEntry||entry.Character!=run.CharacterId||entry.Dungeon!=run.Definition?.Id||entry.Seed!=run.Seed
            ||entry.Hash!=run.Definition.ResourceHash||assets.Receipts[EntryKey(run.RunId)].Revision>assets.Revision)
            throw new InvalidDataException("Abaddon run differs from its frozen admission");
    }
    public static LocalAssetsSnapshot AttachRoom(LocalAssetsSnapshot assets,LocalDungeonState run,string death)
    {
        RequireEntry(assets,run);var room=run.Room!;string key=RoomKey(run.RunId,room.X,room.Y);
        var proof=new LocalAbaddonRoom(run.RunId,room.X,room.Y,death,run.DungeonCleared);
        return LocalReceiptChanges.Add(assets,new(key,JsonSerializer.Serialize(proof),"cleared;item-selection-paused"));
    }
}
public sealed record LocalAbaddonRoom(Guid Run,byte X,byte Y,string Death,bool Terminal);
