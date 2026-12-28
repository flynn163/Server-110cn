using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public enum LocalExperienceItemKind { Fixed,Percent,Table,Mastery,SkillPoint,TraitPoint }
public sealed record LocalExperienceBand(byte MinimumLevel,byte MaximumLevel,uint Amount);
public sealed record LocalExperienceItemDefinition(LocalItemTemplate Template,LocalExperienceItemKind Kind,uint Value,
    ImmutableArray<LocalExperienceBand> Bands,byte MaximumLevel,uint CooldownMilliseconds,uint? CooldownGroup,
    ImmutableArray<string> UsablePlaces)
{public ushort ImpossibleJobs {get;init;}public bool NativeBook {get;init;}}
public interface ILocalExperienceItemCatalog { LocalExperienceItemDefinition? GetExperienceItem(uint template); }
public sealed record LocalExperienceItemCommand(ushort Sequence,ushort Slot,byte List,uint NativeReference,uint TemplateId,
    uint Reserved=0) : SessionCommand
{public bool NativeBook {get;init;}}
public enum LocalExperienceItemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalExperienceItemReplay(string Scene,LocalExperienceItemCommand Request,long Revision,long AccountRevision) : IModuleState;
public sealed record LocalExperienceItemOutcome(LocalExperienceItemStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,bool Apply=false,LocalExperienceItemReplay? Replay=null,
    uint ExperienceAward=0,bool InDungeon=false,bool MasteryAward=false,uint SkillPointAward=0,uint TraitPointAward=0) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public sealed record LocalExperienceItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,uint ExperienceAward,
    uint SkillPointAward=0,uint TraitPointAward=0);

public static class LocalExperienceItemRules
{
    public static bool CanUse(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,
        LocalDungeonSettlementState? settlement=null)=>LocalPotionRules.CanUse(account,run,recovery,settlement);

    public static string Scene(LocalAccountSnapshot account,LocalDungeonState? run=null)
    {
        var active=run is {Phase:not LocalDungeonPhase.Idle}?run:null;
        return $"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
            +$":{active?.RunId:N}:{active?.Scene?.X}:{active?.Scene?.Y}:{active?.Scene?.MapId}:{active?.InCinematicLayer}";
    }

    public static LocalExperienceItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalExperienceItemCommand use,LocalExperienceItemDefinition definition,ILocalProgressionCatalog progression,
        ILocalSkillCatalog skills,ILocalTownRoutes towns,long now,CancellationToken token=default,
        LocalDungeonState? run=null,LocalTownRecovery? recovery=null,LocalDungeonSettlementState? settlement=null)
    {
        var (character, source, award, spAward, tpAward) = PlanGrowth(account, before, use, definition, progression, skills, towns, now,
            token, run, recovery, settlement);
        return new(character, LocalConsumableUse.Plan(account, before, source, character), award, spAward, tpAward);
    }

    internal static (LocalCharacter Character, LocalItemAsset Source, uint Award, uint SkillPointAward, uint TraitPointAward) PlanGrowth(
        LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalExperienceItemCommand use,
        LocalExperienceItemDefinition definition, ILocalProgressionCatalog progression, ILocalSkillCatalog skills,
        ILocalTownRoutes towns, long now, CancellationToken token, LocalDungeonState? run,
        LocalTownRecovery? recovery, LocalDungeonSettlementState? settlement)
    {
        token.ThrowIfCancellationRequested();
        var character=account.Selected??throw new InvalidDataException("Experience item requires a selected character");
        if(!CanUse(account,run,recovery,settlement))
            throw new InvalidDataException("Experience item requires a living character in a ready town or loaded dungeon");
        bool inDungeon=run is not null&&LocalRevivalRules.Active(account,run);
        var template=definition.Template;
        byte maximumLevel=progression.EffectiveMaxLevel;
        bool mastery=definition.Kind==LocalExperienceItemKind.Mastery;
        bool skillPoint=definition.Kind==LocalExperienceItemKind.SkillPoint;
        bool traitPoint=definition.Kind==LocalExperienceItemKind.TraitPoint;
        bool pointBook=skillPoint||traitPoint;
        bool allowMaxLevel=mastery||pointBook;
        if(use.NativeBook&&!allowMaxLevel&&character.Level>=maximumLevel)
            throw new InvalidDataException("Experience book requires a character below the level cap");
        if(pointBook&&character.Level<template.MinimumLevel)
            throw new InvalidDataException("Skill point book requires a character meeting its minimum level");
        bool nativeEffect=mastery?definition.Value!=0
            :skillPoint?definition.Value!=0&&definition.Value==LocalExperienceBookRules.SkillPointAmount(template.TemplateId)
            :traitPoint?definition.Value!=0&&definition.Value==LocalExperienceBookRules.TraitPointAmount(template.TemplateId)
            :definition.Kind==LocalExperienceItemKind.Fixed&&definition.Value!=0
                &&definition.Value==LocalExperienceBookRules.Amount(template.TemplateId);
        bool jobAllowed=character.Job<=15?(template.UsableJobs&(1<<character.Job))!=0:character.Job==16&&template.UsableJobs==ushort.MaxValue;
        bool jobImpossible=character.Job<=15&&(definition.ImpossibleJobs&(1<<character.Job))!=0;
        if(now<=0||use.List!=0||use.Reserved!=0||use.TemplateId!=template.TemplateId
            ||use.NativeBook!=definition.NativeBook
            ||(use.NativeBook?use.NativeReference!=0||!nativeEffect:use.NativeReference==0||allowMaxLevel)
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||template.ResourceHash is not {Length:64}
            ||!template.ResourceHash.All(Uri.IsHexDigit)||definition.CooldownMilliseconds>int.MaxValue
            ||definition.MaximumLevel<template.MinimumLevel||definition.MaximumLevel>maximumLevel
            ||character.Job>16||character.Level<template.MinimumLevel||character.Level>definition.MaximumLevel
            ||(!allowMaxLevel&&character.Level>=maximumLevel)||!jobAllowed||jobImpossible
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Experience item identity, level, job or life state is not qualified");
        string place=inDungeon?"dungeon":towns.IsRoom(character.Town,character.Area)?"seria room":"village";
        if((!inDungeon&&!towns.AllowsPosition(character,LocalTownRules.Point(character)))||definition.UsablePlaces.IsDefault
            ||definition.UsablePlaces.Any(p=>p is not ("village" or "seria room" or "dungeon"))
            ||!definition.UsablePlaces.IsEmpty&&!definition.UsablePlaces.Contains(place))
            throw new InvalidDataException("Experience item cannot be used in this scene");
        var source=LocalConsumableUse.Source(before,0,use.Slot,"Experience item source slot is empty");
        long? resourceExpiration=LocalFixedExpirationPolicy.EffectiveResourceExpiration(template);
        bool lifetime=resourceExpiration is not null||template.RelativeLifetimeSeconds!=0
            ||template.DailyDeletion||template.WeeklyDeletionDay is not null
            ||template.FatigueTimeMonthlyDeletion&&!LocalFixedExpirationPolicy.DisableFixedExpirations;
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||!LocalConsumableUse.UsableOrdinaryStack(source)
            ||!LocalItemQuickSlots.OpenInventory(source,before)
            ||LocalFixedExpirationPolicy.IsExpired(source,now/1000)
            ||resourceExpiration is {} resourceExpiry&&resourceExpiry<=now/1000
            ||lifetime&&source.Attributes.ExpiresAt is null||!source.Detail.IsEmpty)
            throw new InvalidDataException("Experience item source, resource identity, lifetime, lock or core is not qualified");
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{template.TemplateId}";
        var cooldowns=character.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidCooldownKey(p.Key)))
            throw new InvalidDataException("Saved consumable cooldown state is invalid");
        if(cooldowns.GetValueOrDefault(key)>now)throw new InvalidDataException("Experience item cooldown has not elapsed");
        LocalSkillsRules.Validate(character.Gameplay.Skills);LocalSkillBuilds.Validate(character.Gameplay);
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(definition.CooldownMilliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
        }
        if(pointBook)
        {
            if(definition.Value==0||!definition.Bands.IsEmpty)
                throw new InvalidDataException("Skill point book award definition is invalid");
            var current=character.Gameplay.Progression;
            var nextProgression=skillPoint
                ?current with {Sp=checked((ushort)(current.Sp+definition.Value))}
                :current with {Tp=checked((ushort)(current.Tp+definition.Value))};
            var updatedProfile=LocalSkillBuilds.ApplyProgression(character.Gameplay,nextProgression);
            var updatedCharacter=character with {Gameplay=updatedProfile with {PotionCooldowns=cooldowns}};
            return (updatedCharacter,source,0u,skillPoint?definition.Value:0u,traitPoint?definition.Value:0u);
        }
        uint award=Award(character,definition,progression,token);
        if(character.Gameplay.Progression.Experience>ulong.MaxValue-award)
            throw new InvalidDataException("Experience item cumulative experience exceeds U64");
        var change=LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,
            character.Gameplay.Progression,award,progression);
        if(mastery)progression.ExperiencePresentation!.Project(change.Level,change.Progression.Experience);
        var profile=LocalSkillBuilds.ApplyProgression(character.Gameplay,change.Progression);
        if(change.Level!=character.Level)
            profile=LocalSkillsRules.Advance(character.Job,change.Level,profile,change.Progression.GrowType,skills);
        var next=character with {Level=change.Level,Stats=change.Stats,Gameplay=profile with {PotionCooldowns=cooldowns}};
        return (next,source,award,0u,0u);
    }

    public static uint Award(LocalCharacter character,LocalExperienceItemDefinition definition,
        ILocalProgressionCatalog progression,CancellationToken token=default)
    {
        byte maximumLevel=progression.EffectiveMaxLevel;
        if(definition.Kind==LocalExperienceItemKind.Mastery)
        {
            int branch=character.Gameplay.Progression.GrowType&15;
            bool advanced=character.Job is 9 or 10?branch==0:branch is >=1 and <=5;
            if(maximumLevel!=110||character.Level!=maximumLevel||definition.MaximumLevel!=maximumLevel||!advanced
                ||progression.ExperiencePresentation is not {} presentation||presentation.MaximumLevel!=maximumLevel
                ||character.Gameplay.Progression.Experience<presentation.MaximumExperience
                ||!definition.Bands.IsEmpty||definition.Value==0)
                throw new InvalidDataException("Mastery capsule requires a fully leveled character after class advancement");
            return definition.Value;
        }
        if(character.Level==0||character.Level>=maximumLevel||definition.Bands.IsDefault)
            throw new InvalidDataException("Experience item level or award definition is invalid");
        var thresholds=new long[maximumLevel];long previous=0;
        for(byte level=1;level<maximumLevel;level++)
        {
            token.ThrowIfCancellationRequested();long threshold=progression.ThresholdForNext(level);
            if(threshold<=previous)throw new InvalidDataException("Experience item requires strictly increasing positive experience thresholds");
            thresholds[level]=threshold;previous=threshold;
        }
        ulong saved=character.Gameplay.Progression.Experience;
        if(saved<(ulong)thresholds[character.Level-1]||saved>=(ulong)thresholds[character.Level])
            throw new InvalidDataException("Saved experience does not match the current level thresholds");
        switch(definition.Kind)
        {
            case LocalExperienceItemKind.Fixed:
                if(definition.Value is 0 or >int.MaxValue||!definition.Bands.IsEmpty)throw new InvalidDataException("Fixed experience item award is outside the native positive I32 range");
                return definition.Value;
            case LocalExperienceItemKind.Percent:
                if(definition.Value is 0 or >int.MaxValue||!definition.Bands.IsEmpty)throw new InvalidDataException("Percent experience item parameter is outside the native positive I32 range");
                ulong width=checked((ulong)(thresholds[character.Level]-thresholds[character.Level-1]));
                ulong amount=checked(width*definition.Value)/100;
                if(amount>uint.MaxValue)throw new InvalidDataException("Percent experience item award exceeds U32");
                return (uint)amount;
            case LocalExperienceItemKind.Table:
                if(definition.Value!=0||definition.Bands.IsEmpty||definition.Bands.Length>maximumLevel||definition.Bands.Any(b=>b is null))
                    throw new InvalidDataException("Experience table shape is invalid");
                byte maximum=0;LocalExperienceBand? selected=null;
                foreach(var band in definition.Bands.OrderBy(b=>b.MinimumLevel))
                {
                    if(band.MinimumLevel<=maximum||band.MaximumLevel<band.MinimumLevel||band.MaximumLevel>maximumLevel||band.Amount is 0 or >int.MaxValue)
                        throw new InvalidDataException("Experience table ranges overlap or have invalid endpoints or amounts");
                    maximum=band.MaximumLevel;
                    if(character.Level>=band.MinimumLevel&&character.Level<=band.MaximumLevel)selected=band;
                }
                return selected?.Amount??throw new InvalidDataException("Experience table has no award for this level");
            default:throw new InvalidDataException("Experience item kind is unsupported");
        }
    }
    private static bool ValidCooldownKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),NumberStyles.None,CultureInfo.InvariantCulture,out _);
    }
}

public sealed class LocalExperienceItemExecutor(ILocalAssetsStore store,ILocalExperienceItemCatalog catalog,
    ILocalProgressionCatalog progression,ILocalSkillCatalog skills,ILocalTownRoutes towns,ICommandExecutor inner,
    Func<long>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var use=command as LocalExperienceItemCommand;var book=command as LocalExperienceBookCommand;
        if(use is null&&book is null)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        var settlement=context.Snapshot.Get<LocalDungeonSettlementState>();
        bool inDungeon=run is not null&&LocalRevivalRules.Active(account,run);
        CommandEffect Reject(LocalExperienceItemStatus status,string? reason=null)=>new("LocalExperienceItem",new LocalExperienceItemOutcome(status,account,assets,reason,InDungeon:inDungeon));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalExperienceItemStatus.LeaseLost);
        if(!LocalExperienceItemRules.CanUse(account,run,recovery,settlement))
            return Reject(LocalExperienceItemStatus.Rejected,"Experience item requires a living character in a ready town or loaded dungeon");
        try
        {
            assets=await LocalConsumableUse.ReadAsync(store,account,assets,token);
            string scene=LocalExperienceItemRules.Scene(account,run);
            if(context.Snapshot.Get<LocalExperienceItemReplay>() is {} replay&&LocalConsumableUse.MatchesReplay(assets,scene,replay.Scene,replay.Revision,replay.AccountRevision)
                &&(book is null?replay.Request==use:replay.Request.NativeBook&&replay.Request.Sequence==book.Sequence&&replay.Request.Slot==book.Slot))
                return Reject(LocalExperienceItemStatus.Replay,"Already applied; return authoritative growth without applying the native callback twice");
            if(book is not null)
            {
                var source=LocalConsumableUse.Source(assets,0,book.Slot,"Experience book source slot is empty");
                use=new(book.Sequence,book.Slot,0,0,source.Template.TemplateId){NativeBook=true};
            }
            var definition=catalog.GetExperienceItem(use!.TemplateId)??throw new InvalidDataException("Experience item resource is unavailable or requires another action owner");
            var plan=LocalExperienceItemRules.Plan(account,assets,use,definition,progression,skills,towns,
                (clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),token,run,recovery,settlement);
            return await LocalConsumableUse.PrepareAsync(store,account,assets,plan.Character,plan.Assets,null,
                (next,items)=>new LocalExperienceItemOutcome(LocalExperienceItemStatus.Used,next,items,Apply:true,
                    Replay:new(scene,use,items.Revision,items.AccountRevision),ExperienceAward:plan.ExperienceAward,
                    InDungeon:inDungeon,MasteryAward:definition.Kind==LocalExperienceItemKind.Mastery,
                    SkillPointAward:plan.SkillPointAward,TraitPointAward:plan.TraitPointAward),
                Reject(LocalExperienceItemStatus.PersistenceFailure,"Commit rolled back"),token);
        }
        catch(LocalEntryLeaseException){return Reject(LocalExperienceItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalExperienceItemStatus.PersistenceFailure,ex.Phase);}
        catch(LocalSkillRuleException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(InvalidDataException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalExperienceItemStatus.Rejected,"Experience item values exceed supported bounds");}
    }
}
