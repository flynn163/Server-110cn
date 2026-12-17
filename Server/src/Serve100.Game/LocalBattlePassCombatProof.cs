using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalBattlePassCombatStep(
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot BeforeAssets,
    LocalAssetsSnapshot NextAssets,
    LocalBattlePassCombatProof Proof);

// Frozen inside the existing accepted ClientDelegated combat operation. It is
// not an alternate death endpoint and does not introduce a new trust policy.
public sealed record LocalBattlePassCombatProof(LocalDungeonState BeforeRun,LocalDungeonState NextRun,
    LocalDungeonRoom Room,ushort Actor,ILocalQuestCatalog Quests)
{
    public LocalEvildomChallengeCombatProof? EvildomChallenge {get;init;}
    public LocalEvildomWarObjectClearProof? EvildomObject {get;init;}
    public ImmutableArray<LocalBattlePassCombatStep> BatchSteps {get;init;}=[];
    public ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next)
    {
        if(!BatchSteps.IsDefaultOrEmpty)
        {
            ValidateBatchEnvelope(account,before,next);
            var batchEvents=ImmutableArray.CreateBuilder<LocalBattlePassMissionEvent>();
            bool revived=before.Receipts.Keys.Any(key=>key.StartsWith($"revive:{BeforeRun.RunId:N}:",StringComparison.Ordinal));
            foreach(var step in BatchSteps)
            {
                var (stepInput,stepResult)=step.Proof.ValidatePending(step.Account,step.BeforeAssets,step.NextAssets);
                batchEvents.Add(new(1));
                if(stepInput.Type==3)batchEvents.Add(new(2));
                if(stepResult.DungeonCleared&&!revived)batchEvents.Add(new(5));
            }
            return batchEvents.ToImmutable();
        }
        if(EvildomChallenge is {} challenge)return challenge.Events(account,before,next);
        if(EvildomObject is {} objective)
        {
            objective.ValidatePending(account,before,next);
            return before.Receipts.Keys.Any(key=>key.StartsWith($"revive:{BeforeRun.RunId:N}:",StringComparison.Ordinal))?[]:[new(5)];
        }
        var (input,result)=ValidatePending(account,before,next);
        var events=ImmutableArray.CreateBuilder<LocalBattlePassMissionEvent>();events.Add(new(1));
        if(input.Type==3)events.Add(new(2));
        if(result.DungeonCleared&&!before.Receipts.Keys.Any(key=>key.StartsWith($"revive:{BeforeRun.RunId:N}:",StringComparison.Ordinal)))
            events.Add(new(5));
        // Type0 requires separately established recommended-dungeon eligibility;
        // type6 requires an authoritative score. Neither follows from this proof.
        return events.ToImmutable();
    }
    public int? MainMissionKill(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalAssetsSnapshot next,
        Func<uint, bool>? isNamedMonster)
    {
        if (EvildomChallenge is not null || EvildomObject is not null) return null;
        if (!BatchSteps.IsDefaultOrEmpty)
        {
            var all = MainMissionKills(account, before, next, isNamedMonster);
            return all.IsEmpty ? null : all[0];
        }
        _ = ValidatePending(account, before, next);
        var definition = BeforeRun.Definition!;
        ushort first = LocalDungeonNavigation.ActorBase(BeforeRun with { Room = Room });
        return MainMissionMonsterType(definition, Room.Monsters[Actor - first], isNamedMonster);
    }

    public ImmutableArray<int> MainMissionKills(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalAssetsSnapshot next,
        Func<uint, bool>? isNamedMonster)
    {
        if (EvildomChallenge is not null || EvildomObject is not null) return [];
        if (!BatchSteps.IsDefaultOrEmpty)
        {
            ValidateBatchEnvelope(account, before, next);
            var builder = ImmutableArray.CreateBuilder<int>(BatchSteps.Length);
            foreach (var step in BatchSteps)
            {
                _ = step.Proof.ValidatePending(step.Account, step.BeforeAssets, step.NextAssets);
                var def = step.Proof.BeforeRun.Definition!;
                ushort stepFirst = LocalDungeonNavigation.ActorBase(step.Proof.BeforeRun with { Room = step.Proof.Room });
                builder.Add(MainMissionMonsterType(def, step.Proof.Room.Monsters[step.Proof.Actor - stepFirst], isNamedMonster));
            }
            return builder.MoveToImmutable();
        }
        return MainMissionKill(account, before, next, isNamedMonster) is { } single ? [single] : [];
    }

    internal static int MainMissionMonsterType(LocalDungeonDefinition definition, LocalDungeonMonster monster,
        Func<uint, bool>? isNamedMonster)
        => monster.Type == 3 ? 2
            : LocalDungeonNamedExperienceRules.IsNamed(definition, monster) || isNamedMonster?.Invoke(monster.Code) == true ? 1 : 0;

    public void ValidateMaterialized(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot materialized)
    {
        if(!BatchSteps.IsDefaultOrEmpty)
        {
            if(account.Selected is null||materialized.Revision!=checked(before.Revision+1))
                throw new InvalidDataException("Battle Pass combat batch was not materialized in a single revision");
            foreach(var step in BatchSteps)
            {
                if(step.Account.OwnerGuid!=account.OwnerGuid||step.Account.Epoch!=account.Epoch
                    ||step.Account.Selected?.Id!=account.Selected.Id)
                    throw new InvalidDataException("Battle Pass combat step owner differs from materialized account");
                string stepKey=step.Proof.ValidateRun(step.Account,before,materialized);
                if(!materialized.Receipts.TryGetValue(stepKey,out var stepReceipt)||stepReceipt.Revision!=materialized.Revision)
                    throw new InvalidDataException("Battle Pass combat batch step was not materialized with its death");
                _=RequirePlayerSource(stepReceipt);
                _=LocalDungeonCombatRules.ReadCommittedDeath(step.Account,materialized,step.Proof.NextRun,step.Proof.Room,step.Proof.Actor,allowScriptTerminal:false);
            }
            return;
        }
        if(EvildomChallenge is {} challenge){challenge.ValidateMaterialized(account,before,materialized);return;}
        if(EvildomObject is {} objective){objective.ValidateMaterialized(account,before,materialized);return;}
        string key=ValidateRun(account,before,materialized);
        if(!materialized.Receipts.TryGetValue(key,out var receipt)||receipt.Revision!=materialized.Revision
            ||materialized.Revision!=checked(before.Revision+1))throw new InvalidDataException("Battle Pass combat proof was not materialized with its death");
        _=RequirePlayerSource(receipt);
        _=LocalDungeonCombatRules.ReadCommittedDeath(account,materialized,NextRun,Room,Actor,allowScriptTerminal:false);
    }
    private void ValidateBatchEnvelope(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(account.Selected is null||next.Owner!=before.Owner||next.Epoch!=before.Epoch||next.CharacterId!=before.CharacterId
            ||BatchSteps[0].Account.OwnerGuid!=account.OwnerGuid||BatchSteps[0].Account.Epoch!=account.Epoch
            ||BatchSteps[0].BeforeAssets.CharacterId!=before.CharacterId||BatchSteps[0].BeforeAssets.Revision!=before.Revision)
            throw new InvalidDataException("Battle Pass combat batch envelope differs from the starting owner");
        var seenActors=new HashSet<ushort>();
        foreach(var step in BatchSteps)
        {
            if(step.Proof.EvildomChallenge is not null||step.Proof.EvildomObject is not null||!step.Proof.BatchSteps.IsDefaultOrEmpty
                ||step.Proof.BeforeRun.RunId!=BeforeRun.RunId||!seenActors.Add(step.Proof.Actor))
                throw new InvalidDataException("Battle Pass combat batch contains an invalid or duplicate step");
            string key=LocalDungeonCombatRules.DeathKey(step.Proof.BeforeRun,step.Proof.Room,step.Proof.Actor);
            if(!step.NextAssets.Receipts.TryGetValue(key,out var stepReceipt)
                ||!next.Receipts.TryGetValue(key,out var finalReceipt)
                ||!LocalItemRules.SameReceipt(stepReceipt,finalReceipt))
                throw new InvalidDataException("Battle Pass combat batch lost a pending step receipt");
        }
    }
    private (LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result) ValidatePending(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        string key=ValidateRun(account,before,next);
        if(next.Owner!=before.Owner||next.Epoch!=before.Epoch||next.CharacterId!=before.CharacterId
            ||!next.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision!=0)
            throw new InvalidDataException("Battle Pass combat proof requires its new pending death receipt");
        var input=RequirePlayerSource(receipt);
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)
            ??throw new InvalidDataException("Battle Pass combat result is absent");
        ushort first=LocalDungeonNavigation.ActorBase(BeforeRun with {Room=Room});var monster=Room.Monsters[Actor-first];
        var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        var report=new LocalDungeonDeathCommand(Actor,body.Length>=6?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]):(ushort)0,body){EvildomParty=input.EvildomParty};
        bool evildomCohort=false;
        if(input.EvildomParty is {} cohort)
        {
            cohort.Validate(account,before,BeforeRun,report);
            evildomCohort=true;
        }
        // Local shared-guild policy credits this accepted member death to
        // each frozen participant through the same complete combat proof.
        if(!LocalDungeonCombatRules.BodyMatches(report)||report.ReportedOwnerKey!=account.Selected!.Id&&!evildomCohort
                &&!LocalExileCombatRules.SharedOwner(BeforeRun,report)&&!LocalBlackPurgatoryCombatRules.SharedOwner(BeforeRun,report)
                &&!LocalGuildPartyDungeonCombatRules.SharedOwner(BeforeRun,report)
            ||LocalDungeonCombatRules.Input(account,BeforeRun,Room,Actor,monster,report,input.ExperienceHash,input.ExperienceAward)!=receipt.Input
            ||JsonSerializer.Serialize(result)!=receipt.Result||result.Actor!=Actor||result.ExperienceAward>input.ExperienceAward
            ||result.Maps.IsDefault||!result.Maps.SequenceEqual(LocalDungeonCombatRules.RoomMaps(Room))
            ||result.Totals.IsDefault||!result.Totals.SequenceEqual(NextRun.MonsterExperienceTotals)
            ||result.ClearElapsedMilliseconds!=NextRun.ClearElapsedMilliseconds)
            throw new InvalidDataException("Battle Pass combat input differs from its frozen player spawn");
        bool roomClear=LocalDungeonCombatRules.ClearsRoomAfterDeath(account.Selected!,Quests,BeforeRun,NextRun,Room,monster,removal:false);
        bool dungeonClear=LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(BeforeRun,NextRun,Room,roomClear,cinematic:false,account.Selected!,Quests);
        if(result.RoomCleared!=(roomClear||dungeonClear)||result.DungeonCleared!=dungeonClear||NextRun.DungeonCleared!=(BeforeRun.DungeonCleared||dungeonClear)
            ||!NextRun.ClearedRooms.SetEquals(roomClear?BeforeRun.ClearedRooms.Add((Room.X,Room.Y)):BeforeRun.ClearedRooms))
            throw new InvalidDataException("Battle Pass combat clear fact differs from the accepted run transition");
        return(input,result);
    }
    private string ValidateRun(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        bool gaeBolgCrossRoomBoss=LocalDungeonCombatRules.IsGaeBolgPhase4Dungeon(BeforeRun.Definition)
            &&!BeforeRun.InCinematicLayer
            &&Room.X==BeforeRun.Definition!.BossX&&Room.Y==BeforeRun.Definition.BossY
            &&BeforeRun.Scene is {} currentScene&&NextRun.Scene==currentScene
            &&BeforeRun.InitializedRooms.Contains((currentScene.X,currentScene.Y));
        bool bakalCrossRoomBoss=BeforeRun.Definition is {Id:>100003149u and <=100003165u}
            &&!BeforeRun.InCinematicLayer
            &&Room.X==BeforeRun.Definition.BossX&&Room.Y==BeforeRun.Definition.BossY
            &&BeforeRun.Scene is {} bakalScene&&NextRun.Scene==bakalScene
            &&BeforeRun.InitializedRooms.Contains((bakalScene.X,bakalScene.Y));
        bool validScene=BeforeRun.Scene==Room&&NextRun.Scene==Room&&BeforeRun.InitializedRooms.Contains((Room.X,Room.Y))
            ||gaeBolgCrossRoomBoss||bakalCrossRoomBoss;
        if(!BeforeRun.Current(account)||BeforeRun.Phase!=LocalDungeonPhase.Ready||BeforeRun.RunId==Guid.Empty
            ||BeforeRun.Definition is null||BeforeRun.InCinematicLayer
                &&!LocalDungeonScriptTerminal.AwakeningLayerLoaded(BeforeRun)&&!LocalNoireCinematic.Loaded(BeforeRun)
                &&!LocalWisdomStory.Loaded(BeforeRun)&&!LocalWeiyangStory.Loaded(BeforeRun)&&!LocalAventusStory.Loaded(BeforeRun)
            ||!validScene
            ||BeforeRun.GuildParty is {} guild&&(!guild.Matches(BeforeRun)||account.Selected?.Gameplay.Guild?.Id!=guild.GuildId)
            ||NextRun.GuildParty!=BeforeRun.GuildParty||!NextRun.PartyCombatMembers.SequenceEqual(BeforeRun.PartyCombatMembers)
            ||!NextRun.PartyCombatSlots.SequenceEqual(BeforeRun.PartyCombatSlots)
            ||(BeforeRun.Death is not null||account.Selected!.Gameplay.Progression.Hp==0)&&!PeerSource(account,before,next)
            ||before.Owner!=account.OwnerGuid||before.Epoch!=account.Epoch||before.CharacterId!=account.Selected!.Id
            ||!NextRun.Current(account)||NextRun.Phase!=BeforeRun.Phase||NextRun.RunId!=BeforeRun.RunId
            ||NextRun.Definition!=BeforeRun.Definition||NextRun.ActorFirst!=BeforeRun.ActorFirst
            ||BeforeRun.DeadActors.Contains(Actor)||!NextRun.DeadActors.SetEquals(BeforeRun.DeadActors.Add(Actor)
                .Union(LocalDungeonCombatRules.BakalDragonLadyCleanupActors(BeforeRun,NextRun,Actor))))
            throw new InvalidDataException("Battle Pass combat proof lacks a current first player death transition");
        ushort first=LocalDungeonNavigation.ActorBase(BeforeRun with {Room=Room});int index=Actor-first;
        if(index<0||index>=Room.Monsters.Length||Room.Monsters[index].Dummy||Room.Monsters[index].AiScriptIndex is not null)
            throw new InvalidDataException("Battle Pass combat actor is not an ordinary generated monster");
        string key=LocalDungeonCombatRules.DeathKey(BeforeRun,Room,Actor);
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Battle Pass combat death is already committed");
        return key;
    }
    private bool PeerSource(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        // Dead recipients need the actual pending/materialized death source;
        // a scene's non-null special-channel identity alone is insufficient.
        string key=LocalDungeonCombatRules.DeathKey(BeforeRun,Room,Actor);
        if(!next.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key)return false;
        var input=RequirePlayerSource(receipt);
        var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        var report=new LocalDungeonDeathCommand(Actor,body.Length>=6?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]):(ushort)0,body){EvildomParty=input.EvildomParty};
        if(!LocalDungeonCombatRules.BodyMatches(report)||account.Selected is not {} character)return false;
        if(input.EvildomParty is {} cohort)
        {
            cohort.Validate(account,before,BeforeRun,report);
            return true;
        }
        return LocalExileCombatRules.PeerCombat(BeforeRun,report,character)||LocalBlackPurgatoryCombatRules.PeerCombat(BeforeRun,report,character)
            ||LocalGuildPartyDungeonCombatRules.PeerCombat(BeforeRun,report,character);
    }
    private static LocalDungeonDeathReceiptInput RequirePlayerSource(LocalRewardReceipt receipt)
    {
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)
            ??throw new InvalidDataException("Battle Pass combat source is absent");
        if(input.Source!=LocalDungeonCombatRules.Source
            ||(input.EvildomParty is null?input.Version!=LocalDungeonCombatRules.Version:!LocalEvildomWarCombatWitness.Shape(input))
            ||input.Class!=1||input.Opcode!=39||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ScriptTerminal is not null||input.Dummy||input.AiScriptIndex is not null)
            throw new InvalidDataException("Battle Pass combat source is not the existing ordinary player attribution policy");
        return input;
    }
}
