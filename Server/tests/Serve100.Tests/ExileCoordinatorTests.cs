using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ExileCoordinatorTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile actual four owners atomically enter and release loading only after all members confirm",FourMemberAdmission);
        yield return("Exile known group commit rollback preserves every owner fatigue counters selector and actors",Rollback);
        yield return("Exile uncertain group commit retires every reserved member and the original party owner",UnknownCommit);
        yield return("Exile four real members retain every shared native death through all five local stages and permanent clear proof",FiveDungeonCombat);
        yield return("Exile native direct key fortress final route qualifies without either optional dungeon",()=>Combat(false));
        yield return("Exile normal mode allows 1 to 4 flexible members and claims rewards on final boss clear",()=>Combat(false,true,memberCount:1));
        yield return("Exile rollback during immediate final reward preserves frozen plans for C1645 recovery",ImmediateRewardRollbackRecovery);
        yield return("Exile guide native mode2 completes direct key fortress final route with one real owner",()=>Combat(false,mode:2));
        yield return("Exile single native mode6 completes direct key fortress final route with one real owner",()=>Combat(false,mode:6));
        yield return("Exile shared peer death retains native kill proof and lobby return restores the fallen member",PeerDeathAndCoins);
        yield return("Exile admitted returns publish fenced native recovery while preentry cancellation does not",ReturnRecovery);
        yield return("Exile death expiry requires the same personal dead run cycle and elapsed timeout",DeathExpiry);
        yield return("Exile four-person death expiry preserves living members until everyone's revival window expires",PartyExpiry);
        yield return("Exile start selection and entry wait for every real member native recovery confirmation",RecoveryBarrier);
        yield return("Exile dungeon deadline survives room transitions and expires from clock or command",DungeonDeadline);
    }
    private static async Task FourMemberAdmission()
    {
        await using var f=await Fixture.Create(0,4);
        var started=await f.StartRunning();Check.True(started.Accepted,started.Reason??"start failed");
        Check.Equal(0,f.Store.Commits);Check.True(f.Players.All(p=>p.Account.Phase==LocalEntryPhase.Selected));
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonEnterCommand(100000377,true,0){Difficulty=4})).Accepted);
        var entry=await f.Enter();Check.True(entry.Accepted,entry.Reason??"entry failed");Check.Equal(4,entry.Members.Length);Check.Equal(1,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==126&&p.Account.Selected.Revision==2));
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading} run&&run.ExileEntry!.Matches(run)));
        Check.Equal(1,f.Players.Select(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.ActorFirst).Distinct().Count());
        Check.True((await f.Enter()).Accepted);Check.Equal(1,f.Store.Commits);
        for(int i=0;i<4;i++)
        {
            var loaded=await f.Coordinator.ExecuteAsync(f.Players[i].Identity,new LocalDungeonLoadedCommand());Check.True(loaded.Accepted,loaded.Reason??"load failed");
            Check.Equal(i==3,loaded.LoadingReleased);
            Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==(i==3?LocalDungeonPhase.Ready:LocalDungeonPhase.Loading)));
        }
        Check.Equal(1,f.Store.Commits);
        await LocalPartyDungeonPersonalActionsTests.Verify(f.Players[0].Session);
        await LocalPartyDungeonPersonalActionsTests.PersonalMaterialPickup(f.Players[0].Session, f.Memory);
        foreach(var p in f.Players)Check.Equal((byte)1,LocalExileEntryRules.Read(f.Memory.Accounts[p.Account.Account].Assets,100000381,DateTimeOffset.UtcNow).WeeklyUsed);
        var closed=await f.Coordinator.CloseAsync(f.Leader.Session.Id);Check.True(closed.Accepted);Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
        foreach(var member in closed.Members)AssertRecovery((LocalRevivalOutcome)member.Outcome,entry.State!.Run.RunId);
    }
    private static async Task Rollback()
    {
        await using var f=await Fixture.Create(0,4);await f.StartRunning();
        await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));f.Store.Error=new LocalEntryPersistenceException("test rollback",new IOException());
        var result=await f.Enter();Check.True(!result.Accepted);Check.Equal(0,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Account.Selected!.Revision==1&&p.Account.Selected.Gameplay.Progression.Fatigue==156
            &&p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Selecting));
        Check.True(f.Memory.Accounts.Values.All(a=>a.Assets.Receipts.IsEmpty));
        f.Store.Error=null;Check.True((await f.Enter()).Accepted);Check.Equal(1,f.Store.Commits);
    }
    private static async Task UnknownCommit()
    {
        await using var f=await Fixture.Create(0,4);await f.StartRunning();
        await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));f.Store.Error=new IOException("uncertain commit");
        await Check.ThrowsAsync<IOException>(async()=>await f.Enter());
        Check.True(f.Players.All(p=>!p.Session.Snapshot.Active));Check.True(!f.World.Owner.Snapshot.Active);
        Check.True(f.Players.All(p=>p.Account.Selected!.Revision==1));
    }
    private static Task FiveDungeonCombat()=>Combat(true);
    private static async Task PeerDeathAndCoins()
    {
        await using var f=await Fixture.Create(0,4,combat:true);await f.StartRunning();
        await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));Check.True((await f.Enter()).Accepted);
        foreach(var p in f.Players)
        {
            var assets=f.Memory.Accounts[p.Account.Account].Assets with {Coin=10};f.Memory.Accounts[p.Account.Account]=new(p.Account,assets);await p.Publish(assets);
            Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
        }
        var fallen=f.Players[1];Check.True((await f.Coordinator.ExecuteAsync(fallen.Identity,new LocalPlayerDeathCommand(1,2,fallen.Identity.Character))).Accepted);
        Check.Equal(0u,fallen.Account.Selected!.Gameplay.Progression.Hp);
        var run=f.Leader.Session.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run);var body=new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);body[30]=1;
        var clear=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()));
        Check.True(clear.Accepted,clear.Reason??"fallen peer blocked shared death");Check.Equal(100u,fallen.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(LocalDungeonPhase.Idle,fallen.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        foreach(var p in f.Players)await ConfirmRecovery(p,f.Memory);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(100000380,true,0){Difficulty=4})).Accepted);
        foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
        foreach(var p in f.Players)
        {
            Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalPlayerDeathCommand(1,2,p.Identity.Character))).Accepted);
            var revived=await f.Coordinator.ExecuteAsync(p.Identity,new LocalCoinRevivalCommand(p.Identity.Character));Check.True(revived.Accepted,revived.Reason??"revive");
        }
        Check.Equal(4,f.Coordinator.For(f.Leader)!.CoinsUsed);
        await f.Coordinator.ExecuteAsync(f.Leader,new LocalPlayerDeathCommand(1,2,f.Leader.Character));
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalCoinRevivalCommand(f.Leader.Character))).Accepted);
        Check.Equal(9L,f.Memory.Accounts[f.Players[0].Account.Account].Assets.Coin);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonReturnCommand())).Accepted);
        var returned=await f.Coordinator.ExecuteAsync(f.Leader,new LocalExileFailCommand());Check.True(returned.Accepted,returned.Reason??"return recovery");
        Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Hp==100));
    }
    private static async Task Combat(bool optional,bool reward=false,ushort mode=0,int? memberCount=null)
    {
        int count=memberCount??(mode==0?4:1);
        await using var f=await Fixture.Create(mode,count,combat:true,rewards:reward);
        Check.True((await f.StartRunning()).Accepted);
        var definition=f.Catalog.Get(mode)!;
        uint[] route=(optional?definition.Dungeons:definition.Dungeons.Where(d=>d.Slot is 0 or 3 or 4)).Select(d=>d.Dungeon.Id).ToArray();
        foreach(uint dungeon in route)
        {
            var selected=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));Check.True(selected.Accepted,selected.Reason??"select");
            var entry=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4});Check.True(entry.Accepted,entry.Reason??"enter");
            foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            var run=f.Leader.Session.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run);
            var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);body[30]=1;body[^1]=0xA5;
            var died=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()));
            Check.True(died.Accepted,died.Reason??"death failed");Check.Equal(dungeon==definition.FinalDungeon.Dungeon.Id?"Cleared":"SubDungeonCleared",died.Status);
            Check.True(died.Members.All(m=>m.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,DungeonClearCommitted:true}));
            if(dungeon!=definition.FinalDungeon.Dungeon.Id)
            {
                Check.True(died.Members.All(m=>m.Followup is not null)&&f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
                foreach(var member in died.Members)AssertRecovery(member.Followup!,run.RunId);
                foreach(var p in f.Players)await ConfirmRecovery(p,f.Memory);
            }
        }
        var state=f.Coordinator.For(f.Leader)!;Check.Equal(route.Length,state.Runs.Count);Check.Equal(LocalExilePhase.Cleared,state.Phase);
        Check.Equal(route.Length+(reward?2:1),f.Store.Commits);
        Check.Equal(optional?35:0,state.ActiveBuffRate);Check.Equal(optional?25:0,state.PassiveBuffRate);
        foreach(var p in f.Players)
        {
            var assets=f.Memory.Accounts[p.Account.Account].Assets;Check.Equal((ushort)126,p.Account.Selected!.Gameplay.Progression.Fatigue);
            string proof=LocalExileClearRules.Proof(p.Account,assets,state,definition,p.Identity);Check.True(proof.Contains("Sources",StringComparison.Ordinal));
            var missing=assets with {Receipts=assets.Receipts.Remove(assets.Receipts.Keys.First(k=>k.StartsWith("dungeon-death:",StringComparison.Ordinal)))};
            Check.Throws<InvalidDataException>(()=>LocalExileClearRules.Proof(p.Account,missing,state,definition,p.Identity));
        }
        if(reward)
        {
            Check.True(state.RewardsClaimed,"Final C39 must commit Exile rewards synchronously");
            Check.Equal(count,f.RewardCatalog!.Calls);
            Check.Equal(count,state.PendingRewards.Count);
            foreach(var p in f.Players)
            {
                var assets=f.Memory.Accounts[p.Account.Account].Assets;Check.Equal(2L,LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==500).Sum(i=>(long)i.Count));
                Check.True(assets.Receipts.ContainsKey(LocalBlackExileRewardRules.ClaimKey(state.Challenge)));
            }
            int committed=f.Store.Commits;
            var replay=await f.Coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand());
            Check.True(replay.Accepted);Check.Equal("RewardReplay",replay.Status);Check.Equal(committed,f.Store.Commits);
        }
    }
    private static async Task ImmediateRewardRollbackRecovery()
    {
        await using var f=await Fixture.Create(0,2,combat:true,rewards:true);
        Check.True((await f.StartRunning()).Accepted);
        var definition=f.Catalog.Get(0)!;
        uint[] route=definition.Dungeons.Where(d=>d.Slot is 0 or 3 or 4).Select(d=>d.Dungeon.Id).ToArray();
        foreach(uint dungeon in route)
        {
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4})).Accepted);
            foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            var run=f.Leader.Session.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run);
            var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);body[30]=1;body[^1]=0xA5;
            if(dungeon==definition.FinalDungeon.Dungeon.Id)f.Store.FailRewardPrepare=true;
            var died=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()));
            Check.True(died.Accepted,died.Reason??"final boss kill must stay committed even when reward commit fails");
            if(dungeon!=definition.FinalDungeon.Dungeon.Id)
                foreach(var p in f.Players)await ConfirmRecovery(p,f.Memory);
        }
        var frozen=f.Coordinator.For(f.Leader)!;
        Check.Equal(LocalExilePhase.Cleared,frozen.Phase);Check.True(!frozen.RewardsClaimed);
        Check.Equal(2,frozen.PendingRewards.Count);Check.Equal(2,f.RewardCatalog!.Calls);
        int commits=f.Store.Commits;
        var failedReplay=await f.Coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand());
        Check.True(!failedReplay.Accepted);Check.Equal(commits,f.Store.Commits);Check.Equal(2,f.RewardCatalog.Calls);
        f.Store.FailRewardPrepare=false;
        var claimed=await f.Coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand());
        Check.True(claimed.Accepted,claimed.Reason??"reward retry failed");Check.True(claimed.State!.RewardsClaimed);
        Check.Equal(commits+1,f.Store.Commits);Check.Equal(2,f.RewardCatalog.Calls);
        foreach(var p in f.Players)
            Check.Equal(2L,LocalItemRules.All(f.Memory.Accounts[p.Account.Account].Assets).Where(i=>i.Template.TemplateId==500).Sum(i=>(long)i.Count));
    }
    private static async Task ReturnRecovery()
    {
        foreach(SessionCommand end in new SessionCommand[]{new LocalDungeonReturnCommand(),new LocalExileFailCommand()})
        {
            await using var f=await Fixture.Create(0,4);
            await f.StartRunning();await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));
            var entered=await f.Enter();Check.True(entered.Accepted);Guid run=entered.State!.Run.RunId;
            var result=await f.Coordinator.ExecuteAsync(f.Leader,end);Check.True(result.Accepted,result.Reason??"return failed");
            foreach(var member in result.Members)
            {
                var returned=(LocalRevivalOutcome)member.Outcome;AssertRecovery(returned,run);
                Check.Equal(returned.Recovery,member.Identity.Session.Snapshot.Get<LocalTownRecovery>());
            }
        }
        await using var before=await Fixture.Create(2,1);await before.Coordinator.ExecuteAsync(before.Leader,new LocalExileStartCommand());
        var cancelled=await before.Coordinator.ExecuteAsync(before.Leader,new LocalExileFailCommand());Check.True(cancelled.Accepted);
        Check.True(cancelled.Members.All(m=>m.Outcome is LocalRevivalOutcome {Recovery:null}));Check.Equal(0,before.Store.Commits);
        var restarted=await before.StartRunning();
        var stale=await before.Coordinator.TickAsync(cancelled.State!.Challenge);
        Check.True(!stale.Accepted);
        Check.Equal(restarted.State!.Challenge,before.Coordinator.For(before.Leader)!.Challenge);
    }
    private static async Task RecoveryBarrier()
    {
        for(int pending=0;pending<4;pending++)
        {
            await using var f=await Fixture.Create(0,4,combat:true);await f.StartRunning();
            await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));Check.True((await f.Enter()).Accepted);
            foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            var run=f.Leader.Session.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run);var body=new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);body[30]=1;
            Check.Equal("SubDungeonCleared",(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonDeathCommand(actor,f.Leader.Character,body.ToImmutableArray()))).Status);
            for(int at=0;at<4;at++)if(at!=pending)await ConfirmRecovery(f.Players[at],f.Memory);
            var prior=f.Coordinator.For(f.Leader)!;int commits=f.Store.Commits,prepares=f.Store.Prepares;
            var snapshots=f.Players.Select(p=>p.Session.Snapshot).ToArray();
            foreach(SessionCommand command in new SessionCommand[]{new LocalExileStartCommand(),new LocalDungeonSelectCommand(0),
                new LocalDungeonEnterCommand(100000380,true,0){Difficulty=4}})
            {
                var blocked=await f.Coordinator.ExecuteAsync(f.Leader,command);Check.True(!blocked.Accepted,"Member recovery must block every new Exile flow");
                Check.True(blocked.Reason?.Contains("recovery",StringComparison.OrdinalIgnoreCase)==true);
                Check.Equal(commits,f.Store.Commits);Check.Equal(prepares,f.Store.Prepares);Check.True(ReferenceEquals(prior,f.Coordinator.For(f.Leader)));
                for(int at=0;at<4;at++)Check.True(ReferenceEquals(snapshots[at],f.Players[at].Session.Snapshot));
            }
            Check.Equal("ClockIgnored",(await f.Coordinator.TickAsync(prior.Challenge)).Status);
            if(pending==0)
            {
                var failed=await f.Coordinator.ExecuteAsync(f.Leader,new LocalExileFailCommand());Check.True(failed.Accepted,failed.Reason??"Recovery blocked failure handling");
                Check.Equal(LocalExilePhase.Failed,failed.State!.Phase);
                var closed=await f.Coordinator.CloseAsync(f.Leader.Session.Id);Check.True(closed.Accepted,closed.Reason??"Recovery blocked close handling");
                Check.True(f.Coordinator.For(f.Leader) is null);continue;
            }
            await ConfirmRecovery(f.Players[pending],f.Memory);
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
            var entered=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(100000380,true,0){Difficulty=4});
            Check.True(entered.Accepted,entered.Reason??"Confirmed cohort could not enter");Check.Equal(LocalDungeonPhase.Loading,entered.State!.Run.Phase);
            Check.Equal(commits,f.Store.Commits);Check.Equal(prepares,f.Store.Prepares);
        }
    }
    private static async Task DungeonDeadline()
    {
        foreach(bool fromClock in new[]{true,false})
        {
            var clock=new LocalPartyDungeonCoordinatorTests.ManualClock();
            await using var f=await Fixture.Create(0,4,timeProvider:clock,catalog:TwoRooms());
            await f.StartRunning();await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));
            Check.True((await f.Enter()).Accepted);foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            clock.Advance(TimeSpan.FromSeconds(590));var moved=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0));
            Check.True(moved.Accepted,moved.Reason??"Room transition failed");
            foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            clock.Advance(TimeSpan.FromSeconds(9));Check.Equal("ClockIgnored",(await f.Coordinator.TickAsync(moved.State!.Challenge)).Status);
            clock.Advance(TimeSpan.FromSeconds(1));var ended=fromClock?await f.Coordinator.TickAsync(moved.State.Challenge)
                :await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(0,0));
            Check.True(ended.Accepted,ended.Reason??"Dungeon deadline failed");Check.Equal("DungeonTimeout",ended.Status);Check.Equal(LocalExilePhase.Failed,ended.State!.Phase);
            Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
            foreach(var member in ended.Members)AssertRecovery((LocalRevivalOutcome)member.Outcome,moved.State.Run.RunId);
        }
    }
    private static async Task DeathExpiry()
    {
        await using var f=await Fixture.Create(2,1);var player=f.Players[0];
        await f.StartRunning();await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(100000382,true,0){Difficulty=4})).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand())).Accepted);
        var alive=player.Session.Snapshot.Get<LocalDungeonState>()!;int commits=f.Store.Commits;
        Check.Equal("DeathExpiryIgnored",(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDeathExpiryCommand(alive.RunId,alive.DeathCycle))).Status);
        Check.Equal(commits,f.Store.Commits);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalPlayerDeathCommand(1,2,f.Leader.Character))).Accepted);
        var dead=player.Session.Snapshot.Get<LocalDungeonState>()!;commits=f.Store.Commits;
        foreach(var expiry in new[]{new LocalDeathExpiryCommand(Guid.NewGuid(),dead.DeathCycle),new LocalDeathExpiryCommand(dead.RunId,dead.DeathCycle+1),
            new LocalDeathExpiryCommand(dead.RunId,dead.DeathCycle)})
        {
            Check.Equal("DeathExpiryIgnored",(await f.Coordinator.ExecuteAsync(f.Leader,expiry)).Status);
            Check.Equal(commits,f.Store.Commits);Check.Equal(LocalExilePhase.Running,f.Coordinator.For(f.Leader)!.Phase);
        }
        await player.Publish(dead with {Death=dead.Death! with {Started=Stopwatch.GetTimestamp()-11*Stopwatch.Frequency}});
        var ended=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDeathExpiryCommand(dead.RunId,dead.DeathCycle));
        Check.True(ended.Accepted,ended.Reason??"death expiry failed");Check.Equal("DeathExpired",ended.Status);Check.Equal(LocalExilePhase.Failed,ended.State!.Phase);
        AssertRecovery((LocalRevivalOutcome)ended.Members.Single().Outcome,dead.RunId);Check.Equal(100u,player.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(LocalDungeonPhase.Idle,player.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        await ConfirmRecovery(player,f.Memory);
        Check.Equal((byte)1,LocalExileEntryRules.Read(f.Memory.Accounts[player.Account.Account].Assets,100000386,DateTimeOffset.UtcNow).DailyUsed);
    }
    private static ModesCatalog TwoRooms()
    {
        var original=ExileResourceTests.Catalog();var mode=original.Get(0)!;var first=mode.Dungeons[0];
        var start=new LocalDungeonRoom(0,0,101,[],1);var boss=new LocalDungeonRoom(1,0,102,[new(42,135,3)],4);
        var definition=first.Dungeon with {Start=start,BossX=1,BossY=0,Rooms=[start,boss]};
        return new(original.Modes.SetItem(0,mode with {Dungeons=mode.Dungeons.SetItem(0,first with {Dungeon=definition})}));
    }
    private static async Task PartyExpiry()
    {
        await using var f=await Fixture.Create(0,4,combat:true,catalog:TwoRooms());await f.StartRunning();
        await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));Check.True((await f.Enter()).Accepted);
        foreach(var member in f.Players)Check.True((await f.Coordinator.ExecuteAsync(member.Identity,new LocalDungeonLoadedCommand())).Accepted);
        async Task Fall(LocalPartyDungeonCoordinatorTests.Player member)
            =>Check.True((await f.Coordinator.ExecuteAsync(member.Identity,new LocalPlayerDeathCommand(1,2,member.Identity.Character))).Accepted);
        async Task<LocalDeathExpiryCommand> Expire(LocalPartyDungeonCoordinatorTests.Player member)
        {
            var run=member.Session.Snapshot.Get<LocalDungeonState>()!;
            await member.Publish(run with {Death=run.Death! with {Started=Stopwatch.GetTimestamp()-11*Stopwatch.Frequency}});
            return new(run.RunId,run.DeathCycle);
        }
        var leader=f.Players[0];await Fall(leader);var expiry=await Expire(leader);int commits=f.Store.Commits;
        var ignored=await f.Coordinator.ExecuteAsync(f.Leader,expiry);
        Check.Equal("DeathExpiryIgnored",ignored.Status);Check.True(ignored.Members.IsEmpty);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalCoinRevivalCommand(f.Leader.Character))).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonReturnCommand())).Accepted);
        Check.Equal(commits,f.Store.Commits);
        var moved=await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonMoveCommand(1,0));
        Check.True(moved.Accepted,moved.Reason??"The living party could not advance");Check.Equal(4,moved.Members.Length);
        foreach(var member in f.Players)Check.True((await f.Coordinator.ExecuteAsync(member.Identity,new LocalDungeonLoadedCommand())).Accepted);
        Check.Equal(0u,leader.Account.Selected!.Gameplay.Progression.Hp);
        foreach(var member in f.Players.Skip(1)){await Fall(member);if(member!=f.Players[^1])await Expire(member);}
        Check.Equal("DeathExpiryIgnored",(await f.Coordinator.ExecuteAsync(f.Leader,expiry)).Status);
        var last=f.Players[^1];await Expire(last);
        var ended=await f.Coordinator.TickAsync(f.Coordinator.For(f.Leader)!.Challenge);
        Check.Equal(LocalExilePhase.Failed,ended.State!.Phase);Check.Equal("DeathExpired",ended.Status);Check.Equal(4,ended.Members.Length);
        foreach(var member in f.Players)Check.Equal(100u,member.Account.Selected!.Gameplay.Progression.Hp);
    }
    private static void AssertRecovery(LocalRevivalOutcome returned,Guid retiredRun)
    {
        var recovery=returned.Recovery;Check.True(recovery is not null,"Admitted Exile return omitted its native recovery fence");
        Check.Equal((ushort)72,recovery!.RaidChannel);Check.Equal(retiredRun,recovery.RunId);Check.True(recovery.Current(returned.Account));
        Check.True(!recovery.Current(returned.Account with {OwnerGuid=Guid.NewGuid()}));
        Check.True(!recovery.Current(returned.Account with {Epoch=returned.Account.Epoch+1}));
        Check.True(!recovery.Current(returned.Account with {Selected=returned.Account.Selected! with {Id=ushort.MaxValue}}));
    }
    private static async Task ConfirmRecovery(LocalPartyDungeonCoordinatorTests.Player player,LocalPartyDungeonCoordinatorTests.MemoryStore store)
    {
        var executor=new LocalRevivalExecutor(store,new FoundationExecutor());
        var effect=await executor.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),new(player.Session.Id,player.Session.Snapshot),default);
        Check.True(effect.Outcome is LocalTownRecoveryOutcome {Restored:true});await player.Publish(effect.Outcome!.StateChanges.ToArray());
        Check.Equal(LocalTownRecovery.Empty,player.Session.Snapshot.Get<LocalTownRecovery>());
    }
    internal sealed class Fixture : IAsyncDisposable
    {
        public LocalPartyWorld World {get;}=new();public LocalPartyDungeonCoordinatorTests.MemoryStore Memory {get;}=new();
        public List<LocalPartyDungeonCoordinatorTests.Player> Players {get;}=[];public AtomicStore Store {get;}
        public LocalExileCoordinator Coordinator {get;}public LocalPartyIdentity Leader=>Players[0].Identity;public ILocalExileCatalog Catalog {get;}
        public CountingRewards? RewardCatalog {get;}
        private readonly LocalPartyDungeonCoordinatorTests.ManualClock _clock;
        private Fixture(bool combat,bool rewards,LocalPartyDungeonCoordinatorTests.ManualClock? timeProvider,ILocalExileCatalog? catalog)
        {
            _clock=timeProvider??new();
            Store=new(Memory);Catalog=catalog??ExileResourceTests.Catalog(readMap:combat?_=>"[monster]\n109010897 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n":null);
            if(rewards)RewardCatalog=new(LocalBlackExileRewardCatalog.Parse("[dungeon special reward add]\n[dungeon]\n100000381 0 1 1 100 0 4 1 0 1\n[/dungeon]\n[/dungeon special reward add]\n[double reward dungeon list]\n100000381\n[/double reward dungeon list]\n",
                [Catalog.Get(0)!.FinalDungeon.Dungeon],id=>id==100
                    ?new(false,"stackable/100.stk","[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 500 1 1\n[/etc]\n[/booster info]\n",new string('A',64))
                    :id==500?new(false,"stackable/500.stk","[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[material]` 0\n",new string('A',64))
                    :throw new InvalidDataException("Synthetic reward source missing")));
            Coordinator=new(World,Memory,Memory,Store,Catalog,capture=>
            {
                ICommandExecutor ordinary=new LocalRevivalExecutor(capture,new LocalDungeonExecutor(Memory,new Towns(),new EmptyCatalog(),new FoundationExecutor(),capture));
                return combat?new LocalDungeonCombatExecutor(capture,new Quests(),new Progression(),new Experience(),ordinary,true,
                    enableServerQuestDropRolls:false,nativeDropOnly:true):ordinary;
            },peerReady:_=>true,timeProvider:_clock,rewardCatalog:RewardCatalog);
        }
        public static async Task<Fixture> Create(ushort mode,int count,bool combat=false,bool rewards=false,LocalPartyDungeonCoordinatorTests.ManualClock? timeProvider=null,ILocalExileCatalog? catalog=null)
        {
            var f=new Fixture(combat,rewards,timeProvider,catalog);
            for(int i=1;i<=count;i++)
            {
                var p=await LocalPartyDungeonCoordinatorTests.Player.Create(i,f.Memory,72);
                var character=p.Account.Selected!;character=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty with
                    {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12361,1)}}};
                var account=p.Account with {Phase=LocalEntryPhase.Selected,Selected=character,Characters=[character]};var assets=f.Memory.Accounts[account.Account].Assets;
                f.Memory.Accounts[account.Account]=new(account,assets);
                await p.Publish(account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(93,1,990,328,5))
                    {SpecialChannelId=72,SelectionGeneration=1});f.Players.Add(p);
            }
            var set=await f.World.SetAsync(f.Leader,LocalPartyPreferences.Default with {Capacity=mode==0?(byte)4:(byte)1,Difficulty=5,SemiRaidType=7,SemiRaidMode=mode});
            Check.True(set.Accepted,set.Reason??"native Exile party failed");
            foreach(var p in f.Players.Skip(1))
            {Check.True((await f.World.InviteAsync(f.Leader,p.Identity,1)).Accepted);Check.True((await f.World.AnswerAsync(p.Identity,f.Leader.Character,true)).Accepted);}
            return f;
        }
        public async Task<LocalExileResult> StartRunning()
        {
            var start=await Coordinator.ExecuteAsync(Leader,new LocalExileStartCommand());
            Check.True(start.Accepted,start.Reason??"Exile start failed");
            _clock.Advance(TimeSpan.FromSeconds(3));
            var running=await Coordinator.TickAsync(start.State!.Challenge);
            Check.Equal(LocalExilePhase.Running,running.State!.Phase);
            return running;
        }
        public Task<LocalExileResult> Enter()=>Coordinator.ExecuteAsync(Leader,new LocalDungeonEnterCommand(100000377,true,0){Difficulty=4});
        public async ValueTask DisposeAsync(){foreach(var p in Players)await p.Session.DisposeAsync();await World.DisposeAsync();}
    }
    internal sealed class AtomicStore(LocalPartyDungeonCoordinatorTests.MemoryStore memory) : ILocalExileStore
    {
        public int Commits {get;private set;}public int Prepares {get;private set;}public Exception? Error {get;set;}
        public bool FailRewardPrepare {get;set;}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareExileAsync(LocalExileWritePlan plan,CancellationToken token)
        {
            Prepares++;
            if(FailRewardPrepare&&plan.Kind==LocalExileWriteKind.Reward)throw new LocalEntryPersistenceException("test reward prepare rollback",new IOException());
            LocalExileWriteRules.Validate(plan);
            foreach(var member in plan.Members)if(member.BattlePassCombat is {} combat)_=combat.Events(member.Expected,member.Before,member.Assets);
            var proposed=plan.Members.Select(m=>
            {
                long revision=m.Before.Revision+1;
                var items=m.Assets.Items.Select(i=>i.InstanceId==Guid.Empty?i with {InstanceId=Guid.NewGuid()}:i).ToImmutableArray();
                var grants=items.Where(i=>m.Assets.Items.Any(p=>p.InstanceId==Guid.Empty&&p.Location==i.Location&&p.Slot==i.Slot))
                    .Select(i=>new LocalAssetGrantResult(i.InstanceId,i.Template.TemplateId,i.Location,i.Slot,i.Count)).ToImmutableArray();
                var assets=m.Assets with {Items=items,Revision=revision,
                    Receipts=m.Assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision,
                        Grants=grants.IsEmpty?p.Value.Grants:grants}:p.Value)};
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(m.Expected,m.Before,m.Character,assets),assets);
            }).ToImmutableArray();return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Prepared(this,memory,proposed));
        }
        private sealed class Prepared(AtomicStore store,LocalPartyDungeonCoordinatorTests.MemoryStore memory,ImmutableArray<LocalPartyDungeonMemberResult> members) : IPreparedLocalPartyDungeonWrite
        {
            public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>members;
            public void Commit(){if(store.Error is {} error)throw error;foreach(var member in members)memory.Accounts[member.Account.Account]=member;store.Commits++;}
            public void Dispose() { }
        }
    }
    private sealed class Towns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class EmptyCatalog : ILocalDungeonCatalog
    {public ImmutableArray<uint> Available(int gate,byte level)=>[];public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;}
    private sealed class ModesCatalog(ImmutableArray<LocalExileModeDefinition> modes) : ILocalExileCatalog
    {public ImmutableArray<LocalExileModeDefinition> Modes=>modes;public LocalExileModeDefinition? Get(ushort mode)=>modes.SingleOrDefault(m=>m.Mode==mode);
        public LocalExileDungeonDefinition? FindDungeon(uint id)=>modes.SelectMany(m=>m.Dungeons).SingleOrDefault(d=>d.Dungeon.Id==id);}
    private sealed class Quests : ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;}
    private sealed class Progression : ILocalProgressionCatalog
    {public long ThresholdForNext(byte level)=>long.MaxValue;public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats stats)=>stats;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>0;}
    internal sealed class CountingRewards(ILocalBlackExileRewardCatalog source) : ILocalBlackExileRewardCatalog
    {
        public int Calls {get;private set;}public ImmutableArray<LocalBlackExileRewardPrepared> Prepared=>source.Prepared;
        public LocalBlackExileRewardPrepared? Get(uint actualDungeon)=>source.Get(actualDungeon);
        public LocalBlackExileRewardPlan Plan(uint actualDungeon,int stage,Func<uint,uint> random,DateTimeOffset now)
        {Calls++;return source.Plan(actualDungeon,stage,random,now);}
        public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition definition,int stage,Func<uint,uint> random,DateTimeOffset now)
        {Calls++;return source.Plan(definition,stage,random,now);}
    }
}
