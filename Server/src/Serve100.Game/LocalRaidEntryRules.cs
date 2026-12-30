namespace Serve100.Game;

internal static class LocalRaidEntryRules
{
    internal static CommandEffect Move(LocalAccountSnapshot account,LocalChannelState channel,
        SessionSnapshot snapshot,LocalRaidLobbyDefinition? rules,ILocalTownRoutes? towns,ushort x,ushort y)
    {
        CommandEffect Reject(LocalEntryStatus status)=>new("LocalEntry",new LocalEntryOutcome(status,account));
        if(channel is not {Ready:true,Position:{} origin}||account.Phase!=LocalEntryPhase.TownReady
            ||account.Selected is not {} character||rules is null||!LocalRaidLobbyRules.Valid(rules))return Reject(LocalEntryStatus.InvalidPhase);
        if(!LocalRaidLobbyRules.Eligible(character,rules,channel.RelaxedClient110Admission)||origin.Town!=rules.RecruitingPoint.Town)
            return Reject(LocalEntryStatus.InvalidPhase);
        if(!LocalRaidLobbyRules.SameArea(origin,rules.RecruitingPoint))
        {
            var raid=snapshot.Get<LocalRaidState>();
            if(raid?.Current(account,channel)!=true||raid.SourceHash!=rules.SourceHash)
                return Reject(LocalEntryStatus.InvalidPhase);
            var shared=snapshot.Get<LocalRaidSharedPlayerProjection>();
            bool runningInLobby=raid.Phase==LocalRaidPhase.Running
                &&shared?.Runtime is {Phase:LocalRaidSharedRuntimePhase.Running} runtime
                &&runtime.RaidId==raid.RaidId&&shared.Current(account,channel)
                &&snapshot.Get<LocalDungeonState>()?.Phase is null or LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting;
            if(LocalRaidLobbyRules.IsWaitingPoint(origin,rules,raid.Mode))
            {
                if(raid.Phase!=LocalRaidPhase.Recruiting&&!runningInLobby)return Reject(LocalEntryStatus.InvalidPhase);
            }
            else if(rules.RaidType==2&&runningInLobby&&LocalRaidLobbyRules.IsFiendwarBoardArea(origin.Area))
            {
                // Active Fiendwar players may move freely inside unlocked board areas.
            }
            else if(rules.RaidType!=3||!runningInLobby||origin.Area is not (3 or 4 or 5)
                ||shared!.Runtime!.OpenPreyDeck is null&&(rules.PreyDeck is not {} deck||!LocalRaidLobbyRules.SameArea(origin,deck)))
                return Reject(LocalEntryStatus.InvalidPhase);
        }
        var point=origin with {X=x,Y=y};
        if(towns is null)return Reject(LocalEntryStatus.Invalid);
        if(!towns.AllowsPosition(character,point))
        {
            var areas=new List<ushort>{rules.RecruitingPoint.Area,rules.WaitingPoint.Area};
            if(rules.SingleWaitingPoint is {} sw)areas.Add(sw.Area);
            if(rules.RaidType==3){areas.Add(3);areas.Add(4);areas.Add(5);}
            if(rules.RaidType==2)for(ushort a=2;a<=43;a++)if(a!=32)areas.Add(a);
            if(channel.LastTransition is null&&areas.Distinct().Any(area=>area!=origin.Area&&towns.AllowsPosition(character,origin with {Area=area,X=x,Y=y})))
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidMovementObserved,account));
            return Reject(LocalEntryStatus.Invalid);
        }
        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidMovementObserved,account)
            {Channel=channel with {Position=point}});
    }

    internal static CommandEffect Change(LocalAccountSnapshot account,LocalChannelState channel,
        SessionSnapshot snapshot,LocalRaidLobbyDefinition? rules,ILocalTownRoutes? towns,LocalTownChangeCommand change)
    {
        CommandEffect Reject(LocalEntryStatus status)=>new("LocalEntry",new LocalEntryOutcome(status,account));
        if(channel is not {Ready:true,Position:{} origin}||account.Phase!=LocalEntryPhase.TownReady
            ||account.Selected is not {} character||rules is null||!LocalRaidLobbyRules.Valid(rules))return Reject(LocalEntryStatus.InvalidPhase);
        if(change.NativeNpc||change.TransitionKind!=0||change.TargetNpcId!=0||!LocalRaidLobbyRules.Eligible(character,rules,channel.RelaxedClient110Admission)
            ||origin.Town!=rules.RecruitingPoint.Town||change.Town!=origin.Town)
            return Reject(LocalEntryStatus.Invalid);
        var raid=snapshot.Get<LocalRaidState>();
        bool current=raid?.Current(account,channel)==true;
        if(current&&raid is {RaidType:6 or 7,Phase:LocalRaidPhase.Running}&&raid.SourceHash==rules.SourceHash
            &&change.PreviousTown==origin.Town&&change.PreviousArea==origin.Area&&change.Area==origin.Area
            &&LocalRaidSharedTownRecovery.RestoredPhaseOne(account.OwnerGuid,snapshot))
        {
            var refreshed=origin with {X=change.X,Y=change.Y,Direction=change.Direction};
            var waiting=raid.Mode==LocalRaidMode.Guide?(rules.SingleWaitingPoint??rules.WaitingPoint):rules.WaitingPoint;
            if(refreshed.X!=waiting.X||refreshed.Y!=waiting.Y||towns?.AllowsPosition(character,refreshed)!=true)
                return Reject(LocalEntryStatus.Invalid);
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidAreaChanged,account)
                {Channel=channel with {Position=refreshed,LastTransition=null}});
        }
        // The native client requests boarding before the preparation clock expires
        // and can retry after the shared delivery has already projected the deck.
        if(current&&raid is {RaidType:3,Phase:LocalRaidPhase.Running}&&raid.SourceHash==rules.SourceHash
            &&rules.PreyDeck is {} deck&&origin.Area is 2 or 3 or 4 or 5
            &&change.PreviousTown==origin.Town
            &&change.PreviousArea==rules.WaitingPoint.Area&&change.Area==deck.Area
            &&snapshot.Get<LocalRaidSharedPlayerProjection>() is {Runtime:{Phase:LocalRaidSharedRuntimePhase.Running} boarding} projection
            &&boarding.RaidId==raid.RaidId&&boarding.Stage.Scope.RaidType==3
            &&projection.Current(account,channel)&&towns?.AllowsPosition(character,new(deck.Town,deck.Area,change.X,change.Y,change.Direction))==true)
        {
            if(!LocalRaidLobbyRules.SameArea(origin,rules.WaitingPoint)||boarding.Stage.Scope.StageIndex!=0||boarding.Stage.Cleared
                ||snapshot.Get<LocalDungeonState>() is not (null or {Phase:LocalDungeonPhase.Idle}))
                return Reject(LocalEntryStatus.RaidBoardingObserved);
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidBoardingObserved,account)
                {Channel=channel with {Position=deck,LastTransition=null}});
        }
        var target=new LocalTownPoint(origin.Town,change.Area,change.X,change.Y,change.Direction);
        bool replay=channel.LastTransition is {} prior&&prior.CharacterId==character.Id&&prior.To==target&&origin==target
            &&prior.From.Town==change.PreviousTown&&prior.From.Area==change.PreviousArea;
        bool deckChange=rules.RaidType==3&&origin.Area is 3 or 4 or 5&&change.Area is 3 or 4 or 5;
        bool fwChange=rules.RaidType==2&&LocalRaidLobbyRules.IsFiendwarBoardArea(origin.Area)&&LocalRaidLobbyRules.IsFiendwarBoardArea(change.Area);
        if(deckChange)
        {
            var shared=snapshot.Get<LocalRaidSharedPlayerProjection>();
            if(!current||raid!.Phase!=LocalRaidPhase.Running||raid.SourceHash!=rules.SourceHash
                ||shared?.Runtime?.OpenPreyDeck is null||shared.Runtime.RaidId!=raid.RaidId||!shared.Current(account,channel))
                return Reject(LocalEntryStatus.InvalidPhase);
        }
        else if(fwChange)
        {
            var shared=snapshot.Get<LocalRaidSharedPlayerProjection>();
            if(!current||raid!.Phase!=LocalRaidPhase.Running||raid.SourceHash!=rules.SourceHash
                ||shared?.Runtime?.RaidId!=raid.RaidId||!shared.Current(account,channel))
                return Reject(LocalEntryStatus.InvalidPhase);
        }
        else
        {
            var targetPoint=origin with {Area=change.Area};
            bool fromLobby=LocalRaidLobbyRules.SameArea(origin,rules.RecruitingPoint)||LocalRaidLobbyRules.IsWaitingPoint(origin,rules);
            bool toLobby=LocalRaidLobbyRules.SameArea(targetPoint,rules.RecruitingPoint)||LocalRaidLobbyRules.IsWaitingPoint(targetPoint,rules,current?raid!.Mode:null);
            if(!fromLobby||!toLobby)return Reject(LocalEntryStatus.Invalid);
            bool fromWait=LocalRaidLobbyRules.IsWaitingPoint(origin,rules);
            bool toWait=LocalRaidLobbyRules.IsWaitingPoint(targetPoint,rules,current?raid!.Mode:null);
            // Rejoin restores the running roster after login has placed the player in recruiting.
            bool rejoiningWait=toWait&&current&&raid is {Phase:LocalRaidPhase.Running}
                &&raid.SourceHash==rules.SourceHash
                &&LocalRaidLobbyRules.SameArea(replay?channel.LastTransition!.From:origin,rules.RecruitingPoint)
                &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
                &&snapshot.Get<LocalRaidSharedPlayerProjection>() is {Runtime:{Phase:LocalRaidSharedRuntimePhase.Running} runtime} shared
                &&runtime.RaidId==raid.RaidId&&shared.Current(account,channel)
                &&!runtime.RetiredBindings.Contains(shared.Identity)
                &&!runtime.DisconnectedMembers.ContainsKey(account.Account)
                &&(shared.Run is null||shared.Run.Members.All(m=>m.Identity!=shared.Identity||m.Life==LocalRaidSharedMemberLife.Exited));
            if(!rejoiningWait&&((fromWait||toWait)&&(!current||raid!.Phase!=LocalRaidPhase.Recruiting||raid.SourceHash!=rules.SourceHash)
                ||current&&raid!.Phase!=LocalRaidPhase.Recruiting))return Reject(LocalEntryStatus.InvalidPhase);
        }
        bool sameOrigin=change.PreviousTown==origin.Town&&change.PreviousArea==origin.Area;
        if(!sameOrigin&&!replay||sameOrigin&&origin.Area==target.Area&&(origin.X!=target.X||origin.Y!=target.Y))
            return Reject(LocalEntryStatus.Invalid);
        if(towns is null||!towns.AllowsPosition(character,replay?channel.LastTransition!.From:origin)||!towns.AllowsPosition(character,target))
            return Reject(LocalEntryStatus.Invalid);
        if(deckChange&&!replay&&origin.Area!=target.Area&&!towns.AllowsTransition(character,origin,target))
            return Reject(LocalEntryStatus.Invalid);
        return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidAreaChanged,account)
            {Channel=channel with {Position=target,LastTransition=replay?channel.LastTransition:new(character.Id,origin,target,false)}});
    }
}
