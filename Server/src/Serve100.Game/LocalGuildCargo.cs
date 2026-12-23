using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildCargoSnapshot(uint GuildId,long Revision,ushort Capacity,ImmutableArray<LocalItemAsset> Items);
public interface ILocalGuildCargoPolicy
{
    ushort InitialCapacity {get;}
    ushort MaximumCapacity {get;}
    void Prepare(IEnumerable<LocalItemAsset> rows);
    bool CanStore(LocalItemAsset row);
}
public sealed record LocalGuildCargoCommand(ushort Opcode,byte List=0,ushort SourceSlot=0,uint TemplateId=0,uint Count=0,
    ushort DestinationSlot=0,uint DestinationTemplateId=0,ushort Sequence=0,long? NativeRequestPosition=null,bool? NativeRequestIsNew=null):SessionCommand;
public sealed record LocalGuildCargoPlan(LocalGuildCargoCommand Request,LocalAssetsSnapshot Assets,LocalGuildCargoSnapshot Cargo,ushort DestinationSlot);
public interface IPreparedLocalGuildCargoWrite:IPreparedLocalAssetsWrite {LocalGuildCargoSnapshot Cargo {get;} ushort DestinationSlot {get;}}
public interface ILocalGuildCargoStore
{
    ValueTask<LocalGuildCargoSnapshot> ReadGuildCargoAsync(LocalAccountSnapshot expected,CancellationToken token);
    ValueTask<IPreparedLocalGuildCargoWrite> PrepareGuildCargoAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalGuildCargoSnapshot cargo,LocalGuildCargoPlan plan,ILocalGuildCargoPolicy policy,CancellationToken token);
}
public enum LocalGuildCargoStatus {Read,Changed,Replayed,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalGuildCargoViewing(Guid Owner,long Epoch,ushort Character,LocalGuildCargoSnapshot Cargo):IModuleState;
public sealed record LocalGuildCargoReceipt(LocalGuildCargoCommand Request,ushort DestinationSlot);
public sealed record LocalGuildCargoReplay(Guid Owner,long Epoch,ushort Character,uint Guild,ushort LatestSequence,
    ImmutableArray<LocalGuildCargoReceipt> Receipts,long? LatestPosition=null):IModuleState
{
    public bool Current(LocalAccountSnapshot account,uint guild)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&Character==account.Selected?.Id&&Guild==guild;
    public static LocalGuildCargoReplay Empty(LocalAccountSnapshot account,uint guild)=>new(account.OwnerGuid,account.Epoch,account.Selected!.Id,guild,0,[]);
    public LocalGuildCargoReceipt? Find(LocalGuildCargoCommand request)=>request.NativeRequestPosition is {} position
        ?Receipts.FirstOrDefault(r=>r.Request.NativeRequestPosition==position)
        :Receipts.FirstOrDefault(r=>r.Request.NativeRequestPosition is null&&r.Request.Sequence==request.Sequence);
    public static bool SameRequest(LocalGuildCargoCommand a,LocalGuildCargoCommand b)
        =>(a with{NativeRequestIsNew=null})==(b with{NativeRequestIsNew=null});
    public bool CanAdvance(LocalGuildCargoCommand request)=>request.NativeRequestIsNew!=false&&(request.NativeRequestPosition is {} position
        ?position>=0&&unchecked((ushort)position)==request.Sequence&&(LatestPosition is null||position>LatestPosition)
        :LatestPosition is null&&(Receipts.IsEmpty||unchecked((ushort)(request.Sequence-LatestSequence)) is >0 and <32768));
    public LocalGuildCargoReplay Added(LocalGuildCargoCommand request,ushort destination)=>this with{LatestSequence=request.Sequence,
        LatestPosition=request.NativeRequestPosition??LatestPosition,Receipts=Receipts.Add(new(request,destination)).TakeLast(64).ToImmutableArray()};
}
public sealed record LocalGuildCargoOutcome(LocalGuildCargoStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalGuildCargoSnapshot? Cargo=null,ushort DestinationSlot=0,bool Apply=false,string? Reason=null,LocalGuildCargoViewing? Viewing=null,
    LocalGuildCargoReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply)return[];var changes=ImmutableArray.CreateBuilder<IModuleState>();
            if(Assets is not null){changes.Add(Account);changes.Add(Assets);}
            if(Viewing is not null)changes.Add(Viewing);if(Replay is not null)changes.Add(Replay);return changes.ToImmutable();
        }
    }
}
public static class LocalGuildCargoRules
{
    public static void RequireMember(LocalAccountSnapshot account,uint guild)
    {
        LocalEquipmentCraftRules.RequireTown(account);
        if(account.Selected!.Gameplay.Guild is not {Grade:>=1 and <=4} member||member.Id!=guild)
            throw new InvalidDataException("Guild cargo requires current membership and cargo privileges");
    }
    public static void ValidateCargo(LocalGuildCargoSnapshot cargo,ILocalGuildCargoPolicy policy,bool pending=false)
    {
        if(cargo.GuildId is 0 or uint.MaxValue||cargo.Revision<0||cargo.Capacity<policy.InitialCapacity
            ||cargo.Capacity>policy.MaximumCapacity||cargo.Items.IsDefault||cargo.Items.Length>cargo.Capacity
            ||cargo.Items.Select(r=>r.Slot).Distinct().Count()!=cargo.Items.Length
            ||cargo.Items.Where(r=>r.InstanceId!=Guid.Empty).Select(r=>r.InstanceId).Distinct().Count()!=cargo.Items.Count(r=>r.InstanceId!=Guid.Empty))
            throw new InvalidDataException("Guild cargo snapshot is incomplete or invalid");
        foreach(var row in cargo.Items)
        {
            if(row.Location!=0||row.Slot>=cargo.Capacity)throw new InvalidDataException("Guild cargo slot is invalid");
            // Validate the full saved instance under its ordinary template's bag
            // position; a guild slot is owned by this separate global container.
            var shape=new LocalAssetsSnapshot(Guid.Empty,0,0,0,[]){BagExpansion=24};
            LocalItemRules.Validate(row with{Slot=row.Template.FirstBagSlot},shape,pending);
        }
    }
    public static bool Same(LocalGuildCargoSnapshot a,LocalGuildCargoSnapshot b)=>a.GuildId==b.GuildId&&a.Revision==b.Revision
        &&a.Capacity==b.Capacity&&a.Items.Length==b.Items.Length&&a.Items.All(x=>b.Items.Any(y=>LocalItemRules.Same(x,y)));
    public static LocalGuildCargoPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGuildCargoSnapshot cargo,
        LocalGuildCargoCommand request,ILocalGuildCargoPolicy policy)
    {
        LocalAssetsRules.Validate(before,account);RequireMember(account,cargo.GuildId);ValidateCargo(cargo,policy);
        if(request.List!=0||request.Opcode is not (247 or 248 or 249))throw new InvalidDataException("Unsupported guild cargo transfer container");
        var bag=LocalItemRules.All(before).ToList();var shared=cargo.Items.ToList();ushort destination=request.DestinationSlot;
        if(request.Opcode==249)
        {
            if(request.SourceSlot>=cargo.Capacity||destination>=cargo.Capacity||request.SourceSlot==destination)
                throw new InvalidDataException("Invalid guild cargo swap slots");
            var source=shared.SingleOrDefault(i=>i.Slot==request.SourceSlot);var target=shared.SingleOrDefault(i=>i.Slot==destination);
            if(source is null||source.Template.TemplateId!=request.TemplateId||(target?.Template.TemplateId??0)!=request.DestinationTemplateId)
                throw new InvalidDataException("Guild cargo swap source or target changed");
            shared.Remove(source);if(target is not null)shared.Remove(target);
            shared.Add(source with{Slot=destination});if(target is not null)shared.Add(target with{Slot=request.SourceSlot});
        }
        else
        {
            bool deposit=request.Opcode==247;var from=deposit?bag:shared;var to=deposit?shared:bag;
            var source=from.SingleOrDefault(i=>i.Location==0&&i.Slot==request.SourceSlot);
            if(source is null||source.Template.TemplateId!=request.TemplateId||request.Count==0||request.Count>source.Count
                ||deposit&&!LocalItemQuickSlots.OpenInventory(source,before)
                ||source.Template.Kind!=LocalItemKind.Stackable&&request.Count!=1||source.Template.TradePolicy is not null
                ||source.Attributes.TradeState is not null||source.Template.AccountAfterFirstTrade||!policy.CanStore(source))
                throw new InvalidDataException("Guild cargo source quantity or transfer qualification changed");
            if(!deposit)
            {
                int first=LocalItemRules.BagFirstSlot(source.Template),last=LocalItemRules.BagLastSlot(source.Template,before);
                var merge=to.Where(i=>i.Location==0&&i.Slot>=first&&i.Slot<=last&&LocalItemRules.Stack(source,i)
                    &&source.Template.StackLimit-i.Count>=request.Count).OrderBy(i=>i.Slot).FirstOrDefault();
                int free=merge?.Slot??Enumerable.Range(first,last-first+1).FirstOrDefault(n=>to.All(i=>i.Location!=0||i.Slot!=n),-1);
                if(free<0)throw new InvalidDataException("Guild cargo withdrawal inventory is full");destination=checked((ushort)free);
            }
            else if(destination>=cargo.Capacity)throw new InvalidDataException("Guild cargo deposit slot exceeds capacity");
            var target=to.SingleOrDefault(i=>i.Location==0&&i.Slot==destination);
            if(target is not null&&(!LocalItemRules.Stack(source,target)||target.Template.StackLimit-target.Count<request.Count))
                throw new InvalidDataException("Guild cargo target is occupied or cannot hold the complete stack");
            from.Remove(source);if(request.Count<source.Count)from.Add(source with{Count=source.Count-request.Count});
            if(target is not null){to.Remove(target);to.Add(target with{Count=checked(target.Count+request.Count)});}
            else to.Add(source with{Slot=destination,Count=request.Count,InstanceId=request.Count==source.Count?source.InstanceId:Guid.Empty});
        }
        var next=LocalItemRules.WithItems(before,bag) with{LastMove=null};
        foreach(var row in LocalItemRules.All(next))LocalItemRules.Validate(row,next,pending:true);
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        var future=cargo with{Revision=checked(cargo.Revision+1),Items=shared.OrderBy(i=>i.Slot).ToImmutableArray()};
        ValidateCargo(future,policy,pending:true);
        if(LocalItemRules.All(next).Where(i=>i.InstanceId!=Guid.Empty).Any(i=>future.Items.Any(s=>s.InstanceId==i.InstanceId)))
            throw new InvalidDataException("Guild cargo transfer duplicated an item identity");
        return new(request,next,future,destination);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGuildCargoSnapshot cargo,
        LocalGuildCargoPlan plan,ILocalGuildCargoPolicy policy)
    {
        var verified=Plan(account,before,cargo,plan.Request,policy);
        if(!LocalItemRules.SameAssets(verified.Assets,plan.Assets)||!Same(verified.Cargo,plan.Cargo)||verified.DestinationSlot!=plan.DestinationSlot)
            throw new InvalidDataException("Guild cargo differs from its complete conserved transfer plan");
    }
    public static void ValidatePrepared(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGuildCargoSnapshot cargo,
        LocalGuildCargoPlan plan,IPreparedLocalGuildCargoWrite write)
    {
        var oldIds=LocalItemRules.All(before).Concat(cargo.Items).Select(r=>r.InstanceId).ToHashSet();
        LocalItemAsset Resolve(LocalItemAsset row,IEnumerable<LocalItemAsset> actual)
        {
            if(row.InstanceId!=Guid.Empty)return row;
            var saved=actual.SingleOrDefault(r=>r.Location==row.Location&&r.Slot==row.Slot)
                ??throw new InvalidDataException("Guild cargo split identity was not materialized");
            if(saved.InstanceId==Guid.Empty||oldIds.Contains(saved.InstanceId))throw new InvalidDataException("Guild cargo split reused a saved identity");
            return row with{InstanceId=saved.InstanceId};
        }
        var expectedAssets=LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(r=>Resolve(r,LocalItemRules.All(write.ProposedAssets))))
            with{Revision=checked(before.Revision+1)};
        var expectedCargo=plan.Cargo with{Items=plan.Cargo.Items.Select(r=>Resolve(r,write.Cargo.Items)).ToImmutableArray()};
        var character=account.Selected! with{Revision=expectedAssets.Revision};
        var expectedAccount=account with{Selected=character,Characters=account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()};
        if(!LocalItemRules.SameAssets(expectedAssets,write.ProposedAssets)||!Same(expectedCargo,write.Cargo)
            ||!LocalAssetsRules.SameAccountFacts(expectedAccount,write.ProposedAccount)||write.DestinationSlot!=plan.DestinationSlot)
            throw new InvalidDataException("Guild cargo writer changed unrelated facts or complete item instances");
        var ids=LocalItemRules.All(write.ProposedAssets).Concat(write.Cargo.Items).Select(i=>i.InstanceId).ToArray();
        if(ids.Any(id=>id==Guid.Empty)||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Guild cargo materialization duplicated an item identity");
    }
}
