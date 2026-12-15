using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LevelTicketTests
{
    internal const uint Id=490006067;
    private static readonly string Hash=new('A',64);
    private const string Text="[name]\n`Synthetic level ticket`\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n"
        +"[cool time]\n1000\n[stackable type]\n`[etc]` 1\n[maximum level]\n89\n[action type]\n`[level up ticket]`\n[/action type]\n"
        +"[usable game server type]\n-1\n[levelup range]\n1\n[stack limit]\n1000\n[impossible contents]\n`hardcore mode`\n[/impossible contents]\n";
    internal static LocalItemTemplate Template=>LocalPvfGiftItemTemplates.Parse(Id,false,Text,Hash);
    internal sealed class Catalog:ILocalLevelTicketCatalog,ILocalQuestTicketCatalog
    {
        public LocalLevelTicketDefinition Definition=LocalLevelTicketResources.Parse(Template,Text);
        public LocalLevelTicketDefinition? GetLevelTicket(uint id)=>id==Definition.Template.TemplateId?Definition:null;
        public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests {get;init;}=[];
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level ticket native410 independent3B request12B success3B failure and resource-driven identity",ResourcesAndWire);
        yield return("Level ticket SQLite Lv47 to48 source cooldown side quests replay reconnect and last unit",Lifecycle);
        yield return("110 level ticket uses the last resource threshold and rejects reuse at Lv110",Client110LastLevel);
        yield return("Level ticket invalid source level scene expiry cancellation rollback and old owner preserve facts",Guards);
        yield return("Level ticket uncertain commit preserves exception retires owner and reconnects actual facts",UnknownCommit);
        yield return("Level ticket Host send failure cannot undo committed growth or repeat native consumption",SendFailure);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Level ticket real TCP native410 delta then committed views replay and reconnect",CommerceIntegrationTests.LevelTicketTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Level ticket actual PVF490006067 complete acquisition registration and frozen use attributes",ActualResource);}
    private static Task ResourcesAndWire()
    {
        var use=LocalLevelTicketPackets.Read(Convert.FromHexString("050000"));Check.Equal(new LocalLevelTicketRequest(5,0),use);
        Check.Bytes(Convert.FromHexString("010500000807000002000100"),LocalLevelTicketPackets.Accepted(use,1800,2,1));
        Check.Bytes([0,0,0],LocalLevelTicketPackets.Rejected());
        foreach(byte[] bad in new byte[][]{[],[5,0],[5,0,0,0]})Check.Throws<ProtocolException>(()=>LocalLevelTicketPackets.Read(bad));
        // IDs do not authorize use: a different ID with identical properties works.
        foreach(uint id in new uint[]{Id,12345678})
        {
            var template=LocalPvfGiftItemTemplates.Parse(id,false,Text,Hash);var def=LocalLevelTicketResources.Parse(template,Text);
            Check.Equal(id,def.Template.TemplateId);Check.Equal((byte)89,def.MaximumLevel);Check.Equal(1000u,def.CooldownMilliseconds);
            var catalog=new LocalLevelTicketResources();catalog.Prepare(template,Text);Check.True(catalog.GetLevelTicket(id) is not null);
        }
        string altered=Text.Replace("89","49",StringComparison.Ordinal).Replace("1000\n[stackable","3000\n[stackable",StringComparison.Ordinal);
        var changed=LocalLevelTicketResources.Parse(LocalPvfGiftItemTemplates.Parse(9999,false,altered,Hash),altered);
        Check.Equal((byte)49,changed.MaximumLevel);Check.Equal(3000u,changed.CooldownMilliseconds);
        foreach(string bad in new[]{Text.Replace("[levelup range]\n1","[levelup range]\n2",StringComparison.Ordinal),
            Text.Replace("`[etc]` 1","`[etc]` 0",StringComparison.Ordinal),Text.Replace("[/action type]","",StringComparison.Ordinal),
            Text.Replace("89","100",StringComparison.Ordinal),Text.Replace("-1","1",StringComparison.Ordinal),
            Text+"[unknown effect]\n1\n",Text+"[maximum level]\n89\n"})
            Check.Throws<InvalidDataException>(()=>LocalLevelTicketResources.Parse(Template,bad));
        Check.Throws<InvalidDataException>(()=>LocalLevelTicketResources.Parse(Template with {StackLimit=99},Text));
        Check.Throws<InvalidDataException>(()=>LocalLevelTicketResources.Parse(Template,
            Text+"[item category]\n`must use at pcbang`\n[/item category]\n",isClient110:true));
        return Task.CompletedTask;
    }
    private static LocalQuestTicketQuestDefinition Quest(ushort id,byte level,string grade="side")
        =>new(id,Hash,level,100,-1,-1,-1,grade,0,[],[],[],[],[],[]){RewardType="item",GoldAward=500,Rewards=[new(3037,10)]};
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required PotionTests.FaultStore Store;
        public Catalog Catalog=new(){TicketQuests=[Quest(201,47),Quest(202,48),Quest(203,47,"epic"),Quest(204,47) with {Job=1},
            Quest(205,47) with {Required=[[999]]},Quest(206,47) with {Collisions=[3156]},Quest(207,47) with {AdvancementChain=1}]};
        public long Now=1_000_000;
        public LocalLevelTicketReplay? Replay;
        public uint Count=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==Id).Aggregate(0u,(n,i)=>n+i.Count);
        public LocalLevelTicketCommand Request(ushort sequence=10)=>new(sequence,LocalItemRules.All(F.Assets).FirstOrDefault(i=>i.Template.TemplateId==Id)?.Slot??3,0);
        public ILocalProgressionCatalog Progression {get;set;}=new ExperienceItemProtocolTests.Progression();
        public ICommandExecutor Executor=>new LocalLevelTicketExecutor(Store,Catalog,Catalog,Progression,
            new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),new FoundationExecutor(),()=>Now);
        public CommandContext Context()=>F.Context() with {Snapshot=F.Context().Snapshot with {Modules=Replay is null?F.Context().Snapshot.Modules:
            F.Context().Snapshot.Modules!.SetItem(typeof(LocalLevelTicketReplay),Replay)}};
        public async Task<LocalLevelTicketOutcome> Apply(LocalExperienceItemStatus expected,LocalLevelTicketCommand? command=null)
        {
            var effect=await Executor.ExecuteAsync(command??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalLevelTicketOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.True(expected==result.Result,$"Expected {expected}, got {result.Result}: {result.Reason}");
            if(result.Result==LocalExperienceItemStatus.Used){F.Account=result.Account;F.Assets=result.Assets!;Replay=result.Replay;F.Replay=result.QuestReplay!;}
            return result;
        }
        public static async Task<Fixture> Create(Guid? owner=null)
        {
            var f=await QuestCinematicTests.Fixture.Create("level-ticket",owner);var c=f.Account.Selected!;
            await f.Save(c with {Level=47,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=111000,Sp=13,Tp=3},DuelSkills=new([],57,7)}});
            var grants=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new(Template,3,new(0,0))]);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return new(){F=f,Store=new(f.Store)};
        }
    }
    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var request=f.Request();var original=f.F.Account.Selected!;var gold=f.F.Assets.Gold;
        var published=f.F.Assets;
        var result=await f.Apply(LocalExperienceItemStatus.Used,request);Check.Equal(1800u,result.Experience);
        Check.True(ReferenceEquals(published,f.Store.LastReadHint));
        Check.Equal((ushort)2,result.Sp);Check.Equal((ushort)1,result.Tp);Check.Equal(2u,f.Count);
        var c=f.F.Account.Selected!;Check.Equal((byte)48,c.Level);Check.Equal(112800UL,c.Gameplay.Progression.Experience);
        Check.Equal((ushort)15,c.Gameplay.Progression.Sp);Check.Equal((ushort)4,c.Gameplay.Progression.Tp);
        Check.Equal((ushort)59,c.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)8,c.Gameplay.DuelSkills.Tp);
        Check.Equal(original.Gameplay.Progression.GrowType,c.Gameplay.Progression.GrowType);Check.Equal(gold,f.F.Assets.Gold);
        Check.Equal((byte)1,c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)201));
        foreach(ushort id in new ushort[]{202,203,204,205,206,207})Check.Equal((byte)0,c.Gameplay.Quests.Cleared.GetValueOrDefault(id));
        Check.Equal(1,LocalItemRules.All(f.F.Assets).Length);Check.True(f.F.Assets.Receipts.IsEmpty);
        string facts=f.F.Facts();published=f.F.Assets;
        await f.Apply(LocalExperienceItemStatus.Replay,request);Check.Equal(facts,f.F.Facts());
        Check.True(ReferenceEquals(published,f.Store.LastReadHint));Check.Equal(1,f.Store.Calls);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=11});Check.Equal(facts,f.F.Facts());
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        Check.Equal((byte)48,f.F.Account.Selected!.Level);Check.Equal(2u,f.Count);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=12});
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=13});Check.Equal(1u,f.Count);
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=14});Check.Equal(0u,f.Count);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=15});
        await f.F.Reconnect(Guid.NewGuid());Check.Equal((byte)50,f.F.Account.Selected!.Level);Check.Equal(0u,f.Count);
    }
    private sealed class Client110Progression:ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel=>110;
        public long ThresholdForNext(byte level)=>level*100_000_000L;
        public ushort SkillPointsAtLevel(byte level)=>2;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }
    private static async Task Client110LastLevel()
    {
        var f=await Fixture.Create();
        f.Progression=new Client110Progression();
        f.Catalog.Definition=f.Catalog.Definition with {MaximumLevel=109};
        var before=f.F.Account.Selected!;
        await f.F.Save(before with {Level=109,Gameplay=before.Gameplay with
            {Progression=before.Gameplay.Progression with {Experience=10_899_999_999UL}}});
        var result=await f.Apply(LocalExperienceItemStatus.Used);
        Check.Equal(1u,result.Experience);
        Check.Equal((byte)110,f.F.Account.Selected!.Level);
        Check.Equal(10_900_000_000UL,f.F.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(2u,f.Count);
        f.Now+=1000;
        await f.Apply(LocalExperienceItemStatus.Rejected,f.Request(11));
        Check.Equal(2u,f.Count);
    }
    private static async Task Guards()
    {
        var f=await Fixture.Create();string facts=f.F.Facts();var assets=f.F.Assets;var request=f.Request();
        foreach(var bad in new[]{request with {List=2},request with {Slot=64}})
            await f.Apply(LocalExperienceItemStatus.Rejected,bad);
        var good=f.Catalog.Definition;
        foreach(var bad in new[]{good with {MaximumLevel=46},good with {Template=good.Template with {ResourceHash=new('B',64)}},
            good with {Template=good.Template with {UsableJobs=2}}})
        {f.Catalog.Definition=bad;await f.Apply(LocalExperienceItemStatus.Rejected);}
        f.Catalog.Definition=good;
        foreach(string mutation in new[]{"'$.Locked',json('true')","'$.ExpiresAt',999"})
        {
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,"+mutation+")");
            await f.Apply(LocalExperienceItemStatus.Rejected);
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',NULL)");
        }
        var context=f.Context();var loading=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAccountSnapshot),f.F.Account with {Phase=LocalEntryPhase.TownLoading})}};
        Check.Equal(LocalExperienceItemStatus.Rejected,((LocalLevelTicketOutcome)(await f.Executor.ExecuteAsync(request,loading,default)).Outcome!).Result);
        var dungeon=new LocalDungeonState(f.F.Account.OwnerGuid,f.F.Account.Epoch,f.F.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[],null);
        var inDungeon=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),dungeon)}};
        Check.Equal(LocalExperienceItemStatus.Rejected,((LocalLevelTicketOutcome)(await f.Executor.ExecuteAsync(request,inDungeon,default)).Outcome!).Result);
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(request,context,cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(request,context,default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        f.F.Sql("CREATE TRIGGER reject_level_ticket BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'level ticket rollback'); END");
        try{await f.Apply(LocalExperienceItemStatus.PersistenceFailure);}
        finally{f.F.Sql("DROP TRIGGER reject_level_ticket");}
        Check.Equal(facts,f.F.Facts());Check.True(LocalItemRules.SameAssets(assets,await f.F.Store.ReadAssetsAsync(f.F.Account,default)));
        await f.F.Reconnect(Guid.NewGuid());Check.Equal(LocalExperienceItemStatus.LeaseLost,((LocalLevelTicketOutcome)(await f.Executor.ExecuteAsync(request,context,default)).Outcome!).Result);
        var c=f.F.Account.Selected!;await f.F.Save(c with {Level=89,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=391600}}});
        await f.Apply(LocalExperienceItemStatus.Used);Check.Equal((byte)90,f.F.Account.Selected!.Level);
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=20});
    }
    private sealed record Boot(Fixture F):IModuleOutcome
    {public string Status=>"LevelTicketBoot";public ImmutableArray<IModuleState> StateChanges=>[F.F.Account,F.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture F=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("LevelTicketBoot",new Boot(F))):F.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.F=f;
            await owner.SubmitAsync(new ObserveFrameCommand("boot"));f.Store.Next=fault;Exception? error=null;
            try{await owner.SubmitAsync(f.Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(error,owner.UncertainCommit!.Cause));
            await f.F.Reconnect(Guid.NewGuid());Check.Equal(fault==PotionTests.Fault.After?(byte)48:(byte)47,f.F.Account.Selected!.Level);
            Check.Equal(fault==PotionTests.Fault.After?2u:3u,f.Count);Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);
        }
    }
    private static async Task SendFailure()
    {
        var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.F=f;
        await owner.SubmitAsync(new ObserveFrameCommand("boot"));
        var frames=new List<WirePacket>();var failure=new IOException("Synthetic level ticket send failure");bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>
        {
            if(fail)throw failure;
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var request=f.Request();byte[] body=[(byte)request.Slot,(byte)(request.Slot>>8),request.List];
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,410,request.Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
        var handler=new LocalLevelTicketModule(new LocalGameplayRulesTests.QuestCatalog()).Routes().Single().Value;
        Exception? observed=null;try{await handler.HandleAsync(packet,context,default);}catch(IOException ex){observed=ex;}
        Check.True(ReferenceEquals(failure,observed));Check.Equal((byte)48,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Level);
        Check.Equal(2u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        fail=false;await handler.HandleAsync(packet,context,default);Check.Bytes([0,0,0],frames[0].Body);
        Check.Equal(2u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        await f.F.Reconnect(Guid.NewGuid());Check.Equal((byte)48,f.F.Account.Selected!.Level);Check.Equal(2u,f.Count);
    }
    private static Task ActualResource()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadIndex("stackable",1048576).Entries[Id],text=provider.ReadText(path,1048576),hash=provider.Probe(path).Sha256;
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([Id]);Check.True(gifts.Templates.ContainsKey(Id));
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(gifts.Templates.Values);
        var def=items.GetLevelTicket(Id)??throw new InvalidDataException("Actual level ticket was not registered");
        Check.Equal((byte)89,def.MaximumLevel);Check.Equal(1000u,def.CooldownMilliseconds);Check.Equal(hash,def.Template.ResourceHash);
        Check.True(def.Template.PvfGiftItem);Check.Equal(1000u,def.Template.StackLimit);
        Check.True(items.GetExperienceItem(Id) is null);Check.True(items.GetPotion(Id) is null);
        return Task.CompletedTask;
    }
}
