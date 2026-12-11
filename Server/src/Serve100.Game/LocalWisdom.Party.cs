using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalWisdomRules
{
    internal static void ValidatePartyWrite(LocalGuildPartyDungeonMemberCommit member,SessionCommand command,LocalDungeonState admitted)
    {
        var previous=member.Expected.Selected!;
        var definition=admitted.Definition!;
        if(member.Character.Id!=admitted.CharacterId||!admitted.Current(member.Expected)
            ||member.Character.Gameplay.OperationHopeEntries!=previous.Gameplay.OperationHopeEntries)
            throw new InvalidDataException("Wisdom party write changed the admitted character or an unrelated entry counter");
        string key=EntryKey(admitted.RunId);
        Validate(definition.WisdomReward!);
        if(command is LocalDungeonEnterCommand entry)
        {
            if(entry.Dungeon!=Dungeon||entry.Difficulty!=definition.Difficulty||previous.Level<96||
                (admitted.Gate!=Client110Gate&&previous.Level<=100&&previous.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12177)==0)||
                member.BeforeRun is not {Phase:LocalDungeonPhase.Selecting} selector||!SupportedGate(selector.Gate)||
                selector.Gate!=admitted.Gate||
                selector.SharedPartyGeneration!=admitted.SharedPartyGeneration||!selector.Current(member.Expected)||
                !selector.Permissions.Contains(Dungeon)||admitted.Phase!=LocalDungeonPhase.Loading||
                member.Before.Receipts.ContainsKey(key)||!member.Assets.Receipts.TryGetValue(key,out var receipt)||
                receipt.Revision!=0||!receipt.Grants.IsDefaultOrEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)
                throw new InvalidDataException("Wisdom party entry lacks the member's qualified selector or fresh admission");
            var input=ReadEntry(receipt,admitted);
            // Reapply the actual recorded stack identities to the original inventory. This
            // catches a valid-looking invoice without its debit and unrelated grants or receipts.
            var expected=LocalAssetMutations.PlanChange(member.Expected,member.Before,input.Debits,[],new(),
                new(key,receipt.Input,"admitted"),member.Character);
            if(!LocalItemRules.SameAssets(expected,member.Assets))
                throw new InvalidDataException("Wisdom party entry differs from the admitted ticket debit");
            var before=previous.Gameplay.Progression;
            var after=member.Character.Gameplay.Progression;
            int available=before.FatigueDay!=0&&after.FatigueDay>before.FatigueDay?before.FatigueLimit:before.Fatigue;
            if(after.FatigueDay<before.FatigueDay||available==0||after.Fatigue!=Math.Max(0,available-definition.EntryFatigueCost)||
                (after with {FatigueDay=before.FatigueDay,Fatigue=before.Fatigue,LuckPoints=before.LuckPoints})!=before||
                !LocalAuctionRules.SamePlannedCharacter(previous with {Gameplay=previous.Gameplay with {Progression=after}},member.Character))
                throw new InvalidDataException("Wisdom party entry differs from the member's fatigue cost");
        }
        else
        {
            RequireEntry(member.Before,admitted);
            if(!member.Assets.Receipts.TryGetValue(key,out var retained)||!LocalItemRules.SameReceipt(member.Before.Receipts[key],retained))
                throw new InvalidDataException("Wisdom party event changed a committed admission");
            var next=member.NextRun;
            if(next.Phase==LocalDungeonPhase.Idle
                ?command is not (LocalDungeonSettlementExitCommand {Action:1} or LocalGuildPartyDungeonReturnCommand)
                :!LocalOperationHopeAdmission.IsWisdomPartyRun(next)||!next.Current(member.Expected)
                    ||next.RunId!=admitted.RunId||next.Seed!=admitted.Seed||next.ActorFirst!=admitted.ActorFirst
                    ||next.SharedPartyGeneration!=admitted.SharedPartyGeneration
                    ||next.Definition!=definition
                    ||!next.PartyCombatMembers.SequenceEqual(admitted.PartyCombatMembers)||!next.PartyCombatSlots.SequenceEqual(admitted.PartyCombatSlots))
                throw new InvalidDataException("Wisdom party event changed the member's frozen dungeon or reward");
            if(command is LocalDungeonPickupCommand pickup)ValidatePartyPickups(member,[pickup]);
            if(command is LocalDungeonPickupBatchCommand batch)ValidatePartyPickups(member,batch.Items);
            if(command is LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand)
                ValidatePartyDeathDrops(member);
        }
        LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
            LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
    }

    private static void ValidatePartyDeathDrops(LocalGuildPartyDungeonMemberCommit member)
    {
        var run=member.BeforeRun;
        var next=member.NextRun;
        var room=run.Room??run.Definition!.Start;
        var ground=run.GroundDrops;
        foreach(ushort actor in next.DeadActors.Except(run.DeadActors))
        {
            string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
            if(member.Before.Receipts.ContainsKey(key)||!member.Assets.Receipts.TryGetValue(key,out var receipt))
                throw new InvalidDataException("Wisdom party death lost its new personal death receipt");
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input);
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result);
            if(input is null||result is null||input.OwnerGuid!=run.Owner||input.Character!=run.CharacterId||
                input.Epoch!=run.Epoch||input.RunId!=run.RunId||input.Actor!=actor||result.Actor!=actor)
                throw new InvalidDataException("Wisdom party death belongs to another member or spawn");
            LocalDungeonDropRules.ValidateDrops(run,room,actor,run.CharacterId,result.Drops);
            RequirePillarDeathRewards(member.Expected,member.Before,next,room,input,result,checked(member.Before.Revision+1));
            foreach(var drop in result.Drops)ground=ground.Add(drop.ObjectKey,drop);
        }
        if(ground.Count!=next.GroundDrops.Count||ground.Any(pair=>next.GroundDrops.GetValueOrDefault(pair.Key)!=pair.Value))
            throw new InvalidDataException("Wisdom party death must retain every unclaimed drop and publish its complete personal reward");
    }

    private static void ValidatePartyPickups(LocalGuildPartyDungeonMemberCommit member,ImmutableArray<LocalDungeonPickupCommand> requests)
    {
        var run=member.BeforeRun;var room=run.Room??run.Definition!.Start;
        var expected=run.GroundDrops;
        var receipts=LocalReceiptChanges.NewReceipts(member.Before,member.Assets);
        var sources=new Dictionary<ushort,LocalDungeonDropRules.GroundOrigin>();
        int consumed=0;
        foreach(var group in requests.GroupBy(request=>request.ObjectKey))
        {
            if(!expected.TryGetValue(group.Key,out var drop)||member.NextRun.GroundDrops.ContainsKey(group.Key))continue;
            string key=LocalDungeonDropRules.PickupKey(run,room,group.Key);
            if(!sources.TryGetValue(drop.MonsterActor,out var source))
                sources.Add(drop.MonsterActor,source=LocalDungeonDropRules.ReadCommittedGroundOrigin(member.Expected,member.Before,run,room,drop.MonsterActor));
            if(drop.OwnerActorKey!=run.CharacterId||!source.Drops.Contains(drop)||
                member.Before.Receipts.ContainsKey(key)||!member.Assets.Receipts.TryGetValue(key,out var receipt)||
                !group.Any(pickup=>LocalDungeonDropRules.BodyMatches(pickup)&&
                    receipt.Input==LocalDungeonDropRules.PickupInput(member.Expected,run,room,drop,source.DropRuleHash,source.Receipt,pickup)))
                throw new InvalidDataException("Wisdom party pickup lacks its member's original ground qualification");
            expected=expected.Remove(group.Key);
            consumed++;
        }
        if(receipts.Length!=consumed||expected.Count!=member.NextRun.GroundDrops.Count||
            expected.Any(pair=>member.NextRun.GroundDrops.GetValueOrDefault(pair.Key)!=pair.Value))
            throw new InvalidDataException("Wisdom party pickup must consume exactly the receipted personal objects");
    }
}
