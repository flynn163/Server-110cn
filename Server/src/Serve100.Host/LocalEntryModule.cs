using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Wire adaptation only. All account/character state is published by the existing session owner.</summary>
public sealed class LocalEntryModule(ILocalEntryStore store, byte[] channelScript, Func<int> gamePort,
    LocalChannelCatalog? channels=null,Func<int,int>? channelPort=null,bool raidLobbies=false,LocalAdventureDirectory? adventureDirectory=null,
    LocalAradConquestCatalog? aradConquest=null,bool client110AutoResumeOrdinaryDungeon=true,bool relaxedClient110Channels=false,
    LocalContentPhase contentPhase=LocalContentPhase.Cap110Full) : IConnectionLifecycle, IDisposable
{
    internal static bool IsLateClient110PartyLeave(RouteContext context,uint raw,LocalAccountSnapshot? account)
        =>context.Client110Bridge&&raw==0&&account is {Phase:LocalEntryPhase.CharacterList,Selected:null}
            &&LocalEntryRules.Owns(account,context.Session.Id);

    internal static bool IsInitialRaidProjection(RouteResult result)
        =>result.Outcome is "LocalEntryRaidLoading" or "LocalEntryRaidEntered";

    internal static bool IsInitialTownProjection(RouteResult result)
        =>IsInitialRaidProjection(result)
            || result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered" or "LocalEntryOculusLoading" or "LocalEntryOculusEntered";

    private sealed class AccountAdmission(string account)
    {
        public string Account { get; }=account;
        public SemaphoreSlim Gate { get; }=new(1,1);
        public GameSession? Active;
        public int References;
    }
    private readonly object _admissionsSync=new();
    private readonly Dictionary<string,AccountAdmission> _admissions=new(StringComparer.Ordinal);
    private readonly Dictionary<GameSession,AccountAdmission> _sessionAdmissions=[];
    // Fixed reply bytes belong to this connection, never to the legacy C1 identity.
    // ClosedAsync removes them; the weak key also cannot retain a retired session.
    private sealed class LoginReply(byte[] body)
    {
        public byte[] Body {get;}=body;
        public bool SettingsSent;
        public (long SelectionGeneration,LocalEntryStatus Stage)? LastLobbyHotkeys;
    }
    private readonly ConditionalWeakTable<GameSession,LoginReply> _loginReplies=new();
    private bool _disposed;
    private readonly LocalAdventureDirectory? _adventureDirectory=adventureDirectory;
    private readonly byte[]? _aradConquestEntry=aradConquest==null||aradConquest.Zones.Keys.Any(id=>id>2)?null:
        LocalAradConquestModule.Frames(new(),aradConquest,DateTimeOffset.UnixEpoch,client110:false)[0].Body;
    private readonly byte[]? _aradConquestEntry110=aradConquest==null?null:
        LocalAradConquestModule.Frames(new(),aradConquest,DateTimeOffset.UnixEpoch,client110:true)[0].Body;
    internal LocalAdventureDirectory? AdventureDirectory=>_adventureDirectory;
    private readonly byte[] _channelScript=channelScript;
    private readonly Func<int> _gamePort=gamePort;
    private readonly LocalChannelCatalog? _channels=channels;
    private readonly Func<int,int> _channelPort=channelPort ?? (id=>id==19?gamePort():throw new InvalidOperationException("Channel endpoint is unavailable"));
    private readonly bool _client110AutoResumeOrdinaryDungeon=client110AutoResumeOrdinaryDungeon;
    private readonly LocalContentPhase _contentPhase=contentPhase;
    public void Dispose()
    {
        // Active entries retire when their last opening/closing operation and
        // bound connection have finished. No waiter can observe a disposed gate.
        lock(_admissionsSync)_disposed=true;
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(bool client110Bridge = false)
    {
        foreach(ushort op in new ushort[]{1,8,679,684,692,5,4,120,143,63,1715,35,7,3,13,LocalEntryPackets.QuestAcceptOpcode,
            LocalEntryPackets.TownChangeOpcode,LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.MotionOpcode,15,16,37,45,191,LocalDungeonPackets.OperationHopeSelectOpcode,
            LocalDuelEntryPackets.ChannelInfoOpcode,LocalGameOptionPackets.SaveOpcode,LocalHotkeyPackets.SaveOpcode,LocalQuickChatPackets.SaveOpcode,
            LocalAdventurePackets.ProfileRequest,LocalAdventurePackets.CreateName,LocalAdventurePackets.CheckName,LocalAdventurePackets.Candidates,LocalAdventurePackets.Register,LocalAdventurePackets.Remove,LocalAdventurePackets.SelectChallenge,LocalAradDailyModule.Claim,
            LocalClientPreferencePackets.CinematicSkipOpcode,LocalClientPreferencePackets.QuestNotificationsOpcode,LocalRosterLayoutPackets.Opcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(this));
        if (client110Bridge)
        {
            yield return new(RouteTableBuilder.GameKey(6), new Handler(this));
            yield return new(RouteTableBuilder.GameKey(Client110EntryPackets.ServerCharacterListRequestOpcode), new Handler(this));
        }
        foreach(ushort op in new ushort[]{11,9,17})
            yield return new(new(TransportKind.Channel,PacketDirection.ClientToServer,0,op),new Handler(this));
    }
    public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
    {
        if(transport!=TransportKind.Game)return;
        var (kind,type)=context.ChannelId switch
        {
            // 110CN DNF.exe 0x3f2bf2 等 9 处地区频道功能严格要求 ACK1 channelType == 22 (0x16)，与频道脚本 Type=22 一致
            19=>(LocalChannelKind.Town,context.Client110Bridge?(byte)22:(byte)1),
            _ when LocalChannelCatalog.IsTownChannel(context.ChannelId)&&_channels?.Entries.Any(row=>row.Id==context.ChannelId)==true
                =>(LocalChannelKind.Town,context.ChannelId==LocalChannelCatalog.AuctionTradeId?(byte)36:context.Client110Bridge?(byte)22:(byte)1),
            LocalChannelCatalog.FreeDuelId when _channels!=null=>(LocalChannelKind.FreeDuel,(byte)13),
            252 when _channels!=null=>(LocalChannelKind.RankedDuel,(byte)8),
            63 when _channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.OculusId&&row.Type==63)==true
                =>(LocalChannelKind.Oculus,(byte)63),
            LocalChannelCatalog.AntonId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.AntonId&&row.Type==23)==true
                =>(LocalChannelKind.Anton,(byte)23),
            LocalChannelCatalog.LukeId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.LukeId&&row.Type==32)==true
                =>(LocalChannelKind.Luke,(byte)32),
            LocalChannelCatalog.FiendwarId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.FiendwarId&&row.Type==45)==true
                =>(LocalChannelKind.Fiendwar,(byte)45),
            LocalChannelCatalog.PreyId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.PreyId&&row.Type==50)==true
                =>(LocalChannelKind.Prey,(byte)50),
            LocalChannelCatalog.SirocoId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.SirocoId&&row.Type==67)==true
                =>(LocalChannelKind.Siroco,(byte)67),
            LocalChannelCatalog.SirocoGuideId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.SirocoGuideId&&row.Type==68)==true
                =>(LocalChannelKind.SirocoGuide,(byte)68),
            LocalChannelCatalog.OzmaId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.OzmaId&&row.Type==76)==true
                =>(LocalChannelKind.Ozma,(byte)76),
            LocalChannelCatalog.OzmaGuideId when raidLobbies&&_channels?.Entries.Any(row=>row.Id==LocalChannelCatalog.OzmaGuideId&&row.Type==78)==true
                =>(LocalChannelKind.OzmaGuide,(byte)78),
            _ when LocalSpecialChannelRules.Find(context.ChannelId) is {} special
                &&_channels?.Entries.Any(row=>row.Id==special.Id&&row.Type==special.Type)==true
                =>(LocalChannelKind.SpecialLobby,special.Type),
            _=>throw new InvalidOperationException("Unsupported game channel")
        };
        string account=context.AuthenticatedAccount;
        if(!LocalAccountIdentity.IsValid(account))throw new InvalidDataException("Invalid authenticated account identity.");
        var admission=RegisterAdmission(context.Session,account);
        bool entered=false;
        try
        {
            await admission.Gate.WaitAsync(token);
            entered=true;
            // Join the old owner, never the old socket cleanup (which also uses this gate).
            var old=admission.Active;
            if(old!=null && old!=context.Session){old.Cancel();await old.Completion.WaitAsync(token);}
            admission.Active=context.Session;
            var result=await context.Session.SubmitAsync(new LocalLoginCommand(kind,account,
                kind==LocalChannelKind.SpecialLobby?checked((ushort)context.ChannelId):(ushort)0,
                RelaxedClient110Admission:context.Client110Bridge&&relaxedClient110Channels),token);
            var outcome=(LocalEntryOutcome)result.Outcome!;
            await context.RecordResultAsync("LocalAccount"+outcome.Status,$"session={context.Session.Id}; account={outcome.State.Account}; epoch={outcome.State.Epoch}");
            if(outcome.Status!=LocalEntryStatus.LoggedIn)throw new IOException("Local account could not be durably admitted: "+outcome.Status);
            if(context.NativeChannelInformation&&!context.NativeChannelInformationPreSent)
            {
                // One initial notification per admitted connection, before ACK1.
                // The same checked identity is used by every later actor projection.
                byte channel=LocalActorProjection.Channel(context);
                byte[] material=System.Security.Cryptography.RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalChannelInformationPackets.Opcode,0,
                    LocalChannelInformationPackets.Create(channel,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),material,
                        _channels?.Entries.Single(row=>row.Id==channel).Name,
                        context.NativePeerIdentify is {} identify?[identify.Address]:null,
                        context.NativePeerIdentify?.PrimaryPort??0,context.NativePeerIdentify?.SecondaryPort??0,
                        serverGroup:context.Client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0,
                        client110:context.Client110Bridge)),token);
            }
            var reply=new LoginReply(LocalEntryPackets.Login(checked((uint)(context.NativeTcpRelayEndpoint?.Port??_channelPort(context.ChannelId))),type,
                    context.NativePeerKey==0?0xde509f65:context.NativePeerKey,context.NativeTcpRelayEndpoint?.Address.ToString()??context.AdvertisedAddress,
                    checked((ushort)(context.NativeTcpRelayEndpoint?.Port??0))));
            _loginReplies.Add(context.Session,reply);
            // Native C1 arms its 600s timer after sending. An unsolicited ACK1
            // can run before that point and cannot complete this handshake.
            if(!context.NativeChannelInformation)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,reply.Body),token);
                await RestoreSavedSettingsAsync(context,outcome.State,0,token);reply.SettingsSent=true;
            }
        }
        finally
        {
            if(entered)admission.Gate.Release();
            ReleaseAdmission(admission);
        }
    }
    private async ValueTask RestoreSavedSettingsAsync(RouteContext context,LocalAccountSnapshot state,ushort sequence,CancellationToken token)
    {
        if(context.Client110Bridge)
        {
            byte[] optionsBody=state.Client110GameOptions.Length==Client110PreferencePackets.GameOptionBytes
                &&state.Client110GameOptions.AsSpan().IndexOfAnyExcept((byte)0)>=0
                ?Client110PreferencePackets.RestoreGameOptions(state.Client110GameOptions.AsSpan(),state.QuickChat.First.AsSpan(),state.QuickChat.Second.AsSpan())
                :Client110PreferencePackets.EmptyGameOptions(state.QuickChat.First.AsSpan(),state.QuickChat.Second.AsSpan());
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Client110PreferencePackets.GameOptionsNoticeOpcode,sequence,optionsBody),token);
            await RestoreClient110HotkeysAsync(context,state,sequence,token);
            return;
        }
        if(!state.GameOptions.IsDefaultOrEmpty)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalGameOptionPackets.NotificationOpcode,sequence,
                LocalGameOptionPackets.Restore(state.GameOptions.AsSpan(),state.QuickChat.First.AsSpan(),state.QuickChat.Second.AsSpan())),token);
        if(!state.Hotkeys.IsDefaultOrEmpty)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalHotkeyPackets.NotificationOpcode,sequence,
                LocalHotkeyPackets.Restore(state.Hotkeys.AsSpan())),token);
    }
    private static async ValueTask RestoreClient110HotkeysAsync(RouteContext context,LocalAccountSnapshot state,ushort sequence,CancellationToken token)
    {
        var binding=state.Selected is {} selected ? state.KeyProfiles110.Characters.GetValueOrDefault(selected.Id) : null;
        var keys=state.Hotkeys.IsDefaultOrEmpty && binding!=null ? binding.Keys : state.Hotkeys;
        if(!keys.IsDefaultOrEmpty)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Client110PreferencePackets.HotkeyNoticeOpcode,sequence,
                Client110PreferencePackets.RestoreHotkeys(binding?.Layout??state.KeyProfiles110.Layout,keys.AsSpan())),token);
        if(state.Selected!=null && !state.KeyProfiles110.Characters.IsEmpty)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Client110PreferencePackets.CharacterHotkeyNoticeOpcode,sequence,
                Client110PreferencePackets.RestoreCharacterHotkeys(binding==null ? [] : binding.Keys.AsSpan())),token);
    }
    public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
    {
        if(transport!=TransportKind.Game)return;
        _loginReplies.Remove(session);
        // Keep the binding even when opening failed before a snapshot existed.
        // Taking it transfers its reference to this cleanup operation.
        var admission=TakeClosingAdmission(session);
        try {await store.ReleaseOwnerAsync(session.Id,CancellationToken.None);}
        catch(Exception error) when (error is LocalEntryPersistenceException or InvalidOperationException
            || error.GetType().FullName=="MySqlConnector.MySqlException")
        {
            // 断线释放租约遇到瞬态持久化故障时不再向上抛出导致 ConnectionFailed；
            // 下次登录的 PreparePriorityLoginAsync 会原子递增 epoch 接管该账号。
        }
        finally
        {
            if(admission!=null)
            {
                try
                {
                    await admission.Gate.WaitAsync();
                    try {if(admission.Active==session)admission.Active=null;}
                    finally {admission.Gate.Release();}
                }
                finally {ReleaseAdmission(admission);}
            }
        }
    }
    private AccountAdmission RegisterAdmission(GameSession session,string account)
    {
        lock(_admissionsSync)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            if(_sessionAdmissions.ContainsKey(session))throw new InvalidOperationException("Session admission is already registered.");
            if(!_admissions.TryGetValue(account,out var admission))
            {
                admission=new(account);
                _admissions.Add(account,admission);
            }
            _sessionAdmissions.Add(session,admission);
            // One reference belongs to opening and one to the connection until closing.
            admission.References+=2;
            return admission;
        }
    }
    private AccountAdmission? TakeClosingAdmission(GameSession session)
    {
        lock(_admissionsSync)
            return _sessionAdmissions.Remove(session,out var admission)?admission:null;
    }
    private void ReleaseAdmission(AccountAdmission admission)
    {
        bool retire;
        lock(_admissionsSync)
        {
            retire=--admission.References==0;
            if(retire)_admissions.Remove(admission.Account);
        }
        if(retire)admission.Gate.Dispose();
    }
    public static byte[] ReadChannelScript(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("External matching channel script is required",path);
        if(file.Length is <=0 or >65536)throw new InvalidDataException("Channel script exceeds bounded input size");
        string text=File.ReadAllText(path,new UTF8Encoding(false,true));
        int start=text.IndexOf("[server]",StringComparison.OrdinalIgnoreCase);
        if(start<0)throw new InvalidDataException("Channel script has no server section");
        var row=Regex.Match(text[start..],@"(?m)^\s*19\s+`[^`]*`\s+\d+\s+`[^`]*`[^\r\n]*");
        if(!row.Success)throw new InvalidDataException("Channel 19 is absent from the matching external script");
        string online=Regex.Replace(row.Value.Trim(),@"^(19\s+`[^`]*`\s+)\d+",m=>m.Groups[1].Value+"22");
        return LocalChannelCatalog.EncodeScript(text[..start]+"[server]\n0\n"+online+"\n[/server]\n");
    }
    public static LocalCharacterView View(LocalCharacter c) => View(c, c.Gameplay.Progression.Fatigue);
    internal static LocalCharacterView View(LocalCharacter c, ushort remainingFatigue)
    {
        var growth=c.Gameplay.Progression.Present(c.Level);
        var trainerBonus=c.Gameplay.Guild is {Id:>0} activeGuild && Client110GuildRuntimeBridge.GuildExtStore is {} guildExt
            ? guildExt.GetActiveTrainerStatBonus(activeGuild.Id,c.Id,DateTimeOffset.UtcNow)
            : Client110GuildTrainerStatBonus.Zero;
        return LocalSpecialAssetsModule.Decorate(c,new(c.Id,c.Name,c.Job,c.Level,c.Gameplay.Progression.GrowType,c.Created,Stats(c.Stats,trainerBonus),!LocalTutorialRules.Pending(c),
            checked((byte)c.Town),checked((byte)c.Area),c.X,c.Y,c.Direction,c.State,
            Experience:growth.Experience,
            FatigueUsed:c.Gameplay.Initialized?checked((ushort)(c.Gameplay.Progression.FatigueLimit-remainingFatigue)): (ushort)0,
            FatigueLimit:c.Gameplay.Progression.FatigueLimit,
            Weapon:c.Weapon is {} weapon ? new(weapon.TemplateId,weapon.QualitySeed,weapon.Durability) : null)
            {MasteryLevel=growth.MasteryLevel,MasteryExperience=growth.MasteryExperience,
                AttackTypes=Client110SkillsMailPackets.AttackTypes(c.Gameplay.CommandLocks.GetValueOrDefault().AsSpan()),
                ExpertJob=c.Gameplay.ExpertJob?.Job??0,ExpertExperience=c.Gameplay.ExpertJob?.Experience??0,
                BuffSkill=c.Gameplay.BuffRegistration is {Skill:>0} buff&&c.Gameplay.Skills.Any(s=>s.Id==buff.Skill&&s.Level>0)?buff.Skill:(ushort)0,
                CloneTitleId=LocalTitleBookRules.Display(c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                Worn=c.Worn.Select(LocalAssetsModule.EquipmentView).ToArray(),EquipmentSlotMask=(byte)(LocalEquipmentSlotRules.UnlockMask(c.Gameplay.Quests)|(c.Gameplay.AuraSkinUnlocked?8:0)|(c.Gameplay.PetSkinUnlocked?32:0)),
                RenamePending=LocalCharacterRenameRules.State(c).Pending,PurchasedRename=LocalCharacterRenameRules.State(c).PendingSource==LocalCharacterRenameRules.PurchaseSource,
                Guild=c.Gameplay.Guild is {} guild?new(guild.Id,guild.Name,guild.Mark):null,
                PersonalPowerWarPoints=checked((uint)c.Stats.Values.GetValueOrDefault(LocalGuildGrowthRules.PowerWarStat))});
    }
    // An award larger than the remainder in the new level crossed at least one threshold.
    internal static bool CrossedMasteryLevel(LocalCharacterView view,uint award)
        =>view.MasteryLevel>0&&award>view.MasteryExperience;

    internal static bool CrossedMasteryLevel(LocalCharacter character,ulong award)
    {
        if(award==0||character.Gameplay.Progression.ExperiencePresentation is not {} policy
            ||character.Level<policy.MaximumLevel)
            return false;
        ulong after=character.Gameplay.Progression.Experience;
        ulong before=after>award?after-award:0;
        return policy.Project(character.Level,after).MasteryLevel>policy.Project(character.Level,before).MasteryLevel;
    }

    public static byte[] CharacterState(LocalCharacter character)
    {
        var progress=character.Gameplay.Progression;var view=progress.Present(character.Level);
        return LocalDungeonPackets.Loaded(character.Level,view.Experience,progress.Sp,progress.Tp,view.MasteryLevel,view.MasteryExperience);
    }
    private static byte[] Stats(LocalCharacterStats s,Client110GuildTrainerStatBonus trainerBonus=default)
    {
        long statAdd=trainerBonus.AllStats;
        long speedAdd=trainerBonus.SpeedPercent*10L;
        static ushort AddU16(long v,long add)=>checked((ushort)Math.Clamp(v+add,0,ushort.MaxValue));
        static uint AddU32(long v,long add)=>checked((uint)Math.Clamp(v+add,0,uint.MaxValue));
        return LocalEntryPackets.Stats(new LocalStatsView(checked((uint)s.Get("hp_max")),checked((uint)s.Get("mp_max")),
            AddU16(s.Get("strength"),statAdd),AddU16(s.Get("vitality"),statAdd),AddU16(s.Get("intelligence"),statAdd),AddU16(s.Get("spirit"),statAdd),
            checked((short)s.Get("fire_resistance")),checked((short)s.Get("water_resistance")),checked((short)s.Get("dark_resistance")),checked((short)s.Get("light_resistance")),
            checked((uint)s.Get("inventory_limit")),checked((ushort)s.Get("hp_regen_speed")),checked((ushort)s.Get("mp_regen_speed")),AddU32(s.Get("move_speed"),speedAdd),
            AddU16(s.Get("attack_speed"),speedAdd),AddU16(s.Get("cast_speed"),speedAdd),checked((ushort)s.Get("hit_recovery")),checked((ushort)s.Get("jump_power")),checked((uint)s.Get("weight"))));
    }
    private sealed class Handler(LocalEntryModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Transport==TransportKind.Game&&packet.Opcode==1)
            {
                // Transport admission already authenticated the account. Retain
                // legacy C1 as bounded opaque input; it grants no identity/owner.
                LocalEntryPackets.ValidateTransportLoginEnvelope(packet.Body);
                if(!module._loginReplies.TryGetValue(context.Session,out var reply))
                    throw new ProtocolException("Login request has no admitted connection");
                var effect=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
                if(effect.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat} current
                    ||current.State.Account!=context.AuthenticatedAccount)
                    throw new ProtocolException("Login request account owner is retired");
                if(!reply.SettingsSent&&context.Client110Bridge)
                {
                    // 110CN 切进军团/团本频道时，客户端会在 ACK1 处理器内 (0x143f5c050 -> 0x14041ede0 -> 0x1411a9ab0)
                    // 同步校验 EventManager::isOpenEvent(776/621/642 等)；若 N108 晚于 ACK1 到达，客户端会直接弹窗“今日无法进入。”(0x5f73b38)并阻断 C4。
                    // 因此必须在发送 ACK1 之前下发全天候团本/军团/变换器 N108 开关。
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                        Client110FestivalItemsPackets.EventVisibilityOpcode,packet.Sequence,
                        Client110FestivalItemsPackets.EventVisibility108(Client110FateTown.OpenEventIds(
                            LocalContentPhaseRules.FilterEvents(module._contentPhase,Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds),context.Client110Fate))),token);
                }
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,packet.Sequence,reply.Body),token);
                if(!reply.SettingsSent)
                {
                    await module.RestoreSavedSettingsAsync(context,current.State,packet.Sequence,token);
                    reply.SettingsSent=true;
                }
                await context.RecordResultAsync("LocalLoginHandshakeAcknowledged","Bound transport identity; C1 timer reply; no readmission");
                return new("LocalLoginHandshakeAcknowledged");
            }
            if(packet.Transport==TransportKind.Game&&packet.Opcode==LocalAradDailyModule.Claim)
                return await LocalAradDailyModule.HandleAsync(packet,context,module._adventureDirectory??LocalAdventureDirectory.Empty,token);
            if(packet.Transport==TransportKind.Game&&packet.Opcode is LocalAdventurePackets.ProfileRequest or LocalAdventurePackets.CreateName or LocalAdventurePackets.CheckName or LocalAdventurePackets.Candidates or LocalAdventurePackets.Register or LocalAdventurePackets.Remove or LocalAdventurePackets.SelectChallenge)
                return await LocalAdventureModule.HandleAsync(packet,context,module._adventureDirectory??LocalAdventureDirectory.Empty,token);
            if(packet.Transport==TransportKind.Game&&packet.Opcode==LocalRosterLayoutPackets.Opcode)
                return await LocalRosterLayoutModule.HandleAsync(packet,context,token);
            if(packet.Transport==TransportKind.Game&&packet.Opcode is 1417 or 498)
                return await LocalClientPreferenceModule.HandleAsync(packet,context,token);
            if(packet.Transport==TransportKind.Channel)return await Channel(packet,context,token);
            SessionCommand command;
            byte requestedServer = 0;
            switch(packet.Opcode)
            {
                case 13: command=new LocalPartyLeaveCommand(LocalPartyPackets.ReadLeave(packet.Body));break;
                case 15: command=new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));break;
                case LocalDungeonPackets.OperationHopeSelectOpcode:
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalOperationHopeSelectCommand();break;
                case 16:
                    var dungeon=RequestParser.Enter(packet.Body);
                    command=new LocalDungeonEnterCommand(dungeon.Dungeon,context.Client110Bridge?Client110DungeonModule.SupportedOptions110(dungeon):LocalDungeonPackets.SupportedOptions(dungeon),dungeon.QuestHint)
                        {Difficulty=dungeon.Difficulty,ChallengeStage=dungeon.Field5,ClassicHellRequested=context.Client110Bridge&&Client110DungeonModule.ClassicHellMarker110(dungeon)};break;
                case 37: LocalDungeonPackets.ReadLoaded(packet.Body);command=new LocalDungeonLoadedCommand();break;
                case 191: var control=LocalDungeonPackets.ReadSceneControl(packet.Body);command=new LocalDungeonSceneControlCommand(control.State,control.Kind);break;
                case 45: var destination=LocalDungeonPackets.ReadMove(packet.Body);command=new LocalDungeonMoveCommand(destination.X,destination.Y){Layer=destination.Layer,Sequence=packet.Sequence};break;
                case 8:
                    if(context.Client110Bridge && packet.Body.Length==3 && packet.Body[2] is not (2 or 3))
                    {
                        ushort rawTarget=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Body);
                        return new("Client110CharacterRequestIgnored",$"target={rawTarget}; mode={packet.Body[2]}");
                    }
                    var characterRequest=LocalEntryPackets.ReadCharacterRequest(packet.Body);
                    if(characterRequest.Mode==3)return await LocalCharacterInfoModule.HandleAsync(context,characterRequest.Target,token);
                    command=new LocalListCommand();break;
                case 679:
                    if(context.Client110Bridge)Client110EntryPackets.ReadEmptyRosterProbeRequest(packet.Body);
                    else LocalEntryPackets.ReadEmptyRosterProbeRequest(packet.Body);
                    command=new LocalEmptyRosterProbeCommand();break;
                case 684:
                    if(!context.Client110Bridge)return new("UnsupportedOpcode","PENDING; no reply sent");
                    command=new LocalNameCheckCommand(Client110EntryPackets.ReadNameCheckRequest(packet.Body));break;
                case 692: command=new LocalNameCheckCommand(LocalEntryPackets.ReadNameRequest(packet.Body));break;
                case 5:
                    var create=context.Client110Bridge
                        ?Client110EntryPackets.ReadCreateRequest(packet.Body)
                        :LocalEntryPackets.ReadCreateRequest(packet.Body);
                    bool supportedCreate=context.Client110Bridge
                        ?Client110EntryPackets.IsSupportedCreateOptions(create.Job,create.Options)
                        :LocalEntryPackets.IsSupportedCreateOptions(create.Job,create.Options);
                    if(!supportedCreate)
                    {
                        await context.RecordResultAsync("PENDING_CreateOptions",Convert.ToHexString(create.Options));
                        await Reply(5,FailureBody(18));return new("PENDING","Unconfirmed create options rejected; no state/database change");
                    }
                    byte createGrow=context.Client110Bridge
                        ?Client110EntryPackets.ReadCreateGrowType(create.Job,create.Options)
                        :LocalEntryPackets.ReadCreateGrowType(create.Job,create.Options);
                    command=new LocalCreateCommand(create.Job,create.Name,createGrow,CompleteOpening:context.Client110Bridge);break;
                case Client110EntryPackets.ServerCharacterListRequestOpcode when context.Client110Bridge:
                    requestedServer = Client110EntryPackets.ReadServerCharacterListRequest(packet.Body);
                    command = new LocalServerCharacterListCommand(requestedServer == Client110ChannelDirectoryPackets.DefaultServerGroup);
                    break;
                case 6 when context.Client110Bridge:
                    var deletion = Client110EntryPackets.ReadDeleteRequest(packet.Body);
                    command = new LocalDeleteCharacterCommand(deletion.Index, deletion.Confirmation);
                    break;
                case 4: command=new LocalSelectCommand(LocalEntryPackets.ReadSelectRequest(packet.Body).Index);break;
                case 143:
                    var bootstrap=LocalEntryPackets.ReadBootstrapRequest(packet.Body);
                    command=bootstrap.CompletesOpening
                        &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} opening&&LocalTutorialRules.Pending(opening)
                        ?new LocalTutorialCompleteCommand():new LocalTownSyncCommand(BootstrapOnly:true);break;
                case 120: LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalTownSyncCommand();break;
                case 63: LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalAccountInfoCommand();break;
                case LocalHotkeyPackets.SaveOpcode:
                    if(context.Client110Bridge)
                    {
                        var keys110=Client110PreferencePackets.ReadHotkeySave(packet.Body);
                        command=new LocalSaveHotkeysCommand([..keys110.Data]){PerCharacter=keys110.PerCharacter,Layout110=keys110.Layout};
                    }
                    else command=new LocalSaveHotkeysCommand(LocalHotkeyPackets.ReadSave(packet.Body));
                    break;
                case LocalGameOptionPackets.SaveOpcode:
                    if(context.Client110Bridge)
                    {
                        var options506=Client110PreferencePackets.ReadGameOptionsSave(packet.Body);
                        // Reject all-zero snapshots (e.g. probe placeholders) so they never wipe client FPS/display defaults via N173.
                        if(options506.AsSpan().IndexOfAnyExcept((byte)0)<0)
                        {
                            var snapshot=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                            if(snapshot is null||!LocalEntryRules.Owns(snapshot,context.Session.Id)||snapshot.Phase==LocalEntryPhase.Exited)
                                throw new ProtocolException("110CN game options save requires an authenticated session");
                            return new("Client110GameOptionsIgnored","All-zero game options snapshot ignored");
                        }
                        command=new LocalSaveClient110GameOptionsCommand([..options506]);break;
                    }
                    command=new LocalSaveGameOptionsCommand(LocalGameOptionPackets.ReadSave(packet.Body));break;
                case LocalQuickChatPackets.SaveOpcode:
                    if(context.Client110Bridge)
                    {
                        var chat110=Client110PreferencePackets.ReadQuickChatSave(packet.Body);
                        command=new LocalSaveQuickChatCommand(chat110.Block,[..chat110.Data]);
                    }
                    else
                    {
                        var chat=LocalQuickChatPackets.ReadSave(packet.Body);
                        command=new LocalSaveQuickChatCommand(chat.Block,chat.Data);
                    }
                    break;
                case LocalDuelEntryPackets.ChannelInfoOpcode:
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalDuelChannelInfoCommand();break;
                case 1715:
                    var ping=LocalEntryPackets.ReadPingRequest(packet.Body);
                    var heartbeat=await LocalFatigueItemModule.HeartbeatAsync(context,context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id,token);
                    await Reply(1715,LocalEntryPackets.PingAccepted(ping.Tick));
                    if(!context.Client110Bridge)await LocalFatigueItemModule.ProjectRefreshAsync(heartbeat,context,packet.Sequence,token);
                    return new("LocalPing");
                case 35:
                    var position=LocalEntryPackets.ReadPositionRequest(packet.Body);
                    command=new LocalPositionCommand(position.X,position.Y,position.GridDirection,position.Speed)
                        {SkipTransientPersistence=context.Client110Bridge&&position.GridDirection!=5};break;
                case LocalEntryPackets.TownChangeOpcode:
                    var townChange=context.Client110Bridge
                        ?Client110EntryPackets.ReadTownChangeRequest(packet.Body)
                        :LocalEntryPackets.ReadTownChangeRequest(packet.Body);
                    if(context.Client110Bridge && Client110FateTown.IsCampTravel(townChange))
                    {
                        if(Client110FateTown.Travel(townChange,packet.Body,context.Client110Fate) is not {} travel)
                        {
                            await Reply(LocalEntryPackets.TownChangeOpcode,Client110EntryPackets.TownChangeRejected(
                                townChange.Town,townChange.Town==uint.MaxValue&&townChange.Area==byte.MaxValue?uint.MaxValue:townChange.Area));
                            return new("LocalEntryRejected","Invalid activity town request");
                        }
                        command=travel;
                        break;
                    }
                    // The native NPC confirmation uses a recognized U32 tail.
                    // Its unsupported lobby transfer belongs to the owner's
                    // existing business refusal; unknown extended forms do not.
                    var movingKind=context.Session.Snapshot.Get<LocalChannelState>()?.Kind;
                    if(!context.Client110Bridge
                        &&(movingKind is LocalChannelKind.Oculus or LocalChannelKind.SpecialLobby||movingKind is {} raidKind&&LocalRaidLobbyRules.TryGetType(raidKind,out _))
                        &&townChange.CanonicalTargetNpcId==0&&townChange.OpaqueTail.AsSpan().IndexOfAnyExcept((byte)0)>=0)
                        throw new ProtocolException("Special lobby transfer requires the native zero extended fields");
                    command=new LocalTownChangeCommand(townChange.Town,townChange.Area,townChange.X,townChange.Y,
                        townChange.Direction,townChange.PreviousTown,townChange.PreviousArea)
                        {
                            TransitionKind=townChange.CanonicalSeriaWarpKind,
                            TargetNpcId=townChange.CanonicalTargetNpcId,
                            Client110WarpGateButton=context.Client110Bridge
                                &&packet.Body.Length==Client110EntryPackets.TownChangeRequestBytes
                                &&packet.Body[23]==0
                                &&townChange.CanonicalSeriaWarpKind==5
                        };break;
                case LocalEntryPackets.RoomReturnOpcode:
                    LocalEntryPackets.ReadRoomReturnRequest(packet.Body);command=new LocalRoomReturnCommand();break;
                case LocalEntryPackets.MotionOpcode:
                    var motion=LocalEntryPackets.ReadMotionRequest(packet.Body);
                    command=new LocalMotionCommand(motion.X,motion.Y,motion.GridDirection,motion.Speed,
                        motion.VisualState,motion.StateParameter)
                        {SkipTransientPersistence=context.Client110Bridge&&motion.GridDirection!=5};break;
                case 7: LocalEntryPackets.ReadEmptyRequest(packet.Body);command=new LocalReturnCommand();break;
                case 3: command=new LocalExitCommand(LocalEntryPackets.ReadExitRequest(packet.Body).Reason);break;
                case LocalEntryPackets.QuestAcceptOpcode:
                    command=new LocalRejectQuestCommand(LocalEntryPackets.ReadQuestAcceptRequest(packet.Body).QuestId);break;
                default:throw new ProtocolException("Unregistered local entry opcode");
            }
            var previousOptions=context.Client110Bridge && command is LocalSaveClient110GameOptionsCommand
                ? context.Session.Snapshot.Get<LocalAccountSnapshot>() : null;
            bool deferredQuickChat=(command is LocalSaveGameOptionsCommand
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {GameOptions.IsDefaultOrEmpty:true,QuickChat.HasSavedBlock:true})
                ||(command is LocalSaveClient110GameOptionsCommand
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Client110GameOptions.IsDefaultOrEmpty:true,QuickChat.HasSavedBlock:true});
            GameSession.CommandTiming? townTiming = command is LocalTownChangeCommand or LocalRoomReturnCommand ? new() : null;
            var result=await context.Session.SubmitAsync(command,townTiming,token);
            if(result.Outcome is LocalPartyLeaveOutcome leave)
            {
                await Reply(13,LocalPartyPackets.LeaveReply(leave.Accepted));
                if(!leave.Accepted&&!IsLateClient110PartyLeave(context,((LocalPartyLeaveCommand)command).Raw,leave.Account))
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    "当前无法退出队伍，请先结束挑战、返回城镇并等待加载完成。"));
                if(leave.Accepted&&leave.PartyIndex is {} index)
                    await Notice(9,context.Client110Bridge
                        ?LocalOculusModule.PartyRemove(context,index)
                        :LocalPartyPackets.Remove(index,0,context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0));
                if(leave.Accepted&&leave.Channel?.Position is {} point)
                {
                    var actor=View(leave.Account.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                        X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
                    await Notice(23,AreaBody(actor));await Notice(24,TownBody(actor));
                }
                await context.RecordResultAsync("LocalPartyLeave"+leave.Status,leave.Reason);
                return new("LocalPartyLeave"+leave.Status,leave.Reason);
            }
            if(result.Outcome is LocalTutorialOutcome tutorial)
            {
                if(!tutorial.Completed)throw new ProtocolException("Tutorial completion rejected: "+tutorial.Reason);
                await Reply(143,LocalEntryPackets.BootstrapAccepted());
                await LocalTutorialModule.ProjectCompletionAsync(tutorial,context,packet.Sequence,token);
                await context.RecordResultAsync("LocalTutorialCompleted","Opening completion saved; UI=NOT_OBSERVED");
                return new("LocalTutorialCompleted");
            }
            if(result.Outcome is LocalDungeonOutcome dungeonOutcome)
                return await LocalDungeonFlow.SendAsync(packet,dungeonOutcome,context,token);
            var outcome=(LocalEntryOutcome)result.Outcome!;
            if (command is LocalServerCharacterListCommand serverList)
            {
                if (outcome.Status == LocalEntryStatus.ServerCharacterList)
                {
                    Client110ServerCharacterRow[] rows = serverList.LocalServer
                        ? outcome.State.Characters.Select(character => new Client110ServerCharacterRow(character.Name, character.Level,
                            character.Job, character.Gameplay.Progression.GrowType)).ToArray()
                        : [];
                    await Notice(Client110EntryPackets.ServerCharacterListNoticeOpcode,
                        Client110EntryPackets.ServerCharacterList(requestedServer, rows));
                }
                else if (outcome.Status == LocalEntryStatus.LeaseLost)
                    throw new ProtocolException("Server character list account lease was lost");
                return new("LocalEntry" + outcome.Status, outcome.FailurePhase);
            }
            if (command is LocalDeleteCharacterCommand && outcome.Status is LocalEntryStatus.Invalid or
                LocalEntryStatus.InvalidPhase or LocalEntryStatus.DeleteBlocked or LocalEntryStatus.PersistenceFailure)
            {
                await Reply(6, Client110EntryPackets.Failure(2));
                return new("LocalEntry" + outcome.Status, outcome.FailurePhase);
            }
            // C2S35 is a fire-and-forget position/motion save. The native client
            // sends a final one after C7 returns to the roster, where no selected
            // character exists. Drop it instead of retiring the connection.
            if(packet.Opcode==35&&outcome.Status==LocalEntryStatus.InvalidPhase&&outcome.State.Selected is null)
            {
                await context.RecordResultAsync("LocalEntryPositionIgnored","C2S35 after roster return has no selected character; connection retained");
                return new("LocalEntryPositionIgnored");
            }
            // C120 and C143 can trail C7. Only ignore validated town syncs on the owning roster.
            if(context.Client110Bridge&&command is LocalTownSyncCommand
                &&outcome.Status==LocalEntryStatus.InvalidPhase
                &&outcome.State is {Phase:LocalEntryPhase.CharacterList,Selected:null}
                &&LocalEntryRules.Owns(outcome.State,context.Session.Id))
            {
                await context.RecordResultAsync("LocalEntryRosterSyncIgnored",$"C{packet.Opcode} with no selected character");
                return new("LocalEntryRosterSyncIgnored");
            }
            // Native lobby motion has no ACK. A valid report can arrive while the
            // previous room is closing or outside the new lobby's bounds.
            if(outcome.Status is LocalEntryStatus.InvalidPhase or LocalEntryStatus.Invalid
                &&outcome.State.Selected is not null
                &&(command is LocalPositionCommand||command is LocalMotionCommand movement&&LocalTownRules.ValidMotion(movement))
                &&context.Session.Snapshot.Get<LocalChannelState>() is {} lobby
                &&(LocalRaidLobbyRules.TryGetType(lobby.Kind,out _)||lobby.Kind is LocalChannelKind.SpecialLobby or LocalChannelKind.Oculus))
                return new("LocalEntryLobbyMovementIgnored",outcome.Status.ToString());
            // 110CN 客户端 C623(0x477f910)/C35 将有符号整型坐标低16位无符号截断发送。
            // 贴城镇左/上边界门框退出选图器(C132)的瞬间可能上报轻微负坐标(如 -4 -> 65532 > short.MaxValue)；
            // 仅在 110CN 桥接普通城镇频道静默忽略该瞬态越界坐标，不覆盖持久位置、不抛 ProtocolException，且由外层解除 TownRecovery 屏障。
            if(context.Client110Bridge
                &&outcome.Status==LocalEntryStatus.Invalid
                &&outcome.State.Selected is not null
                &&(context.Session.Snapshot.Get<LocalChannelState>()?.Kind is null or LocalChannelKind.Town)
                &&(command is LocalPositionCommand posOut&&(posOut.X>short.MaxValue||posOut.Y>short.MaxValue)
                    ||command is LocalMotionCommand movOut&&LocalTownRules.ValidMotion(movOut)&&(movOut.X>short.MaxValue||movOut.Y>short.MaxValue)))
                return new("LocalEntryTownBoundaryMovementIgnored",outcome.Status.ToString());
            var channelPos=context.Session.Snapshot.Get<LocalChannelState>()?.Position;
            var evidence = new
            {outcome.Status,outcome.FailurePhase,outcome.State.Account,outcome.State.Epoch,outcome.State.Phase,
                ExitOption=command is LocalExitCommand exitRequest?(byte?)exitRequest.Option:null,Character=outcome.State.Selected?.Id,
                CharacterRevision=outcome.State.Selected?.Revision,X=outcome.State.Selected?.X,Y=outcome.State.Selected?.Y,
                Town=outcome.State.Selected?.Town,Area=outcome.State.Selected?.Area,Direction=outcome.State.Selected?.Direction,
                ChannelTown=channelPos?.Town,ChannelArea=channelPos?.Area,
                RequestedX=command is LocalPositionCommand rp?(ushort?)rp.X:command is LocalMotionCommand rm?rm.X:command is LocalTownChangeCommand rtc?(ushort?)rtc.X:null,
                RequestedY=command is LocalPositionCommand rp2?(ushort?)rp2.Y:command is LocalMotionCommand rm2?rm2.Y:command is LocalTownChangeCommand rtc2?(ushort?)rtc2.Y:null,
                RequestedTown=command is LocalTownChangeCommand rtc3?(ushort?)rtc3.Town:null,
                RequestedArea=command is LocalTownChangeCommand rtc4?(ushort?)rtc4.Area:null,
                TransitionKind=command is LocalTownChangeCommand rtc5?(byte?)rtc5.TransitionKind:null,
                TargetNpcId=command is LocalTownChangeCommand rtc6?(uint?)rtc6.TargetNpcId:null};
            string detail;
            if (townTiming is null) detail = System.Text.Json.JsonSerializer.Serialize(evidence);
            else
            {
                var townEvidence = System.Text.Json.JsonSerializer.SerializeToNode(evidence)!.AsObject();
                townEvidence["TownTiming"] = System.Text.Json.JsonSerializer.SerializeToNode(townTiming);
                detail = townEvidence.ToJsonString();
            }
            await context.RecordResultAsync("LocalEntry"+outcome.Status,detail);
            if(packet.Opcode==LocalEntryPackets.RoomReturnOpcode
                && outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
            {
                // Fixed fae explicitly rejects1418 with legacy00/00. Only a
                // confirmed business rejection uses it; lease/storage/unknown
                // commit failures keep the existing retirement/fault path.
                await Reply(LocalEntryPackets.RoomReturnOpcode,FailureBody(0));
                return new("LocalEntryRejected",outcome.Status.ToString());
            }
            if(packet.Opcode==4&&outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.OculusSelectionUnavailable or LocalEntryStatus.SpecialLobbyUnavailable or LocalEntryStatus.RaidSelectionUnavailable)
            {
                await Reply(4,FailureBody(0));
                return new(outcome.Status==LocalEntryStatus.Invalid?"LocalEntryInvalid":"LocalEntryOculusSelectionUnavailable");
            }
            if(packet.Opcode is 35 or LocalEntryPackets.MotionOpcode
                && outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase)
                return new("LocalEntry"+outcome.Status,outcome.FailurePhase);
            if(packet.Opcode==LocalEntryPackets.TownChangeOpcode
                && outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
            {
                var rejected=(LocalTownChangeCommand)command;
                uint rejectedArea=rejected.Town==uint.MaxValue&&rejected.Area==byte.MaxValue?uint.MaxValue:rejected.Area;
                await Reply(LocalEntryPackets.TownChangeOpcode,context.Client110Bridge
                    ?Client110EntryPackets.TownChangeRejected(rejected.Town,rejectedArea)
                    :LocalEntryPackets.TownChangeRejected(rejected.Town,rejected.Area));
                if(!string.IsNullOrWhiteSpace(outcome.RejectionNotice))
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.RejectionNotice));
                return new("LocalEntryRejected",outcome.Status.ToString());
            }
            if(outcome.Status is LocalEntryStatus.LeaseLost or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
                throw new ProtocolException("Local entry session/phase rejected: "+outcome.Status);
            if(outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.NameTaken or LocalEntryStatus.CapacityReached
                or LocalEntryStatus.JobUnavailable or LocalEntryStatus.PersistenceFailure)
            {
                if(packet.Opcode is not (5 or 684 or 692))throw new ProtocolException("No confirmed wire failure envelope for this local entry rejection: "+outcome.Status);
                byte code=outcome.Status==LocalEntryStatus.PersistenceFailure ? (byte)2
                    : packet.Opcode is 684 or 692 ? (byte)(outcome.Status==LocalEntryStatus.NameTaken?20:23)
                    : (byte)(outcome.Status==LocalEntryStatus.CapacityReached?4:18);
                await Reply(packet.Opcode,FailureBody(code));return new("LocalEntry"+outcome.Status,outcome.FailurePhase);
            }
            var state=outcome.State;
            switch(outcome.Status)
            {
                case LocalEntryStatus.OptionsSaved:
                    // N173 cannot safely restore chat without the user's own
                    // options block. First C197 resolves a previously deferred restore.
                    if(!context.Client110Bridge&&deferredQuickChat&&state.GameOptions.Length==372)
                        await Notice(LocalGameOptionPackets.NotificationOpcode,LocalGameOptionPackets.Restore(state.GameOptions.AsSpan(),
                            state.QuickChat.First.AsSpan(),state.QuickChat.Second.AsSpan()));
                    else if(context.Client110Bridge&&deferredQuickChat&&state.Client110GameOptions.Length==Client110PreferencePackets.GameOptionBytes
                        &&state.Client110GameOptions.AsSpan().IndexOfAnyExcept((byte)0)>=0)
                        await Notice(Client110PreferencePackets.GameOptionsNoticeOpcode,Client110PreferencePackets.RestoreGameOptions(
                            state.Client110GameOptions.AsSpan(),state.QuickChat.First.AsSpan(),state.QuickChat.Second.AsSpan()));
                    if(previousOptions?.Selected is {} prior && state.Selected is {} actor && prior.Id==actor.Id)
                    {
                        byte grow=actor.Gameplay.Progression.GrowType;
                        byte flags=Client110PreferencePackets.GrowthEffectFlags(state.Client110GameOptions.AsSpan(),grow);
                        if(flags!=Client110PreferencePackets.GrowthEffectFlags(previousOptions.Client110GameOptions.AsSpan(),grow))
                        {
                            byte[] body=Client110PreferencePackets.GrowthEffectNotice(actor.Id,flags);
                            await Notice(Client110PreferencePackets.GrowthEffectNoticeOpcode,body);
                            LocalTownAppearance.PublishGrowthEffect(context,actor.Id,body);
                        }
                    }
                    break;
                case LocalEntryStatus.List:
                    await Roster();
                    if(module._adventureDirectory!=null)
                    {
                        if(context.Client110Bridge)
                            await Notice(LocalAdventurePackets.NameNotice,LocalAdventurePackets.AccountName110(state.Adventure.Name));
                        else if(state.Adventure.Name==null)
                            await Notice(LocalAdventurePackets.NameNotice,LocalAdventurePackets.AccountName(null));
                    }
                    break;
                case LocalEntryStatus.EmptyRosterProbeRejected: await Reply(679,FailureBody(0));break;
                case LocalEntryStatus.NameAvailable: await Reply(packet.Opcode,LocalEntryPackets.Ack());break;
                case LocalEntryStatus.Created:
                    var created=state.Characters.Single(c=>string.Equals(c.Name,((LocalCreateCommand)command).Name,StringComparison.Ordinal));
                    var createdView=View(created);
                    await Reply(5,context.Client110Bridge?Client110EntryPackets.CreateAccepted(createdView):LocalEntryPackets.CreateAccepted(createdView));await Roster();break;
                case LocalEntryStatus.Deleted:
                    await Reply(6, Client110EntryPackets.DeleteAccepted(((LocalDeleteCharacterCommand)command).DisplayIndex));
                    await Roster();
                    break;
                case LocalEntryStatus.Selected:
                    var selectNow=DateTimeOffset.UtcNow;
                    if(state.Selected is {Gameplay.Initialized:true} loginCharacter
                        &&(loginCharacter.Gameplay.Progression.FatigueDay<LocalProgressionRules.DayKey(selectNow)
                            ||loginCharacter.Gameplay.Progression.FatigueLimit!=LocalPremiumRules.EffectiveFatigueLimit(state.Premium,selectNow)))
                        state=(await LocalFatigueItemModule.HeartbeatAsync(context,loginCharacter.Id,token)).State;
                    var selected=View(state.Selected!);
                    var selectedChannel=context.Session.Snapshot.Get<LocalChannelState>();
                    uint initialTown=selectedChannel?.Kind switch
                    {LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel=>10U,LocalChannelKind.Oculus=>81U,
                        LocalChannelKind.Anton=>19U,LocalChannelKind.Luke=>32U,LocalChannelKind.Fiendwar=>57U,
                        LocalChannelKind.Prey=>59U,LocalChannelKind.Siroco or LocalChannelKind.SirocoGuide=>83U,LocalChannelKind.Ozma or LocalChannelKind.OzmaGuide=>98U,
                        LocalChannelKind.SpecialLobby=>LocalSpecialChannelRules.Find(selectedChannel.SpecialChannelId)!.Town,
                        // Completed31 immediately opens town UI inside ACK4.
                        // Its area lookup needs the selected resource-backed town before C120.
                        _=>state.Selected!.Gameplay.Tutorial is {Completed:true}?selected.Town:0U};
                    ulong conqRem=initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,selectNow);
                    ulong skillRem=initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.SkillMaster,selectNow);
                    ulong blackDiamondRem=initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.BlackDiamond,selectNow);
                    ulong growthRem=initialTown==10?0:LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.Growth,selectNow);
                    ulong crystalRem=LocalPremiumRules.Remaining(state.Premium,LocalPremiumRules.Crystal,selectNow);
                    bool nativeOpen=state.Selected!.Gameplay.Tutorial is not null;
                    var qNotifs=state.Selected.Gameplay.QuestNotifications??[];
                    await Reply(4,context.Client110Bridge
                        ?Client110EntryPackets.Select(selected,initialTown,conqRem,skillRem,crystalRem,nativeOpen,qNotifs,growthRem,blackDiamondRem)
                        :LocalEntryPackets.Select(selected,initialTown,conqRem,skillRem,crystalRem,nativeOpen,qNotifs));
                    await Notice(1378,context.Client110Bridge?Client110EntryPackets.ConvenienceWarpgateReset():LocalEntryPackets.Level(selected));
                    if(context.Client110Bridge&&selected.TutorialDone)
                    {
                        byte[] completedGuides=Client110EntryPackets.AllGuidesCompleted();
                        await Notice(Client110EntryPackets.GuideCharacterCompletedNoticeOpcode,completedGuides);
                        await Notice(Client110EntryPackets.GuideAccountNotifiedNoticeOpcode,completedGuides);
                    }
                    if(context.Client110Bridge)
                    {
                        var selectedGameplay=state.Selected!.Gameplay;
                        await Notice(Client110PreferencePackets.StoryDigestInfoOpcode,
                            Client110PreferencePackets.StoryDigestInfo(selectedGameplay.StoryDigestLevel??0));
                        await Notice(Client110PreferencePackets.SynopsisTableInfoOpcode,
                            Client110PreferencePackets.SynopsisTableInfo(selectedGameplay.ReadSynopses??[]));
                        await Notice(Client110PreferencePackets.GrowthGuideUiInfoNoticeOpcode,
                            Client110PreferencePackets.GrowthGuideUiInfo(selectedGameplay.GrowthGuideWeaponSelection??0));
                    }
                    break;
                case LocalEntryStatus.DuelLoading:
                    await Sync();var duel=DuelView();
                    await Notice(SceneIndexOpcode(),LocalEntryPackets.SceneIndexInitialize());
                    await Notice(2,LocalActorProjection.Mode0(context,duel));
                    if(context.Client110Bridge&&state.Selected!.Gameplay.Initialized)
                        await Client110AssetsSkillsModule.ProjectSkillsAsync(context,packet.Sequence,state.Selected!,token);
                    await Notice(2,LocalActorProjection.Mode1(context,duel));
                    if(!context.Client110Bridge)foreach(var row in LocalSpecialAssetsModule.RuneRefresh(state.Selected!))await Notice(row.Opcode,row.Body);
                    await Notice(LocalEntryPackets.SceneCompleteOpcode,context.Client110Bridge?Client110EntryPackets.SceneComplete():LocalDuelEntryPackets.SceneComplete());
                    if(!context.Client110Bridge)await Notice(LocalEntryPackets.ActorDisplayOpcode,LocalActorProjection.ActorDisplayRemove(context,duel,context.NativePartyNotices));
                    await Notice(22,PositionBody(duel));await Notice(23,AreaBody(duel));
                    await Wallet();await Notice(24,TownBody(duel));
                    if(!context.Client110Bridge)await Notice(41,LocalDuelEntryPackets.EmptyRooms());
                    await context.RecordResultAsync("DuelProjectionSent",$"channel={context.ChannelId}; UI=NOT_OBSERVED");break;
                // Native actor mode3 is an inspect response and opens personal info.
                // Use the ordinary full actor update for ready-time synchronization.
                case LocalEntryStatus.DuelReady:
                    await Sync();await Notice(2,LocalActorProjection.Mode1(context,DuelView(),full:true));
                    if(!context.Client110Bridge)foreach(var row in LocalSpecialAssetsModule.RuneRefresh(state.Selected!))await Notice(row.Opcode,row.Body);
                    break;
                case LocalEntryStatus.SpecialLobbyLoading:
                case LocalEntryStatus.OculusLoading:
                case LocalEntryStatus.OculusEntered:
                case LocalEntryStatus.RaidLoading:
                case LocalEntryStatus.RaidEntered:
                case LocalEntryStatus.TownLoading:
                case LocalEntryStatus.TownEntered:
                    await Sync();var loading=outcome.Status==LocalEntryStatus.SpecialLobbyLoading?SpecialView()
                        :outcome.Status is LocalEntryStatus.RaidLoading or LocalEntryStatus.RaidEntered?RaidView()
                        :outcome.Status is LocalEntryStatus.OculusLoading or LocalEntryStatus.OculusEntered?OculusView():View(state.Selected!);
                    await Notice(SceneIndexOpcode(),LocalEntryPackets.SceneIndexInitialize());
                    await Notice(2,LocalActorProjection.Mode0(context,loading));
                    // 110CN N2 Mode1 (0x4305140) 对本机角色跳过内嵌技能树，本机技能只认 N19 (0x3feaeb0)。
                    // 必须在 N2 Mode1 穿戴槽位 12 武器之前先下发 N376 + N19，否则剑魂/剑帝(光剑)、武神(拳套)、
                    // 缪斯(仙乐弓)、旅人(玄机弓)等需要武器精通被动的职业在解析 Mode1 时查不到被动技能，进城即自动发 C19 脱武器；
                    // 同时也继续满足 N19 严格早于 N124 (RecalcArmorMastery 防具精通防标红)。
                    if(context.Client110Bridge&&state.Selected!.Gameplay.Initialized)
                        await Client110AssetsSkillsModule.ProjectSkillsAsync(context,packet.Sequence,state.Selected!,token);
                    await Notice(2,LocalActorProjection.Mode1(context,loading,
                        full:outcome.Status is LocalEntryStatus.TownEntered or LocalEntryStatus.OculusEntered or LocalEntryStatus.SpecialLobbyLoading or LocalEntryStatus.RaidEntered));
                    if(context.Client110Bridge)
                    {
                        await Notice(Client110EntryPackets.CargoNoticeOpcode,Client110EntryPackets.EmptyCargo(2,8));
                        await Notice(Client110EntryPackets.CargoNoticeOpcode,Client110EntryPackets.EmptyCargo(0x31,LocalCashCargoRules.Client110ExtendedOpeningCapacity));
                        // 必须在 N124 (SceneCompleteOpcode, 客户端 0x144001550 -> 0x144002251) 之前送达，
                        // 否则客户端收到 N124 时 StoryDigestMgr[+0x8c] 仍为 0，必弹出「前情回顾」窗口并重发 C1438。
                        var selectedGameplay=state.Selected!.Gameplay;
                        await Notice(Client110PreferencePackets.CinematicBitmapOpcode,
                            Client110PreferencePackets.CinematicBitmap(selectedGameplay.SkippedCinematics??[]));
                        await Notice(Client110PreferencePackets.StoryDigestInfoOpcode,
                            Client110PreferencePackets.StoryDigestInfo(selectedGameplay.StoryDigestLevel??0));
                        await Notice(Client110PreferencePackets.SynopsisTableInfoOpcode,
                            Client110PreferencePackets.SynopsisTableInfo(selectedGameplay.ReadSynopses??[]));
                        await Notice(Client110PreferencePackets.GrowthGuideUiInfoNoticeOpcode,
                            Client110PreferencePackets.GrowthGuideUiInfo(selectedGameplay.GrowthGuideWeaponSelection??0));
                        var dnlTutorials=BuildDungeonAndLifeTutorials(selectedGameplay,loading.TutorialDone);
                        if(dnlTutorials.Count>0)
                            await Notice(Client110PreferencePackets.DungeonAndLifeNpcStateNoticeOpcode,
                                Client110PreferencePackets.DungeonAndLifeTutorialStates(dnlTutorials));
                    }
                    if(!context.Client110Bridge)foreach(var row in LocalSpecialAssetsModule.RuneRefresh(state.Selected!))await Notice(row.Opcode,row.Body);
                    await Notice(LocalEntryPackets.SceneCompleteOpcode,SceneCompleteBody());
                    // Native town initialization already registers the local
                    // solo actor. N9 is an actual party membership operation.
                    if(!context.Client110Bridge&&!context.NativePartyNotices)await Notice(LocalEntryPackets.ActorDisplayOpcode,
                        LocalActorProjection.ActorDisplayRemove(context,loading,false));
                    if(outcome.Status==LocalEntryStatus.TownLoading&&LocalTutorialRules.Pending(state.Selected!))
                    {await Wallet();break;} // N124 starts native C15/C16; keep the initial projections complete.
                    await Notice(120,LocalEntryPackets.TownScene());
                    await Notice(22,PositionBody(loading));await Notice(23,AreaBody(loading));
                    await Wallet();
                    await Notice(24,TownBody(loading));
                    if(outcome.Status==LocalEntryStatus.RaidEntered)await RaidList();
                    if(!context.Client110Bridge&&outcome.Status==LocalEntryStatus.SpecialLobbyLoading&&context.ChannelId is not (54 or 66))
                        await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("当前频道已开放大厅，副本玩法正在完善中。"));
                    await context.RecordResultAsync(outcome.Status is LocalEntryStatus.RaidLoading or LocalEntryStatus.RaidEntered?"RaidLobbyProjectionSent"
                        :outcome.Status is LocalEntryStatus.OculusLoading or LocalEntryStatus.OculusEntered?"OculusProjectionSent":"TownProjectionSent",
                        outcome.Status is LocalEntryStatus.TownEntered or LocalEntryStatus.OculusEntered or LocalEntryStatus.RaidEntered?"Completed native opening admitted by single C120; UI=NOT_OBSERVED"
                            :"Awaiting subsequent client synchronization; UI=NOT_OBSERVED");break;
                case LocalEntryStatus.SpecialLobbyReady:
                case LocalEntryStatus.OculusReady:
                case LocalEntryStatus.RaidReady:
                case LocalEntryStatus.TownReady:
                    await Sync();await Notice(2,LocalActorProjection.Mode1(context,outcome.Status==LocalEntryStatus.SpecialLobbyReady?SpecialView()
                        :outcome.Status==LocalEntryStatus.RaidReady?RaidView():outcome.Status==LocalEntryStatus.OculusReady?OculusView():View(state.Selected!),full:true));
                    if(!context.Client110Bridge)foreach(var row in LocalSpecialAssetsModule.RuneRefresh(state.Selected!))await Notice(row.Opcode,row.Body);
                    if(outcome.Status==LocalEntryStatus.RaidReady)await RaidList();
                    await context.RecordResultAsync("TownSynchronizationConfirmed","Native visual loading barrier PENDING; UI=NOT_OBSERVED");break;
                case LocalEntryStatus.AlreadyTownReady:
                case LocalEntryStatus.TownSyncIgnored:await Sync();break;
                case LocalEntryStatus.AccountInfo:
                    await Reply(63,LocalEntryPackets.Ack());
                    await Wallet();break;
                case LocalEntryStatus.DuelChannelInfo:
                    await Reply(LocalDuelEntryPackets.ChannelInfoOpcode,LocalDuelEntryPackets.ChannelInfo());break;
                case LocalEntryStatus.DuelChannelInfoUnavailable:
                    await Reply(LocalDuelEntryPackets.ChannelInfoOpcode,LocalDuelEntryPackets.Unavailable());break;
                case LocalEntryStatus.Returned:
                    await Reply(7,context.Client110Bridge?Client110EntryPackets.ReturnAccepted():LocalEntryPackets.Ack());await Roster();break;
                case LocalEntryStatus.Exited:await Reply(3,LocalEntryPackets.ExitAccepted());break;
                case LocalEntryStatus.PendingQuestRejected:
                    // Fixed fae rejection and captured op31 failure are 00 00
                    // on wire; the existing launcher expands error U8 to U16.
                    await Reply(LocalEntryPackets.QuestAcceptOpcode,FailureBody(0));
                    await context.RecordResultAsync("PENDING_QuestRejected",$"quest={((LocalRejectQuestCommand)command).QuestId}; not accepted; no state/database change");break;
                case LocalEntryStatus.PositionSaved:break; // Native C2S35 has no class1 ACK.
                case LocalEntryStatus.RaidBoardingObserved: // Shared delivery sends the authoritative deck scene once.
                case LocalEntryStatus.RaidMovementObserved:break;
                case LocalEntryStatus.RaidAreaChanged:
                    var raidArea=RaidView();await Notice(LocalEntryPackets.AreaOpcode,AreaBody(raidArea));
                    await Notice(LocalEntryPackets.TownOpcode,TownBody(raidArea));break;
                case LocalEntryStatus.TownArrivalObserved:
                    await Notice(22,PositionBody(context.Session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus?OculusView():View(state.Selected!)));break;
                case LocalEntryStatus.SpecialLobbyMovement:break;
                case LocalEntryStatus.SpecialLobbyArrival:await Notice(22,PositionBody(SpecialView()));break;
                case LocalEntryStatus.SpecialLobbyAreaChanged:
                    var specialArea=SpecialView();
                    await Notice(LocalEntryPackets.AreaOpcode,AreaBody(specialArea));
                    await Notice(LocalEntryPackets.TownOpcode,TownBody(specialArea));break;
                case LocalEntryStatus.DuelMovementObserved:break; // Same silent35/623 contract; session projection only.
                case LocalEntryStatus.OculusMovementObserved:break; // Channel position only; no native movement ACK.
                case LocalEntryStatus.OculusAreaChanged:
                    var oculusArea=OculusView();
                    await Notice(LocalEntryPackets.AreaOpcode,AreaBody(oculusArea));
                    await Notice(LocalEntryPackets.TownOpcode,TownBody(oculusArea));break;
                case LocalEntryStatus.DuelArcadeEntrance:
                case LocalEntryStatus.DuelAreaChanged:
                    var arcadeEntrance=DuelView();
                    await Notice(LocalEntryPackets.AreaOpcode,AreaBody(arcadeEntrance));
                    await Notice(LocalEntryPackets.TownOpcode,TownBody(arcadeEntrance));break;
                case LocalEntryStatus.TutorialPositionObserved:
                case LocalEntryStatus.DungeonMotionObserved:break; // Loading/dungeon reports must not overwrite the durable town return point.
                case LocalEntryStatus.MotionSaved:break; // Fixed fae623 has no gameplay reply.
                case LocalEntryStatus.TownAreaChanged:
                case LocalEntryStatus.TownAreaReplay:
                    var town=View(state.Selected!);
                    await Notice(LocalEntryPackets.AreaOpcode,AreaBody(town));
                    await Notice(LocalEntryPackets.TownOpcode,TownBody(town));break;
                case LocalEntryStatus.RoomReturned:
                case LocalEntryStatus.RoomReturnReplay:
                    var returned=View(state.Selected!);
                    await Reply(LocalEntryPackets.RoomReturnOpcode,LocalEntryPackets.RoomReturnAccepted());
                    await Notice(LocalEntryPackets.AreaOpcode,AreaBody(returned));
                    await Notice(LocalEntryPackets.TownOpcode,TownBody(returned));break;
            }
            // 特殊大厅和决斗场保持 Selected。首次场景可能只有一次同步，后续 Ready
            // 会重发完整角色。C120/C143 在同一会话内串行，每次选角各阶段只恢复一次。
            if(context.Client110Bridge && outcome.Status is (LocalEntryStatus.SpecialLobbyLoading or LocalEntryStatus.SpecialLobbyReady
                or LocalEntryStatus.DuelLoading or LocalEntryStatus.DuelReady)
                && outcome.Channel is {} lobbyChannel && module._loginReplies.TryGetValue(context.Session,out var login))
            {
                var stamp=(lobbyChannel.SelectionGeneration,outcome.Status);
                if(login.LastLobbyHotkeys!=stamp)
                {
                    await RestoreClient110HotkeysAsync(context,state,packet.Sequence,token);
                    login.LastLobbyHotkeys=stamp;
                }
            }
            // The client can rebuild its hotkey tables while creating the selected
            // character/scene. Restore committed account settings after that projection,
            // including the native opening that completes in a single synchronization.
            if(outcome.Status is LocalEntryStatus.TownReady or LocalEntryStatus.TownEntered
                or LocalEntryStatus.OculusReady or LocalEntryStatus.OculusEntered
                or LocalEntryStatus.RaidReady or LocalEntryStatus.RaidEntered)
            {
                await module.RestoreSavedSettingsAsync(context,state,packet.Sequence,token);
                if(context.Client110Bridge)
                {
                    var now110=DateTimeOffset.UtcNow;
                    if(state.Adventure.LastLoginDay!=LocalAradDailyRules.Day(now110))
                    {
                        var loginEffect=await context.Session.SubmitAsync(new LocalAdventureLoginCommand(now110),token);
                        if(loginEffect.Outcome is LocalAdventureOutcome {Error:0} loginOutcome)
                            state=loginOutcome.Account;
                    }
                    if(module._adventureDirectory!=null)
                        await Notice(LocalAdventurePackets.NameNotice,LocalAdventurePackets.AccountName110(state.Adventure.Name));
                    await Client110AccountFlagModule.SynchronizeTown110Async(context,state,packet.Sequence,token,directory:module._adventureDirectory);
                    if(state.Phase==LocalEntryPhase.TownReady&&state.Selected is {} selected110&&!LocalTutorialRules.Pending(selected110)
                        &&module._adventureDirectory!=null&&(state.Adventure.Name!=null||module._aradConquestEntry110!=null)
                        &&module._adventureDirectory.DailyAradTokens!=0)
                    {
                        await Notice(LocalAradDailyModule.AccountNotice,LocalAradDailyModule.AccountBody(state.Adventure.Arad,DateTimeOffset.UtcNow));
                        if(module._aradConquestEntry110!=null)await Notice(1969,module._aradConquestEntry110);
                    }
                }
                else if(module._adventureDirectory!=null)
                    await LocalAdventureModule.SynchronizeAsync(context,state,module._adventureDirectory,packet.Sequence,token,module._aradConquestEntry);
            }
            if(outcome.Status is LocalEntryStatus.PositionSaved or LocalEntryStatus.TownArrivalObserved
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.DungeonCheckpoint is not null)
            {
                bool discardOnly=context.Client110Bridge&&!module._client110AutoResumeOrdinaryDungeon;
                var recovered=await context.Session.SubmitAsync(new LocalDungeonResumeCommand(DiscardOnly:discardOnly),token);
                if(!discardOnly&&recovered.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryResumed} resumed)
                {
                    if(context.Client110Bridge)
                        await Client110DungeonModule.SendRecoveredEntryAsync(resumed,context,packet.Sequence,token);
                    else
                        await LocalDungeonFlow.SendRecoveredEntryAsync(resumed,context,packet.Sequence,token);
                }
                else if(recovered.Outcome is LocalDungeonOutcome rejected)
                    await context.RecordResultAsync(discardOnly?"OrdinaryDungeonCheckpointDiscarded":"OrdinaryDungeonRecoveryDeferred",rejected.Reason);
            }
            return new("LocalEntry"+outcome.Status);
            ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,body),token);
            ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
            byte[] FailureBody(byte code)=>context.Client110Bridge?Client110EntryPackets.Failure(code):LocalEntryPackets.Failure(code);
            ushort SceneIndexOpcode()=>context.Client110Bridge?Client110EntryPackets.SceneIndexInitializeOpcode:LocalEntryPackets.SceneIndexInitializeOpcode;
            byte[] SceneCompleteBody()=>context.Client110Bridge?Client110EntryPackets.SceneComplete():LocalEntryPackets.SceneComplete();
            byte[] PositionBody(LocalCharacterView v)=>context.Client110Bridge?Client110EntryPackets.Position(v):LocalEntryPackets.Position(v);
            byte[] AreaBody(LocalCharacterView v)=>context.Client110Bridge?Client110EntryPackets.Area(v):LocalEntryPackets.Area(v);
            byte[] TownBody(LocalCharacterView v)=>context.Client110Bridge?Client110EntryPackets.Town(v):LocalEntryPackets.Town(v);
            async ValueTask Roster()
            {
                var showcase=LocalRosterLayoutRules.ShowcasePositions(state.Characters);
                var currentAssets=context.Client110Bridge?context.Session.Snapshot.Get<LocalAssetsSnapshot>():null;
                IReadOnlyDictionary<ushort,uint>? rosterWeaponSkins=null;
                if(context.Client110Bridge && state.Characters.Length>0 && LocalActorProjection.Client110RosterWeaponSkinsResolver is {} weaponSkinResolver)
                {
                    try
                    {
                        rosterWeaponSkins=await weaponSkinResolver(state.Account,state.Characters.Select(c=>c.Id).ToArray(),token);
                    }
                    catch(OperationCanceledException) { throw; }
                    catch
                    {
                        rosterWeaponSkins=null;
                    }
                }
                var views=state.Characters.Select(c=>
                {
                    var view=View(c) with {ShowcasePosition=showcase[c.Id]};
                    if(context.Client110Bridge)
                    {
                        uint fame=view.Fame;
                        if(fame==0)
                        {
                            var charAssets=currentAssets is not null && currentAssets.CharacterId==c.Id ? currentAssets : null;
                            fame=LocalActorProjection.ResolveClient110Fame(state,c,charAssets);
                        }
                        uint weaponSkin=rosterWeaponSkins is not null && rosterWeaponSkins.TryGetValue(c.Id,out uint ws) ? ws : view.WeaponSkinId;
                        view=view with {Fame=fame,WeaponSkinId=weaponSkin};
                    }
                    return view;
                }).ToArray();
                byte capacity=LocalCharacterSlots.Capacity(state.Premium);
                await Notice(2,context.Client110Bridge
                    ?Client110EntryPackets.Roster(views,capacity)
                    :LocalEntryPackets.Roster(views,capacity));
            }
            ValueTask Wallet()=>Notice(53,LocalEntryPackets.AccountWallet(state.Cera));
            ValueTask Sync()=>Reply(packet.Opcode,packet.Opcode==143
                ?LocalEntryPackets.BootstrapAccepted()
                :context.Client110Bridge?Client110EntryPackets.SyncAccepted():LocalEntryPackets.SyncAccepted());
            async ValueTask RaidList()
            {
                var refreshed=await context.Session.SubmitAsync(new LocalRaidRefreshCommand(),token);
                if(refreshed.Outcome is not LocalRaidOutcome {Result:LocalRaidStatus.List} raidList)
                    throw new ProtocolException("Raid directory owner was retired");
                await LocalRaidModule.SendListAsync(raidList,context,packet.Sequence,token);
                await Notice(LocalRaidPackets.SearchReadyOpcode,[0]);
                if(context.Client110Bridge
                    &&context.Session.Snapshot.Get<LocalChannelState>() is {Kind:var raidKind}
                    &&LocalRaidLobbyRules.TryGetType(raidKind,out byte raidType))
                {
                    await Notice(Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode,
                        Client110LegionPreBakalPackets.Notice1434SingleRaid(raidType));
                }
            }
            LocalCharacterView RaidView()
            {
                var actor=View(state.Selected!);var channel=context.Session.Snapshot.Get<LocalChannelState>();
                if(channel is not {Position:{} point}||!LocalRaidLobbyRules.TryGetType(channel.Kind,out _))
                    throw new ProtocolException("Raid lobby has no current resource position");
                return actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
            }
            LocalCharacterView DuelView()
            {
                var channel=context.Session.Snapshot.Get<LocalChannelState>() ?? throw new ProtocolException("Duel channel identity is absent");
                var spawn=channel.Position ?? LocalDuelEntryRules.Spawn(channel.Kind);
                return View(LocalSkillBuilds.Display(state.Selected!,LocalSkillBuilds.IsDuel(channel))) with {Town=checked((byte)spawn.Town),Area=checked((byte)spawn.Area),
                    X=spawn.X,Y=spawn.Y,Direction=spawn.Direction,AreaState=0};
            }
            LocalCharacterView SpecialView()
            {
                var point=context.Session.Snapshot.Get<LocalChannelState>()?.Position
                    ??throw new ProtocolException("Special lobby position is absent");
                return View(state.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
            }
            LocalCharacterView OculusView()
            {
                var channel=context.Session.Snapshot.Get<LocalChannelState>();
                if(channel is not {Kind:LocalChannelKind.Oculus,Position:{} point})
                    throw new ProtocolException("Oculus channel position is absent");
                return View(state.Selected!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
            }
        }
        private async ValueTask<RouteResult> Channel(WirePacket p,RouteContext context,CancellationToken token)
        {
            int length=p.Opcode switch {11=>32,9=>0,17=>24,_=>-1};
            if(p.Body.Length!=length)throw new ProtocolException("Channel request boundary mismatch");
            string key=DateTime.UtcNow.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"000006";
            var result=await context.Session.SubmitAsync(new ChannelHandshakeCommand(checked((byte)p.Opcode),key),token);
            var outcome=(ChannelHandshakeOutcome)result.Outcome!;
            if(!outcome.Accepted)throw new ProtocolException("Channel opcode/stage mismatch");
            byte opcode;byte[] body;
            if(p.Opcode==11)
            {opcode=12;var raw=new byte[36];Encoding.ASCII.GetBytes(outcome.State.Key).CopyTo(raw,4);body=raw;}
            else if(p.Opcode==9)
            {
                opcode=10;
                byte[] script=module._channels?.ChannelScriptFor(context.Client110Bridge)
                    ??(context.Client110Bridge?RewriteServerGroup(module._channelScript,Client110ChannelDirectoryPackets.DefaultServerGroup):module._channelScript);
                body=ChannelProtection.Protect(script,outcome.State.Key);
            }
            else
            {
                opcode=18;
                byte[] directory=module._channels?.Directory(id=>module._channelPort(id),context.AdvertisedAddress,context.Client110Bridge)
                    ??(context.Client110Bridge
                        ?Client110ChannelDirectoryPackets.Directory([new(19,checked((uint)module._gamePort()))],context.AdvertisedAddress)
                        :ChannelDirectoryPackets.Directory([new(19,checked((uint)module._gamePort()))],context.AdvertisedAddress));
                body=ChannelProtection.Protect(directory,outcome.State.Key);
            }
            await context.SendAsync(PacketCodec.EncodeChannel(PacketDirection.ServerToClient,opcode,body),token);
            return new("ChannelHandshake","Confirmed AES→zlib outgoing order; directory uses actual bound Next game port");
        }
        private static byte[] RewriteServerGroup(byte[] script,uint group)
        {
            byte[] from=Encoding.ASCII.GetBytes("[server]\n0\n");
            int idx=script.AsSpan().IndexOf(from);
            if(idx<0)return script;
            byte[] to=Encoding.ASCII.GetBytes($"[server]\n{group}\n");
            var output=new byte[script.Length-from.Length+to.Length];
            script.AsSpan(0,idx).CopyTo(output);
            to.CopyTo(output.AsSpan(idx));
            script.AsSpan(idx+from.Length).CopyTo(output.AsSpan(idx+to.Length));
            return output;
        }
    }
    private static IReadOnlyDictionary<uint,byte> BuildDungeonAndLifeTutorials(LocalGameplayProfile gameplay,bool tutorialDone)
    {
        var saved=gameplay.DungeonAndLifeTutorials;
        if(!tutorialDone)
            return saved is {Count:>0}?saved:System.Collections.Immutable.ImmutableDictionary<uint,byte>.Empty;
        if(saved is null||saved.Count==0)
            return new Dictionary<uint,byte>{[Client110PreferencePackets.DungeonAndLifeOpeningTutorialId]=1};
        if(saved.TryGetValue(Client110PreferencePackets.DungeonAndLifeOpeningTutorialId,out byte step)&&step>0)
            return saved;
        return saved.SetItem(Client110PreferencePackets.DungeonAndLifeOpeningTutorialId,1);
    }
}
