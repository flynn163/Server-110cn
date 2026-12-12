namespace Serve100.Game;

public static class LocalWeiyangEntryScene
{
    public static LocalDungeonSettlementState? ReservedExit(SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        var run=snapshot.Get<LocalDungeonState>();
        var exit=snapshot.Get<LocalDungeonSettlementState>();
        return account is not null && run is not null && exit is {WeiyangExit:true,WeiyangReservedReturn:true,ExitOption:1}
            && exit.RunId!=Guid.Empty && exit.Exited(account,run) ? exit : null;
    }

    public static bool ChannelEntrance(LocalTownPoint? point)=>point is {Town:126,Area:2,Direction:<=7};

    public static bool PartyLobby(LocalAccountSnapshot? account,LocalChannelState? channel,bool requirePlacement=true)
        =>channel is {SpecialChannelId:69}&&(!requirePlacement||!channel.PendingPlacement)
            &&LocalSpecialChannelRules.CanProjectAssets(account,channel);

    public static bool IsClearedWeiyangRun(LocalAccountSnapshot? account,LocalDungeonState? run)
        =>account is not null&&run is not null&&run.Current(account)
            &&run.Phase==LocalDungeonPhase.Ready&&run.WeiyangEntry is not null&&run.DungeonCleared;

    // Channel69 owns a session-only126/2 position. Its durable character must
    // remain Selected at the ordinary saved town, including throughout a run.
    public static LocalTownPoint? Require(CommandContext context,LocalAccountSnapshot account,ILocalTownRoutes towns)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();
        var run=context.Snapshot.Get<LocalDungeonState>();
        bool clearedWeiyang=IsClearedWeiyangRun(account,run);
        if(channel?.Kind!=LocalChannelKind.SpecialLobby)
        {
            if(clearedWeiyang)
            {
                if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} ordinaryCharacter
                    ||channel is not {Kind:LocalChannelKind.Town}
                    ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                    ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
                    ||towns is null||!towns.AllowsPosition(ordinaryCharacter,LocalTownRules.Point(ordinaryCharacter)))
                    throw new InvalidDataException("Weiyang boss-room chaining requires its qualified ordinary town character without pending recovery");
                return null;
            }
            LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);return null;
        }
        if(account.Phase!=LocalEntryPhase.Selected||account.Selected is not {} character
            ||channel is not {SpecialChannelId:69,Ready:true,PendingPlacement:false,Position:{} point}
            ||!ChannelEntrance(point)||!LocalSpecialChannelRules.Eligible(LocalSpecialChannelRules.Find(69)!,character,channel.RelaxedClient110Admission)
            ||(!channel.RelaxedClient110Admission&&!towns.AllowsPosition(character,point))
            ||!clearedWeiyang&&run is not null&&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch&&run.CharacterId==character.Id
                &&run.Phase is not LocalDungeonPhase.Idle
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true)
            throw new InvalidDataException("Weiyang channel requires its confirmed native126/2 entrance without an active run or recovery");
        return point;
    }
}
