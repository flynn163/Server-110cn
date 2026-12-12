using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class FatigueItemTests
{
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Template()=>new(7005,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
    private static LocalFatigueItemDefinition Definition()=>new(Template(),30,100,1000,null,["village","seria room"]);
    private static readonly Towns TownCatalog=new();
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fatigue resources finite add-fatigue lifecycle and purchase metadata never create a daily use limit",Resources);
        yield return("Fatigue monthly source without use count prepares complete unlimited definition",MonthlyUnlimitedResource);
    }
    internal const string RollbackCase="Fatigue item cancellation rollback discarded prepare and uncertain COMMIT preserve durable facts";
    internal const string DailyUsesCase="Fatigue item daily count persists with debit rejects replay bypass and resets at06";
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Online fatigue refresh at 06 persists once and keeps same-day spending across reconnect",DailyRefresh);
        yield return("Weiyang confirmed channel fatigue use retains saved town and rejects loading recovery and active runs",WeiyangChannel);
        yield return("Fatigue item native fixed156 exact boundary daily rollover level scene and source qualification",Rules);
        yield return("Fatigue item MySQL source debit fatigue shared cooldown immediate replay reconnect and final source",Lifecycle);
        yield return(RollbackCase,Failures);
        yield return(DailyUsesCase,DailyUses);
        yield return("Fatigue unlimited resource refresh preserves old source count and ignores retired cooldown",UnlimitedSourceRefresh);
        yield return("Fatigue refreshed daily source preserves discard and expiry retirement with its original UID",RefreshedSourceRetirement);
        yield return("Fatigue item allows use after selector-only C132 teardown without C35 and rejects dungeon recovery",SelectorOnlyRecovery);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF all398 unlimited fatigue sources and Seria156 one-gold product prepare complete acquisition cores",ActualResources);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlActualCases()
    {
        yield return("Actual PVF10164964 unlimited100 fatigue potion prepares complete source and restores100",ActualDailyPotion);
        yield return("Actual PVF490708653 unlimited156 potion preserves durable debit replay and repeated use",ActualAccumulatePotion);
    }

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38||town==126&&area==0;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 38 or 39||town==126&&area<=2;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class Catalog:ILocalFatigueItemCatalog
    {
        public LocalFatigueItemDefinition Current=Definition();
        public LocalFatigueItemDefinition? GetFatigueItem(uint id)=>id==Current.Template.TemplateId?Current:null;
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public required QuestCinematicTests.Fixture F;
        public required PotionTests.FaultStore Store;
        public required ushort SourceSlot;
        public readonly Catalog Catalog=new();
        public long Now=new DateTimeOffset(2026,10,17,2,0,0,TimeSpan.Zero).ToUnixTimeMilliseconds();
        public LocalFatigueItemReplay? Replay;
        public LocalDungeonState? Run;
        public LocalTownRecovery? Recovery;
        public LocalChannelState? Channel;
        public LocalFatigueItemCommand Request(ushort sequence=321)=>new(sequence,SourceSlot,0);
        public ICommandExecutor Executor=>new LocalFatigueItemExecutor(Store,Catalog,TownCatalog,new FoundationExecutor(),()=>Now);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);var modules=context.Snapshot.Modules!;
            if(Replay is not null)modules=modules.SetItem(typeof(LocalFatigueItemReplay),Replay);
            if(Run is not null)modules=modules.SetItem(typeof(LocalDungeonState),Run);
            if(Recovery is not null)modules=modules.SetItem(typeof(LocalTownRecovery),Recovery);
            if(Channel is not null)modules=modules.SetItem(typeof(LocalChannelState),Channel);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public uint Count=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==7005).Aggregate(0u,(n,i)=>n+i.Count);
        public ushort Fatigue=>F.Account.Selected!.Gameplay.Progression.Fatigue;
        public async Task<LocalFatigueItemOutcome> Apply(LocalFatigueItemStatus expected,LocalFatigueItemCommand? request=null)
        {
            var effect=await Executor.ExecuteAsync(request??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalFatigueItemOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.True(expected==result.Result,$"Expected {expected}, got {result.Result}: {result.Reason}");
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalFatigueItemReplay r:Replay=r;break;}
            return result;
        }
        public Task<string> Facts()=>ReadFacts(F);
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,await Facts());Check.True(LocalItemRules.SameAssets(assets,await F.AssetsStore.ReadAssetsAsync(F.Account,default)));}
        public async Task Reconnect()
        {
            await ReconnectCold(F,Guid.NewGuid());
            Replay=null;
        }
        public static async Task<Fixture> Create(bool quickSlot=false)
        {
            var f=await QuestCinematicTests.Fixture.CreateMySql();
            try
            {
                ushort slot=quickSlot?(ushort)3:(ushort)65;
                var result=new Fixture{F=f,Store=new(f.AssetsStore),SourceSlot=slot};
                var c=f.Account.Selected!;
                await f.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
                    {Fatigue=20,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.FromUnixTimeMilliseconds(result.Now))}}});
                await Grant(f,Template(),3,preferQuickSlots:quickSlot);
                Check.Equal(slot,LocalItemRules.All(f.Assets).Single().Slot);
                return result;
            }
            catch{await f.DisposeAsync();throw;}
        }
        public ValueTask DisposeAsync()=>F.DisposeAsync();
    }

    private static async Task DailyRefresh()
    {
        await using var f=await Fixture.Create();
        var edge=new DateTimeOffset(2026,11,19,6,0,0,TimeSpan.FromHours(8));
        f.Now=edge.AddSeconds(-1).ToUnixTimeMilliseconds();
        var c=f.F.Account.Selected!;
        await f.F.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
            {Fatigue=0,FatigueDay=20261118}}});
        var executor=new LocalFatigueItemExecutor(f.Store,f.Catalog,TownCatalog,
            new LocalEntryExecutor(f.F.EntryStore,new LocalEntryTests.SyntheticTemplates()),()=>f.Now);
        async Task Ping(bool write)
        {
            var effect=await executor.ExecuteAsync(new LocalHeartbeatCommand{FatigueCharacter=c.Id},f.Context(),default);
            using var prepared=effect.Prepared;
            Check.Equal(write,prepared is not null);
            var outcome=(LocalEntryOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            Check.Equal(LocalEntryStatus.Heartbeat,outcome.Status);
            foreach(var state in outcome.StateChanges)
            {
                if(state is LocalAccountSnapshot account)f.F.Account=account;
                if(state is LocalAssetsSnapshot assets)f.F.Assets=assets;
            }
        }
        await Ping(false);
        Check.Equal((ushort)0,f.Fatigue);
        f.Now=edge.ToUnixTimeMilliseconds();
        var before=await f.Facts();
        var discarded=await executor.ExecuteAsync(new LocalHeartbeatCommand{FatigueCharacter=c.Id},f.Context(),default);
        Check.True(discarded.Prepared is not null);
        discarded.Prepared!.Dispose();
        Check.Equal(before,await f.Facts());
        await Ping(true);
        Check.Equal((ushort)156,f.Fatigue);
        Check.Equal(20261119L,f.F.Account.Selected!.Gameplay.Progression.FatigueDay);
        Check.Equal(3u,f.Count);
        await f.Reconnect();
        Check.Equal((ushort)156,f.Fatigue);
        var current=f.F.Account.Selected!;
        await f.F.Save(current with {Gameplay=current.Gameplay with
            {Progression=current.Gameplay.Progression with {Fatigue=122}}});
        await Ping(false);
        Check.Equal((ushort)122,f.Fatigue);
        var legacy=f.F.Account.Selected!;
        await f.F.Save(legacy with {Gameplay=legacy.Gameplay with {Progression=legacy.Gameplay.Progression with {FatigueDay=0}}});
        await Ping(true);
        Check.Equal((ushort)122,f.Fatigue);
        f.Now=edge.AddDays(-1).ToUnixTimeMilliseconds();
        await Ping(false);
        Check.Equal(20261119L,f.F.Account.Selected!.Gameplay.Progression.FatigueDay);
    }

    private static async Task WeiyangChannel()
    {
        await using var f=await Fixture.Create();
        await f.F.Save(f.F.Account.Selected! with {Level=100});
        await f.F.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
        f.F.Account=f.F.Account with {Phase=LocalEntryPhase.Selected};
        var saved=LocalTownRules.Point(f.F.Account.Selected!);
        f.Channel=new(LocalChannelKind.SpecialLobby,true,new(126,0,500,330,5)){SpecialChannelId=69};
        var channel=f.Channel;
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},
            channel with {SpecialChannelId=67},channel with {Position=new(38,1,500,330,5)}})
        {
            f.Channel=invalid;
            await f.Apply(LocalFatigueItemStatus.Rejected);
        }
        f.Channel=channel;
        f.Run=new(f.F.Account.OwnerGuid,f.F.Account.Epoch,f.F.Account.Selected!.Id,LocalDungeonPhase.Loading,246,[],null,0);
        await f.Apply(LocalFatigueItemStatus.Rejected);f.Run=null;
        f.Recovery=new(f.F.Account.OwnerGuid,f.F.Account.Epoch,f.F.Account.Selected!.Id,Guid.NewGuid()){WeiyangChannel=true};
        await f.Apply(LocalFatigueItemStatus.Rejected);f.Recovery=null;
        await f.Apply(LocalFatigueItemStatus.Used);
        Check.Equal((ushort)50,f.F.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(2u,f.Count);Check.Equal(LocalEntryPhase.Selected,f.F.Account.Phase);
        Check.Equal(saved,LocalTownRules.Point(f.F.Account.Selected!));
        var cold=await f.F.AssetsStore.ReadAssetsAsync(f.F.Account,default);
        Check.Equal(2u,LocalItemRules.All(cold).Single(row=>row.Template.TemplateId==7005).Count);
    }

    internal static async Task Grant(QuestCinematicTests.Fixture fixture,LocalItemTemplate template,uint count,bool preferQuickSlots)
    {
        var next=LocalAssetsRules.PlanChange(fixture.Account,fixture.Assets,[],[new(template,count,new(0,0))],new(),preferQuickSlots:preferQuickSlots);
        using var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default);
        write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;
    }

    internal static async Task ReconnectCold(QuestCinematicTests.Fixture fixture,Guid owner)
    {
        var prior=fixture.Account;
        var cold=await fixture.ColdMySqlStoreAsync();
        await fixture.Reconnect(owner);
        Check.Equal(owner,fixture.Account.OwnerGuid);
        Check.True(fixture.Account.Epoch>prior.Epoch);
        Check.Equal(prior.Selected!.Id,fixture.Account.Selected!.Id);
        var assets=await cold.ReadAssetsAsync(fixture.Account,default);
        Check.True(LocalItemRules.SameAssets(fixture.Assets,assets));
        fixture.Assets=assets;
    }

    internal static async Task<string> ReadFacts(QuestCinematicTests.Fixture fixture)
    {
        await using var db=await fixture.OpenMySqlAsync();
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT c.revision,c.level,c.stats_json,c.gameplay_json,c.gold,c.coin,r.receipts_json,
                   i.instance_id,i.template_json,i.count,i.location,i.slot,i.attributes_json,i.raw119,i.detail
            FROM local_entry_characters c JOIN local_character_receipts r ON r.character_id=c.id
            LEFT JOIN local_item_assets i ON i.character_id=c.id
            WHERE c.id=@id ORDER BY i.location,i.slot,i.instance_id
            """;
        command.Parameters.AddWithValue("@id",fixture.Account.Selected!.Id);
        await using var reader=await command.ExecuteReaderAsync();
        var rows=new List<object?[]>();
        while(await reader.ReadAsync())
        {
            var values=new object?[reader.FieldCount];
            for(int i=0;i<values.Length;i++)values[i]=reader.IsDBNull(i)?null:reader.GetValue(i);
            rows.Add(values);
        }
        Check.True(rows.Count>0);
        return JsonSerializer.Serialize(rows);
    }

    internal static Task RejectGameplayWrite(QuestCinematicTests.Fixture fixture)
        =>fixture.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_fatigue BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.gameplay_json <> OLD.gameplay_json THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='fatigue rollback';
                END IF;
            END
            """);

    private static async Task WriteAttributes(QuestCinematicTests.Fixture fixture,byte[] attributes)
    {
        await using var db=await fixture.OpenMySqlAsync();
        using var command=db.CreateCommand();
        command.CommandText="UPDATE local_item_assets SET attributes_json=@attributes WHERE character_id=@id";
        command.Parameters.AddWithValue("@id",fixture.Account.Selected!.Id);
        command.Parameters.AddWithValue("@attributes",attributes);
        Check.Equal(1,await command.ExecuteNonQueryAsync());
    }
    private static async Task Rules()
    {
        await using var f=await Fixture.Create();var account=f.F.Account;var c=account.Selected!;var definition=Definition();
        LocalFatigueItemPlan Plan(LocalCharacter character,LocalFatigueItemDefinition? item=null)
            =>LocalFatigueItemRules.Plan(account with {Selected=character},f.F.Assets,f.Request(),item??definition,TownCatalog,f.Now);
        LocalCharacter With(ushort remaining)=>c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=remaining}}};
        Check.Equal((ushort)156,Plan(With(126)).Character.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)30,Plan(With(0)).Character.Gameplay.Progression.Fatigue);
        Check.Throws<InvalidDataException>(()=>Plan(With(127)));
        Check.Throws<InvalidDataException>(()=>Plan(With(156)));
        Check.Equal((ushort)156,Plan(With(0),definition with {Amount=156}).Character.Gameplay.Progression.Fatigue);
        Check.Throws<InvalidDataException>(()=>Plan(With(1),definition with {Amount=156}));
        Check.Throws<InvalidDataException>(()=>Plan(With(0),definition with {Amount=0}));
        Check.Throws<InvalidDataException>(()=>Plan(With(0),definition with {Amount=157}));
        Check.Throws<InvalidDataException>(()=>Plan(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=157}}}));
        Check.Throws<InvalidDataException>(()=>Plan(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {FatigueDay=20261016}}}));
        // A future saved day never rolls backward. The original state remains immutable.
        Check.Equal(20261018L,Plan(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {FatigueDay=20261018}}}).Character.Gameplay.Progression.FatigueDay);
        Check.Equal((ushort)20,c.Gameplay.Progression.Fatigue);Check.Equal(3u,f.Count);
        string facts=await f.Facts();var assets=f.F.Assets;
        foreach(var request in new[]{f.Request() with {List=2},f.Request() with {Slot=64},f.Request() with {Reserved0=1},
            f.Request() with {Action=108},f.Request() with {Reserved1=1},f.Request() with {Reserved2=1}})
        {await f.Apply(LocalFatigueItemStatus.Rejected,request);await f.Unchanged(facts,assets);}
        foreach(var invalid in new[]{definition with {MaximumLevel=1},definition with {UsablePlaces=["seria room"]},
            definition with {UsablePlaces=[]},definition with {UsablePlaces=["village","dungeon"]},
            definition with {Template=definition.Template with {ResourceHash=new string('B',64)}},
            definition with {Template=definition.Template with {UsableJobs=2}},
            definition with {Template=definition.Template with {ResourceExpiration=f.Now/1000-1}}})
        {f.Catalog.Current=invalid;await f.Apply(LocalFatigueItemStatus.Rejected);await f.Unchanged(facts,assets);}
        f.Catalog.Current=definition;
        foreach(var phase in new[]{LocalDungeonPhase.Selecting,LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
        {f.Run=new(account.OwnerGuid,account.Epoch,c.Id,phase,1,[],null);await f.Apply(LocalFatigueItemStatus.Rejected);}
        f.Run=null;f.Recovery=new(account.OwnerGuid,account.Epoch,c.Id,Guid.NewGuid());await f.Apply(LocalFatigueItemStatus.Rejected);f.Recovery=null;
        Check.True(!LocalFatigueItemRules.CanUse(account with {Phase=LocalEntryPhase.TownLoading},null,null));
        Check.True(!LocalFatigueItemRules.CanUse(account with {Selected=c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Hp=0}}}},null,null));
        Check.Equal((ushort)50,Plan(c with {Level=100}).Character.Gameplay.Progression.Fatigue);
        await f.Unchanged(facts,assets);
    }
    private static async Task Lifecycle()
    {
        await using var f=await Fixture.Create();var original=f.F.Account.Selected!;var source=LocalItemRules.All(f.F.Assets).Single();var request=f.Request();
        await f.Apply(LocalFatigueItemStatus.Used,request);Check.Equal((ushort)50,f.Fatigue);Check.Equal(2u,f.Count);
        Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).Single().InstanceId);
        Check.Equal(f.Now+1000,f.F.Account.Selected!.Gameplay.PotionCooldowns["item:7005"]);
        Check.Equal(original.Gameplay.Progression with {Fatigue=50},f.F.Account.Selected.Gameplay.Progression);
        Check.Equal(original.Gameplay.Quests,f.F.Account.Selected.Gameplay.Quests);Check.True(f.F.Assets.Receipts.IsEmpty);
        string facts=await f.Facts();var assets=f.F.Assets;await f.Apply(LocalFatigueItemStatus.Replay,request);await f.Unchanged(facts,assets);
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(322));await f.Unchanged(facts,assets);
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Used,f.Request(322));Check.Equal((ushort)80,f.Fatigue);Check.Equal(1u,f.Count);
        var stale=f.Context();await f.Reconnect();
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(323));Check.Equal((ushort)80,f.Fatigue);Check.Equal(1u,f.Count);
        var old=await f.Executor.ExecuteAsync(request,stale,default);Check.Equal(LocalFatigueItemStatus.LeaseLost,((LocalFatigueItemOutcome)old.Outcome!).Result);
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Used,f.Request(323));Check.Equal((ushort)110,f.Fatigue);Check.Equal(0u,f.Count);
        facts=await f.Facts();assets=f.F.Assets;await f.Apply(LocalFatigueItemStatus.Replay,f.Request(323));await f.Unchanged(facts,assets);
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(324));await f.Unchanged(facts,assets);
        // The same shared key used by HP/MP and EXP consumables must block this owner too.
        await using var g=await Fixture.Create(quickSlot:true);g.Catalog.Current=Definition() with {CooldownGroup=2};var c=g.F.Account.Selected!;
        await g.F.Save(c with {Gameplay=c.Gameplay with {PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("group:2",g.Now+1)}});
        var quick=LocalItemRules.All(g.F.Assets).Single();
        var rejected=await g.Apply(LocalFatigueItemStatus.Rejected);
        Check.Equal("Fatigue item cooldown has not elapsed",rejected.Reason);
        g.Now++;await g.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,g.Fatigue);
        var remaining=LocalItemRules.All(await g.F.AssetsStore.ReadAssetsAsync(g.F.Account,default)).Single();
        Check.Equal((ushort)3,remaining.Slot);Check.Equal(quick.InstanceId,remaining.InstanceId);Check.Equal(2u,remaining.Count);
    }
    private sealed record Boot(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticFatigueBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticFatigueBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticFatigueBoot",new Boot(Fixture)))
                :Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task Failures()
    {
        await using var f=await Fixture.Create();f.Catalog.Current=Definition() with {DailyLimit=1};
        string facts=await f.Facts();var assets=f.F.Assets;
        using(var cancel=new CancellationTokenSource())
        {cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(f.Request(),f.Context(),cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(f.Request(),f.Context(),default);
        Check.True(discarded.Prepared is not null);
        using(var write=discarded.Prepared!)
        {
            var proposed=(LocalFatigueItemOutcome)write.Success.Outcome!;
            Check.Equal((ushort)50,proposed.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(2u,LocalItemRules.All(proposed.Assets!).Single().Count);
            Check.Equal(facts,await f.Facts());
        }
        await f.Unchanged(facts,assets);
        var source=LocalItemRules.All(assets).Single();
        var original=(byte[])(await f.F.ReadMySqlScalarAsync("SELECT attributes_json FROM local_item_assets"))!;
        foreach(var invalid in new[]{source.Attributes with {Locked=true},source.Attributes with {ExpiresAt=1}})
        {
            await WriteAttributes(f.F,JsonSerializer.SerializeToUtf8Bytes(invalid));
            try
            {
                f.F.Assets=await f.F.AssetsStore.ReadAssetsAsync(f.F.Account,default);var prior=f.F.Assets;
                Check.Equal(invalid,LocalItemRules.All(prior).Single().Attributes);
                var blocked=await f.Facts();
                await f.Apply(LocalFatigueItemStatus.Rejected);await f.Unchanged(blocked,prior);
            }
            finally
            {
                await WriteAttributes(f.F,original);
                f.F.Assets=await f.F.AssetsStore.ReadAssetsAsync(f.F.Account,default);
            }
            await f.Unchanged(facts,assets);
        }
        await RejectGameplayWrite(f.F);
        try
        {
            var failure=await f.Apply(LocalFatigueItemStatus.PersistenceFailure);
            Check.Equal("AssetsPrepare",failure.Reason);
            await f.Unchanged(facts,assets);
        }
        finally{await f.F.ExecuteMySqlAsync("DROP TRIGGER reject_fatigue");}
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var boot=new Bootstrap();await using var g=await Fixture.Create();
            await using var owner=new GameSession(8,boot);
            await ReconnectCold(g.F,owner.Id);boot.Fixture=g;
            g.Catalog.Current=Definition() with {DailyLimit=1};
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticFatigueBoot"));var before=g.F.Assets;
            string rawBefore=await g.Facts();g.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(g.Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(g.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(1,g.Store.Calls);Check.Equal(1,g.Store.Disposals);Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await g.Reconnect();bool committed=fault==PotionTests.Fault.After;
            Check.Equal(committed?2u:3u,LocalItemRules.All(g.F.Assets).Single().Count);
            if(!committed)await g.Unchanged(rawBefore,g.F.Assets);
            Check.Equal(committed?2u:3u,g.Count);Check.Equal(committed?(ushort)50:(ushort)20,g.Fatigue);
            Check.Equal(committed?1:0,g.F.Account.Selected!.Gameplay.FatigueItemUses.Count);
            Check.True(g.F.Assets.Receipts.IsEmpty);await g.Apply(committed?LocalFatigueItemStatus.Rejected:LocalFatigueItemStatus.Used);
        }
    }

    private static async Task DailyUses()
    {
        await using var f=await Fixture.Create();f.Catalog.Current=Definition() with {DailyLimit=1};
        await f.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,f.Fatigue);Check.Equal(2u,f.Count);
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.FatigueItemUses[7005].Count);
        string facts=await f.Facts();var assets=f.F.Assets;
        await f.Apply(LocalFatigueItemStatus.Replay);await f.Unchanged(facts,assets);
        f.Now+=1000;var rejected=await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(322));
        Check.Equal("Fatigue item daily use limit has been reached",rejected.Reason!);await f.Unchanged(facts,assets);
        await f.Reconnect();
        rejected=await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(323));
        Check.Equal("Fatigue item daily use limit has been reached",rejected.Reason!);
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.FatigueItemUses[7005].Count);
        // The day before06 still shares the old quota; after06 new fatigue must
        // first be spent before another potion is eligible, independently of quota.
        f.Now=new DateTimeOffset(2026,10,17,21,59,59,TimeSpan.Zero).ToUnixTimeMilliseconds();
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(324));
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(325));Check.Equal(2u,f.Count);
        var c=f.F.Account.Selected!;
        await f.F.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=20,FatigueDay=20261018}}});
        await f.Apply(LocalFatigueItemStatus.Used,f.Request(326));Check.Equal(1u,f.Count);
        Check.Equal(new LocalFatigueItemUse(20261018,1),f.F.Account.Selected!.Gameplay.FatigueItemUses[7005]);
        f.Now-=24*60*60*1000;await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(327));Check.Equal(1u,f.Count);
        await using var other=await Fixture.Create();other.Catalog.Current=Definition() with {DailyLimit=1};
        await other.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,other.Fatigue);
    }

    private static string Text()=>"[name]\n`Synthetic fatigue source`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +"[attach type]\n`[account]`\n[stackable type]\n`[expert town potion]` 0\n[stack limit]\n99\n"
        +"[action type]\n`[add fatigue]` 30\n[/action type]\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n"
        +"[use action packet]\n1\n[cool time]\n1000\n[cooltime maintenance]\n1 1 1\n";
    private static LocalFatigueItemDefinition Parse(string text)=>LocalFatigueItemResources.Parse(LocalPvfGiftItemTemplates.Parse(7105,false,text,Hash),text);
    private static Task MonthlyUnlimitedResource()
    {
        var item=Parse(Text().Replace("1000\n","0\n",StringComparison.Ordinal)+"[fatiguetime monthly delete]\n");
        Check.Equal((ushort)30,item.Amount);Check.Equal((byte)0,item.DailyLimit);
        Check.Equal(0u,item.CooldownMilliseconds);Check.True(item.Template.FatigueTimeMonthlyDeletion);
        Check.True(!Parse(Text()+"[impossible contents]\n`delete booster` `ban redeemitem`\n[/impossible contents]\n").ConsumeSource);
        Check.Equal((byte)0,Parse(Text()+"[purchase limit]\n`character` `weekly` 1\n[/purchase limit]\n").DailyLimit);
        Check.Equal((byte)0,Parse(Text()+"[daily purchase limit]\n`chraracter` 1\n").DailyLimit);
        return Task.CompletedTask;
    }
    private static async Task UnlimitedSourceRefresh()
    {
        await using var f=await Fixture.Create();var c=f.F.Account.Selected!;
        f.Catalog.Current=Definition() with {Template=Template() with {ResourceHash=new('B',64)},CooldownMilliseconds=0};
        await f.F.Save(c with {Gameplay=c.Gameplay with
        {
            PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("item:7005",f.Now+86400000),
            FatigueItemUses=ImmutableDictionary<uint,LocalFatigueItemUse>.Empty.Add(7005,new(20261017,1))
        }});
        await f.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,f.Fatigue);Check.Equal(2u,f.Count);
        await f.Apply(LocalFatigueItemStatus.Used,f.Request(322));Check.Equal((ushort)80,f.Fatigue);Check.Equal(1u,f.Count);
        await f.Reconnect();await f.Apply(LocalFatigueItemStatus.Used,f.Request(323));
        Check.Equal((ushort)110,f.Fatigue);Check.Equal(0u,f.Count);
        await using var reusable=await Fixture.Create();
        reusable.Catalog.Current=Definition() with {CooldownMilliseconds=0,ConsumeSource=false};
        await reusable.Apply(LocalFatigueItemStatus.Used);
        await reusable.Apply(LocalFatigueItemStatus.Used,reusable.Request(322));
        Check.Equal((ushort)80,reusable.Fatigue);Check.Equal(3u,reusable.Count);
        reusable.Catalog.Current=reusable.Catalog.Current with
            {Template=Template() with {ResourceHash=new('B',64),StackLimit=98}};
        await reusable.Apply(LocalFatigueItemStatus.Rejected,reusable.Request(323));
        Check.Equal((ushort)80,reusable.Fatigue);Check.Equal(3u,reusable.Count);
    }
    private sealed class RefreshedItems(LocalFatigueItemDefinition definition):ILocalItemTemplates,ILocalFatigueItemCatalog,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id==definition.Template.TemplateId?definition.Template:null;
        public LocalFatigueItemDefinition? GetFatigueItem(uint id)=>id==definition.Template.TemplateId?definition:null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} template?new(id,template.ResourceHash):null;
    }
    private static async Task RefreshedSourceRetirement()
    {
        await using var f=await Fixture.Create();
        var source=Template() with {TemplateId=7010,DailyDeletion=true,PvfGiftItem=true};
        // Discard's shared debit primitive checks the real server clock. Keep
        // this isolated daily source alive even across a 06:00 test boundary.
        var grant=LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow.AddDays(1));
        var next=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,[grant]);
        using(var write=await f.F.AssetsStore.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,next,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        var row=LocalItemRules.All(f.F.Assets).Single(i=>i.Template.TemplateId==7010);
        var definition=Definition() with {Template=source with {ResourceHash=new('B',64)},CooldownMilliseconds=0};
        var items=new RefreshedItems(definition);
        var discard=new LocalInventoryDiscardCommand(1,0,0,0,[new(1,row.Slot,7010,1)]);
        var partial=LocalInventoryDiscardRules.Plan(f.F.Account,f.F.Assets,discard,items);
        var remaining=LocalItemRules.All(partial).Single(i=>i.Template.TemplateId==7010);
        Check.Equal(row.InstanceId,remaining.InstanceId);Check.Equal(1u,remaining.Count);
        var expires=DateTimeOffset.FromUnixTimeSeconds(row.Attributes.ExpiresAt!.Value);
        Check.True(ReferenceEquals(f.F.Assets,LocalInventoryExpiryRules.Plan(f.F.Account,f.F.Assets,items,expires.AddSeconds(-1))));
        var retired=LocalInventoryExpiryRules.Plan(f.F.Account,f.F.Assets,items,expires);
        Check.True(!LocalItemRules.All(retired).Any(i=>i.InstanceId==row.InstanceId));
        Check.True(retired.Receipts.ContainsKey("inventory:daily-expiry:"+row.InstanceId.ToString("N")));
        var changed=new RefreshedItems(definition with {Template=definition.Template with {StackLimit=98}});
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.F.Account,f.F.Assets,discard,changed));
        Check.True(ReferenceEquals(f.F.Assets,LocalInventoryExpiryRules.Plan(f.F.Account,f.F.Assets,changed,expires)));
    }
    private static Task Resources()
    {
        var item=Parse(Text());Check.Equal((ushort)30,item.Amount);Check.Equal((byte)100,item.MaximumLevel);Check.True(item.CooldownGroup is null);
        string buying="[need material]\n8073 65\n[/need material]\n[daily purchase limit]\n`account` 1\n[reset daily purchase item]\n";
        var bought=Parse(Text()+buying);Check.Equal(item.Amount,bought.Amount);Check.Equal(item.CooldownMilliseconds,bought.CooldownMilliseconds);
        Check.Equal(item.Template,bought.Template);Check.True(item.UsablePlaces.SequenceEqual(bought.UsablePlaces));
        foreach(string period in new[]{"weekly","accumulate"})
        {
            string purchase=$"[purchase limit]\n`account` `{period}` 2\n[/purchase limit]\n";
            var limited=Parse(Text()+purchase);Check.Equal(item.Amount,limited.Amount);Check.Equal(item.Template,limited.Template);
            Check.Equal((byte)0,limited.DailyLimit);
            Check.Equal((byte)1,Parse(Text()+purchase+"[total usable count]\n1\n").DailyLimit);
        }
        foreach(string invalidPurchase in new[]{"`character` `accumulate` 2","`account` `monthly` 2",
            "`account` `accumulate` 0","`account` `accumulate` -1","`account` `accumulate` 2 1","`account` `accumulate`"})
            Check.Throws<InvalidDataException>(()=>Parse(Text()+$"[purchase limit]\n{invalidPurchase}\n[/purchase limit]\n"));
        foreach(string lifetime in new[]{"[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n7\n","[daily delete item]\n1\n"})
        {
            var definition=Parse(Text()+lifetime);Check.Equal(item.Amount,definition.Amount);
            Check.True(definition.Template.ResourceExpiration is not null||definition.Template.RelativeLifetimeSeconds!=0||definition.Template.DailyDeletion);
            Check.Throws<InvalidDataException>(()=>LocalFatigueItemResources.Parse(item.Template,Text()+lifetime));
        }
        Check.Equal((byte)1,Parse(Text()+"[total usable count]\n1\n").DailyLimit);
        Check.Equal((byte)0,item.DailyLimit);Check.Equal((byte)0,bought.DailyLimit);
        foreach(string invalid in new[]{Text()+"[total usable count]\n0\n",Text()+"[total usable count]\n256\n",
            Text()+"[total weekly usable count]\n1\n",Text()+"[total usable count group]\n1\n",
            Text()+"[hp recovery]\n30\n",Text()+"[expert type]\n`[alchemist]`\n",
            Text()+"[item category]\n`must use at pcbang`\n[/item category]\n",Text()+"[unknown fatigue qualification]\n1\n",
            Text().Replace("1 1 1","1 0 1",StringComparison.Ordinal),Text().Replace("`[add fatigue]` 30","`[add fatigue]` 0",StringComparison.Ordinal),
            Text().Replace("`[add fatigue]` 30","`[add fatigue]` 157",StringComparison.Ordinal),
            Text().Replace("`[add fatigue]` 30","`[random recovery fatigue]` 30",StringComparison.Ordinal),
            Text().Replace("`[add fatigue]` 30","`[add fatigue]` 30 1",StringComparison.Ordinal),
            Text().Replace("[/action type]\n","",StringComparison.Ordinal),Text().Replace("[use action packet]\n1","[use action packet]\n0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        return Task.CompletedTask;
    }
    private static readonly uint[] ActualIds=
    [
        416,7456,7518,7644,7645,8079,8132,8133,8221,2600026,2600413,2680786,
        2682613,2682615,2683254,2683255,2683400,2749135,2749834,2749835,2749836,2749837,10000540,10000541,
        10000884,10000885,10002578,10002851,10002900,10003093,10004133,10005059,10005187,10005911,10006112,10007405,
        10007701,10007904,10007979,10007980,10008144,10008145,10008429,10008473,10013077,10013078,10015010,10015080,
        10089739,10092780,10094058,10094061,10096009,10096010,10096271,10097866,10098020,10098506,10098507,10098508,
        10098509,10098510,10098511,10098512,10098513,10098514,10098515,10099892,10147585,10147645,10148005,10148321,
        10148598,10148601,10149714,10151417,10156209,10156338,10156732,10158697,10158966,10160408,10161254,10161585,
        10162339,10162920,10162921,10162922,10163829,10164964,10164968,10304431,10304452,10306383,10309434,10309435,
        10309436,10309470,10310049,10310325,10310605,10312629,10313711,10313959,10314693,10314698,10314762,10314829,
        10314840,10314841,10314985,10315241,10315289,10315902,10316389,10316821,10317046,10317073,10317278,10317359,
        10318009,10318285,10318287,10318288,10318289,10318664,10318852,10318889,10318910,10318911,10319539,10319750,
        10319781,10320007,10320650,10320800,10320905,10321162,10321494,10321495,10321505,10321514,490000031,490000108,
        490000121,490001383,490001458,490001937,490001940,490001941,490001942,490002419,490002780,490002849,490003268,490005775,
        490006918,490007909,490007911,490007913,490011799,490012301,490013136,490013706,490013997,490014013,490014370,490014371,
        490014372,490014373,490014421,490014499,490014588,490014626,490014640,490014659,490014732,490014733,490014734,490014755,
        490015984,490015985,490015986,490016148,490016156,490016359,490016362,490016401,490016410,490016431,490016545,490016584,
        490016594,490016642,490016643,490016644,490016645,490016646,490016647,490016648,490016740,490016777,490016778,490016779,
        490016843,490016936,490016985,490017008,490017015,490017034,490017102,490017120,490017196,490017207,490017254,490017268,
        490017273,490017276,490017345,490017673,490017793,490017886,490017978,490017980,490017988,490018098,490018182,490018487,
        490018490,490018493,490018497,490018503,490018528,490018542,490018548,490018554,490018556,490018578,490018586,490018588,
        490018589,490018598,490018601,490018611,490018626,490018639,490018692,490018711,490018836,490018864,490019018,490019019,
        490019020,490019060,490019150,490019168,490019796,490019854,490019860,490019912,490019916,490019917,490019969,490020022,
        490020025,490020102,490020154,490020183,490020326,490020383,490020384,490020405,490020426,490020581,490020608,490020675,
        490020709,490020740,490020815,490020842,490020886,490020887,490021240,490021253,490021266,490021276,490021285,490021350,
        490021355,490021474,490021517,490021686,490021690,490021693,490021694,490021702,490021712,490021742,490021766,490021816,
        490021832,490021856,490021899,490021945,490022001,490022004,490022075,490022093,490022106,490022119,490022130,490022140,
        490022595,490022596,490022685,490022686,490022732,490023318,490023493,490023523,490023535,490023548,490023559,490023569,
        490023612,490023629,490023662,490023663,490023675,490700065,490700163,490700192,490700193,490701704,490703081,490704742,
        490704743,490705588,490705641,490705897,490705898,490705899,490705900,490705901,490705921,490706270,490706293,490706294,
        490706295,490706418,490706432,490706433,490706442,490706568,490706692,490706879,490706933,490706934,490707026,490707363,
        490707381,490707495,490707516,490707529,490707728,490707912,490707913,490707914,490708131,490708179,490708328,490708525,
        490708653,490708747,490708784,490708821,490708826,490708885,490708926,490709039,490709070,490709071,490709072,490709073,
        490709098,490709117,490709247,490709304,490709305,490709355,490709381,490709382,490709383,490709410,490709464,490709551,
        490709600,490709752
    ];
    private static Task ActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("S9A1_FATIGUE_CANDIDATE")??config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);
        var items=new LocalPvfItemTemplates(provider);
        Check.Equal(398,ActualIds.Length);Check.Equal(398,ActualIds.Distinct().Count());
        foreach(uint id in ActualIds)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            items.RegisterGiftTemplates([source]);
            var item=items.GetFatigueItem(id);
            Check.True(item is not null,"Fatigue source did not prepare: "+id);
            Check.Equal(source,item!.Template);Check.True(item.Amount is >0 and <=156);
            Check.Equal((byte)0,item.DailyLimit);Check.Equal(0u,item.CooldownMilliseconds);
            Check.Equal((byte)100,item.MaximumLevel);
            Check.True(item.UsablePlaces.Contains("village")&&item.UsablePlaces.Contains("seria room"));
            Check.Equal(id is not (490709117 or 490709410),item.ConsumeSource);
        }
        string shop=provider.ReadText("itemshop/(r)equipmentshop7.shp",1024*1024);
        for(int job=0;job<16;job++)Check.True(LocalPvfNpcShopCatalog.ParseProducts(shop,job).Contains(490000031));
        string product=provider.ReadText(index.Entries[490000031],1024*1024);
        Check.Equal(1L,LocalPvfNpcShopCatalog.GoldPrice(product));
        Check.Equal((ushort)156,items.GetFatigueItem(490000031)!.Amount);
        Check.True(items.Get(490000031)!.ResourceExpiration is null&&items.Get(490000031)!.RelativeLifetimeSeconds==0);
        return Task.CompletedTask;
    }
    private static async Task ActualDailyPotion()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("S9A1_FATIGUE_CANDIDATE")??config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadIndex("stackable",1024*1024).Entries[10164964];
        string text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
        var source=LocalPvfGiftItemTemplates.Parse(10164964,false,text,hash);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates([source]);
        var definition=items.GetFatigueItem(10164964)!;Check.True(definition is not null);
        Check.Equal((ushort)100,definition!.Amount);Check.Equal((byte)0,definition.DailyLimit);
        Check.Equal(0u,definition.CooldownMilliseconds);Check.Equal(1u,source.StackLimit);
        await using var f=await Fixture.Create();var c=f.F.Account.Selected!;
        var grant=LocalGiftBoxRules.Grant(source,1,DateTimeOffset.FromUnixTimeMilliseconds(f.Now));
        var granted=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,[grant]);
        using(var write=await f.F.AssetsStore.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,c,granted,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;granted=write.ProposedAssets;}
        var row=LocalItemRules.All(granted).Single(i=>i.Template.TemplateId==10164964);
        var plan=LocalFatigueItemRules.Plan(f.F.Account,granted,f.Request() with {Slot=row.Slot},definition,TownCatalog,f.Now);
        Check.Equal((ushort)120,plan.Character.Gameplay.Progression.Fatigue);
        Check.True(!plan.Character.Gameplay.FatigueItemUses.ContainsKey(10164964));
        Check.True(!LocalItemRules.All(plan.Assets).Any(i=>i.Template.TemplateId==10164964));
    }
    private static async Task ActualAccumulatePotion()
    {
        const uint id=490708653;
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("S9A1_FATIGUE_CANDIDATE")??config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadCommerceIndex("stackable").Entries[id];
        string text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
        var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates([source]);
        var definition=items.GetFatigueItem(id);Check.True(definition is not null);
        Check.Equal((ushort)156,definition!.Amount);Check.Equal((byte)0,definition.DailyLimit);
        Check.Equal(0u,definition.CooldownMilliseconds);Check.Equal(1000u,source.StackLimit);
        await using var f=await Fixture.Create();f.Catalog.Current=definition;
        var grant=LocalGiftBoxRules.Grant(source,2,DateTimeOffset.FromUnixTimeMilliseconds(f.Now));
        var granted=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,[grant]);
        using(var write=await f.F.AssetsStore.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,granted,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
        f.SourceSlot=LocalItemRules.All(f.F.Assets).Single(i=>i.Template.TemplateId==id).Slot;
        string facts=await f.Facts();var assets=f.F.Assets;
        await f.Apply(LocalFatigueItemStatus.Rejected);await f.Unchanged(facts,assets);
        var c=f.F.Account.Selected!;
        await f.F.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0}}});
        await f.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)156,f.Fatigue);
        Check.Equal(1u,LocalItemRules.All(f.F.Assets).Single(i=>i.Template.TemplateId==id).Count);
        Check.True(!f.F.Account.Selected!.Gameplay.FatigueItemUses.ContainsKey(id));
        facts=await f.Facts();assets=f.F.Assets;
        await f.Apply(LocalFatigueItemStatus.Replay);await f.Unchanged(facts,assets);
        f.Now+=1000;c=f.F.Account.Selected!;
        await f.F.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0}}});
        await f.Reconnect();facts=await f.Facts();assets=f.F.Assets;
        await f.Apply(LocalFatigueItemStatus.Used,f.Request(322));Check.Equal((ushort)156,f.Fatigue);
        Check.True(!LocalItemRules.All(f.F.Assets).Any(i=>i.Template.TemplateId==id));
    }
    private static async Task SelectorOnlyRecovery()
    {
        await using var f=await Fixture.Create();
        var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        var selector=new LocalDungeonState(f.F.Account.OwnerGuid,f.F.Account.Epoch,f.F.Account.Selected!.Id,LocalDungeonPhase.Selecting,2,[3]);
        var context=f.Context();
        context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),selector)}};
        var cancelEffect=await revival.ExecuteAsync(new LocalDungeonSelectionReturnCommand(),context,default);
        using(var prepared=cancelEffect.Prepared!)
        {
            Check.True(prepared.Commit() is null);
            var cancelled=(LocalRevivalOutcome)prepared.Success.Outcome!;
            Check.True(cancelled.Recovery is {SelectorOnly:true});
            f.F.Account=cancelled.Account;f.F.Assets=cancelled.Assets!;
            f.Run=cancelled.Run;f.Recovery=cancelled.Recovery;
        }
        await f.Apply(LocalFatigueItemStatus.Used,f.Request(501));
        Check.Equal((ushort)50,f.Fatigue);Check.Equal(2u,f.Count);
        f.Recovery=new(f.F.Account.OwnerGuid,f.F.Account.Epoch,f.F.Account.Selected!.Id,Guid.NewGuid()){SelectorOnly=false};
        string facts=await f.Facts();var assets=f.F.Assets;
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(502));
        await f.Unchanged(facts,assets);
    }
}
