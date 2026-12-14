using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public interface ILocalRidingPotionCatalog
{
    LocalRidingPotionDefinition? FindRidingPotion(uint template);
}

public sealed record LocalRidingPotionDefinition(uint TemplateId,uint FormId,uint DurationMilliseconds,uint CooldownMilliseconds,
    byte MinimumLevel,ImmutableHashSet<uint> Dungeons,ImmutableHashSet<uint> DisabledMaps);

public sealed record LocalRidingPotionUseCommand(ushort Sequence,ushort Slot,byte List,uint Reserved,uint Action) : SessionCommand
{
    [System.Text.Json.Serialization.JsonIgnore] public long? NativeRequestPosition {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public bool? NativeRequestIsNew {get;init;}
}

public sealed record LocalRidingPotionReplay(long Position,ushort Slot,byte List,uint Action,long Revision,long AccountRevision) : IModuleState;

public sealed record LocalRidingPotionOutcome(LocalPotionStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,bool Apply=false,LocalRidingPotionReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply||Assets is null)return [];
            var builder=ImmutableArray.CreateBuilder<IModuleState>(Replay is null?2:3);
            builder.Add(Account);builder.Add(Assets);
            if(Replay is not null)builder.Add(Replay);
            return builder.ToImmutable();
        }
    }
}

public static class LocalRidingPotionRules
{
    public const uint Action=101;

    public static LocalRidingPotionDefinition? TryParse(uint template,string text)
    {
        if(string.IsNullOrEmpty(text))return null;
        if(HasTag(text,"action usable condition")||HasTag(text,"limit dungeon")||HasTag(text,"cooltime group")
            ||HasTag(text,"total usable count")||HasTag(text,"impossible contents"))return null;
        string[] action=Words(Section(text,"action type"));
        if(action.Length==0||!action[0].Equals("[riding]",StringComparison.Ordinal))return null;
        if(action.Length!=3||!uint.TryParse(action[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint form)||form==0
            ||!uint.TryParse(action[2],NumberStyles.None,CultureInfo.InvariantCulture,out uint duration)||duration==0||duration>int.MaxValue)
            return null;
        string[] kind=Words(Section(text,"stackable type"));
        if(kind.Length!=2||!kind[0].Equals("[waste]",StringComparison.Ordinal)||kind[1]!="0")return null;
        string[] place=Words(Section(text,"action usable place"));
        if(place.Length!=1||!place[0].Equals("[dungeon]",StringComparison.Ordinal))return null;
        string[] job=Words(Section(text,"usable job"));
        if(job.Length!=1||!job[0].Equals("[all]",StringComparison.Ordinal))return null;
        if(!uint.TryParse(Section(text,"cool time").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint cooldown))return null;
        if(!byte.TryParse(Section(text,"minimum level").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out byte level)||level==0)return null;
        var dungeons=ParseIds(Section(text,"action usable dungeon"));
        var disabled=ParseIds(Section(text,"action disable map"));
        if(dungeons is null||dungeons.Count==0||disabled is null)return null;
        return new(template,form,duration,cooldown,level,dungeons,disabled);
    }

    public static (LocalCharacter Character,LocalAssetsSnapshot Assets) Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalRidingPotionUseCommand use,LocalRidingPotionDefinition definition,long now,LocalDungeonState? run,LocalTownRecovery? recovery)
    {
        if(use.List!=0||use.Action!=Action)throw new InvalidDataException("Riding potion request is not a dungeon item action");
        if(LocalDungeonCommerceRules.LoadedRoom(account,run,recovery) is not {} room)
            throw new InvalidDataException("Riding potion requires a loaded dungeon");
        if(!definition.Dungeons.Contains(run!.Definition!.Id))
            throw new InvalidDataException("Riding potion cannot be used in this dungeon");
        if(definition.DisabledMaps.Contains(room.MapId))
            throw new InvalidDataException("Riding potion cannot be used in this area");
        var character=account.Selected??throw new InvalidDataException("Riding potion requires a living character");
        if(character.Level<definition.MinimumLevel)throw new InvalidDataException("Riding potion level is too low");
        var source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==use.List&&row.Slot==use.Slot)
            ??throw new InvalidDataException("Riding potion slot is empty");
        if(source.Template.TemplateId!=definition.TemplateId||source.Count<1||source.Location!=0)
            throw new InvalidDataException("Riding potion source does not match the slot");
        var cooldowns=LocalPotionRules.ApplyCooldown(character,$"item:{definition.TemplateId}",now,definition.CooldownMilliseconds);
        var next=character with {Gameplay=character.Gameplay with {PotionCooldowns=cooldowns}};
        // [need material] on these shop potions is the purchase price already taken at the NPC.
        // The item text does not list a second cost, and the 19-byte use carries no material slots.
        var changed=LocalAssetsRules.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        return (next,changed);
    }

    private static bool HasTag(string text,string tag)=>text.Contains("["+tag+"]",StringComparison.OrdinalIgnoreCase);

    private static string Section(string text,string tag)
    {
        text=text.Replace("\r","");
        string header="["+tag+"]";
        int content=-1;
        for(int at=0;at<=text.Length;)
        {
            int lineEnd=text.IndexOf('\n',at);if(lineEnd<0)lineEnd=text.Length;
            if(text.AsSpan(at,lineEnd-at).TrimEnd(" \t").Equals(header.AsSpan(),StringComparison.OrdinalIgnoreCase))
            {
                content=lineEnd<text.Length?lineEnd+1:lineEnd;
                break;
            }
            if(lineEnd>=text.Length)break;
            at=lineEnd+1;
        }
        if(content<0)return "";
        for(int at=content;at<=text.Length;)
        {
            int lineEnd=text.IndexOf('\n',at);if(lineEnd<0)lineEnd=text.Length;
            if(text.AsSpan(at,lineEnd-at).TrimStart(" \t").StartsWith("[",StringComparison.Ordinal))
                return text.Substring(content,at-content);
            if(lineEnd>=text.Length)break;
            at=lineEnd+1;
        }
        return text[content..];
    }

    private static string[] Words(string body)=>body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
        .Select(word=>word.Trim('`')).Where(word=>word.Length>0).ToArray();

    private static ImmutableHashSet<uint>? ParseIds(string body)
    {
        var ids=ImmutableHashSet.CreateBuilder<uint>();
        foreach(string word in Words(body))
        {
            if(!uint.TryParse(word,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0)return null;
            ids.Add(id);
        }
        return ids.ToImmutable();
    }
}

public sealed class LocalRidingPotionExecutor(ILocalAssetsStore store,ILocalRidingPotionCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRidingPotionUseCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPotionStatus status,string? reason=null)=>new("LocalRidingPotion",new LocalRidingPotionOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPotionStatus.LeaseLost);
        try
        {
            assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            if(use.NativeRequestIsNew==false)
                return Reject(use.List==0&&use.Slot is >=65 and <=120?LocalPotionStatus.Replay:LocalPotionStatus.Rejected,"Old riding potion request");
            long position=use.NativeRequestPosition??-1;
            if(position>=0&&context.Snapshot.Get<LocalRidingPotionReplay>() is {} replay
                &&replay.Position==position&&replay.Slot==use.Slot&&replay.List==use.List&&replay.Action==use.Action
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalPotionStatus.Replay,"Already applied; do not consume the riding potion twice");
            var source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==use.List&&row.Slot==use.Slot)
                ??throw new InvalidDataException("Riding potion slot is empty");
            var definition=catalog.FindRidingPotion(source.Template.TemplateId)
                ??throw new InvalidDataException("Riding potion resource is unavailable");
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();
            var plan=LocalRidingPotionRules.Plan(account,assets,use,definition,now,context.Snapshot.Get<LocalDungeonState>(),
                context.Snapshot.Get<LocalTownRecovery>());
            var write=await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                LocalRidingPotionReplay? saved=position>=0?new(position,use.Slot,use.List,use.Action,items.Revision,items.AccountRevision):null;
                var success=new CommandEffect("LocalRidingPotion",new LocalRidingPotionOutcome(LocalPotionStatus.Used,next,items,Apply:true,Replay:saved));
                return new("LocalRidingPotion",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalPotionStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalPotionStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPotionStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPotionStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalPotionStatus.Rejected,"Riding potion values exceed supported bounds");}
    }
}
