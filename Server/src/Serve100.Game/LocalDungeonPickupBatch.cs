using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Plans independent buffered pickups in wire order and publishes one committed owner snapshot.</summary>
public sealed class LocalDungeonPickupExecutor(ILocalAssetsStore store,ICommandExecutor inner,TimeProvider? time=null,
    LocalWeiyangGroundRules? weiyang=null) : ICommandExecutor
{
    public const int MaximumBatchItems=64;
    private readonly TimeProvider _time=time??TimeProvider.System;
    private readonly ICommandExecutor _weiyang=new LocalWeiyangDungeonPickupExecutor(store,inner,time,weiyang);
    private sealed record Planned(LocalDungeonPickupOutcome Outcome,LocalCharacter? Character,string? ReceiptKey=null,string? Input=null);

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalDungeonPickupCommand&&context.Snapshot.Get<LocalDungeonState>()?.WeiyangEntry is not null)
            return await _weiyang.ExecuteAsync(command,context,token);
        if(command is LocalDungeonPickupBatchCommand batch)return await ExecuteBatchAsync(batch.Items,context,token);
        if(command is not LocalDungeonPickupCommand single)return await inner.ExecuteAsync(command,context,token);
        return Single(await ExecuteBatchAsync([single],context,token));
    }
    private static CommandEffect Single(CommandEffect effect)=>effect with
    {
        Name="LocalDungeonPickup",
        Outcome=effect.Outcome is LocalDungeonPickupBatchOutcome batch?batch.Items[0] with
            {Account=batch.Account,Assets=batch.Assets,Run=batch.Run,Apply=batch.Apply}:effect.Outcome,
        Prepared=effect.Prepared is {} prepared?new SinglePrepared(prepared):null
    };
    private sealed class SinglePrepared(IPreparedCommandEffect inner) : IPreparedCommandEffect
    {
        public CommandEffect Success=>Single(inner.Success);
        public CommandEffect? Commit()=>inner.Commit() is {} effect?Single(effect):null;
        public void Dispose()=>inner.Dispose();
    }
    private async ValueTask<CommandEffect> ExecuteBatchAsync(ImmutableArray<LocalDungeonPickupCommand> items,
        CommandContext context,CancellationToken token)
    {
        if(items.IsDefaultOrEmpty||items.Length>MaximumBatchItems)throw new InvalidDataException("Pickup batch exceeds its bounded command capacity");
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var planned=ImmutableArray.CreateBuilder<Planned>();
        var pendingKeys=new HashSet<string>(StringComparer.Ordinal);
        LocalDungeonPickupOutcome Reject(string reason)=>new(LocalDungeonPickupStatus.Rejected,account,assets,run,Reason:reason);
        CommandEffect Result(ImmutableArray<LocalDungeonPickupOutcome> outcomes,LocalAccountSnapshot owner,
            LocalAssetsSnapshot? snapshot,LocalDungeonState dungeon,bool apply=false)
            =>new("LocalDungeonPickupBatch",new LocalDungeonPickupBatchOutcome(outcomes,owner,snapshot,dungeon,apply));
        CommandEffect Failed(string reason)
        {
            var outcomes=planned.Select(row=>row.ReceiptKey is {} key&&pendingKeys.Contains(key)
                ?Reject(reason):row.Outcome.Result==LocalDungeonPickupStatus.Replay
                    ?row.Outcome with {Account=account,Assets=assets,Run=run}:row.Outcome).ToImmutableArray();
            if(outcomes.Length!=items.Length)outcomes=items.Select(_=>Reject(reason)).ToImmutableArray();
            return Result(outcomes,account,assets,run);
        }
        if(run.WeiyangEntry is not null)
            return Result(items.Select(_=>Reject("Weiyang pickups require individual permanent recipe proofs")).ToImmutableArray(),account,assets,run);
        if(!LocalEntryRules.Owns(account,context.SessionId)||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
            ||run.RunId==Guid.Empty||run.Death is not null||account.Selected is not {Gameplay.Initialized:true} character
            ||character.Gameplay.Progression.Hp==0)
            return Result(items.Select(_=>Reject("Pickup requires a living current loaded player and complete native input")).ToImmutableArray(),account,assets,run);
        var room=LocalDungeonStoryLayers.Room(run);
        if(!run.InitializedRooms.Contains((room.X,room.Y)))
            return Result(items.Select(_=>Reject("The pickup room was not confirmed loaded")).ToImmutableArray(),account,assets,run);
        try
        {
            // A single read covers historical/absent objects. New candidates use the
            // immutable owner snapshot and the writer rechecks every durable dependency.
            if(assets is null||!assets.Current(account)||items.Any(item=>!run.GroundDrops.ContainsKey(item.ObjectKey)
                ||assets.Receipts.ContainsKey(LocalDungeonDropRules.PickupKey(run,room,item.ObjectKey))))
                assets=await store.ReadAssetsAsync(account,assets,token);
            token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            var working=assets;var nextRun=run;var nextCharacter=character;
            // A Wisdom pillar can emit many separate objects from one death.
            // The batch only appends pickup receipts, so its committed death,
            // admission and predecessor receipts are fixed in the starting image.
            Dictionary<ushort,LocalDungeonDropRules.GroundOrigin>? origins=
                items.Length>1&&run.Definition!.Id==LocalWisdomRules.Dungeon?new():null;
            ImmutableArray<LocalSpecialAssetGrant> specialGrants=[];
            foreach(var pickup in items)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(!LocalDungeonDropRules.BodyMatches(pickup))throw new InvalidDataException("Pickup requires complete native input");
                    string key=LocalDungeonDropRules.PickupKey(run,room,pickup.ObjectKey);
                    // 90CN 的宝箱掉落在进房时已经入账，拾取只核销那一行，不要求物体死亡凭证。
                    // 110CN 普通拾取走这条批量路径；箱子编号同时在 PassiveObjectCodes 里，
                    // 不能再把它当成一次未提交的被动物体死亡。
                    LocalDungeonRoom originRoom;
                    LocalDungeonDropRules.GroundOrigin source;
                    // The original snapshot still contains a box picked earlier in this batch.
                    // After commit only its pickup receipt remains; never put it back on the ground.
                    run.GroundDrops.TryGetValue(pickup.ObjectKey,out var boxDrop);
                    if(boxDrop is null&&(run.Definition?.Id==4000||LocalNativeSpecialObjectDrops.Enabled(run.Definition))&&working.Receipts.TryGetValue(key,out var claimed))
                        boxDrop=LocalLostLandObjectDrops.ReadClaimedBox(run,room,pickup.ObjectKey,claimed);
                    if(boxDrop is not null&&LocalLostLandObjectDrops.IsBoxDrop(boxDrop))
                    {
                        if(LocalNativeSpecialObjectDrops.IsDrop(boxDrop))LocalNativeSpecialObjectDrops.ValidatePublished(run,room,boxDrop);
                        if(boxDrop.RoomX!=room.X||boxDrop.RoomY!=room.Y)
                            throw new InvalidDataException("The object is not a reward of this room's committed ground source");
                        if(run.Definition?.LostLandDropHash is not {Length:64} boxHash||!boxHash.All(Uri.IsHexDigit))
                            throw new InvalidDataException("The ground reward lacks frozen rule provenance");
                        originRoom=room;
                        source=new([boxDrop],boxHash,new(boxDrop.DeathKey,"lostland-box","planned",working.Revision));
                    }
                    else
                    {
                        ushort actor=checked((ushort)(pickup.ObjectKey>>16));
                        originRoom=LocalDungeonDropRules.ResolveGroundRoom(run,actor);
                        bool reuseOrigin=origins is not null&&nextRun.GroundDrops.ContainsKey(pickup.ObjectKey)
                            &&!working.Receipts.ContainsKey(key);
                        if(reuseOrigin)
                        {
                            if(!origins!.TryGetValue(actor,out source!))
                            {
                                source=LocalDungeonDropRules.ReadCommittedGroundOrigin(account,assets,run,originRoom,actor);
                                origins.Add(actor,source);
                            }
                        }
                        else source=LocalDungeonDropRules.ReadCommittedGroundOrigin(account,working,run,originRoom,actor);
                    }
                    if(source.DropRuleHash is not {Length:64}||!source.DropRuleHash.All(Uri.IsHexDigit))
                        throw new InvalidDataException("The ground reward lacks frozen rule provenance");
                    var drop=source.Drops.SingleOrDefault(row=>row.ObjectKey==pickup.ObjectKey)
                        ??throw new InvalidDataException("The object is not a reward of this room's committed ground source");
                    if(LocalDungeonDropRules.DeathQualificationInvalid(run,originRoom,drop,source.Receipt,working.Revision))
                        throw new InvalidDataException("The death reward qualification has an invalid committed revision or grant");
                    string input=LocalDungeonDropRules.PickupInput(account,run,originRoom,drop,source.DropRuleHash,source.Receipt,pickup);
                    if(working.Receipts.TryGetValue(key,out var prior))
                    {
                        input=LocalDungeonDropRules.PickupReplayInput(prior,account,run,originRoom,drop,source.DropRuleHash,source.Receipt,pickup);
                        LocalAssetGrantResult? grant=null;
                        if(pendingKeys.Contains(key))
                        {
                            if(prior.Input!=input)throw new InvalidDataException("Pickup conflicts with its permanent complete-input receipt");
                        }
                        else grant=LocalDungeonDropRules.ReadPickupReceipt(prior,key,input,drop,working.Revision);
                        if(nextRun.GroundDrops.TryGetValue(pickup.ObjectKey,out var remaining)&&remaining!=drop)
                            throw new InvalidDataException("The published ground object conflicts with its committed source");
                        planned.Add(new(new(LocalDungeonPickupStatus.Replay,account,working,nextRun,drop,grant)
                            {GrantedRows=prior.Grants,SpecialGranted=prior.SpecialGrants.IsDefault?null:prior.SpecialGrants.Single()},nextCharacter,key,input));
                        continue;
                    }
                    if(!nextRun.GroundDrops.TryGetValue(pickup.ObjectKey,out var current)||current!=drop)
                        throw new InvalidDataException("The current ground object is absent or differs from its permanent death receipt");
                    if(source.GrandineBreaks is int breaks&&source.Drops.Count(d=>working.Receipts.ContainsKey(
                        LocalDungeonDropRules.PickupKey(run,originRoom,d.ObjectKey)))>=breaks)
                        throw new InvalidDataException("Grandine pickup requires another building break");
                    var raw=RewardCore(drop.Reward);
                    ImmutableArray<LocalAssetGrant> grants=drop.Reward.Template is {} template
                        ?[new(template,drop.Reward.ItemCount,new(drop.Reward.QualitySeed,drop.Reward.Durability,
                            Reinforcement:drop.Reward.Reinforcement,AmplificationType:drop.Reward.AmplificationType,
                            AmplificationValue:drop.Reward.AmplificationValue,Binding:template.InitialSealed?(byte)1:(byte)0,
                            ExpiresAt:drop.Reward.ExpiresAt){Mythology=drop.Reward.Mythology,Epic110Options=drop.Reward.Epic110Options,InitialAmplification=drop.Reward.AmplificationType!=0},raw)]:[];
                    var candidate=LocalAssetMutations.PlanChange(account,working,[],grants,new(Gold:drop.Reward.Gold),nextCharacter:nextCharacter,preferQuickSlots:false);
                    var grantRows=GrantedStep(working,candidate);
                    ushort slot=grantRows.IsEmpty?(ushort)0:grantRows[0].Slot;
                    ImmutableArray<LocalSpecialAsset> special=default;
                    var candidateCharacter=nextCharacter;
                    var candidateSpecialGrants=specialGrants;
                    if(drop.Reward.Artifact is {} artifact)
                    {
                        var gift=LocalGiftSpecialRewards.Artifact(artifact,_time.GetUtcNow(),drop.Reward.QualitySeed);
                        candidateSpecialGrants=specialGrants.Add(gift);
                        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,candidateSpecialGrants);
                        special=profile.SpecialAssets.Items.Where(row=>!nextCharacter.Gameplay.SpecialAssets.Items
                            .Any(old=>old.Location==row.Location&&old.Slot==row.Slot)).ToImmutableArray();
                        if(special.Length!=1)throw new InvalidDataException("Artifact pickup must create exactly one complete instance");
                        slot=special[0].Slot;candidateCharacter=nextCharacter with {Gameplay=profile};
                    }
                    string result=JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(drop,slot));
                    candidate=LocalAssetMutations.PlanChange(account,candidate,[],[],new(),
                        new LocalRewardReceipt(key,input,result){SpecialGrants=special,PlannedGrants=grantRows},candidateCharacter);
                    // Install a successful candidate only after every per-item check.
                    // A capacity/weight/wallet rejection leaves the prior working state intact.
                    working=candidate;nextCharacter=candidateCharacter;specialGrants=candidateSpecialGrants;
                    nextRun=nextRun with {GroundDrops=nextRun.GroundDrops.Remove(pickup.ObjectKey)};
                    pendingKeys.Add(key);
                    planned.Add(new(new(LocalDungeonPickupStatus.Accepted,account,working,nextRun,drop),nextCharacter,key,input));
                }
                catch(InvalidDataException error){planned.Add(new(Reject(error.Message),null));}
                catch(OverflowException){planned.Add(new(Reject("Pickup wallet or quantity exceeds its capacity"),null));}
            }
            if(pendingKeys.Count==0)return Result(planned.Select(row=>row.Outcome).ToImmutableArray(),account,assets,run);
            nextCharacter=LocalDungeonCheckpoint.Capture(nextCharacter,nextRun);
            var write=await store.PrepareDungeonPickupAsync(account,assets,nextCharacter,working,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,working);
                if(write is ILocalPreparedGameplayPlan)
                {
                    // The joint owner will validate real UID/grant materialization
                    // after its one outer transaction. These rows are never published.
                    var draft=Result(planned.Select(row=>row.Outcome).ToImmutableArray(),write.ProposedAccount,write.ProposedAssets,nextRun,true);
                    return new("LocalDungeonPickupBatch",Prepared:new LocalDungeonPreparedEffect(write,draft,Failed("Pickup commit rolled back")));
                }
                var actual=write.ProposedAssets;
                var outcomes=planned.Select(row=>
                {
                    if(row.Outcome.Result==LocalDungeonPickupStatus.Rejected)return row.Outcome;
                    var receipt=actual.Receipts[row.ReceiptKey!];var drop=row.Outcome.Drop!;
                    var grant=LocalDungeonDropRules.ReadPickupReceipt(receipt,row.ReceiptKey!,row.Input!,drop,actual.Revision);
                    var projection=MaterializeProjection(row.Outcome.Assets!,actual);
                    var owner=MaterializeProjection(row.Character!,write.ProposedAccount);
                    return row.Outcome with {Account=owner,Assets=projection,Granted=grant,GrantedRows=receipt.Grants,
                        SpecialGranted=receipt.SpecialGrants.IsDefault?null:receipt.SpecialGrants.Single()};
                }).ToImmutableArray();
                var success=Result(outcomes,write.ProposedAccount,actual,nextRun,true);
                return new("LocalDungeonPickupBatch",Prepared:new LocalDungeonPreparedEffect(write,success,Failed("Pickup commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failed("Pickup account owner or revision is stale");}
        catch(LocalEntryPersistenceException error){return Failed("Pickup persistence rolled back: "+error.Phase);}
        catch(InvalidDataException error){return Failed(error.Message);}
        catch(OverflowException){return Failed("Pickup wallet or quantity exceeds its capacity");}
    }
    private ImmutableArray<byte> RewardCore(LocalDungeonDropReward reward)
    {
        var raw=LocalMythologyRules.Raw(reward.Mythology);
        if(reward.ExpiresAt is {} expiry)
        {
            if(expiry<=_time.GetUtcNow().ToUnixTimeSeconds())throw new InvalidDataException("The frozen ground item has expired");
            var core=raw.IsDefault?new byte[119]:raw.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)expiry));raw=core.ToImmutableArray();
        }
        if(reward.Template?.InitialSealed==true)raw=(raw.IsDefault?ImmutableArray.CreateRange(new byte[119]):raw).SetItem(13,1);
        if(reward.Reinforcement!=0)raw=(raw.IsDefault?ImmutableArray.CreateRange(new byte[119]):raw).SetItem(10,reward.Reinforcement);
        if(reward.AmplificationType!=0)
        {
            var core=raw.IsDefault?new byte[119]:raw.ToArray();core[19]=LocalItemAmplificationRules.VisibleType(reward.AmplificationType);
            BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(20),LocalItemAmplificationRules.VisibleValue(reward.AmplificationType,reward.AmplificationValue));raw=core.ToImmutableArray();
        }
        return raw;
    }
    private static ImmutableArray<LocalAssetGrantResult> GrantedStep(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        if(before.Weapons==after.Weapons&&before.Items==after.Items)return [];
        var old=LocalItemRules.All(before).ToDictionary(GrantIdentity);
        return LocalItemRules.All(after).OrderBy(row=>row.Location).ThenBy(row=>row.Slot).Select(row=>
        {
            uint count=old.GetValueOrDefault(GrantIdentity(row))?.Count??0;
            return new LocalAssetGrantResult(row.InstanceId,row.Template.TemplateId,row.Location,row.Slot,row.Count>count?row.Count-count:0);
        }).Where(row=>row.Granted>0).ToImmutableArray();

        static (Guid Uid,uint Template,byte Location,ushort Slot) GrantIdentity(LocalItemAsset row)
            =>row.InstanceId==Guid.Empty?(Guid.Empty,row.Template.TemplateId,row.Location,row.Slot):(row.InstanceId,0U,(byte)0,(ushort)0);
    }
    private static LocalAssetsSnapshot MaterializeProjection(LocalAssetsSnapshot planned,LocalAssetsSnapshot actual)
    {
        var rows=LocalItemRules.All(actual);
        return LocalItemRules.WithItems(planned,LocalItemRules.All(planned).Select(row=>row.InstanceId!=Guid.Empty?row:
            row with {InstanceId=rows.Single(real=>real.Template.TemplateId==row.Template.TemplateId&&real.Location==row.Location&&real.Slot==row.Slot).InstanceId}))
            with {Revision=actual.Revision,AccountRevision=actual.AccountRevision,Receipts=actual.Receipts};
    }
    private static LocalAccountSnapshot MaterializeProjection(LocalCharacter planned,LocalAccountSnapshot actual)
    {
        var profile=planned.Gameplay with {SpecialAssets=planned.Gameplay.SpecialAssets with
            {Items=planned.Gameplay.SpecialAssets.Items.Select(row=>row.InstanceId!=Guid.Empty?row:
                actual.Selected!.Gameplay.SpecialAssets.Items.Single(real=>real.Location==row.Location&&real.Slot==row.Slot)).ToImmutableArray()}};
        var character=actual.Selected! with {Gameplay=profile};
        return actual with {Selected=character,Characters=actual.Characters.Select(row=>row.Id==character.Id?character:row).ToImmutableArray()};
    }
}
