using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSpecialChannel(ushort Id,byte Type,string Name,ushort Town,byte MinimumLevel,ushort RequiredQuest=0,byte LobbyArea=1,byte? EntranceArea=null,ImmutableArray<byte> ExtraAreas=default)
{
    public int Port=>10000+Id;
    public bool AllowsArea(ushort area)=>area==0||area==LobbyArea||area==EntranceArea
        ||(!ExtraAreas.IsDefault&&area<=byte.MaxValue&&ExtraAreas.Contains((byte)area));
}

/// <summary>Server-driven area transfer inside an active special lobby (e.g. Bakal raid start/camp warp).</summary>
public sealed record LocalSpecialLobbyTeleportCommand(ushort Town,ushort Area,ushort X,ushort Y,byte Direction=0) : SessionCommand;

/// <summary>Native channel identities and session-only lobbies; no dungeon/party or asset owner.</summary>
public static class LocalSpecialChannelRules
{
    public static LocalSpecialChannel SirocoGuideChannel {get;}=new(68,68,"希洛克引导",83,100,12312);

    public static LocalSpecialChannel OzmaGuideChannel {get;}=new(78,78,"奥兹玛引导",98,100,12422);

    public static ImmutableArray<LocalSpecialChannel> Channels {get;}=
    [
        new(23,23,"安徒恩",19,100,12829),new(32,32,"卢克",32,86,2903,3),
        new(45,45,"超时空漩涡",57,90,8672),new(50,50,"普雷",59,95,8935),
        new(54,54,"魔界大战",67,95,EntranceArea:2),new(66,66,"魔界大战挑战",124,95,EntranceArea:2),
        new(67,67,"希洛克",83,100,12312),new(69,69,"未央幻境",126,100,EntranceArea:2),
        new(71,71,"冥域时空",79,100),new(72,72,"流放者山脉",93,100,12361,EntranceArea:2),
        new(73,73,"黑鸦之境",85,100,12392,EntranceArea:2),new(74,74,"启示之夜",94,100,12380),
        new(75,75,"永恒大陆",47,100,8751),new(76,76,"奥兹玛",98,100,12422)
    ];

    /// <summary>110CN dedicated legion / pre-Bakal / Bakal raid / Noblesse Code / GaeBolg / Wuling / Unknown Forest channels (published exclusively in 110CN bridge mode).</summary>
    public static ImmutableArray<LocalSpecialChannel> Client110Channels {get;}=
    [
        new(52,52,"五陵",117,1,RequiredQuest:0,LobbyArea:1,EntranceArea:2,ExtraAreas:[3,4]),
        new(80,80,"贵族机要",141,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2,
            ExtraAreas:Enumerable.Range(3,48).Select(static a=>(byte)a).ToImmutableArray()),
        new(81,81,"伊斯大陆",146,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2,ExtraAreas:[3]),
        new(82,82,"巴卡尔攻坚战",152,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2,ExtraAreas:[3,4]),
        new(83,83,"机械崛起：开战",161,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2),
        new(84,84,"次元回廊",160,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2),
        new(87,87,"未知之森",183,1,RequiredQuest:0,LobbyArea:1,EntranceArea:2),
        new(88,88,"代号：盖波加",170,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2),
        new(91,91,"幽暗岛",178,100,RequiredQuest:0,LobbyArea:1,EntranceArea:2)
    ];

    public static bool IsClient110(int id)=>Client110Channels.Any(channel=>channel.Id==id);

    public static bool IsClient110LegionOrPreBakal(int id)=>id is 81 or 83 or 84 or 91;

    /// <summary>110CN special channels that allow native C12 party creation (legion/pre-Bakal + Bakal raid + Unknown Forest + CodeName GaeBolg).</summary>
    public static bool IsClient110PartyChannel(int id)=>IsClient110LegionOrPreBakal(id)||id is 82 or 87 or 88;

    /// <summary>110CN special channels resolve their logical worldmap gate when the town omits native [dungeon gate] entries.</summary>
    public static int? Client110DungeonGate(int specialChannelId)=>specialChannelId switch
    {
        80=>325,
        81=>330,
        82=>198,
        83=>339,
        84=>347,
        87=>358,
        88=>355,
        91=>359,
        _=>null
    };

    /// <summary>
    /// Resolve the authoritative dungeon gate inside a 110CN special channel.
    /// Bakal (ch82) uses per-camp native gates (198/118/119) with 198 fallback;
    /// Legion/PreBakal/Noblesse/UnknownForest/GaeBolg prefer their channel-bound gate because
    /// Town 160 (Cloister), Town 178 (Dusky) and Town 183 (Unknown Forest) share native [dungeon gate] 330 in PVF.
    /// </summary>
    public static int? Client110ResolvedDungeonGate(int specialChannelId,int? nativeTownGate)=>specialChannelId==82
        ?(nativeTownGate??Client110DungeonGate(82))
        :(Client110DungeonGate(specialChannelId)??nativeTownGate);

    /// <summary>110CN ordinary-channel advanced dungeons (Meister / DCOD / Noblesse Twilight / WCV / Solidaris / Unknown Forest / Storm / Arbitrator) gate resolver by dungeon ID.</summary>
    public static int? Client110AdvancedDungeonGateByDungeon(uint dungeonId,int? nativeGate=null)=>dungeonId switch
    {
        400001561u or 400001392u=>323, // 机械七战神实验室 1/2 阶段
        100002627u=>328,               // 毁坏的寂静城
        100003315u=>346,               // 贵族机要：暮色
        100003312u=>356,               // 白云溪谷
        100003318u=>357,               // 索利达里斯
        100003392u or 100003393u=>358, // 未知之森（未知之林 / 隐秘之林）
        100003321u or 100003322u or 100003323u or 100003324u or 100003325u or 100003420u=>355, // 代号：盖波加
        100003305u when nativeGate==351=>351, // 晴烟灯塔选图与进图保留同一入口
        100003305u or 100003395u=>350, // 均衡仲裁者
        100003220u or 100003221u or 100003294u or 100003295u or 100003296u or 100003297u or 400002192u or 400002193u
            =>nativeGate==350?350:340, // 风暴逆鳞（Airship_110=340 / Airship_Seon=350）
        >=400001974u and <=400002065u=>325, // 贵族机要原版 35 张棋盘副本
        _=>null
    };

    /// <summary>110CN ordinary-channel advanced dungeon waiting-area fallback gate resolver.</summary>
    public static int? Client110AdvancedDungeonGateByTownArea(ushort town,ushort area)=>(town,area) switch
    {
        (140,2)=>323, // 纳门洛斯：机械七战神等候区
        (137,1)=>346, // 贵族机要：暮色等候区
        (168,5)=>356, // 晴烟：白云溪谷等候区
        (168,7)=>357, // 晴烟：索利达里斯等候区
        (162,1)=>340, // 风暴逆鳞
        (174,1)=>350, // 均衡仲裁者
        (170,2)=>355, // 代号：盖波加等候区
        _=>null
    };

    public static bool IsClient110PartyLobby(LocalAccountSnapshot? account,LocalChannelState? channel,bool requirePlacement=true)
        =>account is {Phase:LocalEntryPhase.Selected,Selected:{} character}
            &&channel is {Kind:LocalChannelKind.SpecialLobby,Ready:true,Position:{} point}
            &&(!requirePlacement||!channel.PendingPlacement)
            &&IsClient110PartyChannel(channel.SpecialChannelId)
            &&Find(channel.SpecialChannelId) is {} definition&&Eligible(definition,character,channel.RelaxedClient110Admission)
            &&point.Town==definition.Town&&definition.AllowsArea(point.Area);

    public static LocalSpecialChannel? Find(int id)
        =>Channels.FirstOrDefault(channel=>channel.Id==id)
            ??Client110Channels.FirstOrDefault(channel=>channel.Id==id);

    public static bool Eligible(LocalSpecialChannel channel,LocalCharacter character,bool relaxedClient110=false)
    {
        if(!character.Gameplay.Initialized||LocalTutorialRules.Pending(character))return false;
        if(IsClient110(channel.Id)||relaxedClient110)return character.Level>=1;
        return character.Level>=channel.MinimumLevel
            &&(channel.RequiredQuest==0||character.Gameplay.Quests.Cleared.GetValueOrDefault(channel.RequiredQuest)!=0);
    }

    // A ready lobby may read the admitted character's assets while its durable
    // phase stays Selected. This does not grant any town-only write capability.
    public static bool CanProjectAssets(LocalAccountSnapshot? account,LocalChannelState? channel)
        =>account is {Phase:LocalEntryPhase.Selected,Selected:{} character}
            &&channel is {Kind:LocalChannelKind.SpecialLobby,Ready:true,Position:{} point}
            &&Find(channel.SpecialChannelId) is {} definition&&Eligible(definition,character,channel.RelaxedClient110Admission)
            &&point.Town==definition.Town&&definition.AllowsArea(point.Area);

    public static LocalTownPoint? Entry(LocalChannelState channel,LocalCharacter character,ILocalTownRoutes? routes)
    {
        if(channel.Kind!=LocalChannelKind.SpecialLobby||Find(channel.SpecialChannelId) is not {} definition
            ||!Eligible(definition,character,channel.RelaxedClient110Admission))return null;
        if(routes?.ChannelEntry(definition.Town,character) is {Area:0,Direction:<=7} point
            &&point.Town==definition.Town&&routes.AllowsPosition(character,point))
            return point;
        // 110CN legion/Bakal/GaeBolg towns share Area 0 Seria gate (562, 234); Town 141 NoblesseCode uses (565, 234).
        // In relaxed 110CN admission mode, also fall back cleanly when a legacy special channel town lacks an Area 0 gate.
        return IsClient110(definition.Id)||channel.RelaxedClient110Admission
            ? new LocalTownPoint(definition.Town,0,(ushort)(definition.Town==141?565:562),234,0)
            : null;
    }

    private static bool Ready(LocalAccountSnapshot account,LocalChannelState channel,ILocalTownRoutes? routes)
        =>account is {Phase:LocalEntryPhase.Selected,Selected:{} character}&&channel.Ready
            &&channel.Position is {} point&&Find(channel.SpecialChannelId) is {} definition
            &&channel.Kind==LocalChannelKind.SpecialLobby&&point.Town==definition.Town&&definition.AllowsArea(point.Area)
            &&Eligible(definition,character,channel.RelaxedClient110Admission)
            &&(routes?.AllowsPosition(character,point)==true||IsClient110(definition.Id)||channel.RelaxedClient110Admission);

    public static CommandEffect Move(LocalAccountSnapshot account,LocalChannelState channel,ushort x,ushort y,ILocalTownRoutes? routes,bool placement=false)
    {
        if(!Ready(account,channel,routes))return Outcome(LocalEntryStatus.InvalidPhase,account);
        if(placement&&channel.PendingPlacement&&x==0&&y==0)
            return Outcome(LocalEntryStatus.SpecialLobbyArrival,account,channel with {PendingPlacement=false});
        var target=channel.Position! with {X=x,Y=y};
        if(routes?.AllowsPosition(account.Selected!,target)!=true&&!IsClient110(channel.SpecialChannelId)&&!channel.RelaxedClient110Admission)
            return Outcome(LocalEntryStatus.Invalid,account);
        return Outcome(LocalEntryStatus.SpecialLobbyMovement,account,channel with {Position=target,PendingPlacement=false});
    }

    public static CommandEffect Change(LocalAccountSnapshot account,LocalChannelState channel,LocalTownChangeCommand change,ILocalTownRoutes? routes)
    {
        if(channel.SpecialChannelId is 72 or 73&&(change.Area==2||channel.Position?.Area==2))
            return Outcome(LocalEntryStatus.Invalid,account); // The real raid party authorizes its waiting room.
        if(!Ready(account,channel,routes))return Outcome(LocalEntryStatus.InvalidPhase,account);
        var origin=channel.Position!;
        var definition=Find(channel.SpecialChannelId)!;
        bool isClient110=IsClient110(channel.SpecialChannelId);
        bool allowClient110TargetNpc=isClient110&&change.TargetNpcId!=0;
        bool allowedKind=change.TransitionKind==0||(isClient110&&change.TransitionKind==5);
        if(change.NativeNpc||!allowedKind||change.TargetNpcId!=0&&!allowClient110TargetNpc||change.Town!=origin.Town
            ||!definition.AllowsArea(change.Area))
            return Outcome(LocalEntryStatus.Invalid,account);
        var target=new LocalTownPoint(origin.Town,change.Area,change.X,change.Y,change.Direction);
        bool unsetPrevious=change.PreviousTown==uint.MaxValue||change.PreviousArea==byte.MaxValue;
        bool replay=channel.LastTransition is {} prior&&prior.CharacterId==account.Selected!.Id
            &&(prior.To==target&&origin==target
                ||isClient110&&LocalTownRules.SameArea(origin,target)
                    &&(prior.To==target||channel.SpecialChannelId==80&&!unsetPrevious&&prior.RequestedDestination==target)
                    &&prior.TransitionKind==change.TransitionKind&&prior.TargetNpcId==change.TargetNpcId)
            &&(unsetPrevious||prior.From.Town==change.PreviousTown&&prior.From.Area==change.PreviousArea);
        if(!replay&&!unsetPrevious&&(change.PreviousTown!=origin.Town||change.PreviousArea!=origin.Area)
            ||(routes?.AllowsTransition(account.Selected!,replay?channel.LastTransition!.From:origin,target)!=true
                &&!IsClient110(channel.SpecialChannelId)&&!channel.RelaxedClient110Admission))
            return Outcome(LocalEntryStatus.Invalid,account);
        return Outcome(LocalEntryStatus.SpecialLobbyAreaChanged,account,channel with {Position=replay?origin:target,PendingPlacement=false,
            LastTransition=replay?channel.LastTransition:new(account.Selected!.Id,origin,target,false)
                {TransitionKind=change.TransitionKind,TargetNpcId=change.TargetNpcId}});
    }

    public static CommandEffect Teleport(LocalAccountSnapshot account,LocalChannelState channel,LocalSpecialLobbyTeleportCommand teleport)
    {
        if(account is not {Phase:LocalEntryPhase.Selected,Selected:{} character}
            ||channel.Kind!=LocalChannelKind.SpecialLobby||!channel.Ready
            ||Find(channel.SpecialChannelId) is not {} definition
            ||!Eligible(definition,character,channel.RelaxedClient110Admission)
            ||teleport.Town!=definition.Town||!definition.AllowsArea(teleport.Area)||teleport.Direction>7)
            return Outcome(LocalEntryStatus.InvalidPhase,account);
        var origin=channel.Position??new LocalTownPoint(definition.Town,definition.LobbyArea,teleport.X,teleport.Y,0);
        var target=new LocalTownPoint(definition.Town,teleport.Area,teleport.X,teleport.Y,teleport.Direction);
        // Noblesse C1994 projects facing 0. Its C36 confirmation faces 5 at the same waiting-room point.
        var transition=new LocalSceneTransition(character.Id,origin,target,false);
        if(channel.SpecialChannelId==80&&origin is {Town:141,Area:1}&&target is {Area:2,Direction:0})
            transition=transition with {RequestedDestination=target with {Direction=5}};
        return Outcome(LocalEntryStatus.SpecialLobbyAreaChanged,account,channel with {Position=target,PendingPlacement=false,
            LastTransition=transition});
    }

    private static CommandEffect Outcome(LocalEntryStatus status,LocalAccountSnapshot account,LocalChannelState? channel=null)
        =>new("LocalEntry",new LocalEntryOutcome(status,account){Channel=channel});
}
