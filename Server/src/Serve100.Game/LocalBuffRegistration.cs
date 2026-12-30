using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalBuffRegistration(ushort Skill,ImmutableDictionary<byte,Guid> Items);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalBuffRegistration? BuffRegistration {get;init;}
}
public sealed record LocalBuffRegistrationCommand(ushort Skill,byte Part,byte List,ushort Slot):SessionCommand
{
    public bool Client110 {get;init;}
}
public sealed record LocalBuffRegistrationSlot(byte Part,byte List,ushort Slot);

public static class LocalBuffRegistrationRules
{
    public const byte PartCount=38,NoList=49,Client110NoList=50;
    public static void Validate(LocalBuffRegistration? state)
    {
        if(state is not null&&(state.Items is null||state.Items.Count>PartCount
            ||state.Items.Any(p=>p.Key>=PartCount||p.Value==Guid.Empty)
            ||state.Items.Values.Distinct().Count()!=state.Items.Count))
            throw new InvalidDataException("Invalid saved buff registration");
    }
    public static bool Same(LocalBuffRegistration? a,LocalBuffRegistration? b)=>a==b
        ||a is not null&&b is not null&&a.Skill==b.Skill&&a.Items.Count==b.Items.Count
            &&a.Items.All(p=>b.Items.TryGetValue(p.Key,out var id)&&id==p.Value);
    public static LocalCharacter Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalBuffRegistrationCommand command,ILocalSkillCatalog skills,long now)
    {
        LocalAssetsRules.Validate(assets,account);
        var character=account.Selected??throw new InvalidDataException("No selected character");
        var saved=character.Gameplay.BuffRegistration;Validate(saved);
        if(!character.Gameplay.Initialized||!assets.Current(account))throw new InvalidDataException("Character is not ready");
        // This is a saved preference, not a skill grant or a new damage rule.
        if(command.Skill!=0&&(!character.Gameplay.Skills.Any(s=>s.Id==command.Skill&&s.Level>0)
            ||skills.Get(character.Job,command.Skill) is not {Active:true}))
            throw new InvalidDataException("Buff selection must reference a learned active skill");
        // List 49 denotes an empty source on 100CN and a real personal vault on 110CN.
        bool empty=command.List==(command.Client110?Client110NoList:NoList)&&command.Slot==ushort.MaxValue;
        bool selection=command.Part==PartCount&&empty;
        if(!selection&&command.Part>=PartCount)throw new InvalidDataException("Unsupported buff registration part");
        if(!selection&&saved is not null&&command.Skill!=saved.Skill)
            throw new InvalidDataException("Buff selection changed; refresh the registered equipment");
        var items=saved?.Items??ImmutableDictionary<byte,Guid>.Empty;
        if(!selection)
        {
            if(empty)items=items.Remove(command.Part);
            else
            {
                var source=Sources(character,assets,now,command.Client110).SingleOrDefault(s=>s.List==command.List&&s.Slot==command.Slot
                    &&s.Part==command.Part)??throw new InvalidDataException("Registered equipment source is unavailable or has another part");
                items=items.SetItem(command.Part,source.Id);
            }
        }
        LocalBuffRegistration? next=command.Skill==0&&items.IsEmpty?null:new(command.Skill,items);
        Validate(next);
        return Same(saved,next)?character:character with {Gameplay=character.Gameplay with {BuffRegistration=next}};
    }
    // Resolve the current location of the original complete instance. Slots and
    // template IDs are never durable identities; missing/expired items stay absent.
    public static ImmutableArray<LocalBuffRegistrationSlot> Slots(LocalCharacter character,LocalAssetsSnapshot assets,long now,bool client110=false)
    {
        var state=character.Gameplay.BuffRegistration;Validate(state);
        if(state is null)return [];
        var sources=Sources(character,assets,now,client110).ToDictionary(s=>s.Id);
        return state.Items.OrderBy(p=>p.Key).Where(p=>sources.TryGetValue(p.Value,out var source)&&source.Part==p.Key)
            .Select(p=>{var s=sources[p.Value];return new LocalBuffRegistrationSlot(p.Key,s.List,s.Slot);}).ToImmutableArray();
    }
    private sealed record Source(Guid Id,byte Part,byte List,ushort Slot);
    private static IEnumerable<Source> Sources(LocalCharacter character,LocalAssetsSnapshot assets,long now,bool client110)
    {
        foreach(var row in LocalItemRules.All(assets))
            if((row.Location is 0 or 2 or 3 || client110&&row.Location==LocalItemRules.ExtendedPersonalCargoLocation
                    &&row.Slot<assets.ExtendedPersonalCargoCapacity)
                &&row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
                &&row.Template.WornSlot is >=12 and <PartCount
                &&(row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative)
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now))
                yield return new(row.InstanceId,(byte)row.Template.WornSlot,row.Location,row.Slot);
        foreach(var row in character.Gameplay.SpecialAssets.Items)
            if(row.Template.Kind is LocalSpecialItemKind.Avatar or LocalSpecialItemKind.Pet
                &&row.Location is 1 or 3 or 7&&row.Template.WornSlot<PartCount
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now))
                yield return new(row.InstanceId,(byte)row.Template.WornSlot,row.Location,row.Slot);
    }
}

public sealed class LocalBuffRegistrationExecutor(ILocalAssetsStore store,ILocalSkillCatalog skills,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalBuffRegistrationCommand registration)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string? reason=null)=>new("LocalBuffRegistration",new LocalGameplayOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalGameplayStatus.Rejected,"Buff registration requires a ready town");
        try
        {
            // 复用会话内已验证的当前资产快照做规划（与 LocalAssetsExecutor L503 一致），
            // 避免连点登记 12 件 BUFF 换装时每次先执行一次冗余全量 ReadAssetsAsync；
            // 仅当缓存规划结果为 Unchanged 时才回源 ReadAssetsAsync 核验租约（防退休 owner 漏报 LeaseLost），
            // 有实际变更时紧随其后的持久化事务会执行完整锁与租约校验。
            bool usedCached=assets is not null&&assets.Current(account)&&assets.AccountRevision==account.AssetRevision;
            LocalAssetsSnapshot currentAssets=usedCached
                ?assets!
                :await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
            token.ThrowIfCancellationRequested();
            long now=(clock??(()=>DateTimeOffset.UtcNow))().ToUnixTimeSeconds();
            var character=LocalBuffRegistrationRules.Plan(account,currentAssets,registration,skills,now);
            if(ReferenceEquals(character,account.Selected))
            {
                if(usedCached)
                {
                    currentAssets=await store.ReadAssetsAsync(account,currentAssets,token);
                    token.ThrowIfCancellationRequested();
                    character=LocalBuffRegistrationRules.Plan(account,currentAssets,registration,skills,now);
                }
                if(ReferenceEquals(character,account.Selected))
                {
                    assets=currentAssets;
                    return Reject(LocalGameplayStatus.Unchanged);
                }
            }
            assets=currentAssets;
            var write=townScene is null?await store.PrepareGameplayChangeAsync(account,currentAssets,character,currentAssets,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,currentAssets,character,currentAssets,townScene,token);
            try{return new("LocalBuffRegistration",Prepared:new LocalGameplayPrepared(write,account,currentAssets,character,currentAssets,
                (next,items)=>new(LocalGameplayStatus.Accepted,next,items,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Reject(LocalGameplayStatus.PersistenceFailure,e.Phase);}
        catch(InvalidDataException e){return Reject(LocalGameplayStatus.Rejected,e.Message);}
    }
}
