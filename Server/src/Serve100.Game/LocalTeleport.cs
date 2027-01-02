using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalTeleportDefinition(LocalItemTemplate Item,uint CooldownMilliseconds,
    ImmutableArray<LocalTownPoint> Destinations,string DestinationHash);
public sealed record LocalAuraTeleportDefinition(uint TemplateId,string ResourceHash,byte NativeMode,uint CooldownMilliseconds,
    ImmutableArray<LocalTownPoint> Destinations,string DestinationHash);
public sealed record LocalPrivilegeTeleportDefinition(uint CooldownMilliseconds,ImmutableArray<LocalTownPoint> Destinations);
public interface ILocalTeleportCatalog
{
    LocalTeleportDefinition? Get(uint id);
    LocalAuraTeleportDefinition? GetAura(uint id)=>null;
    LocalPrivilegeTeleportDefinition? Privilege=>null;
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long TeleportPotionUsedAt {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long AuraTeleportUsedAt {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long PrivilegeTeleportUsedAt {get;init;}
}
public sealed record LocalTeleportCommand(ushort Sequence,ushort Slot,uint TemplateId,byte List,uint Town,byte Area,ushort X,ushort Y,byte? NativeMode=null) : SessionCommand
{
    public bool FromPrivilege {get;init;}
}
public sealed record LocalAuraTeleportCommand(ushort Sequence,uint Town,byte Area,ushort X,ushort Y) : SessionCommand;
public sealed record LocalTeleportPlan(LocalTeleportCommand Request,LocalTeleportDefinition? Definition,long UsedAt,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalTownRoutes Routes)
{
    public LocalAuraTeleportDefinition? Aura {get;init;}
    public LocalPrivilegeTeleportDefinition? Privilege {get;init;}
}
public sealed record LocalTeleportReplay(Guid Owner,long Epoch,ushort Character,LocalTeleportCommand Request,long Revision,Guid Recovery,LocalTownPoint Destination) : IModuleState;
public enum LocalTeleportStatus {Used,Replay,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalTeleportOutcome(LocalTeleportStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalTownRecovery? Recovery=null,LocalTeleportReplay? Replay=null,bool Apply=false) : IModuleOutcome
{
    public uint RemainingCooldownSeconds {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Recovery is not null&&Replay is not null
        ?[Account,Assets,LocalDungeonState.Empty,LocalDungeonSettlementState.Empty,Recovery,Replay]:[];
}
public static class LocalTeleportRules
{
    public static LocalTeleportPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalTeleportDefinition definition,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected??throw new InvalidDataException("Teleport has no selected character");
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||now<=0||use.FromPrivilege||use.NativeMode is not (null or 1)||definition.Item.TemplateId!=use.TemplateId||!LocalItemRules.ValidTemplate(definition.Item)
            ||definition.Item.Kind!=LocalItemKind.Stackable||definition.Item.FirstBagSlot!=65||use.List!=0||use.Town>255
            ||use.X>short.MaxValue||use.Y>short.MaxValue||definition.Destinations.IsDefaultOrEmpty||definition.Destinations.Length>256
            ||definition.DestinationHash is not {Length:64}||!definition.DestinationHash.All(Uri.IsHexDigit)
            ||definition.CooldownMilliseconds>int.MaxValue||c.Level<definition.Item.MinimumLevel
            ||!LocalItemRules.PermitsJob(definition.Item,c.Job)||!towns.AllowsMovement(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Teleport source, level, job or scene is not ready");
        LocalTownPoint destination;
        if(use.X==short.MaxValue&&use.Y==short.MaxValue)
            destination=definition.Destinations.SingleOrDefault(p=>p.Town==use.Town&&p.Area==use.Area)
                ??throw new InvalidDataException("Teleport destination has no resource default arrival");
        else if(use.X==short.MaxValue||use.Y==short.MaxValue)throw new InvalidDataException("Teleport default coordinates must be paired");
        else destination=new((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!towns.AllowsPosition(c,destination))throw new InvalidDataException("Teleport destination level or quest conditions are not met");
        long last=c.Gameplay.TeleportPotionUsedAt;
        if(last<0||last!=0&&(now<last||now-last<definition.CooldownMilliseconds))throw new InvalidDataException("Teleport potion is cooling down");
        var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==use.List&&i.Slot==use.Slot);
        if(source is null||source.Template.TemplateId!=use.TemplateId||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Item)
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Template.Kind!=LocalItemKind.Stackable
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked
            ||source.Attributes.ExpiresAt is {} end&&end<=now/1000)
            throw new InvalidDataException("Teleport source is missing, locked, expired or changed");
        var gameplay=c.Gameplay with {TeleportPotionUsedAt=now};
        // Native selections supply an explicit town point; 0x7fff/0x7fff uses
        // the PVF's default arrival. Both paths keep the town catalog's eligibility.
        var returnPoint=towns.RoomReturnAfterTravel(c,destination);
        var character=c with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction,
            State=0,Gameplay=gameplay,RoomReturnPoint=returnPoint};
        var assets=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:c with {State=0,Gameplay=gameplay});
        return new(use,definition,now,character,assets,towns);
    }
    public static LocalCharacter RestoreOrigin(LocalCharacter c,LocalCharacter before)=>c with
        {Town=before.Town,Area=before.Area,X=before.X,Y=before.Y,Direction=before.Direction,RoomReturnPoint=before.RoomReturnPoint};
    public static LocalTeleportPlan PlanAura(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalAuraTeleportDefinition definition,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected??throw new InvalidDataException("Teleport has no selected character");
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||now<=0||use.FromPrivilege||use.TemplateId!=0||use.Slot!=0||use.List!=0||use.NativeMode is not (2 or 3)||use.NativeMode!=definition.NativeMode
            ||use.Town>255||use.X>short.MaxValue||use.Y>short.MaxValue||definition.TemplateId==0
            ||!Hash(definition.ResourceHash)||!Hash(definition.DestinationHash)||definition.CooldownMilliseconds is 0 or >int.MaxValue
            ||definition.Destinations.IsDefaultOrEmpty||definition.Destinations.Length>256||!towns.AllowsMovement(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Aura teleport source or scene is not ready");
        LocalSpecialAssetsRules.Validate(c.Gameplay.SpecialAssets);
        var source=c.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==9);
        if(source is null||source.Template.Kind!=LocalSpecialItemKind.Avatar||source.Template.WornSlot!=9
            ||source.Template.TemplateId!=definition.TemplateId||source.Template.ResourceHash!=definition.ResourceHash||source.Avatar is null
            ||LocalFixedExpirationPolicy.IsExpired(source,now/1000)
            ||c.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,c.Job))
            throw new InvalidDataException("Aura teleport requires its equipped unexpired source");
        return PlanFreeTravel(account,before,use,definition.Destinations,definition.CooldownMilliseconds,now,towns) with {Aura=definition};
    }
    public static LocalTeleportPlan PlanPrivilege(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        LocalPrivilegeTeleportDefinition definition,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected??throw new InvalidDataException("Teleport has no selected character");
        long nowSeconds=now/1000;
        bool blackDiamondActive=nowSeconds>0
            &&LocalPremiumRules.IsBlackDiamondActive(account.Premium,DateTimeOffset.FromUnixTimeSeconds(nowSeconds))
            &&LocalPremiumRules.IsBlackDiamondActive(before.Premium,DateTimeOffset.FromUnixTimeSeconds(nowSeconds));
        if(!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||!blackDiamondActive||!use.FromPrivilege
            ||now<=0||use.TemplateId!=0||use.Slot!=0||use.List!=0||use.NativeMode is not null
            ||use.Town>255||use.X>short.MaxValue||use.Y>short.MaxValue||definition.CooldownMilliseconds is 0 or >int.MaxValue
            ||definition.Destinations.IsDefaultOrEmpty||definition.Destinations.Length>256||!towns.AllowsMovement(c,LocalTownRules.Point(c)))
            throw new InvalidDataException("Privilege teleport source or scene is not ready");
        return PlanFreeTravel(account,before,use,definition.Destinations,definition.CooldownMilliseconds,now,towns) with {Privilege=definition};
    }
    private static LocalTeleportPlan PlanFreeTravel(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportCommand use,
        ImmutableArray<LocalTownPoint> destinations,uint cooldown,long now,ILocalTownRoutes towns)
    {
        var c=account.Selected!;
        bool privilege=use.FromPrivilege;
        LocalTownPoint destination;
        if(use.X==short.MaxValue&&use.Y==short.MaxValue)
            destination=destinations.SingleOrDefault(p=>p.Town==use.Town&&p.Area==use.Area)
                ??throw new InvalidDataException("Teleport destination has no resource default arrival");
        else if(use.X==short.MaxValue||use.Y==short.MaxValue)throw new InvalidDataException("Teleport default coordinates must be paired");
        else destination=new((ushort)use.Town,use.Area,use.X,use.Y,5);
        if(!towns.AllowsPosition(c,destination))throw new InvalidDataException("Teleport destination level or quest conditions are not met");
        long last=privilege?c.Gameplay.PrivilegeTeleportUsedAt:c.Gameplay.AuraTeleportUsedAt;
        if(last<0||last!=0&&(now<last||now-last<cooldown))throw new InvalidDataException(privilege?"Privilege teleport is cooling down":"Aura teleport is cooling down");
        if(c.Town==destination.Town&&c.Area==destination.Area&&c.X==destination.X&&c.Y==destination.Y)
            throw new InvalidDataException("Teleport destination is the current position");
        var gameplay=privilege?c.Gameplay with {PrivilegeTeleportUsedAt=now}:c.Gameplay with {AuraTeleportUsedAt=now};
        var returnPoint=towns.RoomReturnAfterTravel(c,destination);
        var character=c with {Town=destination.Town,Area=destination.Area,X=destination.X,Y=destination.Y,Direction=destination.Direction,
            State=0,Gameplay=gameplay,RoomReturnPoint=returnPoint};
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(),nextCharacter:c with {State=0,Gameplay=gameplay});
        return new(use,null,now,character,assets,towns);
    }
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalTeleportPlan plan)
    {
        if((plan.Aura is not null && plan.Definition is not null) || (plan.Privilege is not null && (plan.Aura is not null||plan.Definition is not null)))
            throw new InvalidDataException("Teleport has conflicting source proofs");
        var expected=plan.Privilege is {} service?PlanPrivilege(account,before,plan.Request,service,plan.UsedAt,plan.Routes)
            :plan.Aura is {} aura?PlanAura(account,before,plan.Request,aura,plan.UsedAt,plan.Routes)
            :Plan(account,before,plan.Request,plan.Definition??throw new InvalidDataException("Teleport source proof is absent"),plan.UsedAt,plan.Routes);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Teleport plan changed unrelated facts");
    }
}
public sealed class LocalTeleportExecutor(ILocalAssetsStore store,ILocalTeleportCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null,LocalContentPhase contentPhase=LocalContentPhase.Cap110Full) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        LocalTeleportCommand? use=command as LocalTeleportCommand;
        bool auraCommand=command is LocalAuraTeleportCommand;
        if(use is null&&!auraCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalTeleportStatus status,string? reason=null)=>new("LocalTeleport",new LocalTeleportOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalTeleportStatus.LeaseLost);
        LocalAuraTeleportDefinition? activeAura=null;
        long activeNow=0;
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(auraCommand)
            {
                var request=(LocalAuraTeleportCommand)command;
                if(account.Selected is null)throw new InvalidDataException("Teleport has no selected character");
                var source=account.Selected.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==9);
                var aura=source is null?null:catalog.GetAura(source.Template.TemplateId);
                activeAura=aura;
                use=new LocalTeleportCommand(request.Sequence,0,0,0,request.Town,request.Area,request.X,request.Y,
                    aura?.NativeMode??throw new InvalidDataException("Aura teleport effect is not prepared"));
            }
            if(use is null)throw new InvalidDataException("Teleport request is absent");
            var teleport=use;
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();
            activeNow=now;
            long nowSeconds=now/1000;
            bool blackDiamondActive=nowSeconds>0
                &&LocalPremiumRules.IsBlackDiamondActive(account.Premium,DateTimeOffset.FromUnixTimeSeconds(nowSeconds))
                &&LocalPremiumRules.IsBlackDiamondActive(assets.Premium,DateTimeOffset.FromUnixTimeSeconds(nowSeconds));
            if(teleport.FromPrivilege && (context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
                ||!blackDiamondActive))
                throw new InvalidDataException("Privilege teleport requires an active service in a normal channel");
            var replay=context.Snapshot.Get<LocalTeleportReplay>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            if(replay is not null&&account.Phase==LocalEntryPhase.TownReady&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch&&replay.Character==account.Selected?.Id
                &&replay.Revision==assets.Revision&&replay.Request==teleport&&LocalTownRules.Point(account.Selected!)==replay.Destination
                &&(recovery?.Current(account)!=true||recovery.RunId==replay.Recovery))
                return new("LocalTeleport",new LocalTeleportOutcome(LocalTeleportStatus.Replay,account,assets));
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),recovery))
                throw new InvalidDataException("Teleport requires a ready ordinary town");
            if(teleport.Town<=ushort.MaxValue
                &&!LocalContentPhaseRules.IsTownAllowed(contentPhase,(ushort)teleport.Town,out string? townLockReason))
                throw new InvalidDataException(townLockReason);
            LocalTeleportPlan plan;
            if(teleport.FromPrivilege)
            {
                var service=catalog.Privilege??throw new InvalidDataException("Privilege teleport effect is not prepared");
                plan=LocalTeleportRules.PlanPrivilege(account,assets,teleport,service,now,towns);
            }
            else if(teleport.TemplateId==0&&teleport.NativeMode is 2 or 3)
            {
                var source=account.Selected!.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==9);
                var aura=source is null?null:catalog.GetAura(source.Template.TemplateId);
                activeAura=aura;
                plan=LocalTeleportRules.PlanAura(account,assets,teleport,aura??throw new InvalidDataException("Aura teleport effect is not prepared"),now,towns);
            }
            else
            {
                var definition=catalog.Get(teleport.TemplateId)??throw new InvalidDataException("Teleport item effect is not prepared");
                plan=LocalTeleportRules.Plan(account,assets,teleport,definition,now,towns);
            }
            var write=await store.PrepareTeleportAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount with {LastSceneTransition=null};
                var pending=new LocalTownRecovery(next.OwnerGuid,next.Epoch,next.Selected!.Id,Guid.NewGuid());
                var nextReplay=new LocalTeleportReplay(next.OwnerGuid,next.Epoch,next.Selected.Id,teleport,write.ProposedAssets.Revision,pending.RunId,LocalTownRules.Point(next.Selected));
                var success=new CommandEffect("LocalTeleport",new LocalTeleportOutcome(LocalTeleportStatus.Used,next,write.ProposedAssets,
                    Recovery:pending,Replay:nextReplay,Apply:true));
                return new("LocalTeleport",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalTeleportStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalTeleportStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Result(LocalTeleportStatus.PersistenceFailure,e.Phase);}
        catch(InvalidDataException e)
        {
            uint remainSeconds=0;
            if(e.Message=="Aura teleport is cooling down"&&activeAura is not null&&account.Selected is {} sel&&activeNow>0)
            {
                long last=sel.Gameplay.AuraTeleportUsedAt;
                long remainMs=last>activeNow?activeAura.CooldownMilliseconds:activeAura.CooldownMilliseconds-(activeNow-last);
                if(remainMs>0)remainSeconds=(uint)Math.Min(uint.MaxValue,(remainMs+999L)/1000L);
            }
            return new("LocalTeleport",new LocalTeleportOutcome(LocalTeleportStatus.Rejected,account,assets,e.Message){RemainingCooldownSeconds=remainSeconds});
        }
        catch(OverflowException){return Result(LocalTeleportStatus.Rejected,"Teleport value exceeds native bounds");}
    }
}
