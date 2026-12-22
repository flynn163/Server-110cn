using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalGameplayStatus { Initialized, Unchanged, Learned, Slotted, Accepted, Abandoned, Progressed, Completed, Rejected, LeaseLost, PersistenceFailure, ClassChanged, SkillsReset, SkillCommandLocked, SkillStyleSwitched, SkillCommandsSaved, ClientPreferenceSaved, ComboChainsSaved, SkillAdditionalDataSaved }
public sealed record LocalGameplayOutcome(LocalGameplayStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalSkillTrainingPlan? Training=null,ushort QuestId=0,uint Remaining=0,uint ExperienceAward=0,ushort Error=7,string? Reason=null,bool Apply=false) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ushort? FailureError => Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure or LocalGameplayStatus.LeaseLost ? Error : null;
    public LocalQuestAcceptReplay? QuestReplay { get; init; }
    public LocalDuelTrainingSkills? TrainingSkills {get;init;}
    public LocalDuelAutoAllocation? AutoAllocation {get;init;}
    public LocalCommerceReplay? CommerceReplay {get;init;}
    public LocalQuestReply QuestReply { get; init; }=LocalQuestReply.FullProjection;
    public bool PremiumChanged { get; init; }
    private ImmutableArray<IModuleState> Changes=>Apply && Assets is not null
        ? TrainingSkills is {} training ? [Account,Assets,training] : QuestReplay is {} replay ? [Account,Assets,replay] : [Account,Assets] : [];
    private ImmutableArray<IModuleState> Published=>Apply&&Assets is not null&&AutoAllocation is {} automatic?Changes.Add(automatic):Changes;
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&CommerceReplay is {} commerce?Published.Add(commerce):Published;
}
public sealed record LocalGameplayInitializeCommand : SessionCommand;
public sealed record LocalSkillTrainCommand(LocalSkillTrainingRequest Request) : SessionCommand;
public sealed record LocalSkillResetCommand(byte Tree,byte Action) : SessionCommand;
public sealed record LocalSkillStyleSwitchCommand(byte Current) : SessionCommand;
public sealed record LocalSkillSlotCommand(byte Tree,byte Source,byte Destination,int ContextIndex=-1,byte Mode=0) : SessionCommand;
public sealed record LocalSkillCommandLockCommand(ImmutableArray<byte> Configuration) : SessionCommand;
public sealed record LocalSkillAdditionalDataCommand(ImmutableArray<byte> Data) : SessionCommand;
public sealed record LocalSkillCommandSaveCommand(ImmutableArray<LocalSkillCommandUpdate> Entries) : SessionCommand;
/// <summary>
/// C2S class1/500: the dark knight uploading the six combination chains it
/// currently shows. The client edits this itself, so the upload is authoritative
/// once accepted; it never trains, resets or moves a skill.
/// </summary>
public sealed record LocalComboChainSaveCommand(ImmutableArray<LocalComboGroup> Chains) : SessionCommand;

public static class LocalGameplayInitialization
{
    // Explicit one-time local migration policy. Missing fields use level-one grants,
    // even for an old high-level character; no historical SP/items are awarded.
    public static LocalGameplayProfile Initialize(byte job,LocalCharacterStats saved,LocalGameplayProfile before,
        ILocalSkillCatalog skills,ILocalProgressionCatalog progression,DateTimeOffset now)
    {
        if(job==LocalSkillCombinations.Job && !before.Skills.IsDefaultOrEmpty)
        {
            var restored=LocalSkillCombinations.RestoreRootSlots(before.Skills,skills.ComboPreset(job));
            if(restored!=before.Skills)before=before with {Skills=restored};
        }
        if(before.Initialized)return LocalProgressionRules.BindExperiencePresentation(LocalExpertJobSkills.Restore(before,required:false),progression);
        long Read(string name,long fallback)=>saved.Values.TryGetValue(name,out long value)?value:fallback;
        uint hpMax=checked((uint)saved.Get("hp_max")),mpMax=checked((uint)saved.Get("mp_max"));
        var state=new LocalProgressionState(checked((ulong)Read("exp",0)),checked((ushort)Read("sp",progression.SkillPointsAtLevel(1))),
            checked((ushort)Read("tp",0)),checked((byte)Read("grow_type",0)),checked((ushort)Read("fatigue",156)),
            checked((ushort)Read("fatigue_limit",156)),Read("fatigue_day",LocalProgressionRules.DayKey(now)),
            checked((uint)Read("hp",hpMax)),checked((uint)Read("mp",mpMax)));
        if(state.Hp>hpMax || state.Mp>mpMax || state.GrowType>0x3f || (state.GrowType&15)>5 || state.Fatigue>state.FatigueLimit || state.FatigueDay<0)
            throw new InvalidDataException("Saved gameplay fields exceed their supported limits");
        var learned=before.Skills.IsDefaultOrEmpty?skills.Initial(job):before.Skills;
        LocalSkillsRules.Validate(learned);
        var initialized=before with {Skills=learned,Progression=LocalProgressionRules.RefreshFatigue(state,now),Initialized=true};
        return LocalProgressionRules.BindExperiencePresentation(LocalExpertJobSkills.Restore(initialized,required:false),progression);
    }
}

public sealed class LocalGameplayCharacterTemplates(ILocalCharacterTemplates inner,ILocalSkillCatalog skills,
    ILocalProgressionCatalog progression,Func<DateTimeOffset>? clock=null,ILocalTutorialCatalog? tutorials=null) : ILocalCharacterTemplates
{
    public LocalCharacterTemplate? Get(byte job)
    {
        var template=inner.Get(job);
        return template is null?null:template with {Gameplay=LocalGameplayInitialization.Initialize(job,template.Stats,
            template.Gameplay,skills,progression,(clock??(()=>DateTimeOffset.UtcNow))()) with
            {Tutorial=tutorials?.Get(job) is {} opening?new(opening.Dungeon.Id,opening.Hash,opening.ReturnPoint):null}};
    }
    public LocalCharacterTemplate? Get(byte job,byte growType)
    {
        if(growType>5 || growType!=0 && !skills.SupportsBranch(job,growType))return null;
        var template=Get(job);
        // Explicit new-character policy: level one in the selected profession.
        // Reuse resource grants at that level; do not grant awakening, quest
        // completion, level15 rewards or alter existing characters.
        return template is null || growType==0?template:template with
        {Gameplay=LocalSkillsRules.Advance(job,1,template.Gameplay,growType,skills)};
    }
}

public sealed class LocalSkillsExecutor(ILocalAssetsStore store,ILocalSkillCatalog skills,ILocalProgressionCatalog progression,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,ILocalQuestCatalog? quests=null,bool delegatedCombat=false) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalGameplayInitializeCommand or LocalAutomaticAwakeningRecoverCommand or LocalSkillTrainCommand or LocalSkillSlotCommand or LocalSkillQuickSlotSortCommand or LocalSkillResetCommand or LocalSkillCommandLockCommand or LocalSkillAdditionalDataCommand or LocalSkillStyleSwitchCommand or LocalSkillCommandSaveCommand or LocalCinematicSkipCommand or LocalQuestNotificationsCommand or LocalStoryDigestUpdateCommand or LocalSynopsisReadCommand or LocalDungeonAndLifeTutorialCommand or LocalGrowthGuideWeaponCommand or LocalTrainingRoomDamageSaveCommand or LocalTrainingRoomStopwatchSaveCommand or LocalComboChainSaveCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus result,string? reason=null,ushort error=7)=>new("LocalSkills",new LocalGameplayOutcome(result,account,assets,Error:error,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        if(account.Selected is not {} selected)return Reject(LocalGameplayStatus.Rejected,"No selected character");
        bool initialize=command is LocalGameplayInitializeCommand or LocalAutomaticAwakeningRecoverCommand;
        bool commandLocks=command is LocalSkillCommandLockCommand;
        bool additionalData=command is LocalSkillAdditionalDataCommand;
        bool commandSave=command is LocalSkillCommandSaveCommand;
        bool quickSlotSync=command is LocalSkillQuickSlotSortCommand {Parameter:0,Context:1 or 3};
        bool preference=command is LocalCinematicSkipCommand or LocalQuestNotificationsCommand or LocalStoryDigestUpdateCommand or LocalSynopsisReadCommand or LocalDungeonAndLifeTutorialCommand or LocalGrowthGuideWeaponCommand or LocalTrainingRoomDamageSaveCommand or LocalTrainingRoomStopwatchSaveCommand;
        bool duel=LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>());
        var dungeon=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        // Duel lobbies deliberately retain Selected, so the general town asset
        // gate cannot authorize skills here. Keep this exception local to skills.
        bool duelLobby=CanEditInDuelLobby(account,context.Snapshot.Get<LocalChannelState>(),
            dungeon,recovery,
            context.Snapshot.Get<LocalArcadeState>());
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        // Rearranging learned shortcuts does not train/reset skills or move assets.
        // Bar edits are permitted only in the current loaded run.
        bool canEdit=command is LocalSkillSlotCommand or LocalSkillQuickSlotSortCommand or LocalComboChainSaveCommand && !duel && dungeon is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}
            ? CanMoveSlotsInDungeon(account,dungeon,recovery)
            : duelLobby||LocalAssetsRules.CanMove(account,dungeon,recovery,townScene);
        if(initialize ? account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
            : commandLocks||additionalData||commandSave||preference||quickSlotSync ? !selected.Gameplay.Initialized || account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
            : !canEdit)
            return Reject(LocalGameplayStatus.Rejected,"Gameplay change requires a ready town, an idle duel lobby or a loaded dungeon shortcut move");
        try
        {
            if(command is LocalSkillQuickSlotSortCommand && !quickSlotSync && (duel || context.Snapshot.Get<LocalDuelTrainingSkills>()?.Current(account)==true))
                return Reject(LocalGameplayStatus.Rejected,"Quick-slot sort requires the ordinary committed skill build",0);
            // Repeated client settings do not consume assets. Keep the durable
            // owner/selection and both revision fences before acknowledging them.
            // Stores without this fence retain the complete original read path.
            if(store is ILocalEntryStore versions&&SettingsUnchanged(command,selected,duel)
                &&await versions.IsLocalEntryCurrentAsync(account,token))
            {
                token.ThrowIfCancellationRequested();
                return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,assets));
            }
            var candidate=assets?.BelongsTo(account)==true?assets:null;
            var before=await store.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            // The native C483 success consumer requests C778(0,1/3) after
            // applying its committed rows and point balances. Our reset already
            // owns those facts; complete this callback as a read-only full sync.
            if(quickSlotSync)return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
            var original=selected.Gameplay;
            bool trainingLobby=delegatedCombat&&quests is not null
                &&LocalQuestDuelTraining.LobbyReady(account,context.Snapshot.Get<LocalChannelState>(),
                    context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                &&context.Snapshot.Get<LocalArcadeState>() is not {Closed:false};
            LocalDuelAutoAllocation Automatic(LocalAccountSnapshot saved)=>trainingLobby&&command is LocalSkillResetCommand {Action:1} automatic
                ?LocalDuelAutoAllocation.Arm(saved,quests!,automatic.Tree):LocalDuelAutoAllocation.Empty;
            if(duel && !initialize && !preference && original.DuelSkills is null)return Reject(LocalGameplayStatus.Rejected,"Duel skills are not initialized");
            var profile=duel && !initialize && !preference?LocalSkillBuilds.ForDuel(original):original;
            LocalSkillTrainingPlan? training=null;LocalGameplayStatus status;LocalSkillMasterExpiry? contractExpiry=null;
            LocalAutomaticAwakeningRecovery? awakeningRecovery=null;
            DateTimeOffset now=(clock??(()=>DateTimeOffset.UtcNow))();
            if(command is LocalAutomaticAwakeningRecoverCommand)
            {
                var restored=LocalAutomaticAwakeningRules.Recover(account,skills,now);
                if(ReferenceEquals(restored,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=restored;awakeningRecovery=new(now);status=LocalGameplayStatus.Initialized;
            }
            else if(initialize)
            {
                var initializeNow=(clock??(()=>DateTimeOffset.UtcNow))();
                var initialized=LocalGameplayInitialization.Initialize(selected.Job,selected.Stats,profile,skills,progression,initializeNow);
                // A session can end after death is saved but before its dungeon return commits.
                // Restore zero HP whenever the character is entering town or a special lobby with no active dungeon run.
                if(initialized.Progression.Hp==0
                    && account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                    && (dungeon is null || !dungeon.Current(account) || dungeon.Phase==LocalDungeonPhase.Idle)
                    && recovery?.Current(account)!=true)
                    initialized=initialized with {Progression=LocalRevivalRules.RestoreTownVitals(initialized.Progression,selected.Stats)};
                if(quests is not null)initialized=LocalDailyQuestRules.Refresh(initialized,quests,initializeNow);
                if(duel)initialized=LocalSkillBuilds.InitializeDuel(initialized);
                if(ReferenceEquals(initialized,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true){TrainingSkills=LocalDuelTrainingSkills.Empty,AutoAllocation=LocalDuelAutoAllocation.Empty});
                if(LocalItemRules.SameProfile(initialized,profile))
                {
                    // Resource binding alone is session state; do not save, advance
                    // revisions or manufacture a new experience award on reconnect.
                    var projected=selected with {Gameplay=initialized};
                    var bound=account with {Selected=projected,Characters=account.Characters.Select(c=>c.Id==projected.Id?projected:c).ToImmutableArray()};
                    return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,bound,before,Apply:true)
                        {TrainingSkills=LocalDuelTrainingSkills.Empty,AutoAllocation=LocalDuelAutoAllocation.Empty});
                }
                profile=initialized;status=LocalGameplayStatus.Initialized;
            }
            else if(preference)
            {
                var updated=command switch
                {
                    LocalCinematicSkipCommand skip=>LocalClientPreferences.Skip(profile,skip.Movie),
                    LocalQuestNotificationsCommand notify=>LocalClientPreferences.Track(profile,notify.Quests),
                    LocalStoryDigestUpdateCommand=>LocalClientPreferences.MarkStoryDigestSeen(profile,selected.Level),
                    LocalSynopsisReadCommand read=>LocalClientPreferences.MarkSynopsisRead(profile,read.SynopsisId),
                    LocalDungeonAndLifeTutorialCommand dnl=>LocalClientPreferences.MarkDungeonAndLifeTutorial(profile,dnl.TutorialId,dnl.Step),
                    LocalGrowthGuideWeaponCommand gg=>LocalClientPreferences.SaveGrowthGuideWeapon(profile,gg.WeaponSelectionPlus1),
                    LocalTrainingRoomDamageSaveCommand trDmg=>LocalTrainingRoomRules.SaveDamage(profile,trDmg.MonsterId,trDmg.ModeType,trDmg.Skills,trDmg.IsSpecialFlag),
                    LocalTrainingRoomStopwatchSaveCommand trSw=>LocalTrainingRoomRules.SaveStopwatch(profile,trSw.MonsterId,trSw.StopwatchMs,trSw.IsSpecialFlag),
                    _=>throw new InvalidOperationException("Unexpected preference command")
                };
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.ClientPreferenceSaved;
            }
            else if(command is LocalSkillCommandLockCommand commandLock)
            {
                var updated=LocalSkillCommandLocks.Save(profile,commandLock.Configuration);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.SkillCommandLocked;
            }
            else if(command is LocalSkillAdditionalDataCommand saveAdditional)
            {
                var updated=LocalSkillAdditionalData.Save(profile,saveAdditional.Data);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.SkillAdditionalDataSaved;
            }
            else if(command is LocalSkillCommandSaveCommand saveCommands)
            {
                if(duel)return Reject(LocalGameplayStatus.Rejected,"Ordinary skill commands are unavailable in duel channels",19);
                var updated=LocalSkillCommands.Save(profile,saveCommands.Entries);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.SkillCommandsSaved;
            }
            else if(command is LocalComboChainSaveCommand saveChains)
            {
                // Only the dark knight has a combination bar; the chains are a
                // client-owned arrangement, not a grant, so this never touches
                // levels, slots or points.
                if(duel)return Reject(LocalGameplayStatus.Rejected,"Combination chains are unavailable in duel channels",19);
                if(selected.Job!=LocalSkillCombinations.Job)
                    return Reject(LocalGameplayStatus.Rejected,"Combination chains belong to the dark knight only",19);
                if(saveChains.Chains.IsDefaultOrEmpty || saveChains.Chains.Length>LocalSkillCombinations.MaximumGroups)
                    return Reject(LocalGameplayStatus.Rejected,"Combination chain count is out of range",19);
                try{LocalSkillCombinations.Validate(saveChains.Chains);}
                catch(InvalidDataException error){return Reject(LocalGameplayStatus.Rejected,error.Message,19);}
                // The native combo editor filters an upload instead of rejecting
                // it: a step the character cannot use drops out of the chain and
                // never reaches the save, so one stale entry cannot poison the row.
                var chains=LocalSkillCombinations.Clean(saveChains.Chains,profile.Skills,skills,selected.Job);
                // ImmutableArray equality is reference-based, so compare the chain
                // contents directly or every re-upload would write the row again.
                if(profile.ComboChains is {} current && current.Length==chains.Length
                    && current.Zip(chains).All(pair=>pair.First.RootSkillId==pair.Second.RootSkillId
                        && pair.First.ChildSkillIds.SequenceEqual(pair.Second.ChildSkillIds)))
                    return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=profile with {ComboChains=chains};status=LocalGameplayStatus.ComboChainsSaved;
            }
            else if(command is LocalSkillStyleSwitchCommand change)
            {
                if(duel)return Reject(LocalGameplayStatus.Rejected,"Ordinary skill style switching is unavailable in duel channels",19);
                var restored=LocalAutomaticAwakeningRules.Recover(account,skills,now);
                if(!ReferenceEquals(restored,profile)){profile=restored;awakeningRecovery=new(now){SwitchCurrent=change.Current};}
                profile=LocalSkillStyles.Switch(profile,change.Current);status=LocalGameplayStatus.SkillStyleSwitched;
            }
            else if(command is LocalSkillResetCommand reset)
            {
                if(reset.Tree>1 || reset.Action>1)return Reject(LocalGameplayStatus.Rejected,"Unsupported reset style or duel mode",19);
                training=LocalSkillResetRules.Reset(selected.Job,selected.Level,profile,reset.Tree,skills,
                    !duel&&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,now)>0);
                if(training.Sp==profile.Progression.Sp && training.Tp==profile.Progression.Tp && training.Skills.SequenceEqual(profile.Skills))
                    return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true){TrainingSkills=LocalDuelTrainingSkills.Empty,AutoAllocation=Automatic(account)});
                profile=profile with {Skills=training.Skills,Progression=profile.Progression with {Sp=training.Sp,Tp=training.Tp}};
                status=LocalGameplayStatus.SkillsReset;
            }
            else if(command is LocalSkillQuickSlotSortCommand sort)
            {
                var updated=LocalSkillQuickSlotSort.Arrange(selected.Job,profile,skills,sort.Parameter,sort.Context);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.Slotted;
            }
            else if(command is LocalSkillTrainCommand train)
            {
                training=LocalSkillsRules.Train(selected.Job,selected.Level,profile,train.Request,skills,
                    !duel&&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,now)>0);
                profile=profile with {Skills=training.Skills,Progression=profile.Progression with {Sp=training.Sp,Tp=training.Tp}};status=LocalGameplayStatus.Learned;
            }
            else
            {
                var move=(LocalSkillSlotCommand)command;
                profile=profile with {Skills=LocalSkillsRules.SwapSlots(selected.Job,profile,move.Tree,move.Source,move.Destination,skills,move.ContextIndex,move.Mode)};status=LocalGameplayStatus.Slotted;
            }
            if(duel && !initialize && !preference)profile=LocalSkillBuilds.SaveDuel(original,profile);
            var character=selected with {Gameplay=profile};
            ushort trainingQuest=0;
            if(trainingLobby&&command is LocalSkillTrainCommand {Request.Mode:1} automaticTrain
                &&context.Snapshot.Get<LocalDuelAutoAllocation>() is {} pending
                &&pending.Matches(account,quests!,automaticTrain.Request.Tree))
            {
                character=LocalQuestDuelTraining.Advance(character,quests!.Get(pending.QuestId)!,0);
                trainingQuest=pending.QuestId;
            }
            var write=awakeningRecovery is not null
                ?await store.PrepareAutomaticAwakeningRecoveryAsync(account,before,character,awakeningRecovery,skills,token)
                :contractExpiry is not null
                ?await store.PrepareSkillMasterExpiryAsync(account,before,character,contractExpiry,skills,token)
                :await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalSkills",Prepared:new LocalGameplayPrepared(write,account,before,character,before,
                (next,items)=>new LocalGameplayOutcome(status,next,items,training,QuestId:trainingQuest,Apply:true)
                    {TrainingSkills=commandLocks||additionalData||commandSave||preference?null:LocalDuelTrainingSkills.Empty,AutoAllocation=commandLocks||additionalData||commandSave||preference?null:Automatic(next),
                        CommerceReplay=command is LocalAutomaticAwakeningRecoverCommand {PreserveCommerceReplay:true}
                            ?LocalCommerceReplay.AfterAutomaticAwakening(context.Snapshot.Get<LocalCommerceReplay>(),account,before,next,items):null}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalSkillRuleException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message,ex.Code);}
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalGameplayStatus.Rejected,"Gameplay value exceeds native limits");}
    }

    private bool SettingsUnchanged(SessionCommand command,LocalCharacter character,bool duel)
    {
        if(command is not (LocalSkillCommandLockCommand or LocalSkillAdditionalDataCommand or LocalSkillCommandSaveCommand or LocalCinematicSkipCommand
            or LocalQuestNotificationsCommand or LocalStoryDigestUpdateCommand or LocalSynopsisReadCommand or LocalDungeonAndLifeTutorialCommand or LocalGrowthGuideWeaponCommand or LocalComboChainSaveCommand))return false;
        var original=character.Gameplay;
        if(duel&&original.DuelSkills is null)return false;
        try
        {
            var profile=duel?LocalSkillBuilds.ForDuel(original):original;
            return command switch
            {
                LocalSkillCommandLockCommand locks=>ReferenceEquals(profile,LocalSkillCommandLocks.Save(profile,locks.Configuration)),
                LocalSkillAdditionalDataCommand additional=>ReferenceEquals(profile,LocalSkillAdditionalData.Save(profile,additional.Data)),
                LocalSkillCommandSaveCommand save when !duel=>ReferenceEquals(profile,LocalSkillCommands.Save(profile,save.Entries)),
                LocalCinematicSkipCommand skip=>ReferenceEquals(original,LocalClientPreferences.Skip(original,skip.Movie)),
                LocalQuestNotificationsCommand notify=>ReferenceEquals(original,LocalClientPreferences.Track(original,notify.Quests)),
                LocalStoryDigestUpdateCommand=>ReferenceEquals(original,LocalClientPreferences.MarkStoryDigestSeen(original,character.Level)),
                LocalSynopsisReadCommand read=>ReferenceEquals(original,LocalClientPreferences.MarkSynopsisRead(original,read.SynopsisId)),
                LocalDungeonAndLifeTutorialCommand dnl=>ReferenceEquals(original,LocalClientPreferences.MarkDungeonAndLifeTutorial(original,dnl.TutorialId,dnl.Step)),
                LocalGrowthGuideWeaponCommand gg=>ReferenceEquals(original,LocalClientPreferences.SaveGrowthGuideWeapon(original,gg.WeaponSelectionPlus1)),
                LocalComboChainSaveCommand combo when !duel&&character.Job==LocalSkillCombinations.Job
                    &&!combo.Chains.IsDefaultOrEmpty&&combo.Chains.Length<=LocalSkillCombinations.MaximumGroups=>SameComboSettings(profile,combo.Chains,character.Job),
                _=>false
            };
        }
        // Invalid requests still use the existing durable read and rejection path.
        catch(Exception error) when(error is InvalidDataException or LocalSkillRuleException){return false;}
    }
    private bool SameComboSettings(LocalGameplayProfile profile,ImmutableArray<LocalComboGroup> requested,byte job)
    {
        LocalSkillCombinations.Validate(requested);
        var clean=LocalSkillCombinations.Clean(requested,profile.Skills,skills,job);
        return profile.ComboChains is {} current&&current.Length==clean.Length&&current.Zip(clean).All(pair=>
            pair.First.RootSkillId==pair.Second.RootSkillId&&pair.First.ChildSkillIds.SequenceEqual(pair.Second.ChildSkillIds));
    }
    private static bool CanMoveSlotsInDungeon(LocalAccountSnapshot account,LocalDungeonState? dungeon,LocalTownRecovery? recovery)=>
        account.Selected is {Gameplay.Initialized:true,Gameplay.Progression.Hp:>0}
        && dungeon is {Death:null,InCinematicLayer:false} && LocalRevivalRules.Active(account,dungeon)
        && recovery?.Current(account)!=true;
    private static bool CanEditInDuelLobby(LocalAccountSnapshot account,LocalChannelState? channel,
        LocalDungeonState? dungeon,LocalTownRecovery? recovery,LocalArcadeState? arcade)=>
        account is {Phase:LocalEntryPhase.Selected,Selected:{Level:>=50,Gameplay.Initialized:true}}
        &&channel is {Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel,Ready:true,Position.Town:10}
        &&dungeon is not {Phase:not LocalDungeonPhase.Idle}
        &&recovery?.Current(account)!=true&&arcade is not {Closed:false};
}

// A complete immutable outcome is read and validated before the session commits.
internal sealed class LocalGameplayPrepared : IPreparedCommandEffect
{
    private readonly IPreparedLocalAssetsWrite _write;
    private readonly CommandEffect _failure;
    private int _disposed;
    public CommandEffect Success {get;}
    public LocalGameplayPrepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned,Func<LocalAccountSnapshot,LocalAssetsSnapshot,LocalGameplayOutcome> outcome)
    {
        _write=write;var next=write.ProposedAccount;var items=write.ProposedAssets;
        LocalPreparedGameplayProof.Validate(write,account,before,character,planned);
        Success=new("LocalGameplay",outcome(next,items));
        _failure=new("LocalGameplay",new LocalGameplayOutcome(LocalGameplayStatus.PersistenceFailure,account,before,Reason:"Commit"));
    }
    public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
    public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
}
