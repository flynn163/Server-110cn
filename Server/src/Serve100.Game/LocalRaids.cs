using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidMode { Normal,Guide,Hard,Squad }
public enum LocalRaidPhase { None,Recruiting,Preparing,Running,Cleared,Failed }

public sealed record LocalTownRectangle(ushort Town,byte Area,ushort X,ushort Y,ushort Width,ushort Height)
{
    public bool Contains(LocalTownPoint? point)=>point is not null&&point.Town==Town&&point.Area==Area
        &&point.X>=X&&point.X<=X+Width&&point.Y>=Y&&point.Y<=Y+Height;
}

/// <summary>Frozen rules and temporary lobby projection; never a dungeon admission.</summary>
public sealed record LocalRaidLobbyDefinition(byte RaidType,byte ChannelType,byte MinimumLevel,ushort RequiredQuest,
    LocalTownPoint RecruitingPoint,LocalTownPoint WaitingPoint,uint RecruitNpc,uint StartNpc,
    byte MinimumMembers,byte MaximumMembers,bool HasSingleCost,bool HasHardCost,string SourceHash)
{
    public byte MaximumParties { get; init; }=1;
    public LocalTownPoint? PreyDeck {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalTownRectangle? PreyTailStartArea {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalTownRectangle? PreyHeadStartArea {get;init;}
    public ImmutableArray<LocalRaidEntryCost> NormalEntryCosts {get;init;}=[];
    // Raw source alternatives. A selected-mode lobby freezes the chosen fee in
    // NormalEntryCosts, preserving the historical durable lobby schema.
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<LocalRaidEntryCost> SingleEntryCosts {get;init;}=[];
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalTownPoint? SingleWaitingPoint {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<LocalRaidEntryCost> HardEntryCosts { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public int HardMaximumParties { get; init; }
}
public interface ILocalRaidLobbyCatalog
{
    ImmutableArray<LocalRaidLobbyDefinition> Lobbies { get; }
    LocalRaidLobbyDefinition? Get(byte raidType);
}

public static class LocalRaidLobbyRules
{
    public static bool TryGetType(LocalChannelKind kind,out byte raidType)
    {
        switch(kind)
        {
            case LocalChannelKind.Anton: raidType=0; return true;
            case LocalChannelKind.Luke: raidType=1; return true;
            case LocalChannelKind.Fiendwar: raidType=2; return true;
            case LocalChannelKind.Prey: raidType=3; return true;
            case LocalChannelKind.Siroco:
            case LocalChannelKind.SirocoGuide: raidType=6; return true;
            case LocalChannelKind.Ozma:
            case LocalChannelKind.OzmaGuide: raidType=7; return true;
            default: raidType=0; return false;
        }
    }
    public static byte Type(LocalChannelKind kind)=>TryGetType(kind,out byte raidType)?raidType:(byte)0;
    public static byte ChannelType(LocalChannelKind kind)=>kind switch
    {
        LocalChannelKind.Anton=>23,LocalChannelKind.Luke=>32,LocalChannelKind.Fiendwar=>45,
        LocalChannelKind.Prey=>50,LocalChannelKind.Siroco=>67,LocalChannelKind.SirocoGuide=>68,
        LocalChannelKind.Ozma=>76,LocalChannelKind.OzmaGuide=>78,_=>0
    };

    public static bool IsGuideChannel(byte channelType)=>channelType is 68 or 78;
    // A zero marker keeps pre-guide-channel saves on their original lobby.
    public static byte ProjectionChannel(byte channelType)=>IsGuideChannel(channelType)?channelType:(byte)0;
    public static bool MatchesChannel(byte stored,byte current)=>stored==0?!IsGuideChannel(current):stored==current;

    // The two client routes use the same frozen PVF entry. Cache its route-specific
    // view so roster validation and movement reuse it for this catalog generation.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LocalRaidLobbyDefinition,LocalRaidLobbyDefinition> GuideLobbies=new();
    public static LocalRaidLobbyDefinition? ForChannel(ILocalRaidLobbyCatalog? catalog,LocalChannelKind kind)
        =>TryGetType(kind,out byte raidType)?ForChannel(catalog,raidType,ChannelType(kind)):null;
    public static LocalRaidLobbyDefinition? ForChannel(ILocalRaidLobbyCatalog? catalog,byte raidType,byte channelType)
    {
        if(channelType==0||catalog?.Get(raidType) is not {} rules||rules.RaidType!=raidType)return null;
        if((raidType,rules.ChannelType,channelType) is (6,67,68) or (7,76,78))
            return GuideLobbies.GetValue(rules,static source=>source with {ChannelType=source.RaidType==6?(byte)68:(byte)78});
        return rules.ChannelType==channelType?rules:null;
    }
    public static bool Eligible(LocalCharacter character,LocalRaidLobbyDefinition rules,bool relaxedClient110=false)=>character.Gameplay.Initialized
        &&(relaxedClient110
            ? !LocalTutorialRules.Pending(character)&&character.Level>=1
            : character.Level>=rules.MinimumLevel&&character.Level<=LocalProgressionRules.MaximumLevel
              &&character.Gameplay.Quests.Cleared.GetValueOrDefault(rules.RequiredQuest)!=0);
    public static bool SameArea(LocalTownPoint? position,LocalTownPoint point)=>position is not null
        &&LocalTownRules.SameArea(position,point);
    public static bool IsWaitingPoint(LocalTownPoint? position,LocalRaidLobbyDefinition rules,LocalRaidMode? mode=null)
        =>mode switch
        {
            LocalRaidMode.Guide=>SameArea(position,rules.SingleWaitingPoint??rules.WaitingPoint),
            LocalRaidMode.Normal or LocalRaidMode.Hard=>SameArea(position,rules.WaitingPoint),
            _=>SameArea(position,rules.WaitingPoint)||rules.SingleWaitingPoint is {} single&&SameArea(position,single)
        };
    public static bool IsFiendwarBoardArea(ushort area)=>area is >=2 and <=31 or >=33 and <=43;
    public static bool MatchesRaidType(byte raidType,int channelType)
        =>(raidType,channelType) is (0,23) or (1,32) or (2,45) or (3,50) or (6,67 or 68) or (7,76 or 78);
    public static bool Valid(LocalRaidLobbyDefinition rules)=>MatchesRaidType(rules.RaidType,rules.ChannelType)
        &&rules.RequiredQuest is >0 and <30000&&rules.MinimumLevel is >0 and <=100
        &&rules.RecruitingPoint.Town==(rules.RaidType switch {0=>19,1=>32,2=>57,3=>59,6=>83,_=>98})
        &&rules.RecruitingPoint.Area==(rules.RaidType==1?3:1)
        &&rules.WaitingPoint.Town==rules.RecruitingPoint.Town
        &&(rules.RaidType==1?rules.WaitingPoint.Area==4:rules.RaidType==2?rules.WaitingPoint.Area is 2 or 33:rules.WaitingPoint.Area==2)
        &&(rules.SingleWaitingPoint is null||rules.SingleWaitingPoint.Town==rules.RecruitingPoint.Town&&rules.SingleWaitingPoint.Direction<=7)
        &&rules.RecruitingPoint.Direction<=7&&rules.WaitingPoint.Direction<=7
        &&rules.RecruitNpc!=0&&rules.StartNpc!=0&&rules.MinimumMembers>0
        &&rules.MinimumMembers<=rules.MaximumMembers&&rules.MaximumMembers<=64&&rules.MaximumParties is >0 and <=10
        &&rules.SourceHash.Length==64&&rules.SourceHash.All(Uri.IsHexDigit);
}

/// <summary>One actual local roster inside the existing GameSession queue. A
/// retired roster retains its index high-water mark to avoid ID reuse.</summary>
public sealed record LocalRaidState(Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    Guid RaidId,ushort Index,byte RaidType,LocalRaidMode Mode,LocalRaidPhase Phase,
    ImmutableArray<byte> TitleBytes,byte RecruitRoles,ushort Leader,ImmutableArray<ushort> Members,string SourceHash) : IModuleState
{
    // Existing projections represent the original channel for each raid type.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte ChannelType {get;init;}
    public byte GroupNumber { get; init; }
    public byte PreySlotCode { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long SharedVersion { get; init; }
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Owner==account.OwnerGuid
        &&Epoch==account.Epoch&&CharacterId==account.Selected?.Id&&SelectionGeneration==channel?.SelectionGeneration
        &&channel is {Ready:true}&&LocalRaidLobbyRules.TryGetType(channel.Kind,out byte channelRaidType)&&channelRaidType==RaidType
        &&LocalRaidLobbyRules.MatchesChannel(ChannelType,LocalRaidLobbyRules.ChannelType(channel.Kind))
        &&RaidId!=Guid.Empty&&Phase!=LocalRaidPhase.None;
}

public sealed record LocalRaidCreateCommand(byte RaidType,ImmutableArray<byte> TitleBytes,
    byte SingleRaw,byte HardRaw,byte SingleSubtypeRaw,byte RecruitRoles) : SessionCommand;
public sealed record LocalRaidModifyCommand(byte RaidType,ImmutableArray<byte> TitleBytes,byte RecruitRoles) : SessionCommand;
public sealed record LocalRaidWaitingCommand(byte ActionRaw,byte RaidType) : SessionCommand;
public sealed record LocalRaidRefreshCommand : SessionCommand;
public sealed record LocalRaidLeaveCommand(ushort Member) : SessionCommand;
public sealed record LocalRaidStartCommand : SessionCommand;
public enum LocalRaidStatus { Created,CreateReplay,Modified,ModifyReplay,List,Left,LeaveReplay,Rejected,GroupChanged,GroupReplay,PartyCreated,PartyReplay,Costs,Applied,ApplyReplay,Approved,ApprovalReplay }
public sealed record LocalRaidOutcome(LocalRaidStatus Result,LocalAccountSnapshot Account,LocalRaidState? Raid,
    bool Apply=false,string? Reason=null,LocalChannelState? Channel=null) : IModuleOutcome
{
    string IModuleOutcome.Status=>Result.ToString();
    public LocalRaidSubpartyState? Party { get; init; }
    public bool ApplyParty { get; init; }
    public ImmutableArray<LocalRaidMemberCost> Costs {get;init;}=[];
    public ushort? RemovedPartyIndex { get; init; }
    public LocalRaidRecruitingOutcome? Recruiting { get; init; }
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            ImmutableArray<IModuleState> changes=!Apply?[]:Channel is {} channel?[Raid!,channel]:[Raid!];
            return ApplyParty&&Party is {} party?changes.Add(party):changes;
        }
    }
}

public sealed partial class LocalRaidExecutor(ILocalEntryStore store,ILocalRaidLobbyCatalog catalog,
    ICommandExecutor inner,ILocalAssetsStore? assetsStore,LocalRaidRecruiting? recruiting=null) : ICommandExecutor
{
    public LocalRaidExecutor(ILocalEntryStore store,ILocalRaidLobbyCatalog catalog,ICommandExecutor inner)
        :this(store,catalog,inner,null) { }
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalTeleportCommand or LocalCommunicatorCommand
            &&context.Snapshot.Get<LocalChannelState>() is {} scene&&LocalRaidLobbyRules.TryGetType(scene.Kind,out _))
        {
            var scopeAccount=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
            if(!LocalEntryRules.Owns(scopeAccount,context.SessionId))throw new LocalEntryLeaseException();
            if(scopeAccount.Selected is null)await store.ValidateLocalOwnerAsync(scopeAccount,token);
            else await store.ValidateLocalCharacterAsync(scopeAccount,token);
            token.ThrowIfCancellationRequested();
            const string reason="Leave the raid channel before using an ordinary town transport";
            return command is LocalTeleportCommand
                ?new("LocalTeleport",new LocalTeleportOutcome(LocalTeleportStatus.Rejected,scopeAccount,null,Reason:reason))
                :new("LocalCommunicator",new LocalCommunicatorOutcome(LocalCommunicatorStatus.Rejected,scopeAccount,null,Reason:reason));
        }
        if(command is LocalDungeonSelectCommand or LocalDungeonEnterCommand
            &&context.Snapshot.Get<LocalChannelState>() is {} special&&LocalRaidLobbyRules.TryGetType(special.Kind,out _))
        {
            var blocked=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,blocked,
                context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty,Reason:"Raid admission must use its own stage owner"));
        }
        bool sharedPartyLeave=command is LocalPartyLeaveCommand&&recruiting is not null
            &&context.Snapshot.Get<LocalChannelState>() is {} partyScene&&LocalRaidLobbyRules.TryGetType(partyScene.Kind,out _);
        if(!sharedPartyLeave&&command is not (LocalRaidCreateCommand or LocalRaidModifyCommand or LocalRaidWaitingCommand or LocalRaidRefreshCommand or LocalRaidLeaveCommand or LocalRaidStartCommand
            or LocalRaidManageCommand or LocalRaidPartyCreateCommand or LocalRaidPartyAutoConfirmCommand or LocalRaidCostCommand or LocalRaidApplyCommand or LocalRaidApproveCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=context.Snapshot.Get<LocalChannelState>();var raid=context.Snapshot.Get<LocalRaidState>();
        bool current=raid?.Current(account,channel)==true;
        CommandEffect Result(LocalRaidStatus status,LocalRaidState? next=null,bool apply=false,string? reason=null,LocalChannelState? nextChannel=null)
            =>new("LocalRaid",new LocalRaidOutcome(status,account,next??(current?raid:null),apply,reason,nextChannel));
        CommandEffect Reject(string reason)=>sharedPartyLeave?new("LocalPartyLeave",new LocalPartyLeaveOutcome(false,account,Reason:reason))
            :Result(LocalRaidStatus.Rejected,reason:reason);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        if(account.Selected is null)await store.ValidateLocalOwnerAsync(account,token);
        else await store.ValidateLocalCharacterAsync(account,token);
        token.ThrowIfCancellationRequested();
        byte type=0;
        var rules=channel is not null&&LocalRaidLobbyRules.TryGetType(channel.Kind,out type)?LocalRaidLobbyRules.ForChannel(catalog,channel.Kind):null;
        if(account.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady
            ||channel is not {Ready:true,Position:{}}||rules is null||!LocalRaidLobbyRules.Valid(rules)
            ||!LocalRaidLobbyRules.Eligible(character,rules,channel.RelaxedClient110Admission)||character.Gameplay.Progression.Hp==0
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account)
            ||!LocalRaidLobbyRules.SameArea(channel.Position,rules.RecruitingPoint)
                &&!LocalRaidLobbyRules.IsWaitingPoint(channel.Position,rules,current?raid!.Mode:null))
            return Reject("Raid command requires the qualified current character in its ready lobby");
        if(current&&raid!.SourceHash!=rules.SourceHash)return Reject("Raid resource identity changed");
        if(recruiting is not null)
        {
            if(command is LocalRaidWaitingCommand)
                return Reject("Raid waiting registration is not yet available");
            if(command is LocalRaidCreateCommand or LocalRaidModifyCommand or LocalRaidRefreshCommand or LocalRaidLeaveCommand or LocalRaidApplyCommand or LocalRaidApproveCommand
                or LocalRaidManageCommand or LocalRaidPartyCreateCommand or LocalRaidPartyAutoConfirmCommand or LocalPartyLeaveCommand)
                return await Recruit(command,context,account,channel,raid,rules,token);
            // Shared fees/admission have not been migrated. Do not
            // mutate a per-player projection as a second roster authority.
            return Reject("Shared raid party preparation, costs and admission require their common owner");
        }
        switch(command)
        {
            case LocalRaidWaitingCommand:
                return Reject("Raid waiting registration is not yet available");
            case LocalRaidApplyCommand or LocalRaidApproveCommand:
                return Reject("Shared raid recruiting is not configured");
            case LocalRaidPartyAutoConfirmCommand:
                return Reject("Shared raid parties are not configured");
            case LocalRaidCostCommand cost:
                return await Costs(cost,context,account,channel,current?raid:null,rules,token);
            case LocalRaidRefreshCommand:
                return Result(LocalRaidStatus.List);
            case LocalRaidModifyCommand modify:
                if(!current||raid!.Phase!=LocalRaidPhase.Recruiting||raid.Leader!=character.Id||!LocalRaidModeRules.Supported(type,raid.Mode))
                    return Reject("Raid modification requires the current recruiting leader");
                if(modify.RaidType!=type||modify.TitleBytes.IsDefaultOrEmpty||modify.TitleBytes.Length>255||modify.TitleBytes.Contains((byte)0)
                    ||!LocalRaidModeRules.ValidRecruitRoles(raid.Mode,modify.RecruitRoles))return Reject("Invalid raid title or recruiting roles");
                if(raid.RecruitRoles==modify.RecruitRoles&&raid.TitleBytes.AsSpan().SequenceEqual(modify.TitleBytes.AsSpan()))
                    return Result(LocalRaidStatus.ModifyReplay);
                return Result(LocalRaidStatus.Modified,raid with {TitleBytes=modify.TitleBytes,RecruitRoles=modify.RecruitRoles},true);
            case LocalRaidCreateCommand create:
                if(create.RaidType!=type||!LocalRaidModeRules.TryCreate(create,rules,out var createMode))
                    return Reject(create.SingleRaw==0&&create.HardRaw==0&&create.SingleSubtypeRaw==0
                        ?"Invalid raid title or recruiting roles":"Only the prepared normal, hard or guide raid lobby is available");
                if(create.TitleBytes.IsDefaultOrEmpty||create.TitleBytes.Length>255||create.TitleBytes.Contains((byte)0))
                    return Reject("Invalid raid title or recruiting roles");
                if(!LocalRaidLobbyRules.SameArea(channel.Position,rules.RecruitingPoint))
                    return Reject("Raid creation requires its recruiting area");
                if(current)
                    return raid!.Phase==LocalRaidPhase.Recruiting&&raid.Mode==createMode
                        &&raid.RecruitRoles==create.RecruitRoles&&raid.TitleBytes.AsSpan().SequenceEqual(create.TitleBytes.AsSpan())
                        ?Result(LocalRaidStatus.CreateReplay):Reject("A different raid is already active");
                ushort previous=raid?.Owner==context.SessionId?raid.Index:(ushort)0;
                if(previous==ushort.MaxValue)return Reject("Reconnect before creating another raid");
                var made=new LocalRaidOutcome(LocalRaidStatus.Created,account,new(context.SessionId,account.Epoch,character.Id,channel.SelectionGeneration,
                    Guid.NewGuid(),checked((ushort)(previous+1)),type,createMode,LocalRaidPhase.Recruiting,
                    create.TitleBytes,create.RecruitRoles,character.Id,[character.Id],rules.SourceHash){ChannelType=LocalRaidLobbyRules.ProjectionChannel(rules.ChannelType)},true);
                return new("LocalRaid",RetireSubparty(made,context.Snapshot.Get<LocalRaidSubpartyState>(),account));
            case LocalRaidLeaveCommand leave:
                if(leave.Member!=character.Id)return Reject("Only a real current member may leave");
                if(!current)return Result(LocalRaidStatus.LeaveReplay);
                if(raid!.Phase!=LocalRaidPhase.Recruiting||raid.Leader!=character.Id
                    ||raid.Members.Length!=1||raid.Members[0]!=character.Id)
                    return Reject("Raid departure requires the unchanged recruiting roster");
                var departed=new LocalRaidOutcome(LocalRaidStatus.Left,account,raid with {Phase=LocalRaidPhase.None,Members=[],GroupNumber=0,PreySlotCode=0},true,
                    Channel:channel with {Position=rules.RecruitingPoint,LastTransition=null});
                return new("LocalRaid",RetireSubparty(departed,context.Snapshot.Get<LocalRaidSubpartyState>(),account));
            case LocalRaidManageCommand manage:
                return Manage(manage,context,account,channel,raid,rules);
            case LocalRaidPartyCreateCommand createParty:
                return CreateParty(createParty,context,account,channel,raid,rules);
            case LocalRaidStartCommand:
                // The lobby cannot mint entry, stage or reward facts. R04 owns
                // the later joint admission; do not arm an unsupported run.
                return Reject("Raid stage admission is not yet available");
            default:throw new InvalidOperationException("Unregistered raid command");
        }
    }
}
