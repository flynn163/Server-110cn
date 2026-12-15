using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class QuestTicketTransactionTests
{
    internal const string AwardsCase="Quest ticket MySQL preview is readonly and gold or title-only awards share the source transaction";
    internal const string UpperScrollCase="DPL upper coupon MySQL scroll and flag commit together rollback bag-full replay and reconnect";
    private const uint TicketId=990001,TitleId=990002,OrdinaryRewardId=990003;
    private const ushort QuestId=100;
    private static readonly string Hash=new('A',64);
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Quest ticket MySQL debit flags replay claim refusal and replacement owner recover one committed use",Lifecycle);
        yield return(AwardsCase,AwardsAndPreview);
        yield return("Quest ticket MySQL qualification discard and SQL failure preserve the complete prior state",RejectionsAndRollback);
        yield return("Quest ticket uncertain MySQL COMMIT retires the owner and recovers only actual persisted facts",UnknownCommit);
        yield return(UpperScrollCase,UpperScroll);
    }

    private sealed class Catalog(ImmutableArray<LocalQuestTicketQuestDefinition> quests):ILocalQuestTicketCatalog
    {public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests=>quests;}
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            TicketId or 490016791=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash){PvfGiftItem=true},
            10313702=>new(id,LocalItemKind.Stackable,177,232,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash),
            TitleId=>new(id,LocalItemKind.Equipment,9,64,13,1,45,1,ushort.MaxValue,Hash){WornSlotIsNative=true},
            OrdinaryRewardId=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash),
            _=>null
        };
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private enum Fault { None,Before,After }
    private sealed class FaultStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals;
        public IOException Cause {get;}=new("Synthetic uncertain quest-ticket COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var actualWrite=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;
            return new Write(this,actualWrite,fault);
        }
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(fault==Fault.Before)throw owner.Cause;actual.Commit();if(fault==Fault.After)throw owner.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required QuestCinematicTests.Fixture F;
        public ValueTask DisposeAsync()=>F.DisposeAsync();
        public required LocalQuestTicketDefinition Ticket;
        public required LocalQuestTicketQuestDefinition Quest;
        public required FaultStore Faults;
        public required ushort SourceSlot;
        public LocalQuestTicketReplay? Replay;
        public long Now=1_000_000;
        public LocalQuestTicketCommand Request=>new(SourceSlot,0,0,Ticket.NativeAction,0,0,321);
        public ICommandExecutor Executor=>new LocalQuestTicketExecutor(Faults,id=>id==Ticket.TemplateId?Ticket:null,
            new Catalog([Quest]),new LocalGameplayRulesTests.SkillsCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),
            new Items(),new Towns(),F.Executor(),()=>Now);
        public CommandContext Context()
        {
            var context=F.Context();
            return Replay is null?context:context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalQuestTicketReplay),Replay)}};
        }
        public async Task<IModuleOutcome> Apply(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var published=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=published.Outcome!;
            foreach(var state in outcome.StateChanges)switch(state)
            {
                case LocalAccountSnapshot a:F.Account=a;break;
                case LocalAssetsSnapshot a:F.Assets=a;break;
                case LocalQuestTicketReplay r:Replay=r;break;
                case LocalQuestAcceptReplay r:F.Replay=r;break;
            }
            return outcome;
        }
        public async Task Use(LocalQuestTicketStatus expected,LocalQuestTicketCommand? request=null)
        {
            var outcome=(LocalQuestTicketOutcome)await Apply(request??Request);
            Check.True(expected==outcome.Result,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
        }
        public uint SourceCount=>LocalItemRules.All(F.Assets).Where(row=>row.Template.TemplateId==Ticket.TemplateId).Aggregate(0u,(sum,row)=>sum+row.Count);
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {
            Check.Equal(facts,await F.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(assets,await F.AssetsStore.ReadAssetsAsync(F.Account,default)));
        }
        public static async Task<Fixture> Create(LocalQuestTicketKind kind=LocalQuestTicketKind.AnyQuest,Guid? owner=null,bool upper=false)
        {
            string grade=kind==LocalQuestTicketKind.Achievement?"achievement":"side";
            var ordinary=LocalQuestCatalog.Parse(QuestId,LocalGameplayRulesTests.MeetNpc.Replace("`[normal]`",$"`[{grade}]`",StringComparison.Ordinal)
                .Replace("1 90","22 90",StringComparison.Ordinal));
            var definition=LocalQuestCatalog.ParseTicket(QuestId,LocalGameplayRulesTests.MeetNpc.Replace("`[normal]`",$"`[{grade}]`",StringComparison.Ordinal)
                .Replace("1 90","22 90",StringComparison.Ordinal));
            if(kind==LocalQuestTicketKind.Quest)definition=definition with {GoldAward=75};
            if(kind==LocalQuestTicketKind.Achievement)definition=definition with {RewardType="item",TitleRewards=[TitleId],
                Rewards=[new(TitleId,1),new(OrdinaryRewardId,7)],RewardRows=[new(new(TitleId,1)),new(new(OrdinaryRewardId,7))]};
            var f=await QuestCinematicTests.Fixture.CreateMySql(owner,new LocalGameplayRulesTests.QuestCatalog(ordinary));
            try
            {
                uint itemId=upper?490016791:TicketId;
                if(upper)
                {
                    var c=f.Account.Selected!;
                    await f.Save(c with {Level=100,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=0x21}}});
                    definition=definition with {Id=6413,MinimumLevel=100,MaximumLevel=255,LegacyUpperAwakening=true,AdvancementChain=4,
                        Required=[[6412]],Collisions=[12313],ProhibitedFlags=["exposed by npc"],Rewards=[new(10313702,1)]};
                }
                var source=new Items().Get(itemId)!;
                var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(source,2,new(0,0)));
                using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                uint action=kind switch {LocalQuestTicketKind.Quest=>77u,LocalQuestTicketKind.Achievement=>99u,_=>130u};
                return new(){F=f,Quest=definition,Faults=new(f.AssetsStore),SourceSlot=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==itemId).Slot,
                    Ticket=new(itemId,kind,Hash,1,255,ushort.MaxValue,["village"],1000,
                    upper?[6410,6411,6412,6413]:kind==LocalQuestTicketKind.AnyQuest?[QuestId]:[],false,action)};
            }
            catch
            {
                await f.DisposeAsync();
                throw;
            }
        }
    }

    private static async Task UpperScroll()
    {
        await using var f=await Fixture.Create(upper:true);var before=f.F.Assets;string original=await f.F.ReadFactsAsync();
        await f.F.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_upper_scroll BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='upper scroll rollback'
            """);
        try{await f.Use(LocalQuestTicketStatus.PersistenceFailure);await f.Unchanged(original,before);}
        finally{await f.F.ExecuteMySqlAsync("DROP TRIGGER reject_upper_scroll");}
        await f.Use(LocalQuestTicketStatus.Used);
        Check.Equal(1u,f.SourceCount);Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.Quests.Cleared[6413]);
        Check.True(!f.F.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(12313));
        Check.Equal((byte)0x21,f.F.Account.Selected.Gameplay.Progression.GrowType);
        var scroll=LocalItemRules.All(f.F.Assets).Single(i=>i.Template.TemplateId==10313702);Check.Equal(1u,scroll.Count);
        var saved=f.F.Assets;string committed=await f.F.ReadFactsAsync();await f.Use(LocalQuestTicketStatus.Replay);await f.Unchanged(committed,saved);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;f.Now+=1000;
        await f.Use(LocalQuestTicketStatus.Rejected);Check.Equal(1u,f.SourceCount);
        Check.True(LocalItemRules.All(f.F.Assets).Any(i=>LocalItemRules.Same(i,scroll)));
        await using var full=await Fixture.Create(upper:true);
        Check.Equal((ushort)0,full.F.Assets.BagExpansion);
        var grant=LocalAssetsRules.PlanGrant(full.F.Account,full.F.Assets,new LocalAssetGrant(new Items().Get(10313702)!,3200,new(0,0)));
        using(var write=await full.F.AssetsStore.PrepareGameplayChangeAsync(full.F.Account,full.F.Assets,full.F.Account.Selected!,grant,default))
        {write.Commit();full.F.Account=write.ProposedAccount;full.F.Assets=write.ProposedAssets;}
        original=await full.F.ReadFactsAsync();before=full.F.Assets;await full.Use(LocalQuestTicketStatus.Rejected);await full.Unchanged(original,before);
        Check.Equal(2u,full.SourceCount);
    }

    private static async Task Lifecycle()
    {
        await using var f=await Fixture.Create();await f.F.Apply(new LocalQuestAcceptCommand(QuestId),LocalGameplayStatus.Accepted);
        await f.F.Position(38,1,450,234); // Village-only tickets also work inside Seria's room.
        Check.True(f.F.Account.Selected!.Gameplay.Quests.Active.ContainsKey(QuestId));var before=f.F.Assets;
        var experience=f.F.Account.Selected.Gameplay.Progression.Experience;long revision=f.F.Account.Selected.Revision;
        await f.Use(LocalQuestTicketStatus.Used);
        Check.Equal(1u,f.SourceCount);Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.Quests.Cleared[QuestId]);
        Check.True(!f.F.Account.Selected.Gameplay.Quests.Active.ContainsKey(QuestId));Check.Equal(experience,f.F.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(revision+1,f.F.Account.Selected.Revision);Check.Equal(before.Gold,f.F.Assets.Gold);Check.Equal(1,f.F.Assets.Receipts.Count);
        string committed=await f.F.ReadFactsAsync();var assets=f.F.Assets;
        await f.Use(LocalQuestTicketStatus.Replay);await f.Unchanged(committed,assets);
        await f.Use(LocalQuestTicketStatus.Rejected,f.Request with {Sequence=322});await f.Unchanged(committed,assets);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)await f.Apply(new LocalQuestCompleteCommand(QuestId))).Result);
        Check.True(!f.F.Assets.Receipts.ContainsKey("quest:"+QuestId));await f.Unchanged(committed,assets);
        var stale=f.Context();await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.Quests.Cleared[QuestId]);Check.Equal(1u,f.SourceCount);
        Check.Equal(1,f.F.Assets.Receipts.Count);Check.Equal(experience,f.F.Account.Selected.Gameplay.Progression.Experience);
        var old=await f.Executor.ExecuteAsync(f.Request,stale,default);Check.Equal(LocalQuestTicketStatus.LeaseLost,((LocalQuestTicketOutcome)old.Outcome!).Result);
        committed=await f.F.ReadFactsAsync();assets=f.F.Assets;f.Now+=1000;await f.Use(LocalQuestTicketStatus.Rejected);await f.Unchanged(committed,assets);
    }

    private static async Task AwardsAndPreview()
    {
        await using var gold=await Fixture.Create(LocalQuestTicketKind.Quest);string original=await gold.F.ReadFactsAsync();var before=gold.F.Assets;
        Check.Equal(LocalQuestTicketStatus.Preview,((LocalQuestTicketOutcome)await gold.Apply(new LocalQuestTicketPreviewCommand(TicketId))).Result);
        await gold.Unchanged(original,before);Check.Equal(0,gold.Faults.Calls);Check.Equal(2u,gold.SourceCount);
        await gold.F.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_ticket_gold BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ticket gold rollback'
            """);
        try{await gold.Use(LocalQuestTicketStatus.PersistenceFailure);await gold.Unchanged(original,before);}
        finally{await gold.F.ExecuteMySqlAsync("DROP TRIGGER reject_ticket_gold");}
        await gold.Use(LocalQuestTicketStatus.Used);Check.Equal(before.Gold+75,gold.F.Assets.Gold);Check.Equal(1u,gold.SourceCount);
        Check.Equal((byte)1,gold.F.Account.Selected!.Gameplay.Quests.Cleared[QuestId]);
        await using var title=await Fixture.Create(LocalQuestTicketKind.Achievement);before=title.F.Assets;
        original=await title.F.ReadFactsAsync();
        await title.F.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_ticket_title BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ticket title rollback'
            """);
        try{await title.Use(LocalQuestTicketStatus.PersistenceFailure);await title.Unchanged(original,before);}
        finally{await title.F.ExecuteMySqlAsync("DROP TRIGGER reject_ticket_title");}
        await title.Use(LocalQuestTicketStatus.Used);Check.Equal(before.Gold,title.F.Assets.Gold);Check.Equal(1u,title.SourceCount);
        var granted=LocalItemRules.All(title.F.Assets).Single(row=>row.Template.TemplateId==TitleId);
        Check.Equal(1u,granted.Count);Check.Equal((ushort)13,granted.Template.WornSlot);
        Check.True(LocalItemRules.All(title.F.Assets).All(row=>row.Template.TemplateId!=OrdinaryRewardId));
        string committed=await title.F.ReadFactsAsync();var saved=title.F.Assets;await title.Use(LocalQuestTicketStatus.Replay);await title.Unchanged(committed,saved);
        await title.F.Reconnect(Guid.NewGuid());Check.True(LocalItemRules.All(title.F.Assets).Any(row=>LocalItemRules.Same(row,granted)));
    }

    private static async Task RejectionsAndRollback()
    {
        await using var f=await Fixture.Create();string original=await f.F.ReadFactsAsync();var assets=f.F.Assets;
        foreach(var request in new[]{f.Request with {Action=119},f.Request with {List=1},f.Request with {Reserved=1},f.Request with {Argument0=1},f.Request with {Slot=66}})
        {await f.Use(LocalQuestTicketStatus.Rejected,request);await f.Unchanged(original,assets);}
        var ticket=f.Ticket;f.Ticket=ticket with {MinimumLevel=100};await f.Use(LocalQuestTicketStatus.Rejected);f.Ticket=ticket;
        await f.Unchanged(original,assets);
        f.Ticket=ticket with {UsablePlaces=["seria room"]};
        await f.Use(LocalQuestTicketStatus.Rejected);await f.Unchanged(original,assets);f.Ticket=ticket;
        var loading=f.Context();var account=f.F.Account with {Phase=LocalEntryPhase.TownLoading};
        loading=loading with {Snapshot=loading.Snapshot with {Modules=loading.Snapshot.Modules!.SetItem(typeof(LocalAccountSnapshot),account)}};
        var notReady=await f.Executor.ExecuteAsync(f.Request,loading,default);
        Check.Equal(LocalQuestTicketStatus.Rejected,((LocalQuestTicketOutcome)notReady.Outcome!).Result);
        Check.True(notReady.Prepared is null);await f.Unchanged(original,assets);
        using(var canceled=new CancellationTokenSource())
        {canceled.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(f.Request,f.Context(),canceled.Token));}
        await f.Unchanged(original,assets);
        var discarded=await f.Executor.ExecuteAsync(f.Request,f.Context(),default);Check.True(discarded.Prepared is not null);
        discarded.Prepared!.Dispose();await f.Unchanged(original,assets);
        await f.F.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_ticket BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quest ticket rollback'
            """);
        try{await f.Use(LocalQuestTicketStatus.PersistenceFailure);await f.Unchanged(original,assets);}
        finally{await f.F.ExecuteMySqlAsync("DROP TRIGGER reject_ticket");}
        await f.Use(LocalQuestTicketStatus.Used);Check.Equal(1u,f.SourceCount);Check.Equal(1,f.F.Assets.Receipts.Count);
    }

    private sealed record BootOutcome(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticTicketBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets,Fixture.F.Replay];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>
            command is ObserveFrameCommand {Name:"SyntheticTicketBoot"}?ValueTask.FromResult(new CommandEffect("SyntheticTicketBoot",new BootOutcome(Fixture))):Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
            await using var f=await Fixture.Create(LocalQuestTicketKind.Quest,owner.Id);bootstrap.Fixture=f;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTicketBoot"));var before=f.F.Assets;f.Faults.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(f.Request);}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(f.Faults.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            Check.True(!owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared.ContainsKey(QuestId));
            Check.Equal(1,f.Faults.Calls);Check.Equal(1,f.Faults.Disposals);
            await f.F.Reconnect(Guid.NewGuid());bool committed=fault==Fault.After;
            Check.Equal(committed?1u:2u,f.SourceCount);Check.Equal(committed?(byte)1:(byte)0,f.F.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(QuestId));
            Check.Equal(before.Gold+(committed?75:0),f.F.Assets.Gold);
            Check.Equal(committed?1:0,f.F.Assets.Receipts.Count);f.Now+=1000;
            await f.Use(committed?LocalQuestTicketStatus.Rejected:LocalQuestTicketStatus.Used);
            Check.Equal(1u,f.SourceCount);Check.Equal(1,f.F.Assets.Receipts.Count);
        }
    }
}
