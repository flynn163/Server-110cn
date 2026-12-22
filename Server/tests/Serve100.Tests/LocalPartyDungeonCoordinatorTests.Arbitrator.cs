using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonCoordinatorTests
{
    private static async Task ArbitratorParty(int gate,int count,ILocalDungeonCatalog? resource=null)
    {
        const uint id=LocalDungeonCombatRules.ArbitratorDungeonId,mist=10345004;
        await using var f=await Fixture.Create(count);
        var towns=new Towns(gate);
        var room=new LocalDungeonRoom(0,0,100008762,[
            new(200,140,3){HellPhase=1},new(LocalDungeonCombatRules.ArbitratorDropDummyCode,140,3){HellPhase=2}]);
        f.Catalog.Definition=new(id,110,0,0,0,room)
        {
            HellDungeon=true,Rooms=[room],ResourceHash=new('A',64),DisableClearReward=true,
            EntryFatigueCost=6,RoomFatigueCost=0,MaterialEntryCost=new(mist,36,"雾核","均衡仲裁者",[],[])
        };
        var catalog=resource??f.Catalog;
        var quests=new LocalGuildPartyDungeonTests.Quests();
        ICommandExecutor Planner(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
        {
            ICommandExecutor executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),assets,quests,true);
            executor=new LocalDungeonCombatExecutor(assets,quests,new ArbitratorProgression(),
                new LocalGuildPartyDungeonTests.Experience(),executor,true,new LocalGuildPartyDungeonTests.Drops(),
                enableServerQuestDropRolls:false,nativeDropOnly:true);
            return new LocalDungeonSettlementExecutor(f.Store,assets,new LocalRevivalExecutor(assets,executor));
        }
        async Task Give(Player player,uint amount)
        {
            var seed=f.Store.Accounts[player.Account.Account];
            var item=new LocalItemAsset(Guid.NewGuid(),WisdomTemplate(mist),amount,0,121,new(0,0),new byte[119].ToImmutableArray(),[]);
            var assets=seed.Assets with {Items=[item]};
            f.Store.Accounts[player.Account.Account]=seed with {Assets=assets};
            await player.Publish(assets);
        }
        var last=f.Players[^1];
        foreach(var player in f.Players)
        {
            await player.Change(c=>c with {Level=110,Gameplay=c.Gameplay with {ArbitratorGauge=player==last?103:0}},f.Store);
            await Give(player,player==last?35u:37u);
        }
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,towns,catalog,quests,
            peerReady:_=>true,client110Fame:(_,_,_)=>100000u,guildEventPlannerFactory:Planner);
        async Task Call(LocalPartyIdentity player,SessionCommand command)
        {
            var result=await coordinator.ExecuteAsync(player,command);
            Check.True(result.Accepted,$"{command.GetType().Name} gate {gate}: {result.Reason??result.Status}");
        }
        await Call(f.Leader,new LocalDungeonSelectCommand(0));
        Check.True(coordinator.For(f.Leader)!.Run.Permissions.Contains(id),$"Missing Arbitrator at gate {gate}");
        var enter=new LocalDungeonEnterCommand(id,true,0);
        var shortage=await coordinator.ExecuteAsync(f.Leader,enter);
        Check.True(!shortage.Accepted&&shortage.Members.Single().Outcome is LocalDungeonOutcome
            {Rejection:LocalDungeonRejection.WisdomTicketUnavailable},shortage.Reason??"Missing per-member cost rejection");
        Check.Equal(0,f.Store.Commits);
        await Give(last,37);
        await Call(f.Leader,enter);
        await Call(f.Leader,enter);
        Check.Equal(1,f.Store.Commits);
        foreach(var player in f.Players)
        {
            Check.Equal(1u,f.Store.Accounts[player.Account.Account].Assets.Items.Single().Count);
            await Call(player.Identity,new LocalDungeonLoadedCommand());
        }
        var run=coordinator.For(f.Leader)!.Run;
        Check.True(LocalOperationHopeAdmission.IsOrdinaryPartyRun(run)&&run.Phase==LocalDungeonPhase.Ready);
        if(resource is not null)return;
        ushort boss=LocalDungeonNavigation.ActorBase(run),pillar=checked((ushort)(boss+1));
        await Call(last.Identity,LocalGuildPartyDungeonTests.Death(boss,last.Identity.Character));
        Check.True(f.Players.All(p=>!p.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared));
        byte[] body=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body,pillar);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
        var cleanup=new LocalDungeonDeathCommand(pillar,ushort.MaxValue,body.ToImmutableArray());
        await Call(f.Leader,cleanup);
        int writes=f.Store.Commits;
        await Call(last.Identity,cleanup);
        Check.Equal(writes,f.Store.Commits);
        foreach(var player in f.Players)
        {
            Check.True(player.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            Check.Equal(player==last?3:LocalArbitratorGaugeRules.ComputeGain(run.Seed),player.Account.Selected!.Gameplay.ArbitratorGauge);
        }
        byte[] confirmation=new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation,last.Identity.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),pillar);
        await Call(last.Identity,new LocalDungeonBossConfirmationCommand(pillar,last.Identity.Character,confirmation.ToImmutableArray()));
        byte[] score=new byte[42];score[10]=5;
        await Call(f.Leader,new LocalDungeonPlayResultCommand(5,score.ToImmutableArray()));
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true}));
        await Call(f.Leader,new LocalDungeonSettlementExitCommand(1,2,[1,2]));
        Check.True(coordinator.For(f.Leader) is null);
    }

    private sealed class ArbitratorProgression:ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel=>110;
        public long ThresholdForNext(byte level)=>long.MaxValue;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats stats)=>stats;
    }

    private static async Task ArbitratorPartyResources(string path,string profile)
    {
        using var pvf=new PvfResourceProvider(path,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalDungeonCatalog(pvf);
        await ArbitratorParty(350,2,catalog);
        await ArbitratorParty(351,4,catalog);
    }
}
