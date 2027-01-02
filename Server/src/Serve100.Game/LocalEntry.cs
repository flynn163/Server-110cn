using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Serve100.Game;

public enum LocalEntryPhase { Authenticated, CharacterList, Selected, TownLoading, TownReady, Exited }
public enum LocalEntryStatus
{
    LoggedIn, List, AccountInfo, Heartbeat, NameAvailable, NameTaken, Created, Selected, TownLoading, TownReady, AlreadyTownReady, TownSyncIgnored,
    PositionSaved, Returned, Exited, EmptyRosterProbeRejected, Invalid, InvalidPhase, JobUnavailable, CapacityReached, LeaseLost, PersistenceFailure,
    PendingQuestRejected, MotionSaved, TownAreaChanged, RoomReturned, TownAreaReplay, RoomReturnReplay, TownRouteUnavailable, DungeonMotionObserved,
    DuelChannelInfo, DuelChannelInfoUnavailable, DuelLoading, DuelReady, OptionsSaved, DuelMovementObserved, DuelArcadeEntrance, DuelAreaChanged,
    OculusSelectionUnavailable, OculusLoading, OculusReady, OculusMovementObserved, OculusAreaChanged, TownEntered, TownArrivalObserved, OculusEntered,
    SpecialLobbyUnavailable, SpecialLobbyLoading, SpecialLobbyReady, SpecialLobbyMovement, SpecialLobbyAreaChanged, SpecialLobbyArrival,
    TutorialPositionObserved,
    RaidSelectionUnavailable, RaidLoading, RaidReady, RaidMovementObserved, RaidAreaChanged, RaidEntered, CharacterInfo, RaidBoardingObserved, Deleted, DeleteBlocked, ServerCharacterList
}
public enum LocalChannelKind { Town, FreeDuel, RankedDuel, Oculus, SpecialLobby, Anton, Luke, Fiendwar, Prey, Siroco, Ozma, SirocoGuide, OzmaGuide }
public sealed record LocalChannelState(LocalChannelKind Kind,bool Ready=false,LocalTownPoint? Position=null,
    LocalSceneTransition? LastTransition=null) : IModuleState
{
    // Session-only selection identity. A successful character re-selection must
    // not inherit a party created for the previous selection of the same UID.
    public long SelectionGeneration { get; init; }
    public ushort SpecialChannelId { get; init; }
    public bool PendingPlacement {get;init;}
    public bool RelaxedClient110Admission { get; init; }
}
public static class LocalDuelEntryRules
{
    public const byte MinimumLevel=50;
    // Native lobby Arcade button sends C36 to this point in the ranked lobby.
    public static LocalTownPoint ArcadeEntrance { get; }=new(10,4,550,300,5);
    // Matching Fair_PVP.twn gate. Area4 is the native Sizki Arcade window;
    // area0 is this server's initial main-lobby location for both channels.
    // This is a session projection, never the character's saved town position.
    public static LocalTownPoint Spawn(LocalChannelKind kind)=>kind switch
    {
        LocalChannelKind.FreeDuel=>new(10,0,474,234,5),
        LocalChannelKind.RankedDuel=>new(10,0,474,234,5),
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
public sealed record LocalCharacterStats(ImmutableDictionary<string,long> Values)
{
    public bool HasSameValues(LocalCharacterStats other)=>ReferenceEquals(Values,other.Values)
        ||Values.Count==other.Values.Count&&Values.All(pair=>other.Values.TryGetValue(pair.Key,out long value)&&value==pair.Value);
    public long Get(string name)=>Values.TryGetValue(name,out long value)?value:throw new InvalidOperationException("Missing local character stat: "+name);
}
public sealed record LocalCharacterTemplate(byte Job, LocalCharacterStats Stats, string SourceHash)
{
    public LocalGameplayProfile Gameplay { get; init; } = LocalGameplayProfile.Empty;
}
public interface ILocalCharacterTemplates
{
    LocalCharacterTemplate? Get(byte job);
    LocalCharacterTemplate? Get(byte job,byte growType)=>growType==0?Get(job):null;
}
public sealed record LocalCharacter(ushort Id, byte StorageSlot, string Name, byte Job, byte Level, uint Created,
    long Revision, LocalCharacterStats Stats, ushort Town, ushort Area, ushort X, ushort Y, byte Direction, byte State,
    string StoredResourceHash, ushort WireTail=100, LocalTownPoint? RoomReturnPoint=null, LocalEquippedWeapon? Weapon=null)
{
    public LocalGameplayProfile Gameplay { get; init; } = LocalGameplayProfile.Empty;
    public ImmutableArray<LocalItemAsset> Worn { get; init; } = [];
}
public sealed partial record LocalAccountSnapshot(string Account, Guid OwnerGuid, long Epoch, LocalEntryPhase Phase,
    ImmutableArray<LocalCharacter> Characters, LocalCharacter? Selected, long Cera=0, bool EmptyRosterProbe=false,
    LocalSceneTransition? LastSceneTransition=null, long AssetRevision=0) : IModuleState
{
    public const string LocalAccount="local";
    public long AccountCargoGold { get; init; }
    public LocalAccountPremium Premium { get; init; } = LocalAccountPremium.Empty;
    public LocalFateExchangeState Exchange { get; init; } = LocalFateExchangeState.Empty;
    public ImmutableArray<byte> GameOptions { get; init; } = [];
    public ImmutableArray<byte> Client110GameOptions { get; init; } = [];
    public ImmutableArray<byte> Hotkeys { get; init; } = [];
    public Client110KeyProfiles KeyProfiles110 { get; init; } = Client110KeyProfiles.Empty;
    public LocalQuickChatState QuickChat {get;init;}=LocalQuickChatState.Empty;
    public static LocalAccountSnapshot Empty(Guid owner,string account=LocalAccount)
    {
        if(!LocalAccountIdentity.IsValid(account))throw new ArgumentException("Invalid account identity.",nameof(account));
        return new(account,owner,0,LocalEntryPhase.Exited,[],null);
    }
}
public static class LocalAccountIdentity
{
    public static bool IsValid(string? account)
        => account==LocalAccountSnapshot.LocalAccount || account is {Length: >6 and <=16}
            && account.StartsWith("cloud:",StringComparison.Ordinal) && account[6] is >= '1' and <= '9'
            && uint.TryParse(account.AsSpan(6),NumberStyles.None,CultureInfo.InvariantCulture,out uint id) && id>0;
}
public sealed record LocalEntryOutcome(LocalEntryStatus Status, LocalAccountSnapshot State, bool ApplyState=false,
    string? FailurePhase=null) : IModuleOutcome
{
    public string? RejectionNotice { get; init; }
    public LocalChannelState? Channel { get; init; }
    public LocalInitialTownArrival? Arrival { get; init; }
    public LocalAssetsSnapshot? RefreshedFatigueAssets { get; init; }
    public LocalRaidPreyReturnRecovery? RaidReturnRecovery {get;init;}
    public LocalRaidSharedTownRecovery? SharedRaidReturnRecovery {get;init;}
    public LocalTownLivePosition? LivePosition {get;init;}
    string IModuleOutcome.Status=>Status.ToString();
    private ImmutableArray<IModuleState> AccountChanges=>!ApplyState ? []
        : Status is LocalEntryStatus.LoggedIn or LocalEntryStatus.List or LocalEntryStatus.Created or LocalEntryStatus.Selected
            or LocalEntryStatus.Returned or LocalEntryStatus.Exited or LocalEntryStatus.TownAreaChanged or LocalEntryStatus.RoomReturned
            ? Status is LocalEntryStatus.TownAreaChanged or LocalEntryStatus.RoomReturned
                ?[State,LocalDungeonState.Empty,LocalFateState.Empty,LocalArcadeState.Empty,LocalDuelTrainingSkills.Empty,LocalDuelAutoAllocation.Empty,LocalQuestTicketReplay.Empty,LocalLevel100CapsuleReplay.Empty,LocalTownLivePosition.Empty]:[State,LocalDungeonState.Empty,LocalFateState.Empty,LocalArcadeState.Empty,LocalDuelTrainingSkills.Empty,LocalDuelAutoAllocation.Empty,LocalTownRecovery.Empty,LocalQuestAcceptReplay.Empty,LocalQuestTicketReplay.Empty,LocalLevel100CapsuleReplay.Empty,LocalTownLivePosition.Empty] : [State];
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            var changes=Channel is {} channel?AccountChanges.Add(channel):AccountChanges;
            if(RefreshedFatigueAssets is {} assets)changes=changes.Add(assets);
            if(RaidReturnRecovery is {} recovery)changes=changes.Add(recovery);
            if(SharedRaidReturnRecovery is {} sharedRecovery)changes=changes.Add(sharedRecovery);
            if(LivePosition is {} livePos && !changes.Any(static state => state is LocalTownLivePosition))changes=changes.Add(livePos);
            if(ApplyState&&Status is LocalEntryStatus.LoggedIn or LocalEntryStatus.List or LocalEntryStatus.Selected
                or LocalEntryStatus.Returned or LocalEntryStatus.Exited)
                changes=changes.Add(LocalDungeonLuckClock.Empty).Add(LocalInitialTownArrival.Empty)
                    .Add(Client110SkinStorageSnapshot.Cleared);
            return Arrival is {} arrival?changes.Add(arrival):changes;
        }
    }
}
public sealed record LocalTownLivePosition(Guid Owner,long Epoch,ushort Character,ushort Town,ushort Area,ushort X,ushort Y) : IModuleState
{
    public static LocalTownLivePosition Empty {get;}=new(Guid.Empty,0,0,0,0,0,0);
    public bool Matches(LocalAccountSnapshot account,LocalCharacter selected)=>account.Phase==LocalEntryPhase.TownReady
        &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==selected.Id&&Town==selected.Town&&Area==selected.Area;
}
// Only the completed native C4 -> single C120 path can arm this one-shot
// observation. The client may queue its zero placement before reading N22/N24.
public sealed record LocalInitialTownArrival(Guid Owner,long Epoch,ushort Character,LocalTownPoint? Position,LocalChannelKind Kind=LocalChannelKind.Town) : IModuleState
{
    public static LocalInitialTownArrival Empty {get;}=new(Guid.Empty,0,0,null);
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel=null)=>account.Phase==LocalEntryPhase.TownReady&&Owner==account.OwnerGuid
        &&Epoch==account.Epoch&&Character==account.Selected?.Id&&account.Selected is {} selected
        &&(Kind==LocalChannelKind.Town?(channel is null or {Kind:LocalChannelKind.Town})&&Position==LocalTownRules.Point(selected)
            :Kind==LocalChannelKind.Oculus&&channel is {Kind:LocalChannelKind.Oculus,Ready:true}&&Position==channel.Position);
}
public sealed record LocalLoginCommand(LocalChannelKind Channel=LocalChannelKind.Town,
    string Account=LocalAccountSnapshot.LocalAccount,ushort SpecialChannelId=0,bool RelaxedClient110Admission=false) : SessionCommand;
public sealed record LocalListCommand : SessionCommand;
public sealed record LocalEmptyRosterProbeCommand : SessionCommand;
public sealed record LocalAccountInfoCommand : SessionCommand;
public sealed record LocalHeartbeatCommand : SessionCommand
{
    public ushort? FatigueCharacter { get; init; }
}
public sealed record LocalSaveHotkeysCommand(ImmutableArray<byte> Keys) : SessionCommand
{
    public bool PerCharacter { get; init; }
    public byte? Layout110 { get; init; }
}
public sealed record Client110KeyBinding(byte Layout, ImmutableArray<byte> Keys);
public sealed record LocalSaveCooldownLayoutCommand(bool AccountWide, ImmutableArray<byte> Layout) : SessionCommand;
public sealed record Client110KeyProfiles(byte Layout, ImmutableDictionary<ushort,Client110KeyBinding> Characters)
{
    public static Client110KeyProfiles Empty {get;}=new(0,ImmutableDictionary<ushort,Client110KeyBinding>.Empty);
    // C2077 is independent of C198. Keep both in the existing account/character preference JSON.
    public ImmutableArray<byte> AccountCooldown { get; init; } = [];
    public ImmutableDictionary<ushort,ImmutableArray<byte>> CharacterCooldowns { get; init; }
        = ImmutableDictionary<ushort,ImmutableArray<byte>>.Empty;
    public bool Same(Client110KeyProfiles other)=>ReferenceEquals(this,other) || (Layout==other.Layout
        && AccountCooldown.AsSpan().SequenceEqual(other.AccountCooldown.AsSpan())
        && CharacterCooldowns.Count==other.CharacterCooldowns.Count
        && CharacterCooldowns.All(pair=>other.CharacterCooldowns.TryGetValue(pair.Key,out var layout)
            && layout.AsSpan().SequenceEqual(pair.Value.AsSpan()))
        && Characters.Count==other.Characters.Count && Characters.All(pair=>other.Characters.TryGetValue(pair.Key,out var binding)
            && binding.Layout==pair.Value.Layout && binding.Keys.AsSpan().SequenceEqual(pair.Value.Keys.AsSpan())));
    public void Validate()
    {
        if(Characters is null || Characters.Count>256 || Characters.Any(p=>p.Key==0 || p.Value is null
            || p.Value.Keys.IsDefaultOrEmpty || p.Value.Keys.Length>=1400))
            throw new InvalidDataException("Invalid 110 character hotkey profile");
        if(AccountCooldown.IsDefault || AccountCooldown.Length is not (0 or 14) || CharacterCooldowns is null
            || CharacterCooldowns.Count>256 || CharacterCooldowns.Any(p=>p.Key==0 || p.Value.IsDefault || p.Value.Length!=14))
            throw new InvalidDataException("Invalid 110 cooldown layout profile");
    }
    public static LocalAccountSnapshot Apply(LocalAccountSnapshot current, LocalSaveHotkeysCommand command)
    {
        if(command.Layout110 is not byte layout)return current with {Hotkeys=command.Keys};
        if(!command.PerCharacter)return current with {Hotkeys=command.Keys,
            KeyProfiles110=current.KeyProfiles110 with {Layout=layout,Characters=Empty.Characters}};
        ushort id=current.Selected?.Id??throw new InvalidDataException("Character hotkeys require a selected character");
        var profiles=current.KeyProfiles110;
        var overrides=profiles.Characters.SetItem(id,new(layout,command.Keys));
        return current with {KeyProfiles110=profiles with {Characters=overrides}};
    }
}
public sealed record LocalSaveGameOptionsCommand(ImmutableArray<byte> Options,int ExpectedLength=372) : SessionCommand;
public sealed record LocalSaveClient110GameOptionsCommand(ImmutableArray<byte> Options,int ExpectedLength=506) : SessionCommand;
public sealed record LocalDuelChannelInfoCommand : SessionCommand;
public sealed record LocalNameCheckCommand(string Name) : SessionCommand;
public sealed record LocalCreateCommand(byte Job,string Name,byte GrowType=0,bool CompleteOpening=false) : SessionCommand;
public sealed record LocalServerCharacterListCommand(bool LocalServer) : SessionCommand;
public sealed record LocalDeleteCharacterCommand(ushort DisplayIndex, string Confirmation) : SessionCommand;
public sealed record LocalSelectCommand(ushort DisplayIndex) : SessionCommand;
public sealed record LocalTownSyncCommand(bool BootstrapOnly=false) : SessionCommand;
public sealed record LocalPositionCommand(ushort X,ushort Y,byte GridDirection,ushort WireTail=100) : SessionCommand
{
    public bool SkipTransientPersistence { get; init; }
}
public sealed record LocalReturnCommand : SessionCommand;
public sealed record LocalExitCommand(byte Option) : SessionCommand;
// A confirmed failure boundary for a client request; no quest state or acceptance is implemented.
public sealed record LocalRejectQuestCommand(ushort QuestId) : SessionCommand;

public interface IPreparedLocalEntryWrite : IDisposable
{
    LocalAccountSnapshot Proposed { get; }
    void Commit();
}
public interface ILocalEntryStore
{
    Task InitializeLocalEntryAsync(CancellationToken token);
    Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token);
    // A revision fence that avoids materializing the complete roster when the
    // published session snapshot still matches the durable owner/version.
    Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>Task.FromResult(false);
    async Task ValidateLocalOwnerAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var current=await ReadLocalEntryAsync(expected.OwnerGuid,expected.Epoch,token);
        if(current.Account!=expected.Account || current.OwnerGuid!=expected.OwnerGuid || current.Epoch!=expected.Epoch)
            throw new LocalEntryLeaseException();
    }
    // Position planning and dungeon presentation need the current selected character fence,
    // not a second materialization of the roster and asset aggregates.
    async Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var current=await ReadLocalEntryAsync(expected.OwnerGuid,expected.Epoch,token);
        if(current.Account!=expected.Account||current.OwnerGuid!=expected.OwnerGuid||current.Epoch!=expected.Epoch
            ||current.Phase!=expected.Phase||expected.Selected is null||current.Selected?.Id!=expected.Selected.Id
            ||current.Selected.Revision!=expected.Selected.Revision)
            throw new LocalEntryLeaseException();
    }
    async Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
    {
        // Older stores keep their complete read/fence path. A specialized store
        // can answer the same name-only question without loading any assets.
        var current=await ReadLocalEntryAsync(expected.OwnerGuid,expected.Epoch,token);
        if(!LocalEntryRules.Owns(current,expected.OwnerGuid)||current.Account!=expected.Account||current.Epoch!=expected.Epoch
            ||current.Phase!=expected.Phase||current.Selected?.Id!=expected.Selected?.Id)
            throw new LocalEntryLeaseException();
        token.ThrowIfCancellationRequested();
        return !current.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name));
    }
    ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,string account,CancellationToken token)
        => account==LocalAccountSnapshot.LocalAccount ? PrepareLoginAsync(owner,token)
            : throw new NotSupportedException("This entry store cannot admit cloud accounts.");
    ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,
        LocalCharacterTemplate template,uint created,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareDeleteCharacterAsync(LocalAccountSnapshot expected,
        LocalCharacter target, CancellationToken token) => throw new LocalCharacterDeleteBlockedException();
    ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        bool releaseOwner,CancellationToken token);
    ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        ImmutableArray<LocalQuestDefinition> definitions,CancellationToken token) =>
        throw new NotSupportedException("This store cannot atomically save town position and range arrival");
    Task ReleaseOwnerAsync(Guid owner,CancellationToken token);
}
public sealed class LocalEntryLeaseException : Exception;
public sealed class LocalEntryNameTakenException : Exception;
public sealed class LocalEntryCapacityException : Exception;
public sealed class LocalCharacterDeleteBlockedException : Exception;
public sealed class LocalEntryPersistenceException(string phase,Exception inner) : Exception("Local entry storage failed during "+phase,inner)
{ public string Phase { get; }=phase; }

public static class LocalEntryRules
{
    public const int MaximumCharacters=LocalCharacterSlots.MaximumCapacity;
    public const long InitialRevivalCoins=10;
    public static bool ValidName(string? name)
    {
        if(string.IsNullOrEmpty(name))return false;
        int count=0;
        foreach(var rune in name.EnumerateRunes())
        {if(Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) || rune.Value==0xFFFD || ++count>30)return false;}
        return count is >=2 and <=30;
    }
    // The local policy folds ASCII only, matching SQLite's NOCASE behavior;
    // non-ASCII spelling is preserved rather than inventing a locale-specific rule.
    public static string NameKey(string name)=>string.Create(name.Length,name,static (target,source)=>
    {for(int i=0;i<source.Length;i++)target[i]=source[i] is >= 'A' and <= 'Z'?(char)(source[i]+('a'-'A')):source[i];});
    public static bool Owns(LocalAccountSnapshot state,Guid owner)=>owner!=Guid.Empty && LocalAccountIdentity.IsValid(state.Account)
        && state.OwnerGuid==owner && state.Epoch>0 && state.Phase!=LocalEntryPhase.Exited;
    public static bool CanManageRoster(LocalAccountSnapshot state)=>state.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList;
    public static bool CanSelect(LocalAccountSnapshot state,ushort index)=>state.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList
        && index<state.Characters.Length;
    public static bool CanRejectEmptyRosterProbe(LocalAccountSnapshot state)=>state.Phase==LocalEntryPhase.CharacterList
        && state.Characters.IsEmpty && state.EmptyRosterProbe;
    public static bool CanTownSync(LocalAccountSnapshot state)=>state.Selected!=null
        && state.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;
    public static bool CanPosition(LocalAccountSnapshot state,LocalPositionCommand command)=>state.Selected!=null
        && state.Phase==LocalEntryPhase.TownReady && ValidPosition(command);
    public static bool ValidPosition(LocalPositionCommand command)=>command.GridDirection is >=1 and <=9;
    public static bool CanRejectPendingQuest(LocalAccountSnapshot state)=>CanTownSync(state);
}

/// <summary>Account ownership and the character/town entry loop use the existing session command owner.</summary>
public sealed class LocalEntryExecutor(ILocalEntryStore store,ILocalCharacterTemplates templates,ILocalTownRoutes? towns=null,
    ILocalQuestCatalog? quests=null,ILocalOculusCatalog? oculus=null,ILocalRaidLobbyCatalog? raids=null,
    ILocalProgressionCatalog? progression=null,LocalContentPhase contentPhase=LocalContentPhase.Cap110Full) : ICommandExecutor
{
    private readonly FoundationExecutor _foundation=new();
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalPartyAuthorityCommand authority)return await LocalPartyAuthority.ExecuteAsync(store,authority,context,token);
        if(command is LocalPartyPeerRegisterCommand peer)return await LocalPartyPeerRegistration.ExecuteAsync(store,peer,context,token);
        if(command is LocalAdventureRequest adventure)return await LocalAdventureRules.ExecuteAsync(store,adventure,context,token);
        if(command is LocalAdventureLoginCommand adventureLogin)return await LocalAdventureLoginRules.ExecuteAsync(store,adventureLogin,context,token);
        if(command is LocalAdventureWeeklyDungeonConfigCommand weeklyDungeonConfig)return await LocalAdventureWeeklyDungeonConfigRules.ExecuteAsync(store,weeklyDungeonConfig,context,token);
        if(command is LocalCommunityStatusCommand community)return await LocalCommunityStatus.ExecuteAsync(store,community,context,token);
        if(command is LocalAradDailyCommand aradDaily)return await LocalAradDailyRules.ExecuteAsync(store,aradDaily,context,token);
        if(command is LocalAradEconomyCommand aradEconomy)return await LocalAradEconomyCommands.ExecuteAsync(store,aradEconomy,context,token);
        if(command is LocalRosterLayoutCommand layout)return await LocalRosterLayoutExecutor.ExecuteAsync(store,layout,context,token);
        if(command is LocalOrdinaryPartyCreateCommand createParty)return await LocalOrdinaryParty.CreateAsync(store,createParty,context,token);
        if(command is LocalPartyLeaveCommand leave)return await LocalPartyLeave.ExecuteAsync(store,oculus,leave,context,token);
        if(command is ObserveFrameCommand)return await _foundation.ExecuteAsync(command,context,token);
        var existing=context.Snapshot.Get<LocalAccountSnapshot>();
        var before=existing ?? LocalAccountSnapshot.Empty(context.SessionId,
            command is LocalLoginCommand requested && LocalAccountIdentity.IsValid(requested.Account)
                ?requested.Account:LocalAccountSnapshot.LocalAccount);
        CommandEffect Result(LocalEntryStatus status,string? phase=null)=>new("LocalEntry",new LocalEntryOutcome(status,before,FailurePhase:phase));
        if(command is LocalLoginCommand login)
        {
            if(existing!=null)return Result(LocalEntryStatus.InvalidPhase);
            if(!Enum.IsDefined(login.Channel)||!LocalAccountIdentity.IsValid(login.Account)
                ||(login.Channel==LocalChannelKind.SpecialLobby?LocalSpecialChannelRules.Find(login.SpecialChannelId) is null:login.SpecialChannelId!=0))return Result(LocalEntryStatus.Invalid);
            try{return Prepared(await store.PrepareLoginAsync(context.SessionId,login.Account,token),before,LocalEntryStatus.LoggedIn,channel:new(login.Channel){SpecialChannelId=login.SpecialChannelId,RelaxedClient110Admission=login.RelaxedClient110Admission});}
            catch(LocalEntryPersistenceException ex){return Result(LocalEntryStatus.PersistenceFailure,ex.Phase);}
        }
        if(existing==null)return Result(LocalEntryStatus.InvalidPhase);
        if(!LocalEntryRules.Owns(before,context.SessionId))return Result(LocalEntryStatus.LeaseLost);
        try
        {
            if (command is LocalServerCharacterListCommand serverList)
            {
                if (!serverList.LocalServer)
                {
                    await store.ValidateLocalOwnerAsync(before, token);
                    return Result(LocalEntryStatus.ServerCharacterList);
                }

                var account = await store.ReadLocalEntryAsync(context.SessionId, before.Epoch, token);
                if (account.Account != before.Account || account.OwnerGuid != before.OwnerGuid ||
                    account.Epoch != before.Epoch || account.Phase != before.Phase ||
                    account.Selected?.Id != before.Selected?.Id)
                    return Result(LocalEntryStatus.LeaseLost);
                token.ThrowIfCancellationRequested();
                return new("LocalEntry", new LocalEntryOutcome(LocalEntryStatus.ServerCharacterList, account));
            }
            if(command is LocalCharacterInfoCommand)
            {
                if(before.Selected is null)await store.ValidateLocalOwnerAsync(before,token);
                else await store.ValidateLocalCharacterAsync(before,token);
                token.ThrowIfCancellationRequested();
                return Result(LocalCharacterInfoRules.Ready(context.Snapshot)?LocalEntryStatus.CharacterInfo:LocalEntryStatus.InvalidPhase);
            }
            if(command is LocalHeartbeatCommand)
            {
                await store.ValidateLocalOwnerAsync(before,token);
                token.ThrowIfCancellationRequested();
                return Result(LocalEntryStatus.Heartbeat);
            }
            if(command is LocalNameCheckCommand check)
            {
                // A successful name lookup fences its own durable lease. Invalid
                // requests still prove ownership before keeping their old status.
                if(!LocalEntryRules.CanManageRoster(before)||!LocalEntryRules.ValidName(check.Name))
                {
                    await store.ValidateLocalOwnerAsync(before,token);
                    token.ThrowIfCancellationRequested();
                    return Result(!LocalEntryRules.CanManageRoster(before)?LocalEntryStatus.InvalidPhase:LocalEntryStatus.Invalid);
                }
                bool available=await store.IsLocalNameAvailableAsync(before,check.Name,token);
                token.ThrowIfCancellationRequested();
                return Result(available?LocalEntryStatus.NameAvailable:LocalEntryStatus.NameTaken);
            }
            // Even reads must prove this connection still owns the durable account lease.
            LocalAccountSnapshot current;
            // Roster/list/create/select decisions inspect every character, so they
            // keep the complete materialization; selected-character actions can use
            // the account and revision fence instead.
            bool rosterCommand=command is LocalListCommand or LocalCreateCommand or LocalDeleteCharacterCommand or LocalSelectCommand
                or LocalEmptyRosterProbeCommand;
            if(command is LocalPositionCommand or LocalMotionCommand && before.Selected is not null)
            {
                // Planning already uses the published immutable character. The
                // position save still reads/revalidates the complete local
                // roster/shared facts before SQL and synchronous COMMIT.
                await store.ValidateLocalCharacterAsync(before,token);
                current=before;
            }
            // The durable owner/version fence is enough to reuse the published
            // session snapshot; a stale revision falls back to the full read.
            else if(!rosterCommand&&await store.IsLocalEntryCurrentAsync(before,token)) current=before;
            else current=await store.ReadLocalEntryAsync(context.SessionId,before.Epoch,token);
            if(current.Account!=before.Account || current.OwnerGuid!=before.OwnerGuid || current.Epoch!=before.Epoch)
                return Result(LocalEntryStatus.LeaseLost);
            token.ThrowIfCancellationRequested();
            var channel=context.Snapshot.Get<LocalChannelState>() ?? new(LocalChannelKind.Town);
            bool duel=channel.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;
            bool oculusChannel=channel.Kind==LocalChannelKind.Oculus;
            bool isRaidChannel=LocalRaidLobbyRules.TryGetType(channel.Kind,out _);var raidRules=LocalRaidLobbyRules.ForChannel(raids,channel.Kind);
            if(isRaidChannel&&(current.Selected?.Id!=before.Selected?.Id||current.Selected?.Revision!=before.Selected?.Revision))
                throw new LocalEntryLeaseException();
            bool specialLobby=channel.Kind==LocalChannelKind.SpecialLobby;
            if(specialLobby&&context.Snapshot.Get<LocalDungeonState>() is {} specialRun&&specialRun.Current(before)
                &&command is LocalTownChangeCommand)
                return Result(LocalEntryStatus.InvalidPhase);
            bool arcade=context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcadeRun && arcadeRun.BelongsTo(before);
            switch(command)
            {
                case LocalEmptyRosterProbeCommand:
                    if(!LocalEntryRules.CanRejectEmptyRosterProbe(before))return Result(LocalEntryStatus.InvalidPhase);
                    return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.EmptyRosterProbeRejected,before with {EmptyRosterProbe=false},ApplyState:true));
                case LocalAccountInfoCommand:
                    if(before.Cera!=current.Cera || before.AssetRevision!=current.AssetRevision || before.Premium!=current.Premium
                        || !LocalFateExchangeRules.Same(before.Exchange,current.Exchange))return Result(LocalEntryStatus.LeaseLost);
                    return Result(LocalEntryStatus.AccountInfo);
                case LocalSaveCooldownLayoutCommand cooldown:
                    if(current.Selected is not { } hero || before.Selected?.Id!=hero.Id || current.Phase==LocalEntryPhase.Exited)
                        return Result(LocalEntryStatus.InvalidPhase);
                    if(cooldown.Layout.IsDefault || cooldown.Layout.Length!=14)return Result(LocalEntryStatus.Invalid);
                    var profiles=current.KeyProfiles110;
                    var updated=cooldown.AccountWide
                        ? profiles with {AccountCooldown=cooldown.Layout,CharacterCooldowns=profiles.CharacterCooldowns.Remove(hero.Id)}
                        : profiles with {CharacterCooldowns=profiles.CharacterCooldowns.SetItem(hero.Id,cooldown.Layout)};
                    if(profiles.Same(updated))return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,current with {KeyProfiles110=updated},false,token),
                        before,LocalEntryStatus.OptionsSaved);
                case LocalSaveHotkeysCommand hotkeys:
                    if(hotkeys.Keys.IsDefaultOrEmpty || hotkeys.Keys.Length>=1400)return Result(LocalEntryStatus.Invalid);
                    if(hotkeys.PerCharacter && (hotkeys.Layout110 is null || current.Selected is null))return Result(LocalEntryStatus.InvalidPhase);
                    var updatedKeys=Client110KeyProfiles.Apply(current,hotkeys);
                    if(current.Hotkeys.AsSpan().SequenceEqual(updatedKeys.Hotkeys.AsSpan()) && current.KeyProfiles110.Same(updatedKeys.KeyProfiles110))
                        return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,updatedKeys,false,token),before,LocalEntryStatus.OptionsSaved);
                case LocalSaveGameOptionsCommand options:
                    if(options.Options.IsDefault || options.Options.Length!=options.ExpectedLength)return Result(LocalEntryStatus.Invalid);
                    if(current.GameOptions.AsSpan().SequenceEqual(options.Options.AsSpan()))return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,current with {GameOptions=options.Options},false,token),before,LocalEntryStatus.OptionsSaved);
                case LocalSaveClient110GameOptionsCommand options110:
                    if(options110.Options.IsDefault || options110.Options.Length!=options110.ExpectedLength
                        || options110.Options.AsSpan().IndexOfAnyExcept((byte)0)<0)return Result(LocalEntryStatus.Invalid);
                    if(current.Client110GameOptions.AsSpan().SequenceEqual(options110.Options.AsSpan()))return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,current with {Client110GameOptions=options110.Options},false,token),before,LocalEntryStatus.OptionsSaved);
                case LocalSaveQuickChatCommand chat:
                    if(chat.Block>1||!LocalQuickChatRules.ValidBlock(chat.Data.AsSpan()))return Result(LocalEntryStatus.Invalid);
                    LocalQuickChatRules.Validate(current.QuickChat);
                    var chats=chat.Block==0?current.QuickChat with {First=chat.Data}:current.QuickChat with {Second=chat.Data};
                    if(LocalQuickChatRules.Same(current.QuickChat,chats))return Result(LocalEntryStatus.OptionsSaved);
                    return Prepared(await store.PrepareSaveAsync(before,current with {QuickChat=chats},false,token),before,LocalEntryStatus.OptionsSaved);
                case LocalDuelChannelInfoCommand:
                    // The selector is a read of the current owner, not a channel
                    // transfer or a PvP admission. Do not save/reset the character.
                    return Result((before.Phase==LocalEntryPhase.TownReady || duel && channel.Ready) && before.Selected!=null
                        && (context.Snapshot.Get<LocalDungeonState>()?.Phase is null or LocalDungeonPhase.Idle)
                        ? LocalEntryStatus.DuelChannelInfo : LocalEntryStatus.DuelChannelInfoUnavailable);
                case LocalRejectQuestCommand quest:
                    if(!LocalEntryRules.CanRejectPendingQuest(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(quest.QuestId is 0 or >=30000)return Result(LocalEntryStatus.Invalid);
                    // Observe the durable owner lease above, but do not prepare
                    // a transaction, publish state or pretend to accept a quest.
                    return Result(LocalEntryStatus.PendingQuestRejected);
                case LocalListCommand:
                    if(!LocalEntryRules.CanManageRoster(before))return Result(LocalEntryStatus.InvalidPhase);
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token),before,LocalEntryStatus.List,channel:channel with {Ready=false,Position=null});
                case LocalCreateCommand create:
                    if(before.Phase!=LocalEntryPhase.CharacterList)return Result(LocalEntryStatus.InvalidPhase);
                    byte maxCreateJob=create.CompleteOpening?(byte)16:(byte)15;
                    if(!LocalEntryRules.ValidName(create.Name) || create.Job>maxCreateJob || create.GrowType>5)return Result(LocalEntryStatus.Invalid);
                    if(current.Characters.Length>=LocalCharacterSlots.Capacity(current.Premium))return Result(LocalEntryStatus.CapacityReached);
                    if(current.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(create.Name)))return Result(LocalEntryStatus.NameTaken);
                    var template=templates.Get(create.Job,create.GrowType);
                    if(template==null || template.Job!=create.Job || template.Gameplay.Progression.GrowType!=create.GrowType)
                        return Result(LocalEntryStatus.JobUnavailable);
                    if(create.CompleteOpening&&template.Gameplay.Tutorial is {Completed:false} openingTutorial)
                        template=template with {Gameplay=template.Gameplay with {Tutorial=openingTutorial with {Completed=true,ReturnPoint=new(38,1,450,234,5)}}};
                    uint created=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    return Prepared(await store.PrepareCreateAsync(before,create.Name,template,created,token),before,LocalEntryStatus.Created);
                case LocalDeleteCharacterCommand delete:
                    if (before.Phase != LocalEntryPhase.CharacterList || before.Selected is not null)
                        return Result(LocalEntryStatus.InvalidPhase);
                    if (delete.DisplayIndex >= before.Characters.Length)
                        return Result(LocalEntryStatus.Invalid);
                    var deleteTarget = before.Characters[delete.DisplayIndex];
                    if (!string.Equals(deleteTarget.Name, delete.Confirmation, StringComparison.Ordinal))
                        return Result(LocalEntryStatus.Invalid);
                    return Prepared(await store.PrepareDeleteCharacterAsync(before, deleteTarget, token), before, LocalEntryStatus.Deleted);
                case LocalSelectCommand select:
                    if(!LocalEntryRules.CanSelect(before,select.DisplayIndex))return Result(LocalEntryStatus.InvalidPhase);
                    var displayed=before.Characters[select.DisplayIndex];
                    var selected=current.Characters.FirstOrDefault(c=>c.Id==displayed.Id);
                    if(selected==null || selected.Revision!=displayed.Revision)return Result(LocalEntryStatus.LeaseLost);
                    if(LocalCharacterRenameRules.State(selected).Pending)return Result(LocalEntryStatus.InvalidPhase);
                    if(duel && selected.Level<LocalDuelEntryRules.MinimumLevel)return Result(LocalEntryStatus.Invalid);
                    if(oculusChannel&&(!LocalOculusLobbyRules.Eligible(selected,channel.RelaxedClient110Admission)||LocalOculusLobbyRules.RecruitPoint(oculus) is null))
                        return Result(LocalEntryStatus.OculusSelectionUnavailable);
                    if(specialLobby&&LocalSpecialChannelRules.Entry(channel,selected,towns) is null)
                        return Result(LocalEntryStatus.SpecialLobbyUnavailable);
                    if(isRaidChannel&&(raidRules is null||!LocalRaidLobbyRules.Valid(raidRules)||!LocalRaidLobbyRules.Eligible(selected,raidRules,channel.RelaxedClient110Admission)
                        ||towns is null||!towns.AllowsPosition(selected,raidRules.RecruitingPoint)))
                        return Result(LocalEntryStatus.RaidSelectionUnavailable);
                    // Completed episode maps can close their admission while the
                    // character is still saved inside. Resolve their validated
                    // return before ACK4 lets the native client initialize town UI.
                    if(channel.Kind==LocalChannelKind.Town&&selected is {Town:82,Area:0}
                        &&selected.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6423)>0
                        &&!LocalTutorialRules.Pending(selected)&&towns is not null
                        &&!towns.AllowsPosition(selected,LocalTownRules.Point(selected)))
                    {
                        var selectionExit=towns.LoginRoomReturnPoint(selected);
                        if(selectionExit is null||selectionExit.Direction>7||towns.IsRoom(selectionExit.Town,selectionExit.Area)||!towns.AllowsPosition(selected,selectionExit))
                            return Result(LocalEntryStatus.Invalid);
                        var returned=selected with {Town=selectionExit.Town,Area=selectionExit.Area,X=selectionExit.X,Y=selectionExit.Y,Direction=selectionExit.Direction,State=0};
                        if(towns.RoomEntry(returned) is null)return Result(LocalEntryStatus.Invalid);
                        selected=returned;
                    }
                    // Character selection starts in the resource-backed home room.
                    // Reset saved in-room coordinates too: every character/channel
                    // selection must start at the resource spawn, not a prior exit
                    // or obstructed point. Keep the region's resource-defined exit.
                    if(channel.Kind==LocalChannelKind.Town && !LocalTutorialRules.Pending(selected) && towns?.RoomEntry(selected) is {} home)
                    {
                        var outdoor=LocalTownRules.Point(selected);
                        var roomReturn=towns.LoginRoomReturnPoint(selected);
                        if(!towns.IsRoom(home.Town,home.Area) || home.Direction>7
                            || !towns.AllowsPosition(selected,home)
                            || !towns.AllowsPosition(selected,outdoor)
                            ||roomReturn!=selected.RoomReturnPoint && roomReturn is {} loginExit&&(loginExit.Direction>7||towns.IsRoom(loginExit.Town,loginExit.Area)||!towns.AllowsPosition(selected,loginExit)))
                            return Result(LocalEntryStatus.Invalid);
                        if(outdoor!=home||roomReturn!=selected.RoomReturnPoint)
                        {
                            selected=selected with {Town=home.Town,Area=home.Area,
                                X=home.X,Y=home.Y,Direction=home.Direction,
                                State=towns.IsRoom(outdoor.Town,outdoor.Area)?selected.State:(byte)0,RoomReturnPoint=roomReturn,
                                Revision=checked(selected.Revision+1)};
                            current=current with {Characters=current.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
                        }
                    }
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.Selected,Selected=selected},false,token),before,LocalEntryStatus.Selected,
                        channel:channel with {Ready=false,Position=null,LastTransition=null,
                            SelectionGeneration=checked(channel.SelectionGeneration+1)});
                case LocalTownSyncCommand sync:
                    if(!LocalEntryRules.CanTownSync(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(duel && arcade)return Result(LocalEntryStatus.TownSyncIgnored);
                    if(specialLobby)
                    {
                        if(before.Phase!=LocalEntryPhase.Selected||LocalSpecialChannelRules.Entry(channel,before.Selected!,towns) is not {} entry)
                            return Result(LocalEntryStatus.SpecialLobbyUnavailable);
                        return new("LocalEntry",new LocalEntryOutcome(channel.Ready?LocalEntryStatus.SpecialLobbyReady:LocalEntryStatus.SpecialLobbyLoading,before)
                            {Channel=channel with {Ready=true,Position=channel.Position??entry,PendingPlacement=!channel.Ready||channel.PendingPlacement}});
                    }
                    // Duel lobby admission never promotes the durable town phase:
                    // durable town writes, shops and dungeon entry remain unavailable.
                    if(duel)return new("LocalEntry",new LocalEntryOutcome(channel.Ready?LocalEntryStatus.DuelReady:LocalEntryStatus.DuelLoading,before)
                        {Channel=channel with {Ready=true,Position=channel.Ready?channel.Position:LocalDuelEntryRules.Spawn(channel.Kind)}});
                    if(sync.BootstrapOnly && before.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)return Result(LocalEntryStatus.TownSyncIgnored);
                    if(before.Phase==LocalEntryPhase.TownReady)return channel.Ready?Result(LocalEntryStatus.AlreadyTownReady)
                        :new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.AlreadyTownReady,before)
                            {Channel=channel with {Ready=true}});
                    var phase=before.Phase==LocalEntryPhase.Selected?LocalEntryPhase.TownLoading:LocalEntryPhase.TownReady;
                    if(isRaidChannel)
                    {
                        if(raidRules is null||!LocalRaidLobbyRules.Valid(raidRules)||!LocalRaidLobbyRules.Eligible(before.Selected!,raidRules,channel.RelaxedClient110Admission)
                            ||towns is null||!towns.AllowsPosition(before.Selected!,raidRules.RecruitingPoint))return Result(LocalEntryStatus.InvalidPhase);
                        bool entered=before.Phase==LocalEntryPhase.Selected&&!sync.BootstrapOnly&&before.Selected!.Gameplay.Tutorial is {Completed:true};
                        if(entered)phase=LocalEntryPhase.TownReady;
                        return Prepared(await store.PrepareSaveAsync(before,before with {Phase=phase},false,token),before,
                            entered?LocalEntryStatus.RaidEntered:phase==LocalEntryPhase.TownLoading?LocalEntryStatus.RaidLoading:LocalEntryStatus.RaidReady,
                            channel:channel with {Ready=phase==LocalEntryPhase.TownReady,Position=channel.Position??raidRules.RecruitingPoint});
                    }
                    if(oculusChannel)
                    {
                        var recruit=LocalOculusLobbyRules.RecruitPoint(oculus);
                        if(recruit is null||!LocalOculusLobbyRules.Eligible(before.Selected!,channel.RelaxedClient110Admission))return Result(LocalEntryStatus.InvalidPhase);
                        bool entered=before.Phase==LocalEntryPhase.Selected&&!sync.BootstrapOnly&&before.Selected!.Gameplay.Tutorial is {Completed:true};
                        if(entered)phase=LocalEntryPhase.TownReady;
                        return Prepared(await store.PrepareSaveAsync(before,before with {Phase=phase},false,token),before,
                            entered?LocalEntryStatus.OculusEntered:phase==LocalEntryPhase.TownLoading?LocalEntryStatus.OculusLoading:LocalEntryStatus.OculusReady,
                            channel:channel with {Ready=phase==LocalEntryPhase.TownReady,Position=channel.Position??recruit});
                    }
                    // Completed native opening key31 suppresses C143. Its C4
                    // consumer sends only C120, so this transaction completes
                    // admission while TownEntered still owns the full first projection.
                    if(before.Phase==LocalEntryPhase.Selected&&!sync.BootstrapOnly&&before.Selected!.Gameplay.Tutorial is {Completed:true})
                        return Prepared(await store.PrepareSaveAsync(before,before with {Phase=LocalEntryPhase.TownReady},false,token),before,
                            LocalEntryStatus.TownEntered,channel:channel with {Ready=true});
                    return Prepared(await store.PrepareSaveAsync(before,before with {Phase=phase},false,token),before,
                        phase==LocalEntryPhase.TownLoading?LocalEntryStatus.TownLoading:LocalEntryStatus.TownReady,
                        channel:channel with {Ready=phase==LocalEntryPhase.TownReady});
                case LocalPositionCommand position:
                    if(!LocalEntryRules.ValidPosition(position))return Result(LocalEntryStatus.Invalid);
                    // N124 can queue this exact loading report before native C15.
                    // The durable character/owner/revision was validated above.
                    // Observe only: it is neither town movement nor admission.
                    if(channel.Kind==LocalChannelKind.Town&&before.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                        &&before.Selected?.Gameplay.Tutorial is {Completed:false}
                        &&position is {X:0,Y:0,GridDirection:5,WireTail:104})
                        return Result(LocalEntryStatus.TutorialPositionObserved);
                    if(specialLobby)return LocalSpecialChannelRules.Move(before,channel,position.X,position.Y,towns,placement:position.GridDirection==5);
                    if(duel)return MoveDuel(position.X,position.Y);
                    if(position is {X:0,Y:0,GridDirection:5}
                        &&context.Snapshot.Get<LocalInitialTownArrival>() is {Position:{X:>0,Y:>0}} arrival&&arrival.Current(before,channel))
                        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.TownArrivalObserved,before)
                            {Arrival=LocalInitialTownArrival.Empty});
                    if(oculusChannel)return MoveOculus(position.X,position.Y);
                    if(isRaidChannel)return LocalRaidEntryRules.Move(before,channel,context.Snapshot,raidRules,towns,position.X,position.Y);
                    if(!LocalEntryRules.CanPosition(before,position))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns!=null && !towns.AllowsMovement(before.Selected!,LocalTownRules.Point(before.Selected!) with {X=position.X,Y=position.Y}))
                        return Result(LocalEntryStatus.Invalid);
                    // Native35 and623 use the same grid-axis producer. Scene
                    // projection direction is updated by a confirmed transition,
                    // never by treating this movement axis as facing.
                    return await SaveTownMovement(position.X,position.Y,position.WireTail,LocalEntryStatus.PositionSaved,position.SkipTransientPersistence);
                case LocalMotionCommand motion:
                    if(!LocalTownRules.ValidMotion(motion))return Result(LocalEntryStatus.Invalid);
                    if(specialLobby)return MoveSpecial(motion.X,motion.Y);
                    if(duel)return MoveDuel(motion.X,motion.Y);
                    if(oculusChannel)return MoveOculus(motion.X,motion.Y);
                    if(isRaidChannel)return LocalRaidEntryRules.Move(before,channel,context.Snapshot,raidRules,towns,motion.X,motion.Y);
                    if(!LocalTownRules.CanMove(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    if(!towns.AllowsMovement(before.Selected!,LocalTownRules.Point(before.Selected!) with {X=motion.X,Y=motion.Y}))return Result(LocalEntryStatus.Invalid);
                    // Native35 and623 share the 1..9 grid axis; never store it in scene direction.
                    return await SaveTownMovement(motion.X,motion.Y,motion.Speed,LocalEntryStatus.MotionSaved,motion.SkipTransientPersistence);
                case LocalSpecialLobbyTeleportCommand teleport:
                    if(!specialLobby)return Result(LocalEntryStatus.InvalidPhase);
                    if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return Result(LocalEntryStatus.InvalidPhase);
                    return LocalSpecialChannelRules.Teleport(before,channel,teleport);
                case LocalTownChangeCommand change:
                    if(!LocalTownRules.ValidChangeFields(change))return Result(LocalEntryStatus.Invalid);
                    if(isRaidChannel)
                    {
                        if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return Result(LocalEntryStatus.InvalidPhase);
                        return LocalRaidEntryRules.Change(before,channel,context.Snapshot,raidRules,towns,change);
                    }
                    if(specialLobby)
                    {
                        if(context.Snapshot.Get<LocalEvildomWarMemberState>()?.Current(before,channel)==true)
                            return Result(LocalEntryStatus.InvalidPhase);
                        return LocalSpecialChannelRules.Change(before,channel,change,towns);
                    }
                    // Oculus lobby transitions must use the channel projection
                    // and the current party; never fall through to SaveTown.
                    if(oculusChannel)
                    {
                        if(!channel.Ready||channel.Position is not {} oculusOrigin
                            ||before.Phase!=LocalEntryPhase.TownReady||before.Selected is not {} oculusCharacter
                            ||context.Snapshot.Get<LocalDungeonState>()?.Phase is not (null or LocalDungeonPhase.Idle))
                            return Result(LocalEntryStatus.InvalidPhase);
                        if(change.NativeNpc||change.TransitionKind!=0||change.TargetNpcId!=0
                            ||oculusOrigin.Town!=81||oculusOrigin.Area is not (1 or 2)||change.Town!=81
                            ||change.Area is not (1 or 2)||!LocalOculusLobbyRules.Eligible(oculusCharacter,channel.RelaxedClient110Admission))
                            return Result(LocalEntryStatus.Invalid);
                        var party=context.Snapshot.Get<LocalOculusState>();
                        bool currentParty=party?.Current(before,channel)==true;
                        var completed=context.Snapshot.Get<LocalDungeonSettlementState>();
                        bool endedExit=currentParty&&change.Area==1&&(party!.Phase==LocalOculusPhase.Failed
                            ||party.Phase==LocalOculusPhase.Cleared&&completed is {ResultSent:true}
                                &&completed.RunId==party.PartyId&&completed.Exited(before,
                                    context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty));
                        if(!endedExit&&(currentParty&&party!.Phase!=LocalOculusPhase.Recruiting
                            ||(oculusOrigin.Area==2||change.Area==2)&&(!currentParty||party!.Phase!=LocalOculusPhase.Recruiting)))
                            return Result(LocalEntryStatus.InvalidPhase);
                        var expectedPoint=change.Area==1?LocalOculusLobbyRules.RecruitPoint(oculus)
                            :LocalOculusLobbyRules.WaitingPoint(oculus,party!.Mode);
                        if(expectedPoint is null||towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                        var oculusTarget=new LocalTownPoint(81,change.Area,change.X,change.Y,change.Direction);
                        // The resource supplies town/area/X/Y, not facing. The
                        // command's already validated native facing is retained;
                        // direction5 is only the initial local spawn projection.
                        if(oculusTarget.Town!=expectedPoint.Town||oculusTarget.Area!=expectedPoint.Area
                            ||oculusTarget.X!=expectedPoint.X||oculusTarget.Y!=expectedPoint.Y)
                            return Result(LocalEntryStatus.Invalid);
                        bool sameOrigin=change.PreviousTown==oculusOrigin.Town&&change.PreviousArea==oculusOrigin.Area;
                        bool replay=channel.LastTransition is {} prior&&prior.CharacterId==oculusCharacter.Id
                            &&prior.To==oculusTarget&&oculusOrigin==oculusTarget
                            &&prior.From.Town==change.PreviousTown&&prior.From.Area==change.PreviousArea;
                        if(!sameOrigin&&!replay||sameOrigin&&oculusOrigin.Area==oculusTarget.Area
                            &&(oculusOrigin.X!=oculusTarget.X||oculusOrigin.Y!=oculusTarget.Y))
                            return Result(LocalEntryStatus.Invalid);
                        var routeOrigin=replay?channel.LastTransition!.From:oculusOrigin;
                        if(!towns.AllowsPosition(oculusCharacter,routeOrigin)||!towns.AllowsPosition(oculusCharacter,oculusTarget))
                            return Result(LocalEntryStatus.Invalid);
                        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.OculusAreaChanged,before)
                            {Channel=channel with {Position=oculusTarget,LastTransition=replay?channel.LastTransition:
                                new(oculusCharacter.Id,oculusOrigin,oculusTarget,false)}});
                    }
                    if(duel)
                    {
                        if(arcade)return Result(LocalEntryStatus.InvalidPhase);
                        if(channel.Kind!=LocalChannelKind.RankedDuel || !channel.Ready || channel.Position is not {} duelOrigin
                            || before.Phase!=LocalEntryPhase.Selected || before.Selected is null)
                            return Result(LocalEntryStatus.InvalidPhase);
                        if(change.NativeNpc || change.TransitionKind!=0 || change.TargetNpcId!=0
                            || duelOrigin.Town!=10 || change.Town!=10)
                            return Result(LocalEntryStatus.Invalid);
                        var duelTarget=new LocalTownPoint(10,change.Area,change.X,change.Y,change.Direction);
                        bool sameOrigin=change.PreviousTown==duelOrigin.Town && change.PreviousArea==duelOrigin.Area;
                        bool replay=channel.LastTransition is {} previous && previous.CharacterId==before.Selected.Id
                            && previous.To==duelTarget && duelOrigin==duelTarget
                            && previous.From.Town==change.PreviousTown && previous.From.Area==change.PreviousArea;
                        if(!sameOrigin && !replay)return Result(LocalEntryStatus.Invalid);
                        if(towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                        var routeOrigin=replay?channel.LastTransition!.From:duelOrigin;
                        bool arcadeButton=duelTarget==LocalDuelEntryRules.ArcadeEntrance;
                        // The explicit Arcade button is a shortcut. Ordinary exits
                        // must instead follow the directed PVF roads, including 4->1.
                        bool routeAllowed=arcadeButton
                            ?towns.AllowsPosition(before.Selected,routeOrigin) && towns.AllowsPosition(before.Selected,duelTarget)
                            :towns.AllowsTransition(before.Selected,routeOrigin,duelTarget);
                        if(!routeAllowed)return Result(LocalEntryStatus.Invalid);
                        return new("LocalEntry",new LocalEntryOutcome(arcadeButton?LocalEntryStatus.DuelArcadeEntrance:LocalEntryStatus.DuelAreaChanged,before)
                            {Channel=channel with {Position=duelTarget,LastTransition=replay?channel.LastTransition:new(before.Selected.Id,duelOrigin,duelTarget,false)}});
                    }
                    if(!LocalTownRules.CanMove(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    var origin=LocalTownRules.Point(before.Selected!);
                    var target=new LocalTownPoint((ushort)change.Town,change.Area,change.X,change.Y,change.Direction);
                    if(target.Town!=origin.Town&&!LocalContentPhaseRules.IsTownAllowed(contentPhase,target.Town,out string? townLockReason))
                        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.Invalid,before,FailurePhase:"ContentPhaseLocked"){RejectionNotice=townLockReason});
                    bool unsetPrevious=change.PreviousTown==uint.MaxValue||change.PreviousArea==byte.MaxValue;
                    var declared=unsetPrevious?origin:new LocalTownPoint((ushort)change.PreviousTown,change.PreviousArea,0,0,0);
                    if(LocalTownRules.Replay(before,target,declared,false,change.TransitionKind,change.TargetNpcId,change.NativeNpc))
                        return !change.NativeNpc || towns.AllowsNpcTransition(before.LastSceneTransition!.From,target,before.Selected!,change.TargetNpcId)
                            ?Result(LocalEntryStatus.TownAreaReplay):Result(LocalEntryStatus.Invalid);
                    bool seonWarpGate=change is {Client110WarpGateButton:true,TransitionKind:5,TargetNpcId:0,
                        NativeNpc:false,PreviousTown:38,PreviousArea:1};
                    if(seonWarpGate&&before.LastSceneTransition is {} previousWarp
                        &&LocalTownRules.Replay(before,target,previousWarp.From,false,change.TransitionKind)
                        &&towns.AllowsClient110SeonWarpGate(before.Selected!,previousWarp.From,target))
                        return Result(LocalEntryStatus.TownAreaReplay);
                    bool allowedSeonWarp=seonWarpGate&&towns.AllowsClient110SeonWarpGate(before.Selected!,origin,target);
                    if(!allowedSeonWarp&&!LocalTownRules.SameArea(origin,declared))return Result(LocalEntryStatus.Invalid);
                    var requestedTownPoint = target;
                    if (!change.NativeNpc && change.TargetNpcId == 0 && change.TransitionKind == 0)
                    {
                        if (towns.ResolveTransition(before.Selected!, origin, requestedTownPoint, before.LastSceneTransition) is not {} townArrival)
                            return Result(LocalEntryStatus.Invalid);
                        target = townArrival;
                    }
                    else
                    {
                        bool allowed=change.NativeNpc?towns.AllowsNpcTransition(origin,target,before.Selected!,change.TargetNpcId)
                            :change.TargetNpcId!=0?towns.AllowsNpcWarp(before.Selected!,origin,target,change.TargetNpcId)
                            :allowedSeonWarp||towns.AllowsSeriaWarp(before.Selected!,origin,target,change.TransitionKind);
                        if(!allowed)return Result(LocalEntryStatus.Invalid);
                    }
                    var returnPoint=towns.RoomReturnAfterTravel(before.Selected!,target);
                    return await SaveTown(before.Selected! with {Town=target.Town,Area=target.Area,X=target.X,Y=target.Y,
                        Direction=target.Direction,State=0,RoomReturnPoint=returnPoint,Revision=checked(before.Selected!.Revision+1)},
                        LocalEntryStatus.TownAreaChanged, target != requestedTownPoint ? requestedTownPoint : null);
                case LocalRoomReturnCommand:
                    if(oculusChannel||isRaidChannel)return Result(LocalEntryStatus.InvalidPhase);
                    if(!LocalTownRules.CanMove(before))return Result(LocalEntryStatus.InvalidPhase);
                    if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    var room=LocalTownRules.Point(before.Selected!);
                    if(!towns.IsRoom(room.Town,room.Area))
                    {
                        if(before.LastSceneTransition is {RoomReturn:true} prior && prior.CharacterId==before.Selected!.Id
                            && LocalTownRules.SameArea(room,prior.To))return Result(LocalEntryStatus.RoomReturnReplay);
                        return Result(LocalEntryStatus.InvalidPhase);
                    }
                    var returningCharacter=before.Selected!;
                    var exit=towns.RoomReturnPoint(returningCharacter);
                    if(exit!=null && (towns.IsRoom(exit.Town,exit.Area) || exit.Direction>7
                        || !towns.AllowsPosition(returningCharacter,exit)))
                        return Result(LocalEntryStatus.Invalid);
                    if(exit==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                    return await SaveTown(returningCharacter with {Town=exit.Town,Area=exit.Area,X=exit.X,Y=exit.Y,
                        Direction=exit.Direction,State=0,RoomReturnPoint=towns.RoomReturnAfterTravel(returningCharacter,exit),
                        Revision=checked(returningCharacter.Revision+1)},LocalEntryStatus.RoomReturned);
                case LocalReturnCommand:
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token),before,LocalEntryStatus.Returned,channel:channel with {Ready=false,Position=null});
                case LocalExitCommand:
                    // Opcode 3's one-byte reason is opaque; the original client sends 00.
                    return Prepared(await store.PrepareSaveAsync(before,current with {Phase=LocalEntryPhase.Exited,OwnerGuid=Guid.Empty,Selected=null},true,token),before,LocalEntryStatus.Exited);
                default:return await _foundation.ExecuteAsync(command,context,token);
            }
            CommandEffect MoveSpecial(ushort x,ushort y)
                =>LocalSpecialChannelRules.Move(before,channel,x,y,towns);
            CommandEffect MoveDuel(ushort x,ushort y)
            {
                if(!channel.Ready || channel.Position is not {} origin || before.Phase!=LocalEntryPhase.Selected || before.Selected==null)
                    return Result(LocalEntryStatus.InvalidPhase);
                // Native local Arcade owns battlefield coordinates. Preserve the
                // remembered lobby point until its confirmed room-leave event.
                if(arcade)return Result(LocalEntryStatus.DuelMovementObserved);
                if(towns==null)return Result(LocalEntryStatus.TownRouteUnavailable);
                var point=origin with {X=x,Y=y};
                if(!towns.AllowsPosition(before.Selected,point))return Result(LocalEntryStatus.Invalid);
                // Only the channel owner projection moves. The persisted town,
                // return point, character revision and account phase stay intact.
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.DuelMovementObserved,before)
                    {Channel=channel with {Position=point}});
            }
            CommandEffect MoveOculus(ushort x,ushort y)
            {
                if(!channel.Ready||channel.Position is not {} origin||before.Phase!=LocalEntryPhase.TownReady
                    ||before.Selected is not {} character)return Result(LocalEntryStatus.InvalidPhase);
                if(origin.Area==2&&context.Snapshot.Get<LocalOculusState>()?.Current(before,channel)!=true)
                    return Result(LocalEntryStatus.InvalidPhase);
                if(towns is null)return Result(LocalEntryStatus.TownRouteUnavailable);
                var point=origin with {X=x,Y=y};
                if(!LocalOculusLobbyRules.Eligible(character)||origin.Town!=81||origin.Area is not (1 or 2)
                    ||!towns.AllowsPosition(character,point))return Result(LocalEntryStatus.Invalid);
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.OculusMovementObserved,before)
                    {Channel=channel with {Position=point},Arrival=LocalInitialTownArrival.Empty});
            }
            ValueTask<CommandEffect> SaveTownMovement(ushort x,ushort y,ushort wireTail,LocalEntryStatus status,bool transient)
            {
                var character=before.Selected!;
                if(transient&&(quests is null||character.Gameplay.Quests.Active.IsEmpty))
                    return ValueTask.FromResult(LiveTownMovement(character,x,y,status));
                var destination=character.X==x&&character.Y==y&&character.WireTail==wireTail
                    ?character:character with {X=x,Y=y,WireTail=wireTail,Revision=transient?character.Revision:checked(character.Revision+1)};
                return SaveTown(destination,status,transientMovement:transient);
            }
            CommandEffect LiveTownMovement(LocalCharacter character,ushort x,ushort y,LocalEntryStatus status) =>
                new("LocalEntry",new LocalEntryOutcome(status,before)
                    {LivePosition=new(before.OwnerGuid,before.Epoch,character.Id,character.Town,character.Area,x,y)});
            async ValueTask<CommandEffect> SaveTown(LocalCharacter character,LocalEntryStatus status,
                LocalTownPoint? requestedDestination=null,bool transientMovement=false)
            {
                var previous=before.Selected!;
                bool unchanged=ReferenceEquals(previous,character);
                var definitions=quests is null||previous.Gameplay.Quests.Active.IsEmpty
                    ?ImmutableArray<LocalQuestDefinition>.Empty:LocalQuestTownRange.Eligible(previous,quests,pendingOnly:transientMovement);
                var arrived=definitions.IsEmpty?character:LocalQuestTownRange.Advance(previous,character,definitions,towns);
                bool rangeChanged=!ReferenceEquals(arrived,character);
                if(transientMovement&&!rangeChanged)
                    return LiveTownMovement(character,character.X,character.Y,status);
                if(unchanged&&!rangeChanged)return Result(status);
                character=unchanged||transientMovement?arrived with {Revision=checked(previous.Revision+1)}:arrived;
                var next=before with {Selected=character,Characters=before.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()};
                long prepareStartedAt = context.Timing is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                var write=rangeChanged?await store.PrepareTownArrivalAsync(before,next,definitions,token)
                    :await store.PrepareSaveAsync(before,next,false,token);
                if (context.Timing is { } timing)
                    timing.StoragePrepareMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(prepareStartedAt).TotalMilliseconds;
                return Prepared(write,before,status,
                    command is LocalTownChangeCommand transition?transition.TransitionKind:(byte)0,
                    command is LocalTownChangeCommand npcTransition?npcTransition.TargetNpcId:0,
                    nativeNpc:command is LocalTownChangeCommand {NativeNpc:true},requestedDestination:requestedDestination);
            }
        }
        catch(LocalEntryLeaseException){return Result(LocalEntryStatus.LeaseLost);}
        catch(LocalEntryNameTakenException){return Result(LocalEntryStatus.NameTaken);}
        catch(LocalEntryCapacityException){return Result(LocalEntryStatus.CapacityReached);}
        catch(LocalCharacterDeleteBlockedException){return Result(LocalEntryStatus.DeleteBlocked);}
        catch(LocalEntryPersistenceException ex){return Result(LocalEntryStatus.PersistenceFailure,ex.Phase);}
    }
    private CommandEffect Prepared(IPreparedLocalEntryWrite write,LocalAccountSnapshot before,LocalEntryStatus status,
        byte transitionKind=0,uint targetNpcId=0,LocalChannelState? channel=null,bool nativeNpc=false,LocalTownPoint? requestedDestination=null)
    {
        try{return new("LocalEntry",Prepared:new LocalPrepared(write,before,status,transitionKind,targetNpcId,channel,nativeNpc,requestedDestination,progression));}
        catch{write.Dispose();throw;}
    }
    private sealed class LocalPrepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalEntryWrite _write;
        private readonly LocalAccountSnapshot _before;
        private int _disposed;
        public CommandEffect Success { get; }
        public LocalPrepared(IPreparedLocalEntryWrite write,LocalAccountSnapshot before,LocalEntryStatus status,byte transitionKind,uint targetNpcId,LocalChannelState? channel,bool nativeNpc,LocalTownPoint? requestedDestination,ILocalProgressionCatalog? progression)
        {
            _write=write;_before=before;
            var next=write.Proposed;
            if(next.Account!=before.Account)throw new LocalEntryLeaseException();
            if(status==LocalEntryStatus.LoggedIn &&
                (!LocalEntryRules.Owns(next,before.OwnerGuid)||next.Phase!=LocalEntryPhase.Authenticated))
                throw new LocalEntryLeaseException();
            // Position/entry writes may materialize the durable profile again.
            // Keep this owner's prepared, non-serialized resource binding for
            // every loaded character; never copy old cumulative EXP/state.
            var presentation=progression?.ExperiencePresentation;
            if(presentation is null&&next.OwnerGuid==before.OwnerGuid&&next.Epoch==before.Epoch
                &&next.Selected is {} curSelected&&before.Selected is {} previous&&curSelected.Id==previous.Id)
            {
                presentation=previous.Gameplay.Progression.ExperiencePresentation;
            }
            if(presentation is not null)
            {
                LocalCharacter Bind(LocalCharacter c)=>ReferenceEquals(c.Gameplay.Progression.ExperiencePresentation,presentation)
                    ?c:c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {ExperiencePresentation=presentation}}};
                var boundSelected=next.Selected is {} sel?Bind(sel):null;
                bool listNeedsBind=next.Characters.Any(c=>!ReferenceEquals(c.Gameplay.Progression.ExperiencePresentation,presentation));
                if(listNeedsBind||!ReferenceEquals(boundSelected,next.Selected))
                {
                    var boundCharacters=listNeedsBind?next.Characters.Select(Bind).ToImmutableArray():next.Characters;
                    next=next with {Selected=boundSelected,Characters=boundCharacters};
                }
            }
            // A source-confirmed once-per-empty-roster probe is connection state, not character data.
            bool probe=status is LocalEntryStatus.List or LocalEntryStatus.Created or LocalEntryStatus.Deleted or LocalEntryStatus.Returned
                ? next.Characters.IsEmpty : next.Phase==LocalEntryPhase.CharacterList && before.EmptyRosterProbe;
            var trace=status is LocalEntryStatus.TownAreaChanged or LocalEntryStatus.RoomReturned
                ? new LocalSceneTransition(next.Selected!.Id,LocalTownRules.Point(before.Selected!),LocalTownRules.Point(next.Selected),status==LocalEntryStatus.RoomReturned)
                    {TransitionKind=transitionKind,TargetNpcId=targetNpcId,NativeNpc=nativeNpc,RequestedDestination=requestedDestination}
                : status is LocalEntryStatus.PositionSaved or LocalEntryStatus.MotionSaved or LocalEntryStatus.TownLoading or LocalEntryStatus.TownReady or LocalEntryStatus.TownEntered
                    or LocalEntryStatus.OculusLoading or LocalEntryStatus.OculusReady or LocalEntryStatus.OculusEntered or LocalEntryStatus.OptionsSaved
                    ? before.LastSceneTransition : null;
            Success=new("LocalEntry",new LocalEntryOutcome(status,next with {EmptyRosterProbe=probe,LastSceneTransition=trace},ApplyState:true)
                {Channel=channel,Arrival=status is LocalEntryStatus.TownEntered or LocalEntryStatus.OculusEntered
                    ?new(next.OwnerGuid,next.Epoch,next.Selected!.Id,status==LocalEntryStatus.OculusEntered?channel!.Position:LocalTownRules.Point(next.Selected),
                        status==LocalEntryStatus.OculusEntered?LocalChannelKind.Oculus:LocalChannelKind.Town)
                    :status is LocalEntryStatus.PositionSaved or LocalEntryStatus.MotionSaved?LocalInitialTownArrival.Empty:null,
                 LivePosition=status is LocalEntryStatus.PositionSaved or LocalEntryStatus.MotionSaved?LocalTownLivePosition.Empty:null});
        }
        public CommandEffect? Commit()
        {
            try{_write.Commit();return null;}
            catch(LocalEntryPersistenceException ex){Dispose();return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.PersistenceFailure,_before,FailurePhase:ex.Phase));}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
