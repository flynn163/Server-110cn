using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Activity commands share the existing owner, outer asset transaction and durable account fences.</summary>
public sealed class LocalFateExecutor(ILocalAssetsStore store,ILocalFateCatalog catalog,ICommandExecutor inner,
    Func<DateTimeOffset>? utcNow=null,Func<int,int>? entropy=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var definition=catalog.Definition;
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var dungeon=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var fate=context.Snapshot.Get<LocalFateState>()??LocalFateState.Empty;
        var oldAssets=context.Snapshot.Get<LocalAssetsSnapshot>();
        bool activity=definition is not null && dungeon.Current(account) && dungeon.Definition?.Id==definition.DungeonId;
        bool authorized=definition is not null && fate.Current(account) && fate.ResourceHash==definition.ResourceHash;
        bool native=command is LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand
            or LocalDungeonMoveCommand or LocalDungeonSelectionReturnCommand or LocalDungeonReturnCommand;
        bool protectedRun=activity && command is LocalDungeonDeathCommand or LocalCoinRevivalCommand or LocalPlayerDeathCommand
            or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDeathExpiryCommand
            or LocalDungeonBossConfirmationCommand or LocalDungeonPlayResultCommand or LocalDungeonCardScrollCommand
            or LocalDungeonCardLayoutCommand or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand or LocalDungeonSettlementExitCommand;
        if(command is not LocalFateCommand && !(native&&authorized) && !protectedRun)
            return await inner.ExecuteAsync(command,context,token);
        CommandEffect Failure(LocalFateStatus status,string reason)=>new("LocalFate",new LocalFateOutcome(status,account,oldAssets,dungeon,fate,Reason:reason){Definition=definition});
        if(definition is null)return Failure(LocalFateStatus.Rejected,"Activity resources are not available");
        if(account.Selected is not {} character || !LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalFateStatus.LeaseLost,"No current activity owner");
        bool resultExitRetry=command is LocalFateResultExitCommand && fate.HasResultExit(account);
        if(account.Phase!=LocalEntryPhase.TownReady || context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true && !resultExitRetry)
            return Failure(LocalFateStatus.Rejected,"Activity requires a ready scene after native town recovery");
        try
        {
            LocalFateRules.ValidateDefinition(definition);LocalFateRules.ValidateProfile(character.Gameplay.Fate,definition);
            var assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);token.ThrowIfCancellationRequested();
            var profile=character.Gameplay.Fate;var now=(utcNow??(()=>DateTimeOffset.UtcNow))();var random=entropy??RandomNumberGenerator.GetInt32;
            LocalFateProfile nextProfile=profile;LocalAssetsSnapshot nextAssets=assets;
            LocalDungeonState nextDungeon=dungeon;LocalFateState nextFate=fate;
            LocalFateStatus status;LocalFateGroundDrop? ground=null;ushort? collectionSlot=null;
            LocalDungeonActorSpace? actorSpace=null;LocalFateSceneSpace? sceneSpace=null;LocalTownRecovery? recovery=null;
            bool removeBuff=false;var progression=character.Gameplay.Progression;
            byte tier=Client110FateDifficulty.Tier(character.Level,profile,definition);
            bool camp=LocalTownRules.SameArea(LocalTownRules.Point(character),definition.Town.Camp) && character.Level>=definition.MinimumLevel;
            bool loaded=activity && fate.Current(account,dungeon) && fate.ResourceHash==definition.ResourceHash
                && profile.Run?.RunId==dungeon.RunId && profile.Run.ResourceHash==definition.ResourceHash
                && dungeon.Phase==LocalDungeonPhase.Ready;
            LocalGameplayProfile gameplay=character.Gameplay;
            switch(command)
            {
                case LocalFateAuthorizeCommand authorize:
                    if(!authorize.CompleteBody.IsDefaultOrEmpty || !camp || activity || dungeon.Current(account) && dungeon.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                        return Failure(LocalFateStatus.Rejected,"Activity authorization requires the native camp and minimum level without a live run");
                    if(!character.Gameplay.Initialized)return Failure(LocalFateStatus.Rejected,"An initialized character is required");
                    if(profile.Run is {Settled:false})
                    {
                        (nextProfile,gameplay,nextAssets)=Settle(character,profile,definition,assets,now,true,"reconnect-forfeit");
                        progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                    }
                    else if(profile.Run is {Settled:true,Dead:true} && progression.Hp==0)
                    {
                        // A result may commit before the native town-return ACK is lost.
                        // The validated settled run is preserved; this only restores camp health.
                        progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                    }
                    else if(progression.Hp==0)return Failure(LocalFateStatus.Rejected,"A living character is required");
                    if(authorized && fate.Client110Tier==tier && fate.AuthorizationTown==LocalTownRules.Point(character))
                    {status=LocalFateStatus.AuthorizationReplay;nextFate=fate;}
                    else
                    {
                        nextFate=new(context.SessionId,account.Epoch,character.Id,Guid.Empty,Client110FateDifficulty.ChoosePresets(definition,tier,random))
                            {Authorized=true,Client110Tier=tier,AuthorizationTown=LocalTownRules.Point(character),ResourceHash=definition.ResourceHash};
                        status=LocalFateStatus.Authorized;
                    }
                    nextDungeon=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,definition.Town.Gate,[definition.DungeonId]);
                    break;
                case LocalDungeonSelectCommand select:
                    if(!camp || !authorized || tier!=fate.Client110Tier || activity || select.Target!=0 && select.Target!=definition.DungeonId)
                        return Failure(LocalFateStatus.Rejected,"Selector has no native activity authorization");
                    status=dungeon.Current(account)&&dungeon.Phase==LocalDungeonPhase.Selecting?LocalFateStatus.SelectorReplay:LocalFateStatus.Selector;
                    nextDungeon=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Selecting,definition.Town.Gate,[definition.DungeonId]);break;
                case LocalDungeonEnterCommand enter:
                    if(!camp || !authorized || tier!=fate.Client110Tier || fate.AuthorizationTown!=LocalTownRules.Point(character) || !enter.NormalOptions || enter.Dungeon!=definition.DungeonId)
                        return Failure(LocalFateStatus.Rejected,"Activity entry changes authorized source, target or options");
                    if(activity)
                    {
                        if(dungeon.Phase!=LocalDungeonPhase.Loading || !fate.Current(account,dungeon))return Failure(LocalFateStatus.Rejected,"A conflicting activity run is already active");
                        status=LocalFateStatus.EntryReplay;break;
                    }
                    if(profile.Run is {Settled:false})return Failure(LocalFateStatus.Rejected,"The previous activity reward plan must be settled before entry");
                    if(!character.Gameplay.Initialized || progression.Hp==0)return Failure(LocalFateStatus.Rejected,"Activity entry requires a living player");
                    Client110FateDifficulty.ValidatePresets(definition,fate.Client110Tier,fate.Presets);
                    var allocation=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition.LoadingDungeon);
                    actorSpace=allocation.Next;Guid runId=Guid.NewGuid();
                    nextProfile=profile with {Run=new(runId,definition.ResourceHash,fate.Presets)
                    {
                        Client110Tier=fate.Client110Tier,EventId=definition.EventId,DungeonId=definition.DungeonId,PhaseRewards=definition.Rewards,Collection=definition.Collection,
                        ShopProducts=definition.ShopProducts,
                        ShopNodes=Enumerable.Range(0,5).SelectMany(phase=>definition.Layouts[(fate.Presets[phase*2],fate.Presets[phase*2+1])].Nodes.Values
                            .Where(node=>definition.ShopNodeTypes.Contains(node.Type)).Select(node=>$"{phase}:{node.Id}")).ToImmutableHashSet()
                    }};
                    nextDungeon=new(context.SessionId,account.Epoch,character.Id,LocalDungeonPhase.Loading,definition.Town.Gate,[definition.DungeonId],definition.LoadingDungeon,
                        (uint)random(int.MaxValue)){RunId=runId,ActorFirst=allocation.First,RewardLevel=character.Level,StartedAtTimestamp=Stopwatch.GetTimestamp(),
                        Room=definition.LoadingDungeon.Start,Visited=ImmutableHashSet.Create((definition.LoadingDungeon.Start.X,definition.LoadingDungeon.Start.Y))};
                    nextFate=fate with {RunId=runId,ResultSent=false,PublishedDrops=ImmutableHashSet<int>.Empty,LastMutation="",MutationRevision=-1};
                    status=LocalFateStatus.Entered;break;
                case LocalDungeonLoadedCommand:
                    if(!activity || !fate.Current(account,dungeon) || profile.Run?.RunId!=dungeon.RunId
                        || dungeon.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))return Failure(LocalFateStatus.Rejected,"No current activity slice is awaiting loading");
                    status=dungeon.Phase==LocalDungeonPhase.Ready?LocalFateStatus.LoadReplay:LocalFateStatus.Loaded;
                    nextDungeon=dungeon with {Phase=LocalDungeonPhase.Ready,InitializedRooms=dungeon.InitializedRooms.Add((definition.LoadingDungeon.Start.X,definition.LoadingDungeon.Start.Y))};break;
                case LocalDungeonMoveCommand:
                    return Failure(LocalFateStatus.Rejected,"Activity nodes are native layered reports, not ordinary dungeon doors");
                case LocalFateAuxiliaryReportCommand report:
                    if(!activity || !fate.Current(account,dungeon) || profile.Run?.RunId!=dungeon.RunId
                        || dungeon.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                        || !LocalFateRules.AuxiliaryReportOpcodes.Contains(report.Opcode)
                        || report.CompleteBody.IsDefault || report.CompleteBody.Length>1_048_576)
                        return Failure(LocalFateStatus.Rejected,"Auxiliary activity report has no current native run or exceeds the transport bound");
                    // Matched reference delegates these reports to native event scripts.
                    // Their opaque bodies grant no ordinary kills, cards or rewards.
                    status=LocalFateStatus.Ignored;break;
                case LocalFateEmptyConsumptionCommand consumption:
                    if(!loaded || profile.Run!.Dead || profile.Run.Settled || !EmptyConsumption(consumption.CompleteBody))
                        return Failure(LocalFateStatus.Rejected,"Only the native empty material receipt of a living activity run is supported");
                    status=LocalFateStatus.Consumed;break;
                case LocalFateAbilityReportCommand ability:
                    if(!loaded || profile.Run!.Dead || profile.Run.Settled || ability.Kind>2
                        || ability.CompleteBody.IsDefault || ability.CompleteBody.Length is not (12 or 16)
                        || ability.CompleteBody.Length==16 && ability.CompleteBody.AsSpan().Slice(12).IndexOfAnyExcept((byte)0)>=0
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ability.CompleteBody.AsSpan())!=0
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ability.CompleteBody.AsSpan().Slice(4))!=ability.Kind
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ability.CompleteBody.AsSpan().Slice(8))!=ability.ReportedId)
                        return Failure(LocalFateStatus.Rejected,"Ability report has no living loaded activity run or differs from its native fields");
                    // IDs remain client reports under the local delegated policy.
                    // Accepting them creates no asset, permanent stat or reward fact.
                    status=LocalFateStatus.AbilityReported;break;
                case LocalFateNodeCommand node:
                    if(!loaded)return Failure(LocalFateStatus.Rejected,"Node report has no current loaded activity run");
                    var advance=LocalFateRules.Node(profile,definition,node,now);nextProfile=advance.Profile;
                    status=advance.Replay?LocalFateStatus.NodeReplay:LocalFateStatus.Node;
                    if(advance.Type==3)
                    {
                        if(advance.Replay)
                        {
                            // An accepted historical node keeps its acknowledgement, but
                            // a ground object belongs only to its living current phase.
                            if(node.Phase==profile.Run!.Phase && !profile.Run.Dead && !profile.Run.Settled)
                                ground=profile.Run.Drops.SingleOrDefault(drop=>drop.Phase==node.Phase);
                        }
                        else if(definition.SelectCollectionEffect?.Invoke(LocalFateRules.SinSpent(profile,definition),random) is >0 and var effect)
                        {
                            var source=definition.Collection.Single(item=>item.EffectId==effect);
                            var reserved=(context.Snapshot.Get<LocalFateSceneSpace>()??new(context.SessionId)).Reserve(context.SessionId);
                            sceneSpace=reserved.Next;var position=definition.BossPositions[node.Phase];
                            ground=new(reserved.Scene,reserved.Scene,node.Phase,effect,source.Template,position.X,position.Y)
                                {RuleHash=definition.ResourceHash,NodeKey=$"{node.Phase}:{node.Node}"};
                            nextProfile=nextProfile with {Run=nextProfile.Run! with {Drops=nextProfile.Run.Drops.Add(ground)}};
                        }
                    }
                    if(!advance.Replay)nextAssets=Receipt(nextAssets,$"fate-node:{dungeon.RunId:N}:{node.Phase}:{node.Node}",
                        JsonSerializer.Serialize(new{Policy=LocalFateRules.Policy,definition.ResourceHash,node.Phase,node.Node,Body=Convert.ToBase64String(node.CompleteBody.AsSpan()),ground}),
                        JsonSerializer.Serialize(new{nextProfile.ArchangelPoints,nextProfile.StoryCount,Completed=nextProfile.Run!.CompletedPhases.Order()}));
                    break;
                case LocalFateResultCommand result:
                    if(result.CompleteBody.IsDefault || result.CompleteBody.Length is not (8 or 16) || result.CompleteBody.AsSpan().Slice(4).IndexOfAnyExcept((byte)0)>=0)
                        return Failure(LocalFateStatus.Rejected,"Result request has an invalid complete native body");
                    if(!activity)
                    {
                        // Native1894 also queries an empty result without an event
                        // binding. It must not settle a saved or ordinary run.
                        status=LocalFateStatus.ResultQuery;break;
                    }
                    if(!loaded)return Failure(LocalFateStatus.Rejected,"Result request has no current loaded activity run");
                    string resultBody=Convert.ToBase64String(result.CompleteBody.AsSpan());
                    status=profile.Run!.Settled?LocalFateStatus.ResultReplay:LocalFateStatus.Result;
                    if(profile.Run.Settled && profile.Run.ResultBody!=resultBody && profile.Run.ResultBody!="reconnect-forfeit")
                        return Failure(LocalFateStatus.Rejected,"Activity result retry changes its original body");
                    (nextProfile,gameplay,nextAssets)=Settle(character,profile,definition,assets,now,false,resultBody);
                    // A mid-run query cannot close the 110CN retreat path before a result is committed.
                    nextFate=fate with {ResultSent=nextProfile.Run!.Settled};break;
                case LocalFateStoryCloseCommand story:
                    if(story.CompleteBody.IsDefault || story.CompleteBody.Length!=8
                        || Read(story.CompleteBody,0)!=definition.EventId || Read(story.CompleteBody,4)!=7)
                        return Failure(LocalFateStatus.Rejected,"Story-window close requires its complete native lifecycle report");
                    // The native close lifecycle is verified, but neither a
                    // reward nor a reset of byte150 has a confirmed contract.
                    // Preserve the connection and durable facts with a complete
                    // failure envelope until that business contract is closed.
                    return Failure(LocalFateStatus.Rejected,"Story-window close business effect is not yet confirmed");
                case LocalFateRankCommand rank:
                    if(!camp || activity || !BodyRank(rank,definition))return Failure(LocalFateStatus.Rejected,"Rank mutation requires camp and exact event operands");
                    if(fate.Owner==account.OwnerGuid && fate.Epoch==account.Epoch && fate.CharacterId==character.Id
                        && fate.ResourceHash==definition.ResourceHash && fate.LastMutation==rank.RequestIdentity && fate.MutationRevision==character.Revision)
                    {status=LocalFateStatus.RankReplay;break;}
                    if(rank.Action>=4 && profile.Run is {Settled:false,Client110Tier:>0})
                        return Failure(LocalFateStatus.Rejected,"Previous activity must settle before changing sins");
                    nextProfile=LocalFateRules.Rank(profile,definition,rank.Action,rank.Rank);status=LocalFateStatus.Rank;
                    nextFate=new(context.SessionId,account.Epoch,character.Id,Guid.Empty,fate.Current(account)?fate.Presets:[])
                        {Authorized=fate.Current(account),Client110Tier=fate.Client110Tier,AuthorizationTown=fate.AuthorizationTown,ResourceHash=definition.ResourceHash,
                            LastMutation=rank.RequestIdentity,MutationRevision=checked(character.Revision+1)};break;
                case LocalFateEquipCommand equip:
                    if(!camp || activity || !BodyEquip(equip))return Failure(LocalFateStatus.Rejected,"Equipment selection requires camp and exact operands");
                    nextProfile=LocalFateRules.Equip(profile,definition,assets,equip.EffectId,equip.Slot);
                    status=profile.EquippedEffects.SequenceEqual(nextProfile.EquippedEffects)?LocalFateStatus.EquipReplay:LocalFateStatus.Equipped;break;
                case LocalFateShopCommand shop:
                    if(!BodyShop(shop,definition))return Failure(LocalFateStatus.Rejected,"Activity shop request differs from its complete native fields");
                    if(!loaded)return Failure(LocalFateStatus.Rejected,"Activity shop requires the current loaded activity run");
                    if(profile.Run!.Settled)return Failure(LocalFateStatus.Rejected,"Activity shop run has already settled");
                    if(profile.Run.Dead)return Failure(LocalFateStatus.Rejected,"Activity shop character is dead");
                    if(profile.Run.LastNode is not {} currentNode || !definition.ShopNodeTypes.Contains(definition.Layouts[(profile.Run.Presets[profile.Run.Phase*2],profile.Run.Presets[profile.Run.Phase*2+1])].Nodes[currentNode].Type))
                        return Failure(LocalFateStatus.Rejected,"Current activity node is not a shop");
                    if(shop.Kind==0)
                    {
                        if(!definition.ShopProducts.Contains(shop.ProductId))return Failure(LocalFateStatus.Rejected,"Activity shop material is outside the frozen material list");
                    }
                    else
                    {
                        if(shop.Kind is not (1 or 2))return Failure(LocalFateStatus.Rejected,"Unsupported activity shop product kind");
                        if(!definition.ShopPrices.TryGetValue((character.Job,shop.Kind,shop.ProductId),out int price))
                            return Failure(LocalFateStatus.Rejected,"Activity shop product is not offered for this kind and character job");
                        if(shop.Price!=price)return Failure(LocalFateStatus.Rejected,"Activity shop price differs from the frozen offer");
                    }
                    // Native purchase handling consumes the run-local currency and applies the effect.
                    status=LocalFateStatus.Shop;break;
                case LocalFateFactionCommand faction:
                    if(!loaded || profile.Run!.Dead || profile.Run.Settled || faction.Faction is <0 or >1
                        || faction.CompleteBody.IsDefault || faction.CompleteBody.Length is not (12 or 16) || Read(faction.CompleteBody,0)!=definition.EventId
                        || Read(faction.CompleteBody,4)!=9 || Read(faction.CompleteBody,8)!=faction.Faction)
                        return Failure(LocalFateStatus.Rejected,"Faction selection requires a living loaded activity and exact native operands");
                    // Native scripts own this run's faction effects. Confirm only
                    // this scoped action; no points, ranks, collection or rewards.
                    status=LocalFateStatus.Faction;break;
                case LocalFatePickupCommand pickup:
                    if(!loaded || !BodyPickup(pickup))return Failure(LocalFateStatus.Rejected,"Pickup has no current activity visit or complete native telemetry");
                    ground=profile.Run!.Drops.SingleOrDefault(drop=>drop.ObjectKey==pickup.ObjectKey);
                    if(ground is null || ground.RuleHash!=definition.ResourceHash || ground.Phase!=profile.Run.Phase || profile.Run.Dead || profile.Run.Settled)
                        return Failure(LocalFateStatus.Rejected,"Activity pickup does not identify an eligible frozen object");
                    if(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pickup.CompleteBody.AsSpan().Slice(12))!=ground.X
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pickup.CompleteBody.AsSpan().Slice(14))!=ground.Y)
                        return Failure(LocalFateStatus.Rejected,"Pickup changes frozen ground coordinates");
                    string pickupBody=Convert.ToBase64String(pickup.CompleteBody.AsSpan());
                    if(ground.Claimed)
                    {
                        if(ground.PickupBody!=pickupBody)return Failure(LocalFateStatus.Rejected,"Activity pickup retry changes its complete body");
                        status=LocalFateStatus.PickupReplay;
                    }
                    else
                    {
                        nextAssets=LocalFateRules.Collect(account,assets,definition,ground,pickupBody);
                        ground=ground with {Claimed=true,PickupBody=pickupBody};
                        nextProfile=profile with {Run=profile.Run with {Drops=profile.Run.Drops.Select(drop=>drop.ObjectKey==ground.ObjectKey?ground:drop).ToImmutableArray()}};
                        status=LocalFateStatus.PickedUp;
                    }
                    collectionSlot=definition.Collection.Single(item=>item.EffectId==ground.EffectId).Slot;break;
                case LocalFateDeathCommand death:
                    bool shortDeath=death.Client110 && death.CompleteBody.Length==4 && death.Related==0;
                    if(!loaded || !shortDeath && death.CompleteBody.Length!=6 || death.Related!=0 && death.Related!=character.Id
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.CompleteBody.AsSpan())!=death.X
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.CompleteBody.AsSpan().Slice(2))!=death.Y
                        || !shortDeath && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.CompleteBody.AsSpan().Slice(4))!=death.Related)
                        return Failure(LocalFateStatus.Rejected,"Activity death report has no living loaded player");
                    string deathBody=Convert.ToBase64String(death.CompleteBody.AsSpan());
                    if(profile.Run!.Settled)return Failure(LocalFateStatus.Rejected,"Settled activity cannot die again");
                    if(profile.Run.Dead)
                    {
                        if(profile.Run.DeathBody!=deathBody)return Failure(LocalFateStatus.Rejected,"Activity death retry changes its complete body");
                        status=LocalFateStatus.DeathReplay;break;
                    }
                    nextProfile=profile with {Run=profile.Run with {Dead=true,DeathBody=deathBody}};
                    progression=progression with {Hp=0};
                    nextDungeon=dungeon with {DeathCycle=checked(dungeon.DeathCycle+1),Death=new(death.X,death.Y,death.Related,Stopwatch.GetTimestamp(),deathBody)};
                    status=LocalFateStatus.Dead;break;
                case LocalFateResultExitCommand exit:
                    if(exit.CompleteBody.IsDefault || exit.CompleteBody.Length!=3 || exit.Action is not (1 or 2)
                        || exit.Option!=2 || exit.CompleteBody[0]!=exit.Action || exit.CompleteBody[1]!=exit.Option
                        || exit.CompleteBody[2]!=1 && !(definition.Client110Rewards is not null && exit.Action==2 && exit.CompleteBody[2]==0))
                        return Failure(LocalFateStatus.Rejected,"Activity result exit requires the proved native town-return selector");
                    if(fate.HasResultExit(account))
                    {
                        if(exit.Action!=1 || dungeon.Phase!=LocalDungeonPhase.Idle || fate.ResultExitRevision!=character.Revision
                            || fate.ResourceHash!=definition.ResourceHash || fate.ResultExitBody!=Convert.ToBase64String(exit.CompleteBody.AsSpan()))
                            return Failure(LocalFateStatus.Rejected,"Activity exit retry no longer matches its current owner and complete accepted body");
                        status=LocalFateStatus.ReturnReplay;break;
                    }
                    if(!loaded || !profile.Run!.Settled || !fate.ResultSent || !profile.Run.Dead && profile.Run.CompletedPhases.Count!=5)
                        return Failure(LocalFateStatus.Rejected,"Activity exit has no committed result of the current loaded run");
                    if(exit.Action==2){status=LocalFateStatus.ResultExitPreview;break;}
                    progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                    nextDungeon=LocalDungeonState.Empty;
                    nextFate=fate with {Authorized=false,ResultExitBody=Convert.ToBase64String(exit.CompleteBody.AsSpan()),ResultExitRevision=-1};
                    recovery=new(account.OwnerGuid,account.Epoch,character.Id,dungeon.RunId);
                    removeBuff=true;status=LocalFateStatus.Returned;break;
                case LocalDungeonReturnCommand:
                    if(!loaded)return Failure(LocalFateStatus.Rejected,"No loaded activity to return from");
                    (nextProfile,gameplay,nextAssets)=Settle(character,profile,definition,assets,now,true,"return-forfeit");
                    progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                    nextDungeon=LocalDungeonState.Empty;nextFate=LocalFateState.Empty;
                    recovery=new(account.OwnerGuid,account.Epoch,character.Id,dungeon.RunId);removeBuff=true;status=LocalFateStatus.Returned;break;
                case LocalDungeonSelectionReturnCommand:
                    if(activity || !authorized || dungeon.Phase!=LocalDungeonPhase.Selecting)return Failure(LocalFateStatus.Rejected,"Activity selector is not cancellable");
                    nextDungeon=LocalDungeonState.Empty;nextFate=LocalFateState.Empty;
                    recovery=new(account.OwnerGuid,account.Epoch,character.Id,Guid.NewGuid());status=LocalFateStatus.Returned;break;
                case LocalDeathExpiryCommand:
                    // Native activity results own the death-to-camp workflow. The ordinary10-second timer cannot discard it.
                    status=LocalFateStatus.Ignored;break;
                case LocalDungeonDeathCommand:
                    // Native event scripts spawn their own waves; this report is not a standard actor grant.
                    // C1919 is the explicit delegated completion contract; no ordinary reward or clear fact is minted here.
                    status=LocalFateStatus.Ignored;break;
                default:return Failure(LocalFateStatus.Rejected,"Ordinary combat rewards, revival coins and cards do not apply to this activity");
            }
            LocalFateRules.ValidateProfile(nextProfile,definition);
            var nextCharacter=character with {Gameplay=gameplay with {Fate=nextProfile,Progression=progression},State=status==LocalFateStatus.Returned?(byte)0:character.State};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
            try
            {
                if(LocalItemRules.SameProfile(nextCharacter.Gameplay,character.Gameplay))
                    LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
                else LocalCommerceExecutor.ValidatePrepared(account,assets,nextCharacter,nextAssets,write.ProposedAccount,write.ProposedAssets);
                if(status==LocalFateStatus.Rank)nextFate=nextFate with {MutationRevision=write.ProposedAccount.Selected!.Revision};
                if(command is LocalFateResultExitCommand && status==LocalFateStatus.Returned)
                    nextFate=nextFate with {ResultExitRevision=write.ProposedAccount.Selected!.Revision};
                var outcome=new LocalFateOutcome(status,write.ProposedAccount,write.ProposedAssets,nextDungeon,nextFate,true)
                    {Definition=definition,Ground=ground,CollectionSlot=collectionSlot,ActorSpace=actorSpace,SceneSpace=sceneSpace,Recovery=recovery,RemoveInstanceBuff=removeBuff,
                        MailChanged=!nextCharacter.Gameplay.Mailbox.Mails.SequenceEqual(character.Gameplay.Mailbox.Mails)};
                return new("LocalFate",Prepared:new LocalDungeonPreparedEffect(write,new("LocalFate",outcome),Failure(LocalFateStatus.PersistenceFailure,"Activity COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalFateStatus.LeaseLost,"Activity owner or complete durable facts changed");}
        catch(LocalEntryPersistenceException ex){return Failure(LocalFateStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalFateStatus.Rejected,ex.Message);}
    }
    private static (LocalFateProfile Fate,LocalGameplayProfile Gameplay,LocalAssetsSnapshot Assets) Settle(LocalCharacter character,LocalFateProfile profile,
        LocalFateDefinition definition,LocalAssetsSnapshot assets,DateTimeOffset now,bool forfeit,string body)
    {
        var result=LocalFateRules.Settle(profile,definition,now,forfeit,body);var gameplay=character.Gameplay;
        if(result.Profile==profile)return(profile,gameplay,assets);
        string day=LocalFateRules.DayKey(now);
        var run=profile.Run!;
        var mailbox=Client110FateRewards.Deliver(character.Id,gameplay.Mailbox,profile,definition,now);
        var input=JsonSerializer.Serialize(new{definition.ResourceHash,Day=day,Body=body,forfeit,Stages=run.CompletedPhases.Order()});
        var delivered=result.Rewards.Select(reward=>new{reward.Template.TemplateId,reward.Count});
        var summary=run.Client110Tier==0
            ?JsonSerializer.Serialize(new{result.Profile.FullClears,result.Profile.DailyClaims,Delivered=delivered})
            :JsonSerializer.Serialize(new{result.Profile.FullClears,result.Profile.DailyClaims,Delivered=delivered,run.Client110Tier,
                NewMail=mailbox.Mails.Where(mail=>!gameplay.Mailbox.DeliveryReceipts.ContainsKey(mail.DeliveryKey))
                    .Select(mail=>new{mail.DeliveryKey,Attachments=mail.Attachments.Select(a=>new{a.Asset.Template.TemplateId,a.Asset.Count})})});
        var next=Receipt(assets,$"fate-result:{run.RunId:N}",input,summary);
        return(result.Profile,gameplay with {Mailbox=mailbox},next);
    }
    private static LocalAssetsSnapshot Receipt(LocalAssetsSnapshot assets,string key,string input,string result)
    {
        if(assets.Receipts.TryGetValue(key,out var prior))
            return prior.Input==input && prior.Result==result?assets:throw new InvalidDataException("Activity event identity conflicts with its original complete facts");
        return LocalReceiptChanges.Add(assets,new(key,input,result));
    }
    private static bool BodyRank(LocalFateRankCommand command,LocalFateDefinition definition)=>command.RequestIdentity.Length is >0 and <=128
        && !command.CompleteBody.IsDefault && command.CompleteBody.Length is 8 or 12 or 16
        && Read(command.CompleteBody,0)==definition.EventId && Read(command.CompleteBody,4)==command.Action
        && (command.CompleteBody.Length==8?command.Action is 3 or 6 && command.Rank==0:
            (command.CompleteBody.Length!=12 || command.Action is not (3 or 6)) && Read(command.CompleteBody,8)==command.Rank
            && command.CompleteBody.AsSpan().Slice(12).IndexOfAnyExcept((byte)0)<0);
    private static bool BodyEquip(LocalFateEquipCommand command)=>command.RequestIdentity.Length is >0 and <=128 && command.CompleteBody.Length==8
        && Read(command.CompleteBody,0)==command.EffectId && Read(command.CompleteBody,4)==command.Slot;
    private static bool BodyShop(LocalFateShopCommand command,LocalFateDefinition definition)=>!command.CompleteBody.IsDefault && command.CompleteBody.Length is 24 or 32
        && Read(command.CompleteBody,0)==definition.EventId && Read(command.CompleteBody,4)==8 && Read(command.CompleteBody,8)==command.Kind
        && Read(command.CompleteBody,12)==command.ProductId && Read(command.CompleteBody,16)==command.Price && Read(command.CompleteBody,20)==command.Remaining
        && command.Price>=0 && command.Remaining>=0 && (long)command.Price+command.Remaining<=int.MaxValue
        && command.CompleteBody.AsSpan().Slice(24).IndexOfAnyExcept((byte)0)<0;
    private static bool BodyPickup(LocalFatePickupCommand command)=>!command.CompleteBody.IsDefault && command.CompleteBody.Length is 20 or 24
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(command.CompleteBody.AsSpan())==command.ObjectKey
        && command.CompleteBody[4]==0 && command.CompleteBody.AsSpan().Slice(20).IndexOfAnyExcept((byte)0)<0
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(command.CompleteBody.AsSpan().Slice(10))%7==0
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(command.CompleteBody.AsSpan().Slice(16))%7==0;
    private static bool EmptyConsumption(ImmutableArray<byte> body)
    {
        if(body.IsDefault)return false;
        if(body.Length==9)return body.AsSpan()[..8].SequenceEqual<byte>([4,0,0,0,16,0,32,0]) && body[8]<=1;
        if(body.Length!=16)return false;
        uint length=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan());
        if(length>4 || body[checked(4+(int)length)]>1 || body.AsSpan().Slice(checked(5+(int)length)).IndexOfAnyExcept((byte)0)>=0)return false;
        int at=4,end=checked(4+(int)length);bool context=false,space=false;
        uint? Varint()
        {
            uint value=0;
            for(int shift=0;shift<=28;shift+=7)
            {
                if(at>=end)return null;byte part=body[at++];
                if(shift==28 && (part&0xF0)!=0)return null;
                value|=(uint)(part&0x7F)<<shift;if((part&0x80)==0)return value;
            }
            return null;
        }
        while(at<end)
        {
            uint? tag=Varint();
            if(tag==16 && !space)space=true;
            else if(tag==32 && !context)context=true;
            else return false;
            if(Varint()!=0)return false;
        }
        return true;
    }
    private static int Read(ImmutableArray<byte> body,int offset)=>System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan().Slice(offset));
}
