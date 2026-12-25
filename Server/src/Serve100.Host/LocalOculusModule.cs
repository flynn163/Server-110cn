using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native Oculus party commands. A party is not a committed dungeon
/// admission, and its start animation never grants entry or reward eligibility.</summary>
public static class LocalOculusModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalOculusCatalog catalog)
    {
        foreach(var route in inner)yield return route;
        foreach(ushort opcode in new ushort[]{12,1735,1736})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(catalog));
    }
    private sealed class Handler(ILocalOculusCatalog catalog):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==12)
            {
                var create=context.Client110Bridge
                    ?Client110PartyPackets.ReadCreate110(packet.Body)
                    :LocalPartyCreatePackets.Read(packet.Body);
                if(create.SemiRaidType!=6)
                {
                    bool ordinarySupported=context.Client110Bridge
                        ?create.SemiRaidType!=6
                        :context.NativePartyNotices&&create.SemiRaidType==0&&create.SemiRaidMode==0;
                    var ordinary=await context.Session.SubmitAsync(new LocalOrdinaryPartyCreateCommand(create.KindRaw,create.TitleStyle,
                        create.TitleBytes.ToImmutableArray(),create.Capacity,create.Difficulty,create.DetailRaw8,create.OptionsRaw,
                        ordinarySupported)
                        {Dungeon=create.Dungeon,DetailRaw6=create.DetailRaw6},token);
                    var party=ordinary.Outcome as LocalOrdinaryPartyOutcome??throw new ProtocolException("Unexpected ordinary party owner result");
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,12,packet.Sequence,
                        party.Accepted?LocalOculusPackets.CommandAccepted():LocalOculusPackets.CommandRejected()),token);
                    if(party.Accepted)
                    {
                        var state=party.Party!;
                        var view=new LocalOculusPartySelfView(9999,state.Character,PartyChannelGroup(context),
                            context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,state.Character,
                            state.Dungeon,state.Difficulty,state.TitleStyle,0,0,new(0,0,0),
                            new(state.KindRaw,0,state.Capacity,state.DetailRaw6,state.DetailRaw8,0,0,0,0,0,0,0,0,0,0),
                            new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0)) {TitleBytes=state.TitleBytes.ToArray()};
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,9,packet.Sequence,
                            context.Client110Bridge?Client110PartyPackets.Self110(view):LocalPartyPackets.Self(view)),token);
                    }
                    else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,488,packet.Sequence,
                        LocalServerNoticePackets.Announcement("当前无法创建或修改普通队伍，请返回普通城镇，结束挑战并检查队伍设置后重试。")),token);
                    return new("LocalOrdinaryParty"+party.Status,party.Reason);
                }
                bool supported=create.TitleStyle==0&&create.Dungeon==0&&create.Difficulty==5
                    &&create.DetailRaw6==0&&create.DetailRaw8==0&&create.SemiRaidType==6
                    &&create.Capacity==(create.SemiRaidMode is 2 or 6?1:4);
                command=new LocalOculusCreateCommand(create.SemiRaidMode,create.KindRaw,
                    create.TitleBytes.ToImmutableArray(),create.OptionsRaw,supported);
            }
            else if(packet.Opcode==1736){LocalOculusPackets.ReadStart(packet.Body);command=new LocalOculusStartCommand();}
            else{LocalOculusPackets.ReadFail(packet.Body);command=new LocalOculusFailCommand();}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalOculusOutcome??throw new ProtocolException("Oculus owner returned an unexpected result");
            await SendAsync(outcome,catalog,context,packet.Sequence,packet.Opcode,token);
            return new("LocalOculus"+outcome.Result,outcome.Reason);
        }
    }

    public static async ValueTask SendRetreatAsync(LocalOculusOutcome outcome,RouteContext context,ushort sequence,byte option,CancellationToken token)
    {
        bool preview=outcome.Result==LocalOculusStatus.ChoicePreview;
        bool accepted=preview||outcome.Result is LocalOculusStatus.Retreated or LocalOculusStatus.RetreatReplay;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,72,sequence,
            accepted?LocalDungeonSettlementPackets.Exit(preview?(byte)2:(byte)1,2):LocalDungeonSettlementPackets.ExitRejected(option)),token);
        if(outcome.Result==LocalOculusStatus.Retreated)await Lobby(outcome,context,sequence,token);
        await context.RecordResultAsync("LocalOculus"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,outcome.Party?.PartyId,outcome.Party?.Scenes?.Generation,ClientUI="NOT_OBSERVED"}));
    }

    // The connection clock uses the same projection and existing serialized
    // send path as a native request, without manufacturing a client ACK.
    public static async ValueTask SendAsync(LocalOculusOutcome outcome,ILocalOculusCatalog catalog,RouteContext context,
        ushort sequence,ushort? requestOpcode,CancellationToken token)
    {
        if(outcome.Result==LocalOculusStatus.ClockIgnored)return;
        if(requestOpcode is {} request)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,request,sequence,
                outcome.Result==LocalOculusStatus.Rejected?LocalOculusPackets.CommandRejected():LocalOculusPackets.CommandAccepted()),token);
        // The common failure envelope releases the pending native command but
        // error0 has no useful explanation. Use the existing native UI503 notice;
        // never expose an arbitrary ledger/resource exception as player text.
        if(outcome.Result==LocalOculusStatus.Rejected&&requestOpcode is 12 or 1736)
            await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(RejectionText(outcome,catalog)));
        if(outcome.Result is LocalOculusStatus.Created or LocalOculusStatus.CreateReplay)
        {
            var party=outcome.Party!;
            // This fixed branch has one actual self member. Identity0/0 is
            // the same pair used by the current local N2 actor projection.
            // Raw3 is the native slot-loop bound, not the actual member count.
            // Title style0 deliberately uses the proven fixed-title branch;
            // the original requested title remains in the owner state.
            var view=new LocalOculusPartySelfView(9999,party.PartyIndex,PartyChannelGroup(context),
                context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,party.CharacterId,0,5,0,6,party.Mode,
                new(0,0,0),new(0,0,party.Mode is 2 or 6?(byte)1:(byte)4,0,0,0,0,0,0,0,0,0,0,0,0),
                new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            byte[] partyBody=context.Client110Bridge
                ?Client110PartyPackets.Self110(view)
                :context.NativePartyNotices?LocalOculusPackets.PartySelf(view):LocalOculusPackets.PartySelfLauncher(view);
            await Notice(9,partyBody);
            if(context.Client110Bridge)
            {
                LocalOculusEntryCounts? counts=outcome.Counts;
                if(counts is null&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} snapAssets
                    &&snapAssets.BelongsTo(outcome.Account))
                {
                    try
                    {
                        var read=LocalOculusEntryRules.Read(snapAssets,DateTimeOffset.UtcNow);
                        bool unlimited=catalog.Get(party.Mode)?.Rules.UnlimitedChallenges==true;
                        counts=unlimited?read with {UnlimitedChallenges=true}:read;
                    }
                    catch(InvalidDataException) { }
                }
                if(counts is {} createdCounts)
                    await Notice(LocalOculusPackets.CountersOpcode,EntryCounters(createdCounts));
            }
        }
        else if(outcome.Result is LocalOculusStatus.StartArmed or LocalOculusStatus.Failed or LocalOculusStatus.TimedOut or LocalOculusStatus.RitualUpdated)
        {
            var mode=catalog.Get(outcome.Party!.Mode)??throw new ProtocolException("Oculus mode disappeared after owner publication");
            bool failed=outcome.Result is LocalOculusStatus.Failed or LocalOculusStatus.TimedOut;
            var coins=outcome.Party.Coins??LocalOculusCoinRules.Start(mode);
            await Notice(1771,LocalOculusPackets.State(outcome.Result==LocalOculusStatus.StartArmed?1U:failed?5U:2U,
                failed?2U:0U,outcome.Party.PrayerProgress,coins.Total,coins.Used,0));
            if(context.Client110Bridge&&outcome.Counts is {} endCounts)
                await Notice(LocalOculusPackets.CountersOpcode,EntryCounters(endCounts));
            if(outcome.LobbyPoint is not null)
            {
                await Lobby(outcome,context,sequence,token);
            }
        }
        else if((outcome.Result is LocalOculusStatus.Retreated or LocalOculusStatus.RetreatReplay)&&outcome.LobbyPoint is not null)
            await Lobby(outcome,context,sequence,token);
        await context.RecordResultAsync("LocalOculus"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,Character=outcome.Account.Selected?.Id,outcome.Party?.PartyId,outcome.Party?.Mode,
            Members=outcome.Party?.Members.Length,Phase=outcome.Party?.Phase.ToString(),outcome.Party?.PrayerProgress,
            outcome.Counts,ClientUI="NOT_OBSERVED"}));
        async ValueTask Notice(ushort opcode,byte[] body)=>await context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }

    private static string RejectionText(LocalOculusOutcome outcome,ILocalOculusCatalog catalog)=>outcome.Reason switch
    {
        "Insufficient fatigue for Oculus entry"=>outcome.Party is {} party&&catalog.Get(party.Mode) is {} mode
            ?$"疲劳值不足，进入洞察之眼需要{mode.Rules.NeedFatigue}点疲劳。":"疲劳值不足，无法开始洞察之眼任务。",
        "Oculus shared daily or weekly entry limit is exhausted"=>"洞察之眼的每日或每周入场次数已用尽。",
        "The account already bound four Oculus guide characters this week"=>"本周洞察之眼引导模式已绑定四个角色，请使用已绑定角色挑战。",
        "No current Oculus party"=>"请先创建洞察之眼队伍。",
        "Oculus start requires its unchanged prepared waiting area"=>"请进入当前队伍的等候室后再开始任务。",
        "Oculus party does not have the resource-required real members"=>"队伍状态或人数不符合当前模式的入场要求。",
        "Oculus party requires a selected character"=>"请先选择角色再创建洞察之眼队伍。",
        "Oculus party requires the qualified current character in its ready channel lobby"=>"角色不满足洞察之眼的频道或入场条件。",
        "Unsupported Oculus creation options or unavailable prepared mode"=>"当前洞察之眼模式或建队选项不可用。",
        "Oculus parties can only be created at the prepared recruiting point"=>"请在洞察之眼招募区域创建队伍。",
        "A different Oculus party is already active"=>"已有其他洞察之眼队伍，请先退出当前队伍。",
        "Reconnect before creating another Oculus party"=>"请重新登录后再创建洞察之眼队伍。",
        _=>"洞察之眼当前无法执行该操作，请稍后重试。"
    };

    public static byte[] RunningState(LocalOculusState party)
    {
        var coins=party.Coins??throw new ProtocolException("Oculus running state lacks committed revival counters");
        return LocalOculusPackets.State(2,0,party.PrayerProgress,coins.Total,coins.Used,0);
    }

    public static byte[] EntryCounters(LocalOculusEntryCounts counts)
    {
        // The official policy shares the known mode0/2/6 entry ledger. Native
        // 025CF920/025CF8E0 read daily/weekly used by mode, not remaining.
        var daily=new sbyte[7];var weekly=new sbyte[7];
        foreach(int mode in new[]{0,2,6})
        {
            daily[mode]=counts.UnlimitedChallenges?(sbyte)0:checked((sbyte)counts.DailyUsed);
            weekly[mode]=counts.UnlimitedChallenges?(sbyte)0:checked((sbyte)counts.WeeklyUsed);
        }
        // 025C9E4E zeroes RBP;025C9F43 zeroes manager+3DE..3E5.
        // Preserve that initial raw group and tail. Their gameplay meaning is
        // unresolved; neither is populated from the special-card claim ledger.
        return LocalOculusPackets.Counters(daily,weekly,new sbyte[7],0);
    }

    public static byte[]? NamedDeathRooms(LocalDungeonCombatOutcome outcome,LocalOculusState? currentParty=null)
    {
        var run=outcome.Run;
        // A replay has no state changes. Its already-published party comes from
        // the same serial session snapshot, rather than a new death mutation.
        var projectedParty=outcome.Oculus??currentParty;
        if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay)
            ||outcome.PassiveObjectCode is not null||run.Phase!=LocalDungeonPhase.Ready
            ||projectedParty is not {Mode:2 or 6,Phase:LocalOculusPhase.Running,Layout:not null} party
            ||run.Room is not {} room||!run.DeadActors.Contains(outcome.Actor))return null;
        int index=outcome.Actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length)return null;
        // The owner has already committed this exact actor death. Refresh the
        // complete layout only for a defeated named cell in the current room;
        // ordinary kills and old-room replays do not reschedule the map.
        bool named=LocalOculusLayoutRules.Status(party,run).Any(status=>status.Defeated
            &&status.Cell.Position.X==room.X&&status.Cell.Position.Y==room.Y
            &&status.Cell.Monster==room.Monsters[index].Code);
        return named?Rooms(party,run):null;
    }

    public static byte[] Rooms(LocalOculusState party,LocalDungeonState run)
    {
        var layout=party.Layout??throw new ProtocolException("Oculus snapshot lacks its committed layout");
        var views=Enumerable.Repeat(new LocalOculusRoomView(0,0,0),60).ToArray();
        foreach(var status in LocalOculusLayoutRules.Status(party,run))
        {
            var cell=status.Cell;
            byte raw=cell.Kind switch
            {
                LocalOculusCellKind.GrimSeeker=>1,LocalOculusCellKind.Imposter=>2,
                LocalOculusCellKind.Kaiju=>3,LocalOculusCellKind.Soryun=>4,LocalOculusCellKind.Stairs=>5,
                _=>throw new ProtocolException("Unsupported Oculus layout cell")
            };
            if(status.Defeated&&cell.Monster!=layout.RescueMonster)raw=0;
            views[cell.Position.Y*10+cell.Position.X]=new(raw,cell.Monster,status.Defeated?(byte)1:(byte)0);
        }
        return LocalOculusPackets.Rooms(views);
    }

    public static byte[] PartyRemove(RouteContext context,ushort partyIndex)
    {
        byte group=PartyChannelGroup(context);
        byte channel=context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0;
        return context.Client110Bridge
            ?Client110PartyPackets.Remove110(partyIndex,group,channel)
            :LocalPartyPackets.Remove(partyIndex,group,channel);
    }

    public static async ValueTask SendEntry110Async(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,
        bool acknowledgeEntry,CancellationToken token,bool sendPreparationN27=false)
    {
        var selected=outcome.Account.Selected??throw new ProtocolException("110CN Oculus entry lacks a committed character");
        var definition=outcome.Run.Definition??throw new ProtocolException("110CN Oculus entry lacks a committed definition");
        var room=outcome.Run.Room??definition.Start;
        var actor=LocalEntryModule.View(selected);
        var ctx110=context.Client110Bridge?context:context with {Client110Bridge=true};
        var wireRun=new LocalDungeonWireRun(definition.Id,definition.MazeIndex,definition.BossX,definition.BossY,
            room.X,room.Y,room.MapId,outcome.Run.Seed,
            room.Monsters.Where(m=>!m.WatcherIntruder).Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)
            {AiScriptIndex=m.AiScriptIndex,NativeSpawnIndex=m.NativeSpawnIndex,HellPhase=m.HellPhase}).ToArray(),
            LocalDungeonNavigation.ActorBase(outcome.Run),CreateRoom:true)
        {
            Companions=room.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),
            Difficulty=definition.Difficulty,
            ChallengeStage=definition.ChallengeStage
        };
        LocalAssetsSnapshot? wornAssets=outcome.Assets;
        if(wornAssets is null&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} snapshotAssets&&snapshotAssets.BelongsTo(outcome.Account))
            wornAssets=snapshotAssets;

        if(sendPreparationN27)
            await Notice(27,Client110DungeonPackets.EmptyN27());
        if(acknowledgeEntry)
            await ctx110.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,16,sequence,Client110DungeonPackets.EnterAccepted()),token);
        await Notice(5,LocalDungeonPackets.Permissions([definition.Id]));
        await Notice(2,LocalActorProjection.Mode0(ctx110,actor));
        await Notice(2,LocalActorProjection.Mode1(ctx110,actor));
        if(wornAssets is not null)
            await Client110AssetsSkillsModule.ProjectAllWorn188Async(ctx110,sequence,selected,wornAssets,token);
        if(outcome.Oculus is {Layout:not null} layoutParty)
            await Notice(LocalOculusPackets.RoomsOpcode,Rooms(layoutParty,outcome.Run));
        await Notice(28,Client110DungeonPackets.DungeonStateN28(wireRun));
        await Notice(29,Client110DungeonPackets.RoomStateN29(wireRun));
        await Notice(36,Client110EntryPackets.Fatigue(actor));
        await Notice(120,LocalEntryPackets.TownScene());
        if(outcome.Oculus is {} runningParty)
            await Notice(LocalOculusPackets.StateOpcode,RunningState(runningParty));
        if(BuildRitualTimer110(outcome.Oculus) is {} timer1474)
            await Notice(Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,timer1474);
        if(outcome.OculusEntryCounts is {} entryCounts)
            await Notice(LocalOculusPackets.CountersOpcode,EntryCounters(entryCounts));

        ValueTask Notice(ushort opcode,byte[] body)=>ctx110.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }

    public static byte[]? BuildRitualTimer110(LocalOculusState? oculus)
    {
        if(oculus?.Ritual is not {LimitSeconds:>0} ritual)return null;
        long nowUnix=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long elapsed=ritual.StartedAt>0&&ritual.Frequency>0
            ?Math.Max(0L,(long)((System.Diagnostics.Stopwatch.GetTimestamp()-ritual.StartedAt)/(double)ritual.Frequency))
            :0L;
        uint startUnix=checked((uint)Math.Max(0L,nowUnix-elapsed));
        return Client110LegionPreBakalPackets.Notice1474(checked((uint)ritual.LimitSeconds),startUnix);
    }

    private static byte PartyChannelGroup(RouteContext context)
        =>context.Client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0;

    private static async ValueTask Lobby(LocalOculusOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var point=outcome.LobbyPoint??throw new ProtocolException("Oculus return lacks its prepared lobby point");
        // The channel lobby never replaces the saved ordinary return town.
        var actor=LocalEntryModule.View(outcome.Account.Selected!) with
        {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
        byte[] area=context.Client110Bridge?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor);
        byte[] town=context.Client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor);
        foreach(var (opcode,body) in new (ushort,byte[])[]{(23,area),(24,town)})
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
}
