using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalFateCatalog
{
    LocalFateDefinition? Definition { get; }
}

public sealed record LocalFateRankRule(int Maximum,int Cost);
public sealed record LocalFateNode(int Id,int Type,ImmutableArray<int> Next)
{
    public bool Hidden { get; init; }
    public ImmutableArray<ImmutableArray<int>> FixedWaves { get; init; }=[];
}
public sealed record LocalFateLayout(int Grid,int Preset,ImmutableDictionary<int,LocalFateNode> Nodes);
public sealed record LocalFateCollectionItem(int EffectId,ushort Slot,LocalItemTemplate Template);
public sealed record LocalFatePhaseReward(LocalItemTemplate Template,uint Count);
public sealed record LocalFateBossPosition(ushort X,ushort Y);
public sealed record LocalFateTownRoute(LocalTownPoint Camp,LocalTownPoint Seria,uint EntryNpc,uint CampNpc,int Gate)
{
    public ushort EntryQuest { get; init; }=8884;
}

/// <summary>Immutable, prepared resource facts. The Game layer does not read PVF or SQL.</summary>
public sealed record LocalFateDefinition(uint EventId,uint DungeonId,byte MinimumLevel,
    LocalDungeonDefinition LoadingDungeon,string ResourceHash)
{
    public LocalFateTownRoute Town { get; init; }=new(new(135,0,0,0,0),new(38,1,0,0,0),0,0,261);
    public int PointLimit { get; init; }
    public int SinPointLimit { get; init; }
    public int StoryCapacity { get; init; }
    public Client110FateRewards? Client110Rewards { get; init; }
    public int DefaultGrid { get; init; }
    public ImmutableDictionary<(int Phase,int NodeType),uint> NodeMaps { get; init; }=ImmutableDictionary<(int,int),uint>.Empty;
    public uint ShopMapId { get; init; }
    public uint ShopNpc { get; init; }
    public int DropWeight { get; init; }
    public int NoDropWeight { get; init; }
    public ushort CarrierResetX { get; init; }
    public ushort CarrierResetY { get; init; }
    public uint GoldenMonsterId { get; init; }
    public int GoldenWave { get; init; }
    public int GoldenPoints { get; init; }
    public bool ArchivedEventReactivated { get; init; }
    public ImmutableDictionary<uint,string> SourceExpirationDates { get; init; }=ImmutableDictionary<uint,string>.Empty;
    public ImmutableHashSet<int> ShopProducts { get; init; }=ImmutableHashSet<int>.Empty;
    public ImmutableDictionary<(byte Job,int Kind,int Product),int> ShopPrices { get; init; }=ImmutableDictionary<(byte,int,int),int>.Empty;
    public ImmutableArray<LocalFateRankRule> Blessings { get; init; }=[];
    public ImmutableArray<LocalFateRankRule> Sins { get; init; }=[];
    public ImmutableArray<LocalFateCollectionItem> Collection { get; init; }=[];
    public ImmutableArray<LocalFatePhaseReward> Rewards { get; init; }=[];
    public ImmutableDictionary<uint,LocalFateBoxRule> StageBoxes { get; init; }=ImmutableDictionary<uint,LocalFateBoxRule>.Empty;
    public ImmutableDictionary<(int Grid,int Preset),LocalFateLayout> Layouts { get; init; }=ImmutableDictionary<(int,int),LocalFateLayout>.Empty;
    public ImmutableDictionary<int,ImmutableArray<int>> Points { get; init; }=ImmutableDictionary<int,ImmutableArray<int>>.Empty;
    public ImmutableArray<LocalFateBossPosition> BossPositions { get; init; }=[];
    public int InstanceBuff { get; init; }
    public byte BuffMinimumLevel { get; init; }
    public byte BuffMaximumLevel { get; init; }
    public ImmutableHashSet<int> ShopNodeTypes { get; init; }=ImmutableHashSet<int>.Empty;
    public string SourceExpiration { get; init; }="";
    public string OpeningPolicy { get; init; }="ArchivedEventReactivated";
    // The source equipment-drop policy is interpreted by the prepared catalog.
    public Func<int,Func<int,int>,int>? SelectCollectionEffect { get; init; }
}

/// <summary>Activity authorization and projection state owned by the existing serial GameSession.</summary>
public sealed record LocalFateState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,ImmutableArray<int> Presets) : IModuleState
{
    public static LocalFateState Empty { get; }=new(Guid.Empty,0,0,Guid.Empty,[]);
    public string ResourceHash { get; init; }="";
    public byte Client110Tier { get; init; }
    public bool Authorized { get; init; }
    public LocalTownPoint? AuthorizationTown { get; init; }
    public bool ResultSent { get; init; }
    public ImmutableHashSet<int> PublishedDrops { get; init; }=ImmutableHashSet<int>.Empty;
    public string LastMutation { get; init; }="";
    public long MutationRevision { get; init; }=-1;
    public string? ResultExitBody { get; init; }
    public long ResultExitRevision { get; init; }=-1;
    public bool HasResultExit(LocalAccountSnapshot account)=>ResultExitBody is not null && !Authorized
        && Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==account.Selected?.Id;
    public bool Current(LocalAccountSnapshot account)=>Authorized && Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && account.Phase==LocalEntryPhase.TownReady;
    public bool Current(LocalAccountSnapshot account,LocalDungeonState dungeon)=>Current(account) && RunId!=Guid.Empty
        && dungeon.Current(account) && dungeon.RunId==RunId;
}

public sealed record LocalFateSceneSpace(Guid Owner,int NextScene=1) : IModuleState
{
    public (ushort Scene,LocalFateSceneSpace Next) Reserve(Guid owner)
    {
        if(Owner!=owner || NextScene is <=0 or >=ushort.MaxValue)throw new InvalidDataException("Activity scene identity space is exhausted");
        return(checked((ushort)NextScene),this with {NextScene=checked(NextScene+1)});
    }
}

public abstract record LocalFateCommand(ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalFateAuthorizeCommand(ImmutableArray<byte> CompleteBody=default) : LocalFateCommand(CompleteBody);
public sealed record LocalFateNodeCommand(int Phase,int Node,uint ReportedShopPoints,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateResultCommand(ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateResultExitCommand(byte Action,byte Option,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateRankCommand(int Action,int Rank,string RequestIdentity,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateStoryCloseCommand(ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateEquipCommand(int EffectId,int Slot,string RequestIdentity,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateShopCommand(int Kind,int ProductId,int Price,int Remaining,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateFactionCommand(int Faction,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateAbilityReportCommand(uint Kind,uint ReportedId,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFatePickupCommand(uint ObjectKey,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
// Complete native death input is retained; ordinary LocalPlayerDeathCommand does not carry it.
public sealed record LocalFateDeathCommand(ushort X,ushort Y,ushort Related,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody)
{
    public bool Client110 {get;init;}
}
public sealed record LocalFateEmptyConsumptionCommand(ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);
public sealed record LocalFateAuxiliaryReportCommand(ushort Opcode,ImmutableArray<byte> CompleteBody) : LocalFateCommand(CompleteBody);

public enum LocalFateStatus { Authorized,AuthorizationReplay,Selector,SelectorReplay,Entered,EntryReplay,Loaded,LoadReplay,
    Node,NodeReplay,Result,ResultReplay,Rank,RankReplay,Equipped,EquipReplay,Shop,PickedUp,PickupReplay,Dead,DeathReplay,
    Returned,ReturnReplay,Consumed,ResultQuery,Faction,AbilityReported,ResultExitPreview,Ignored,Rejected,LeaseLost,PersistenceFailure }

public sealed record LocalFateOutcome(LocalFateStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Dungeon,LocalFateState Fate,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalFateDefinition? Definition { get; init; }
    public LocalFateGroundDrop? Ground { get; init; }
    public LocalDungeonActorSpace? ActorSpace { get; init; }
    public LocalFateSceneSpace? SceneSpace { get; init; }
    public LocalTownRecovery? Recovery { get; init; }
    public ushort? CollectionSlot { get; init; }
    public bool RemoveInstanceBuff { get; init; }
    public bool MailChanged { get; init; }
    public bool RecoveredAbandonedRun { get; init; }
    public string Status=>"Fate"+Result;
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply)return [];
            ImmutableArray<IModuleState> changes=Assets is null?[Dungeon,Fate]:[Account,Assets,Dungeon,Fate];
            if(ActorSpace is not null)changes=changes.Add(ActorSpace);
            if(SceneSpace is not null)changes=changes.Add(SceneSpace);
            if(Recovery is not null)changes=changes.Add(Recovery);
            if(Result is LocalFateStatus.Entered or LocalFateStatus.Returned)changes=changes.Add(LocalDungeonSettlementState.Empty);
            return changes;
        }
    }
}
