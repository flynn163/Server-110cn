using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class BlackPurgatoryEntryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black Purgatory unlimited admission exceeds byte counters preserves fatigue and native provenance",Unlimited);
        yield return("Black Purgatory living players continue after a follower or leader death until the last revival window expires",PartyDeath);
        yield return("Black Purgatory changed native death statistics replay the permanent kill without another award",RepeatedDeathStatistics);
        yield return("Black Purgatory native provenance rejects copied owner mode party actor and resource identities",Identity);
        yield return("Black Purgatory entry journal rejects malformed and unpaired durable admission facts",Journal);
        yield return("Black Purgatory guide countdown admits once and waits for real room loading",()=>Admission(1,2));
        yield return("Black Purgatory four actual members share one normal admission transaction",()=>Admission(4,0));
        yield return("Black Purgatory squad fallback keeps one actual member without fabricated teammates",()=>Admission(1,5));
        yield return("Black Purgatory single countdown admits its actual member once",()=>Admission(1,6));
        yield return("Black Purgatory known rollback preserves every selector fatigue quota and pending challenge",Rollback);
        yield return("Black Purgatory committed clear draws only at movie close and freezes reward period across death and claim rollback",CombatAndClaim);
        yield return("Black Purgatory retreat continuation and replay expose the native dungeon outcome without another debit",RetreatResume);
        yield return("Black Purgatory stale death expiry cannot terminate a different run cycle or living challenge",StaleExpiry);
        yield return("Black Purgatory actual follower can synchronize kind1 for the frozen cohort without saving progress",StageMembers);
        yield return("Black Purgatory dead-member retreat heals all original owners and installs the native recovery barrier before continuation",RetreatRecovery);
    }
    private static Task Unlimited()
    {
        foreach(ushort id in new ushort[]{0,2,5,6})
        {
            var (account,assets)=LocalEvildomWarAdmissionTests.Source();var mode=new MemoryCatalog(id).Mode;
            var flag=typeof(LocalBlackPurgatoryModeRules).GetProperty("UnlimitedChallenges");
            Check.True(flag is not null,"Black Purgatory immutable rules must carry explicit unlimited challenge policy");flag!.SetValue(mode.Rules,true);
            for(int i=0;i<260;i++)
            {
                var character=account.Selected! with {Gameplay=account.Selected!.Gameplay with
                    {Progression=account.Selected.Gameplay.Progression with {Fatigue=100},
                    Quests=account.Selected.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12392,1)}}};
                account=account with {Selected=character,Characters=[character]};Guid challenge=Guid.NewGuid();
                var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Loading,-73,[mode.DungeonId],mode.Dungeon,12)
                    {RunId=Guid.NewGuid(),SharedPartyGeneration=Guid.NewGuid(),Room=mode.Dungeon.Start,ActorFirst=402,RequestedDungeon=mode.DungeonId,PartyMemberCount=id==0?(byte)4:(byte)1};
                var marker=new LocalBlackPurgatoryRunIdentity(challenge,run.RunId,run.SharedPartyGeneration,id,mode.DungeonId,
                    mode.Dungeon.MazeIndex,mode.SourceHash,mode.Dungeon.ResourceHash,12,402,run.Room.X,run.Room.Y,run.Room.MapId,
                    id==0?[character.Id,101,102,103]:[character.Id]);run=run with {BlackPurgatoryEntry=marker};
                var plan=LocalBlackPurgatoryEntryRules.Plan(account,assets,run,mode,1,LocalEvildomWarAdmissionTests.Now);
                Check.Equal((ushort)70,plan.Character.Gameplay.Progression.Fatigue);long revision=assets.Revision+1;
                assets=plan.Assets with {Revision=revision,Receipts=plan.Assets.Receipts.ToImmutableDictionary(p=>p.Key,
                    p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
                character=plan.Character with {Revision=revision};account=account with {Selected=character,Characters=[character]};
                LocalBlackPurgatoryEntryRules.Require(account,assets,run);
                Check.Throws<InvalidDataException>(()=>LocalBlackPurgatoryEntryRules.Plan(account,assets,run,mode,1,LocalEvildomWarAdmissionTests.Now));
            }
            Check.Equal(260,assets.Receipts.Count);
            Check.Equal((byte)0,LocalBlackPurgatoryEntryRules.Read(assets,LocalEvildomWarAdmissionTests.Now).WeeklyUsed);
        }
        return Task.CompletedTask;
    }
    private static Task Identity()
    {
        var room=new LocalDungeonRoom(0,0,123,[new(9,135,3)]);string hash=new('A',64);
        var definition=new LocalDungeonDefinition(100000526,100,0,0,0,room){Rooms=[room],Difficulty=2,ResourceHash=hash};
        var run=new LocalDungeonState(Guid.NewGuid(),1,7,LocalDungeonPhase.Loading,-73,[100000526],definition,12)
            {RunId=Guid.NewGuid(),SharedPartyGeneration=Guid.NewGuid(),RequestedDungeon=100000526,ActorFirst=402};
        var identity=new LocalBlackPurgatoryRunIdentity(Guid.NewGuid(),run.RunId,run.SharedPartyGeneration,2,definition.Id,0,hash,hash,12,402,0,0,123,[7]);
        run=run with {BlackPurgatoryEntry=identity};Check.True(identity.Matches(run));
        Check.True(!identity.Matches(run with {RunId=Guid.NewGuid()}));Check.True(!identity.Matches(run with {ActorFirst=403}));
        Check.True(!(identity with {Mode=6}).Matches(run));Check.True(!(identity with {MemberCharacters=[8]}).Matches(run));
        byte[] body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,402);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),7);
        Check.True(LocalBlackPurgatoryCombatRules.SharedOwner(run,new(402,7,body.ToImmutableArray())));
        Check.True(!LocalBlackPurgatoryCombatRules.SharedOwner(run,new(402,8,[])));return Task.CompletedTask;
    }
    private static Task Journal()
    {
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,7,1,[]);var now=new DateTimeOffset(2026,11,13,12,0,0,TimeSpan.FromHours(8));
        var counts=LocalBlackPurgatoryEntryRules.Read(assets,now);Check.Equal((byte)0,counts.DailyUsed);Check.Equal((byte)0,counts.WeeklyUsed);
        string key=LocalBlackPurgatoryEntryRules.RunKey(Guid.NewGuid());
        var broken=assets with {Receipts=assets.Receipts.Add(key,new(key,"{}","admitted",1))};
        Check.Throws<InvalidDataException>(()=>LocalBlackPurgatoryEntryRules.Read(broken,now));return Task.CompletedTask;
    }
    private static async Task Admission(int count,ushort mode)
    {
        await using var f=await RuntimeFixture.Create(count,mode);
        var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());Check.True(armed.Accepted,armed.Reason??"arm rejected");
        Check.Equal("StartArmed",armed.Status);Check.Equal(0,f.Store.Commits);
        var early=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId));Check.Equal("CountdownPending",early.Status);
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
        var entered=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State.ChallengeId));Check.True(entered.Accepted,entered.Reason??"entry rejected");
        Check.Equal("EntryStarted",entered.Status);Check.Equal(1,f.Store.Commits);Check.Equal(count,entered.Members.Length);
        foreach(var player in f.Base.Players)
        {
            Check.Equal(LocalEntryPhase.Selected,player.Account.Phase);Check.Equal((ushort)30,player.Account.Selected!.Gameplay.Progression.Fatigue);
            var run=player.Session.Snapshot.Get<LocalDungeonState>()!;Check.True(run.Current(player.Account));Check.Equal(entered.State!.Run.RunId,run.RunId);
            Check.Equal((byte)count,run.PartyMemberCount);Check.Equal((byte)1,LocalBlackPurgatoryEntryRules.Read(f.Base.Store.Accounts[player.Account.Account].Assets,f.Now).DailyUsed);
        }
        var replay=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonEnterCommand(f.Catalog.Mode.DungeonId,true,0){Difficulty=2});
        Check.Equal("EntryReplay",replay.Status);Check.Equal(1,f.Store.Commits);
        foreach(var player in f.Base.Players)
        {var loaded=await f.Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand());Check.True(loaded.Accepted);}
        Check.Equal(LocalDungeonPhase.Ready,f.Coordinator.For(f.Base.Leader)!.Run.Phase);
        await LocalPartyDungeonPersonalActionsTests.Verify(f.Base.Players[0].Session);
        await LocalPartyDungeonPersonalActionsTests.PersonalMaterialPickup(f.Base.Players[^1].Session, f.Base.Store);
        var blocked=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonMoveCommand(1,0));Check.True(!blocked.Accepted);
    }
    private static async Task Rollback()
    {
        await using var f=await RuntimeFixture.Create(4,0);var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        Check.True(armed.Accepted,armed.Reason??"arm rejected");f.Base.Clock.Advance(TimeSpan.FromSeconds(5));f.Store.Rollback=true;
        var result=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId));
        Check.True(!result.Accepted);Check.Equal(0,f.Store.Commits);
        foreach(var player in f.Base.Players)
        {Check.Equal((ushort)60,player.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(LocalDungeonPhase.Selecting,player.Session.Snapshot.Get<LocalDungeonState>()!.Phase);}
        Check.Equal(armed.State.ChallengeId,f.Coordinator.For(f.Base.Leader)!.ChallengeId);
    }
    private static async Task CombatAndClaim()
    {
        await using var f=await RuntimeFixture.Create(4,0,new(2026,11,19,5,59,0,TimeSpan.FromHours(8)));var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));Check.True((await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId))).Accepted);
        async Task Load(){foreach(var player in f.Base.Players)Check.True((await f.Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);}
        async Task<LocalBlackPurgatoryResult> Kill(bool accepted=true)
        {
            var run=f.Coordinator.For(f.Base.Leader)!.Run;ushort actor=LocalDungeonNavigation.ActorBase(run);byte[] body=new byte[74];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Base.Leader.Character);
            var result=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonDeathCommand(actor,f.Base.Leader.Character,body.ToImmutableArray()));
            if(!accepted){Check.True(!result.Accepted);return result;}
            Check.True(result.Accepted,result.Reason??"death rejected");
            foreach(var player in f.Base.Players)
            {
                var scene=player.Session.Snapshot.Get<LocalDungeonState>()!;var assets=f.Base.Store.Accounts[player.Account.Account].Assets;
                var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(scene,scene.Room!,actor)];
                var input=System.Text.Json.JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
                Check.Bytes(body,Convert.FromBase64String(input.Body));
            }
            return result;
        }
        await Load();f.Store.Rollback=true;await Kill(accepted:false);Check.Equal(0,f.Coordinator.For(f.Base.Leader)!.Stage);
        f.Store.Rollback=false;var nonterminal=await Kill();Check.Equal(1,nonterminal.State!.Stage);
        Check.True((await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonMoveCommand(1,0))).Accepted);await Load();
        var early=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalOculusMovieCompletedCommand());Check.True(!early.Accepted);
        int priorCommits=f.Store.Commits;f.Store.Rollback=true;await Kill(accepted:false);
        Check.Equal(priorCommits,f.Store.Commits);Check.Equal(0,f.Rewards.Draws);
        Check.Equal(LocalBlackPurgatoryPhase.Running,f.Coordinator.For(f.Base.Leader)!.Phase);
        Check.True(f.Coordinator.For(f.Base.Leader)!.PendingRewards.IsEmpty);
        f.Store.Rollback=false;var clear=await Kill();Check.Equal(LocalBlackPurgatoryPhase.Cleared,clear.State!.Phase);Check.Equal(0,f.Rewards.Draws);
        foreach(var player in f.Base.Players)
            Check.True(f.Coordinator.ClearProof(player.Account,f.Base.Store.Accounts[player.Account.Account].Assets,player.Session.Snapshot.Get<LocalDungeonState>()!,clear.State).Length>0);
        f.Store.Rollback=true;var failed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalOculusMovieCompletedCommand());Check.True(!failed.Accepted);Check.Equal(4,f.Rewards.Draws);
        var frozen=f.Coordinator.For(f.Base.Leader)!;Check.Equal(f.Now.ToUniversalTime(),frozen.PendingRewardPlannedAt);
        string frozenPlans=System.Text.Json.JsonSerializer.Serialize(frozen.PendingRewards);
        f.Now=f.Now.AddMinutes(2);Check.Equal(20261119L,LocalOculusEntryRules.Periods(f.Now).Week);
        f.Store.Rollback=false;var granted=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalOculusMovieCompletedCommand());Check.True(granted.Accepted,granted.Reason??"claim rejected");
        Check.Equal("RewardGranted",granted.Status);Check.Equal(4,f.Rewards.Draws);
        Check.Equal(frozen.PendingRewardPlannedAt,granted.State!.PendingRewardPlannedAt);
        Check.Equal(frozenPlans,System.Text.Json.JsonSerializer.Serialize(granted.State.PendingRewards));
        foreach(var player in f.Base.Players)
        {
            var assets=f.Base.Store.Accounts[player.Account.Account].Assets;Check.Equal(1U,LocalItemRules.All(assets).Single().Count);
            var claim=System.Text.Json.JsonSerializer.Deserialize<LocalBlackExileRewardClaimInput>(assets.Receipts[LocalBlackExileRewardRules.ClaimKey(clear.State.ChallengeId)].Input)!;
            Check.Equal(20261112L,claim.Period);
        }
        int commits=f.Store.Commits;var replay=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalOculusMovieCompletedCommand());Check.Equal("RewardReplay",replay.Status);Check.Equal(commits,f.Store.Commits);
    }
    private static async Task RetreatResume()
    {
        await using var f=await RuntimeFixture.Create(1,2);var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));Check.True((await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId))).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonLoadedCommand())).Accepted);
        var original=f.Base.Players[0].Session.Snapshot.Get<LocalDungeonState>()!;
        var retreat=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]));Check.True(retreat.Accepted);
        Check.True(f.Base.Players[0].Session.Snapshot.Get<LocalTownRecovery>() is {RaidChannel:73});
        await f.Base.Players[0].Publish(LocalTownRecovery.Empty);int commits=f.Store.Commits;
        var resumed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonEnterCommand(f.Catalog.Mode.DungeonId,true,0){Difficulty=2});
        Check.True(resumed.Accepted,resumed.Reason??"continuation rejected");Check.True(resumed.Members.Single().Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryResumed,Apply:true});
        Check.Equal(original.RunId,((LocalDungeonOutcome)resumed.Members.Single().Outcome).Run.RunId);Check.Equal(commits,f.Store.Commits);
        var replay=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonEnterCommand(f.Catalog.Mode.DungeonId,true,0){Difficulty=2});
        Check.True(replay.Members.Single().Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryReplay,Apply:false});Check.Equal(commits,f.Store.Commits);
    }
    private static async Task PartyDeath()
    {
        foreach(int fallenIndex in new[]{3,0})
        {
            await using var f=await RuntimeFixture.Create(4,0);
            var team=f.Base.Players;var leader=f.Base.Leader;
            var fallen=team[fallenIndex];var survivor=team[fallenIndex==0?1:0];
            Task<LocalBlackPurgatoryResult> Send(int index,SessionCommand command)=>f.Coordinator.ExecuteAsync(team[index].Identity,command);
            async Task Load()
            {
                foreach(var p in team)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            }
            async Task Fall(int index)
            {
                var dead=await Send(index,new LocalPlayerDeathCommand(1,2,team[index].Identity.Character));
                Check.True(dead.Accepted,dead.Reason??dead.Status);
            }
            async Task<LocalDeathExpiryCommand> Expire(int index)
            {
                var p=team[index];var run=p.Session.Snapshot.Get<LocalDungeonState>()!;
                await p.Publish(run with {Death=run.Death! with {Started=System.Diagnostics.Stopwatch.GetTimestamp()-11*System.Diagnostics.Stopwatch.Frequency}});
                return new(run.RunId,run.DeathCycle);
            }
            var armed=await Send(0,new LocalBlackPurgatoryStartCommand());
            f.Base.Clock.Advance(TimeSpan.FromSeconds(5));var clock=new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId);
            Check.True((await Send(0,clock)).Accepted);await Load();
            await Fall(fallenIndex);
            var expiry=await Expire(fallenIndex);int writes=f.Store.Commits;
            Check.Equal("ExpiryIgnored",(await Send(fallenIndex,expiry)).Status);
            Check.Equal("ClockIgnored",(await Send(0,clock)).Status);
            Check.True(!(await Send(fallenIndex,new LocalCoinRevivalCommand(fallen.Identity.Character))).Accepted);
            Check.True(!(await Send(fallenIndex,new LocalDungeonReturnCommand())).Accepted);
            Check.Equal(writes,f.Store.Commits);
            Check.Equal(0U,fallen.Account.Selected!.Gameplay.Progression.Hp);
            async Task Kill()
            {
                var run=f.Coordinator.For(leader)!.Run;ushort actor=LocalDungeonNavigation.ActorBase(run);
                byte[] body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),survivor.Identity.Character);
                var kill=await f.Coordinator.ExecuteAsync(survivor.Identity,new LocalDungeonDeathCommand(actor,survivor.Identity.Character,[..body]));
                Check.True(kill.Accepted,kill.Reason??kill.Status);
            }
            await Kill();
            Check.True(!(await Send(fallenIndex,new LocalDungeonMoveCommand(1,0))).Accepted);
            if(fallenIndex!=0)Check.True(!(await Send(1,new LocalDungeonMoveCommand(1,0))).Accepted);
            var move=await f.Coordinator.ExecuteAsync(survivor.Identity,new LocalDungeonMoveCommand(1,0));
            Check.True(move.Accepted,move.Reason??move.Status);await Load();
            Check.True(fallen.Session.Snapshot.Get<LocalDungeonState>()!.Death is not null);
            Check.True(team.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Room!.X==1));
            if(fallenIndex!=0)
            {
                await Kill();
                Check.Equal(LocalBlackPurgatoryPhase.Cleared,f.Coordinator.For(leader)!.Phase);
                var terminal=fallen.Session.Snapshot.Get<LocalDungeonState>()!;
                var assets=f.Base.Store.Accounts[fallen.Account.Account].Assets;
                Check.Throws<InvalidDataException>(()=>f.Coordinator.ClearProof(fallen.Account,assets,
                    terminal with {DeathCycle=terminal.DeathCycle+1},f.Coordinator.For(leader)!));
                Check.Equal("RewardGranted",(await Send(0,new LocalOculusMovieCompletedCommand())).Status);
                Check.Equal("RewardReplay",(await Send(0,new LocalOculusMovieCompletedCommand())).Status);
                Check.Equal(4,f.Rewards.Draws);
                continue;
            }
            foreach(int i in Enumerable.Range(0,team.Count).Where(i=>i!=fallenIndex))await Fall(i);
            Check.Equal("ExpiryIgnored",(await Send(fallenIndex,expiry)).Status);
            foreach(int i in Enumerable.Range(0,team.Count).Where(i=>i!=fallenIndex))await Expire(i);
            Check.Equal("Failed",(await Send(0,clock)).Status);
            Check.True(team.All(p=>p.Session.Snapshot.Get<LocalTownRecovery>()?.RaidChannel==73));
        }
    }
    private static async Task StaleExpiry()
    {
        await using var f=await RuntimeFixture.Create(1,2);var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId));
        await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonLoadedCommand());var player=f.Base.Players[0];var run=player.Session.Snapshot.Get<LocalDungeonState>()!;
        foreach(var expiry in new[]{new LocalDeathExpiryCommand(Guid.NewGuid(),0),new LocalDeathExpiryCommand(run.RunId,0)})
        {var ignored=await f.Coordinator.ExecuteAsync(f.Base.Leader,expiry);Check.Equal("ExpiryIgnored",ignored.Status);Check.Equal(LocalBlackPurgatoryPhase.Running,f.Coordinator.For(f.Base.Leader)!.Phase);}
        Check.True((await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalPlayerDeathCommand(1,2,f.Base.Leader.Character))).Accepted);
        run=player.Session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal("ExpiryIgnored",(await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle+1))).Status);
        Check.Equal("ExpiryIgnored",(await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle))).Status);
        await player.Publish(run with {Death=run.Death! with {Started=System.Diagnostics.Stopwatch.GetTimestamp()-11*System.Diagnostics.Stopwatch.Frequency}});
        var expired=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle));Check.Equal("Failed",expired.Status);
    }
    private static async Task RetreatRecovery()
    {
        await using var f=await RuntimeFixture.Create(4,0);var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId));
        foreach(var player in f.Base.Players)await f.Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand());
        var fallen=f.Base.Players[1];Check.True((await f.Coordinator.ExecuteAsync(fallen.Identity,new LocalPlayerDeathCommand(1,2,fallen.Identity.Character))).Accepted);
        Check.Equal(0U,fallen.Account.Selected!.Gameplay.Progression.Hp);Guid run=f.Coordinator.For(f.Base.Leader)!.Run.RunId;
        var coins=f.Base.Players.Select(player=>f.Base.Store.Accounts[player.Account.Account].Assets.Coin).ToArray();int commits=f.Store.Commits;
        var returned=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]));
        Check.True(returned.Accepted,returned.Reason??"dead-member retreat rejected");Check.Equal(commits+1,f.Store.Commits);
        foreach(var player in f.Base.Players)
        {
            Check.Equal(100U,player.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(100U,player.Account.Selected.Gameplay.Progression.Mp);
            Check.Equal((ushort)30,player.Account.Selected.Gameplay.Progression.Fatigue);Check.Equal(LocalEntryPhase.Selected,player.Account.Phase);
            var recovery=player.Session.Snapshot.Get<LocalTownRecovery>()!;Check.Equal((ushort)73,recovery.RaidChannel);Check.Equal(run,recovery.RunId);Check.True(recovery.Current(player.Account));
        }
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonEnterCommand(f.Catalog.Mode.DungeonId,true,0){Difficulty=2})).Accepted);
        foreach(var player in f.Base.Players)await player.Publish(LocalTownRecovery.Empty);
        var resumed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonEnterCommand(f.Catalog.Mode.DungeonId,true,0){Difficulty=2});Check.True(resumed.Accepted,resumed.Reason??"healed continuation rejected");
        Check.True(f.Base.Players.All(player=>player.Session.Snapshot.Get<LocalDungeonState>()!.Death is null));
        Check.True(coins.SequenceEqual(f.Base.Players.Select(player=>f.Base.Store.Accounts[player.Account.Account].Assets.Coin)));
    }
    private sealed class RuntimeFixture : IAsyncDisposable
    {
        public LocalPartyDungeonCoordinatorTests.Fixture Base {get;private init;}=null!;
        public BlackStore Store {get;private init;}=null!;
        public MemoryCatalog Catalog {get;private init;}=null!;
        public LocalBlackPurgatoryCoordinator Coordinator {get;private set;}=null!;
        public MemoryRewards Rewards {get;}=new();
        public DateTimeOffset Now {get;set;}=new(2026,11,13,12,0,0,TimeSpan.FromHours(8));
        public static async Task<RuntimeFixture> Create(int count,ushort mode,DateTimeOffset? now=null,ILocalAwakeningMaterialDropCatalog? materials=null,bool stageClient=false)
        {
            static ICommandExecutor StageOwner(LocalPartyDungeonCoordinatorTests.MemoryStore store,ICommandExecutor inner)
                =>new LocalPartyDungeonGuardExecutor(new LocalSkillsExecutor(new PreferenceStore(store),new LocalGameplayRulesTests.SkillsCatalog(),
                    new Progression(),new LocalCommerceExecutor(store,new ClosedStageCommerce(),new StageItems(),inner)));
            var root=await LocalPartyDungeonCoordinatorTests.Fixture.Create(1,73,stageClient?StageOwner:null);
            for(int id=2;id<=count;id++)
                root.Players.Add(await LocalPartyDungeonCoordinatorTests.Player.Create(id,root.Store,73,stageClient?inner=>StageOwner(root.Store,inner):null));
            var f=new RuntimeFixture{Base=root,Store=new(root.Store),Catalog=new(mode,stageBoss:stageClient),Now=now??new(2026,11,13,12,0,0,TimeSpan.FromHours(8))};
            foreach(var player in root.Players)
            {
                var character=player.Account.Selected!;character=character with {Gameplay=character.Gameplay with
                    {Progression=character.Gameplay.Progression with {Fatigue=60,FatigueDay=LocalProgressionRules.DayKey(f.Now)},
                     Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.SetItem(12392,1)}}};
                var account=player.Account with {Phase=LocalEntryPhase.Selected,Selected=character,Characters=[character]};
                root.Store.Accounts[account.Account]=root.Store.Accounts[account.Account] with {Account=account};
                await player.Publish(account,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(85,2,350,220,5)){SpecialChannelId=73,SelectionGeneration=1});
            }
            var set=await root.World.SetAsync(root.Leader,LocalPartyPreferences.Default with {SemiRaidType=8,SemiRaidMode=mode,Difficulty=5,Capacity=mode==0?(byte)4:(byte)1});Check.True(set.Accepted,set.Reason??"party rejected");
            foreach(var player in root.Players.Skip(1))
            {Check.True((await root.World.InviteAsync(root.Leader,player.Identity,1)).Accepted);Check.True((await root.World.AnswerAsync(player.Identity,root.Leader.Character,true)).Accepted);}
            f.Coordinator=new(root.World,root.Store,root.Store,f.Store,f.Catalog,
                eventPlannerFactory:assets=>new LocalDungeonCombatExecutor(assets,new EmptyQuests(),new Progression(),new Experience(),
                    new LocalDungeonExecutor(root.Store,new LocalPartyDungeonCoordinatorTests.Towns(),new LocalPartyDungeonCoordinatorTests.DungeonCatalog(),
                        new LocalRevivalExecutor(assets,new FoundationExecutor()),assets),true,timeProvider:root.Clock,materialDrops:materials),
                timeProvider:root.Clock,clock:()=>f.Now,rewardCatalog:f.Rewards);return f;
        }
        public ValueTask DisposeAsync()=>Base.DisposeAsync();
    }
    internal sealed class MemoryCatalog : ILocalBlackPurgatoryCatalog
    {
        public LocalBlackPurgatoryModeDefinition Mode {get;}
        public MemoryCatalog(ushort mode,bool unlimited=false,bool stageBoss=false,bool extraMonster=false)
        {
            string hash=new('A',64);uint id=mode switch {0=>100000521,2=>100000526,5=>100000527,_=>100002663};
            var start=new LocalDungeonRoom(0,0,10,[new(100,135,stageBoss?(byte)3:(byte)0)],1);var boss=new LocalDungeonRoom(1,0,11,[new(101,135,3)],4);
            if(extraMonster)start=start with {Monsters=start.Monsters.Add(new(42,135,0))};
            var dungeon=new LocalDungeonDefinition(id,100,0,1,0,start){Rooms=[start,boss],BasisLevel=135,Difficulty=2,ResourceHash=hash,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=30,RoomFatigueCost=0};
            var rules=new LocalBlackPurgatoryModeRules{UnlimitedChallenges=unlimited,NeedFatigue=30,PlayTimeSeconds=1500,WarningPlayTimeSeconds=300,MinimumMembers=mode==0?(byte)4:(byte)1,
                RecruitingArea=new(85,1,680,130),WaitingArea=new(85,2,350,220),MovieTime=80,EnterTime=5,DisconnectWaitTime=300,DisconnectRetryItemId=10319668,
                BossMonsterId=101,DarkMonsterIds=[100],RescueTriggerMonsterId=102,SourceCoinLimit=5,SourceHash=hash,
                EntryQuota=new(1,2,[0,4,100000521,100000526,100000527,100002663,1,0,2],hash)};
            var maze=new LocalBlackPurgatoryMazeDefinition(dungeon,[new(0,0)],[],11,1,ImmutableDictionary<uint,ImmutableArray<LocalBlackPurgatoryEventPosition>>.Empty,
                new([],[],[],[],[],[],hash),hash);Mode=new(mode,id,rules,[maze]);
        }
        public ImmutableArray<LocalBlackPurgatoryModeDefinition> Modes=>[Mode];
        public LocalBlackPurgatoryModeDefinition? Get(ushort mode)=>Mode.Mode==mode?Mode:null;
    }
    private sealed class BlackStore(LocalPartyDungeonCoordinatorTests.MemoryStore source) : ILocalBlackPurgatoryStore
    {
        public int Commits;public bool Rollback;
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members,CancellationToken token)
        {
            foreach(var member in members)LocalBlackPurgatoryStorageRules.Validate(member);
            var proposed=members.Select(member=>
            {
                var assets=LocalItemRules.WithItems(member.Assets,LocalItemRules.All(member.Assets).Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item));
                var grants=LocalAssetMutations.Granted(member.Before,assets);
                assets=LocalReceiptChanges.MapNewReceipts(member.Before,assets,receipt=>receipt with
                    {Revision=member.Before.Revision+1,Grants=LocalReceiptChanges.MaterializedGrants(receipt,assets,grants)}) with {Revision=member.Before.Revision+1};
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(member.Expected,member.Before,member.Character,assets),assets);
            }).ToImmutableArray();return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,source,proposed));
        }
        private sealed class Write(BlackStore parent,LocalPartyDungeonCoordinatorTests.MemoryStore source,ImmutableArray<LocalPartyDungeonMemberResult> members) : IPreparedLocalPartyDungeonWrite
        {
            public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>members;
            public void Commit(){if(parent.Rollback)throw new LocalEntryPersistenceException("KnownBlackRollback",new IOException("Known rollback"));foreach(var member in members)source.Accounts[member.Account.Account]=member;parent.Commits++;}
            public void Dispose() { }
        }
    }
    private sealed class EmptyQuests : ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;}
    private sealed class Progression : ILocalProgressionCatalog
    {public long ThresholdForNext(byte level)=>long.MaxValue;public ushort SkillPointsAtLevel(byte level)=>0;public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;public string Hash=>new('B',64);}
    private sealed class MemoryRewards : ILocalBlackExileRewardCatalog
    {
        public int Draws;public ImmutableArray<LocalBlackExileRewardPrepared> Prepared=>[];public LocalBlackExileRewardPrepared? Get(uint id)=>null;
        public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon,int stage,Func<uint,uint> random,DateTimeOffset now)=>Plan(dungeon.Id,stage,random,now);
        public LocalBlackExileRewardPlan Plan(uint id,int stage,Func<uint,uint> random,DateTimeOffset now)
        {
            Draws++;var item=new LocalItemTemplate(500,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('C',64)){PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
            var grant=new LocalAssetGrant(item,1,new(0,0),new byte[119].ToImmutableArray(),[]);
            var round=new LocalBlackExileRewardRound(0,100,[grant],[]){SourceColumns=[100,0,-1,2,stage,10000,0,1]};
            return new(LocalBlackExileRewardRules.Policy,new('C',64),id,100000521,1,1,stage,1,[round]){Difficulty=2};
        }
    }
}
