using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalLevel100CapsuleCommand(ushort Slot,byte List,uint Reserved,uint Action,uint Argument0,uint Argument1,ushort Sequence) : SessionCommand;
public sealed record LocalLevel100CapsuleDefinition(LocalItemTemplate Template,uint NativeAction,byte TargetLevel,
    uint CooldownMilliseconds,ImmutableArray<string> UsablePlaces)
{public string? UnsupportedReason {get;init;} public byte MaximumLevel {get;init;}=99;public uint? CooldownGroup {get;init;}
public bool ForbidScene8 {get;init;}}
public enum LocalLevel100CapsuleStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalLevel100CapsuleReplay(string Scene,LocalLevel100CapsuleCommand? Request,long Revision,long AccountRevision) : IModuleState
{public static LocalLevel100CapsuleReplay Empty {get;}=new("",null,-1,-1);}
public sealed record LocalLevel100CapsuleOutcome(LocalLevel100CapsuleStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,bool Apply=false,LocalLevel100CapsuleReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets,Replay??LocalLevel100CapsuleReplay.Empty]:[];
}
public sealed partial record LocalGameplayProfile
{public long Level100CapsuleCooldownUntilMilliseconds {get;init;}}

public static class LocalLevel100CapsuleRules
{
    public const uint TemplateId=490016725;
    public const uint NativeAction=193;
    public static LocalCharacter Use(LocalCharacter character,ILocalProgressionCatalog progression,ILocalSkillCatalog skills,CancellationToken token=default)
        =>Use(character,100,0,progression,skills,token);
    public static LocalCharacter Use(LocalCharacter character,uint selectedGrow,ILocalProgressionCatalog progression,ILocalSkillCatalog skills,CancellationToken token=default)
        =>Use(character,100,selectedGrow,progression,skills,token);
    public static LocalCharacter Use(LocalCharacter character,byte targetLevel,uint selectedGrow,
        ILocalProgressionCatalog progression,ILocalSkillCatalog skills,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var before=character.Gameplay;
        byte maxLevel=progression.EffectiveMaxLevel;
        if(!before.Initialized||character.Job>16||targetLevel<2||targetLevel>maxLevel
            ||character.Level==0||character.Level>=targetLevel||before.Progression.GrowType>>4>3
            ||(before.Progression.GrowType&15)>5)
            throw new InvalidDataException("Level capsule requires an initialized character below its verified target");
        byte branch=(byte)(before.Progression.GrowType&15);
        byte growType=before.Progression.GrowType;
        if(character.Job is not (9 or 10)&&branch==0)
        {
            if(growType!=0||selectedGrow is <1 or >5||!skills.SupportsBranch(character.Job,(byte)selectedGrow))
                throw new InvalidDataException("Capsule profession selection is not a supported current job branch");
            branch=checked((byte)selectedGrow);growType=branch;
        }
        else if(selectedGrow!=0)
            throw new InvalidDataException("An already advanced or special profession capsule requires no profession selection");
        if(character.Job is 9 or 10?branch!=0:!skills.SupportsBranch(character.Job,branch))
            throw new InvalidDataException("Level100 capsule requires the character's existing supported branch");
        LocalSkillsRules.Validate(before.Skills);
        long previous=-1;
        for(byte level=1;level<targetLevel;level++)
        {
            token.ThrowIfCancellationRequested();long threshold=progression.ThresholdForNext(level);
            if(threshold<0||threshold<=previous)throw new InvalidDataException("Level100 capsule requires strictly increasing experience thresholds");
            previous=threshold;
        }
        ulong target=checked((ulong)previous);
        if(before.Progression.Experience>target)throw new InvalidDataException("Saved experience exceeds the capsule target");
        // The capsule sets the validated cumulative U64 target. A zero extra
        // award then reuses the normal level/SP/TP/growth calculation without
        // narrowing the difference to U32 or applying an experience activity.
        var change=LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,
            before.Progression with {Experience=target,GrowType=growType},0,progression);
        if(change.Level!=targetLevel||change.Progression.Experience!=target||change.Progression.GrowType!=growType)
            throw new InvalidDataException("Level capsule progression differs from its exact target");
        var profile=LocalSkillBuilds.ApplyProgression(before,change.Progression);
        if((profile.Progression.GrowType&15)!=0||character.Job is 9 or 10)
            profile=LocalSkillsRules.Advance(character.Job,targetLevel,profile,profile.Progression.GrowType,skills);
        if(targetLevel>=100&&maxLevel>LocalProgressionRules.MaximumLevel)
        {
            var cleared=profile.Quests.Cleared.ToBuilder();
            bool questChanged=false;
            foreach(ushort prereqId in LocalQuestsRules.Client110Level100PrerequisiteQuests)
            {
                if(cleared.GetValueOrDefault(prereqId)!=0||profile.Quests.Active.ContainsKey(prereqId))continue;
                cleared[prereqId]=1;
                questChanged=true;
            }
            if(questChanged)
                profile=profile with {Quests=profile.Quests with {Cleared=cleared.ToImmutable()}};
        }
        return character with {Level=targetLevel,Stats=change.Stats,Gameplay=profile};
    }
}

public sealed class LocalLevel100CapsuleExecutor(ILocalAssetsStore store,Func<uint,LocalLevel100CapsuleDefinition?> definition,
    ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null) : ICommandExecutor
{
    public LocalLevel100CapsuleExecutor(ILocalAssetsStore store,Func<LocalLevel100CapsuleDefinition?> definition,
        ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null)
        :this(store,id=>definition() is {} parsed&&parsed.Template.TemplateId==id?parsed:null,skills,progression,towns,inner,clock) { }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLevel100CapsuleCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalLevel100CapsuleStatus status,string? why=null)=>new("LocalLevel100Capsule",new LocalLevel100CapsuleOutcome(status,account,before,why));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalLevel100CapsuleStatus.LeaseLost);
        try
        {
            var townScene=LocalChannelTownScene.CaptureTown(context,account);
            if(townScene is not {IsClient110Scene:true}
                &&(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                    ||!LocalPotionRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),
                        context.Snapshot.Get<LocalDungeonSettlementState>())))
                throw new InvalidDataException("Level100 capsule requires a ready town");
            before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var character=account.Selected!;string scene=$"{account.OwnerGuid:N}:{account.Epoch}:{character.Id}:{character.Town}:{character.Area}";
            if(context.Snapshot.Get<LocalLevel100CapsuleReplay>() is {} replay&&replay.Scene==scene&&replay.Request==use
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalLevel100Capsule",new LocalLevel100CapsuleOutcome(LocalLevel100CapsuleStatus.Replay,account,before));
            if(use.List!=0||use.Reserved!=0||use.Argument1!=0||use.Action!=LocalLevel100CapsuleRules.NativeAction)
                throw new InvalidDataException("Level100 capsule action or arguments do not match");
            var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==use.List&&i.Slot==use.Slot)
                ??throw new InvalidDataException("Level100 capsule source slot is empty");
            var capsule=definition(source.Template.TemplateId)??throw new InvalidDataException("Level capsule source resource is unavailable");
            if(capsule.ForbidScene8)townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();
            if(!LocalItemQuickSlots.OpenInventory(source,before))throw new InvalidDataException("Level capsule source slot is not open");
            Qualify(character,source,capsule,now,towns,progression.EffectiveMaxLevel,townScene);
            byte effectiveTargetLevel=Math.Min(capsule.TargetLevel,progression.EffectiveMaxLevel);
            string cooldownKey=capsule.CooldownGroup is {} group?$"group:{group}":$"item:{capsule.Template.TemplateId}";
            var cooldowns=character.Gameplay.PotionCooldowns;
            if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidCooldownKey(p.Key)))
                throw new InvalidDataException("Saved consumable cooldown state is invalid");
            if(cooldowns.GetValueOrDefault(cooldownKey)>now)throw new InvalidDataException("Level capsule cooldown has not elapsed");
            var nextCharacter=LocalLevel100CapsuleRules.Use(character,effectiveTargetLevel,use.Argument0,progression,skills,token);
            cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
            if(capsule.CooldownMilliseconds>0)
            {
                if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(cooldownKey))throw new InvalidDataException("Consumable cooldown capacity is full");
                cooldowns=cooldowns.SetItem(cooldownKey,checked(now+capsule.CooldownMilliseconds));
            }
            nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {PotionCooldowns=cooldowns,
                // Preserve the old single-DPL deadline without applying it to other templates.
                Level100CapsuleCooldownUntilMilliseconds=capsule.Template.TemplateId==LocalLevel100CapsuleRules.TemplateId&&capsule.CooldownMilliseconds>0
                    ?checked(now+capsule.CooldownMilliseconds):nextCharacter.Gameplay.Level100CapsuleCooldownUntilMilliseconds}};
            var receipt=new LocalRewardReceipt($"level100-capsule:{source.InstanceId:N}:{checked(before.Revision+1)}",
                JsonSerializer.Serialize(new{Request=use,Source=source.InstanceId,Template=capsule.Template.TemplateId,Hash=capsule.Template.ResourceHash,Target=effectiveTargetLevel}),
                JsonSerializer.Serialize(new{Version=1,Level=nextCharacter.Level,Experience=nextCharacter.Gameplay.Progression.Experience,
                    Sp=nextCharacter.Gameplay.Progression.Sp,Tp=nextCharacter.Gameplay.Progression.Tp,Grow=nextCharacter.Gameplay.Progression.GrowType}));
            var planned=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),receipt,nextCharacter);
            var write=townScene is null
                ?await store.PrepareGameplayChangeAsync(account,before,nextCharacter,planned,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,before,nextCharacter,planned,townScene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,nextCharacter,planned);
                var next=write.ProposedAccount;var assets=write.ProposedAssets;
                var saved=new LocalLevel100CapsuleReplay(scene,use,assets.Revision,assets.AccountRevision);
                var success=new CommandEffect("LocalLevel100Capsule",new LocalLevel100CapsuleOutcome(LocalLevel100CapsuleStatus.Used,next,assets,Apply:true,Replay:saved));
                return new("LocalLevel100Capsule",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalLevel100CapsuleStatus.PersistenceFailure,"Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalLevel100CapsuleStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalLevel100CapsuleStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalLevel100CapsuleStatus.Rejected,ex.Message);}
        catch(LocalSkillRuleException ex){return Reject(LocalLevel100CapsuleStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalLevel100CapsuleStatus.Rejected,"Level100 capsule values exceed native bounds");}
    }

    private static void Qualify(LocalCharacter character,LocalItemAsset source,LocalLevel100CapsuleDefinition capsule,long now,ILocalTownRoutes towns,byte maxLevel=LocalProgressionRules.MaximumLevel,LocalChannelTownScene? townScene=null)
    {
        var template=capsule.Template;
        bool lifetime=template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null;
        bool fixedDisabled=LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool jobAllowed=character.Job<16?(template.UsableJobs&(1<<character.Job))!=0:character.Job==16&&template.UsableJobs==ushort.MaxValue;
        byte effectiveTarget=Math.Min(capsule.TargetLevel,maxLevel);
        if(now<=0||capsule.UnsupportedReason is not null||capsule.TargetLevel<2||capsule.TargetLevel>110||effectiveTarget<2
            ||capsule.MaximumLevel>=capsule.TargetLevel||capsule.MaximumLevel<template.MinimumLevel||capsule.CooldownMilliseconds>int.MaxValue
            ||capsule.NativeAction!=LocalLevel100CapsuleRules.NativeAction||!LocalItemRules.ValidTemplate(template)
            ||template.Kind!=LocalItemKind.Stackable||!template.PvfGiftItem||template.FirstBagSlot!=65||template.LastBagSlot!=120
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,template)
            ||source.InstanceId==Guid.Empty||source.Count==0||source.Location!=0||!LocalItemRules.OrdinaryNew(source)
            ||source.Attributes.Locked||source.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000
            ||!fixedDisabled&&template.ResourceExpiration is {} resourceExpiry&&resourceExpiry<=now/1000
            ||!fixedDisabled&&lifetime&&source.Attributes.ExpiresAt is null||!source.Detail.IsEmpty
            ||!jobAllowed||character.Level<template.MinimumLevel||character.Level>capsule.MaximumLevel
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||template.TemplateId==LocalLevel100CapsuleRules.TemplateId&&character.Gameplay.Level100CapsuleCooldownUntilMilliseconds>now)
            throw new InvalidDataException(capsule.UnsupportedReason??"Level100 capsule source, level, job, expiry or cooldown is not qualified");
        if(character.Level>=effectiveTarget)
            throw new InvalidDataException($"当前服务器等级上限为 {maxLevel} 级，角色已达到当前版本等级上限。");
        if(townScene is not {IsClient110Scene:true})
        {
            bool room=towns.IsRoom(character.Town,character.Area);
            if(!room||capsule.UsablePlaces.IsDefault||!capsule.UsablePlaces.SequenceEqual(new[]{"seria room"})
                ||!towns.AllowsPosition(character,LocalTownRules.Point(character)))
                throw new InvalidDataException("Level100 capsule cannot be used in this town scene");
        }
    }
    private static bool ValidCooldownKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _);
    }
}
