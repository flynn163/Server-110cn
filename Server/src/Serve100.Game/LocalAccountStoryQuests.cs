using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAccountStoryClaim(ushort Character,string ObjectiveHash,string Input,string Result);
public sealed partial record LocalAdventureState
{
    // Permanent account facts use the existing account JSON and owner transaction.
    public ImmutableDictionary<ushort,LocalAccountStoryClaim> StoryClaims {get;init;}=ImmutableDictionary<ushort,LocalAccountStoryClaim>.Empty;
    public ImmutableSortedSet<ushort> AccountClearedQuests {get;init;}=ImmutableSortedSet<ushort>.Empty;
    public bool SameStories(LocalAdventureState other)=>(ReferenceEquals(StoryClaims,other.StoryClaims)
        ||StoryClaims.Count==other.StoryClaims.Count&&StoryClaims.All(p=>other.StoryClaims.GetValueOrDefault(p.Key)==p.Value))
        &&(ReferenceEquals(AccountClearedQuests,other.AccountClearedQuests)
            ||AccountClearedQuests.Count==other.AccountClearedQuests.Count&&AccountClearedQuests.SequenceEqual(other.AccountClearedQuests));
}

public sealed record LocalAccountStoryPlan(LocalQuestDefinition Quest,LocalCharacter Character,LocalAssetsSnapshot Assets);
public interface ILocalAccountStoryStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountStoryAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAccountStoryPlan plan,CancellationToken token);
}

public static class LocalAccountStoryRules
{
    public const ushort Client110SeonHiddenQuest = 21304;
    public const string Client110SeonHiddenQuestHash = "2240CC27FAC7426A69EE8BBBFD8D6BF688072D4C5674C9370622A71AEB81D46A";
    public const ushort Client110StrangeAuraQuest = 21321;
    public static readonly ImmutableDictionary<ushort,string> Client110HiddenQuests =
        ImmutableDictionary<ushort,string>.Empty
            .Add(Client110SeonHiddenQuest,Client110SeonHiddenQuestHash)
            .Add(Client110StrangeAuraQuest,"B337C020B28A103DB1485648FC10DA28A279BE5AEB878D18769EF55A0B267AF8");

    public static bool Known(ushort id)=>id is 3100 or 3101 || Client110HiddenQuests.ContainsKey(id);

    public static bool Client110HiddenSource(ushort id, string hash)
        => Client110HiddenQuests.TryGetValue(id,out var expected) && hash == expected;
    public static void Validate(LocalAdventureState state)
    {
        if(state.StoryClaims is null||state.AccountClearedQuests is null)throw new InvalidDataException("Invalid account story claims");
        if(state.AccountClearedQuests.Any(id=>id is 0 or >=40000))
            throw new InvalidDataException("Invalid permanent account cleared quest ID");
        foreach(var (id,claim) in state.StoryClaims)
        {
            if(!Known(id)||claim is null||Client110HiddenQuests.ContainsKey(id)&&!Client110HiddenSource(id,claim.ObjectiveHash)||claim.Character==0||string.IsNullOrEmpty(claim.ObjectiveHash)||claim.ObjectiveHash.Length!=64||!claim.ObjectiveHash.All(Uri.IsHexDigit)
                ||claim.Input is null||claim.Result is null||claim.Input.Length>256||claim.Result.Length>8192)
                throw new InvalidDataException("Invalid permanent account story identity");
            var request=JsonSerializer.Deserialize<LocalQuestCompleteCommand>(claim.Input);
            var receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(claim.Result);
            if(request!=new LocalQuestCompleteCommand(id)||receipt is null||receipt.QuestId!=id||receipt.ObjectiveHash!=claim.ObjectiveHash
                ||receipt.Rewards.IsDefault||!receipt.Rewards.IsEmpty||receipt.DailyDay!=0||receipt.DungeonRunId!=Guid.Empty)
                throw new InvalidDataException("Account story claim differs from its ordinary reward receipt");
        }
    }

    public static LocalGameplayProfile Inherit(LocalGameplayProfile profile,LocalAdventureState state)
    {
        Validate(state);
        var quests=profile.Quests;
        foreach(ushort id in state.StoryClaims.Keys)
            if(quests.Cleared.GetValueOrDefault(id)!=1||quests.Active.ContainsKey(id))
                quests=quests with {Cleared=quests.Cleared.SetItem(id,1),Active=quests.Active.Remove(id)};
        foreach(ushort id in state.AccountClearedQuests)
            if(quests.Cleared.GetValueOrDefault(id)==0||quests.Active.ContainsKey(id))
                quests=quests with {Cleared=quests.Cleared.GetValueOrDefault(id)==0?quests.Cleared.SetItem(id,1):quests.Cleared,Active=quests.Active.Remove(id)};
        return ReferenceEquals(quests,profile.Quests)?profile:profile with {Quests=quests};
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAccountStoryPlan plan)
    {
        var q=plan.Quest;
        if(!q.AccountStory||!Known(q.Id)||Client110HiddenQuests.ContainsKey(q.Id)&&!Client110HiddenSource(q.Id,q.Hash)||q.HasUnsupportedEligibility||q.UnsupportedReason is not null
            ||account.Selected is not {} previous||previous.Id!=plan.Character.Id||account.Adventure.StoryClaims.ContainsKey(q.Id)
            ||account.Characters.Any(c=>c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0)
            ||!previous.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)||active.ObjectiveHash!=q.Hash||active.Remaining.Any(n=>n!=0)
            ||q.Id==Client110SeonHiddenQuest&&!LocalQuestTownRange.HasArrival(active,q)
            ||q.Id==Client110StrangeAuraQuest&&!active.NpcMet
            ||plan.Character.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=1||plan.Character.Gameplay.Quests.Active.ContainsKey(q.Id)
            ||before.Receipts.ContainsKey("quest:"+q.Id)||!plan.Assets.Receipts.ContainsKey("quest:"+q.Id))
            throw new InvalidDataException("Account story has no fresh qualified completion");
        Validate(account.Adventure);
    }

    public static LocalAccountSnapshot Proposed(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest)
    {
        var receipt=assets.Receipts["quest:"+quest.Id];
        var next=LocalAssetsRules.ProposedGameplayAccount(account,before,character,assets);
        var state=next.Adventure with {StoryClaims=next.Adventure.StoryClaims.Add(quest.Id,
            new(character.Id,quest.Hash,receipt.Input,receipt.Result))};
        Validate(state);
        return next with {Adventure=state,Characters=next.Characters.Select(c=>
        {
            if(c.Id==character.Id)return next.Selected!;
            var profile=Inherit(c.Gameplay,state);
            return ReferenceEquals(profile,c.Gameplay)?c:c with {Gameplay=profile,Revision=checked(c.Revision+1)};
        }).ToImmutableArray()};
    }
}

public sealed record LocalAccountQuestCompletionPlan(
    LocalQuestDefinition Quest,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    LocalContractGrantProof? ContractGrant=null);

public sealed record LocalAccountQuestSyncPlan(
    ImmutableSortedSet<ushort> QuestIds,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets);

public interface ILocalAccountQuestStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountQuestCompletionAsync(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalAccountQuestCompletionPlan plan,
        CancellationToken token);

    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountQuestSyncAsync(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalAccountQuestSyncPlan plan,
        CancellationToken token);
}

public static class LocalAccountQuestRules
{
    public static ImmutableSortedSet<ushort> CollectClearedIds(LocalAccountSnapshot account,ILocalQuestCatalog? catalog)
    {
        var ids=account.Adventure.AccountClearedQuests;
        if(ids.IsEmpty&&catalog is null)return ids;
        var builder=ids.ToBuilder();
        if(catalog is not null)
        {
            foreach(var character in account.Characters)
            {
                foreach(var (id,flag) in character.Gameplay.Quests.Cleared)
                {
                    if(flag!=0&&id is >0 and <40000&&catalog.Get(id) is {AccountShared:true})
                        builder.Add(id);
                }
            }
        }
        return builder.ToImmutable();
    }

    public static bool IsClearedByAccount(LocalAccountSnapshot account,ushort questId)
        =>account.Adventure.AccountClearedQuests.Contains(questId)
            ||account.Characters.Any(c=>c.Gameplay.Quests.Cleared.GetValueOrDefault(questId)!=0);

    public static bool NeedsSync(LocalAccountSnapshot account,ILocalQuestCatalog catalog)
    {
        var cleared=CollectClearedIds(account,catalog);
        return NeedsSync(account,cleared);
    }

    public static bool NeedsSync(LocalAccountSnapshot account,ImmutableSortedSet<ushort> clearedIds)
    {
        if(clearedIds.IsEmpty)return false;
        if(!clearedIds.IsSubsetOf(account.Adventure.AccountClearedQuests))return true;
        foreach(var c in account.Characters)
        {
            var quests=c.Gameplay.Quests;
            foreach(ushort id in clearedIds)
            {
                if(quests.Cleared.GetValueOrDefault(id)==0||quests.Active.ContainsKey(id))
                    return true;
            }
        }
        return false;
    }

    public static LocalCharacter ApplyToCharacter(LocalCharacter character,ImmutableSortedSet<ushort> clearedIds)
    {
        if(clearedIds.IsEmpty)return character;
        var quests=character.Gameplay.Quests;
        var cleared=quests.Cleared;
        var active=quests.Active;
        bool changed=false;
        foreach(ushort id in clearedIds)
        {
            if(cleared.GetValueOrDefault(id)==0)
            {
                cleared=cleared.SetItem(id,1);
                changed=true;
            }
            if(active.ContainsKey(id))
            {
                active=active.Remove(id);
                changed=true;
            }
        }
        return !changed?character
            :character with {Gameplay=character.Gameplay with {Quests=quests with {Cleared=cleared,Active=active}}};
    }

    public static void ValidateCompletionPlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAccountQuestCompletionPlan plan)
    {
        var q=plan.Quest;
        if(!q.AccountShared||q.UnsupportedReason is not null||q.HasUnsupportedEligibility
            ||account.Selected is not {} previous||previous.Id!=plan.Character.Id
            ||account.Adventure.AccountClearedQuests.Contains(q.Id)
            ||account.Characters.Any(c=>c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0))
            throw new InvalidDataException("Account quest has no fresh qualified completion");
        if(plan.Character.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)==0
            ||plan.Character.Gameplay.Quests.Active.ContainsKey(q.Id))
            throw new InvalidDataException("Account quest completion did not mark the quest cleared");
        string key=LocalDailyQuestRules.CompletionKey(plan.Character.Gameplay,q);
        if(before.Receipts.ContainsKey(key)||!plan.Assets.Receipts.ContainsKey(key))
            throw new InvalidDataException("Account quest completion has no fresh completion receipt");
        LocalAccountStoryRules.Validate(account.Adventure);
    }

    public static void ValidateSyncPlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAccountQuestSyncPlan plan)
    {
        if(account.Selected is not {} previous||previous.Id!=plan.Character.Id
            ||plan.QuestIds is null||plan.QuestIds.IsEmpty||plan.QuestIds.Any(id=>id is 0 or >=40000))
            throw new InvalidDataException("Account quest sync plan has invalid target state");
        foreach(ushort id in plan.QuestIds)
        {
            if(!account.Adventure.AccountClearedQuests.Contains(id)
                &&!account.Characters.Any(c=>c.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0))
                throw new InvalidDataException("Account quest sync cannot fabricate an uncleared quest");
            if(plan.Character.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0
                ||plan.Character.Gameplay.Quests.Active.ContainsKey(id))
                throw new InvalidDataException("Account quest sync did not update selected character");
        }
        LocalAccountStoryRules.Validate(account.Adventure);
    }

    public static LocalAccountSnapshot ProposedCompletion(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest)
    {
        var next=LocalAssetsRules.ProposedGameplayAccount(account,before,character,assets);
        var state=next.Adventure with {AccountClearedQuests=next.Adventure.AccountClearedQuests.Add(quest.Id)};
        LocalAccountStoryRules.Validate(state);
        ImmutableSortedSet<ushort> added=[quest.Id];
        return next with {Adventure=state,Characters=next.Characters.Select(c=>
        {
            if(c.Id==character.Id)return next.Selected!;
            var updated=ApplyToCharacter(c,added);
            return ReferenceEquals(updated,c)?c:updated with {Revision=checked(c.Revision+1)};
        }).ToImmutableArray()};
    }

    public static LocalAccountSnapshot ProposedSync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot assets,ImmutableSortedSet<ushort> questIds)
    {
        var next=LocalAssetsRules.ProposedGameplayAccount(account,before,character,assets);
        var state=next.Adventure with {AccountClearedQuests=next.Adventure.AccountClearedQuests.Union(questIds)};
        LocalAccountStoryRules.Validate(state);
        return next with {Adventure=state,Characters=next.Characters.Select(c=>
        {
            if(c.Id==character.Id)return next.Selected!;
            var updated=ApplyToCharacter(c,questIds);
            return ReferenceEquals(updated,c)?c:updated with {Revision=checked(c.Revision+1)};
        }).ToImmutableArray()};
    }
}
