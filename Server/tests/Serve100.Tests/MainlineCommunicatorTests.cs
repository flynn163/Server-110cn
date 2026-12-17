using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MainlineCommunicatorTests
{
    private const ushort Id=12122;
    private const string Text="[grade]\n`[epic]`\n[type]\n`[use item n meet npc]`\n[sub type]\n1\n[int data]\n1 10312154 1 100000198\n[/int data]\n[level]\n95 10000\n[npc index]\n100000301\n[complete npc index]\n100000198\n[go guide]\n76 0 100000198 -1 `[bottom]`\n[pre required quest]\n12121\n[/pre required quest]\n";
    private static LocalQuestDefinition Definition()=>LocalQuestCatalog.Parse(Id,Text) with
    {CommunicatorTarget=new(new('A',64),new('B',64),new(76,0,1783,300,5)),NpcRangeTarget=new(100000198,76,0,1916,292,new('B',64))};
    private static LocalQuestTriggerCommand Echo=>new(Id,0x10,0){HasExplicitTrigger=true};
    private static LocalQuestTriggerCommand Meet=>new(Id,0x20,0){HasExplicitTrigger=true};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN actual communicator Q12122 binds the use-only objective to item10312154 and Q13595", Actual110Resources);
        yield return("Mainline communicator native507 bounded nineteen-byte request and success failure consumers",Wire);
        yield return("110CN communicator receiptless clear permits only transport while keeping quests and inventory intact",ReceiptlessClear);
        yield return("110CN C507 on a receiptless clear commits transport once and denies claims in local storage",
            ()=>ReceiptlessClearTransaction(mysql:false));
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN communicator action236 commits use and opens claim without a second NPC objective", UseOnlyTransaction);
        yield return("110CN communicator retains historical client-action claim and allows the first genuine use", Previous110Claim);
        yield return("110CN C507 on a receiptless clear commits transport once and denies claims in MySQL",
            ()=>ReceiptlessClearTransaction(mysql:true));
        yield return("Mainline communicator use and meeting survive transaction rollback real recovery barrier and new owner",Transaction);
        yield return("Mainline communicator completion preserves unlimited repeat transport and persisted cooldown",RepeatAfterClaim);
        yield return("Mainline communicator owner rejects forged progress stale routes receipts and unrelated replay",Rejections);
        yield return("Mainline communicator Host commits before507 then23 and24 and retains commit after send failure",Host);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Mainline communicator actual12121 item12122 scene and12123 dependency stay resource-bound",ActualResources);}
    private static Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(provider);quests.Prepare(new ushort[]{12121,12122,12123});var q=quests.Get(Id)!;
        Check.True(LocalCommunicatorRules.Supported(q),q.UnsupportedReason??"communicator resources");
        Check.True(quests.Get(12121)!.Rewards.Any(r=>r.Template==10312154&&r.Count==1));
        Check.True(quests.Get(12123)!.Required.Any(g=>g.Contains(Id)));Check.Equal((byte)97,quests.Get(12123)!.MinimumLevel);
        Check.Equal(new LocalTownPoint(76,0,1783,300,5),q.CommunicatorTarget!.Arrival);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare(new uint[]{10312154});var template=templates.Get(10312154)!;
        Check.True(template is not null);Check.Equal((ushort)65,template!.FirstBagSlot);Check.Equal((ushort)120,template.LastBagSlot);
        Check.Equal((byte)96,template.MinimumLevel);Check.Equal(1U,template.StackLimit);
        string item=provider.ReadText("stackable/10312001/10312154.stk",1024*1024);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10312154,false,item,new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10312155,false,item,template.ResourceHash));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10312154,false,item.Replace("3000","3001"),template.ResourceHash));
        return Task.CompletedTask;
    }
    private static LocalQuestDefinition? Load110Definition()
    {
        string? pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(string.IsNullOrWhiteSpace(pvf)||string.IsNullOrWhiteSpace(profile))return null;
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(provider);quests.Prepare([12122,12123,13595]);
        var quest=quests.Get(Id)!;
        Check.True(LocalCommunicatorRules.Supported(quest),quest.UnsupportedReason??"110CN communicator owner is absent");
        Check.True(LocalCommunicatorRules.Client110UseOnly(quest));
        Check.True(quests.Get(13595)!.Rewards.Any(r=>r.Template==10312154&&r.Count==1));
        Check.True(quests.Get(12123)!.Required.Any(group=>group.Contains(Id)));
        var items=new LocalPvfItemTemplates(provider);items.Prepare([10312154]);
        var item=items.Get(10312154)!;
        Check.Equal((byte)93,item.MinimumLevel);
        Check.Equal(quest.CommunicatorTarget!.ItemHash,item.ResourceHash);
        Check.Equal(new LocalTownPoint(76,0,1783,300,5),quest.CommunicatorTarget.Arrival);
        return quest;
    }

    private static Task Actual110Resources()
    {
        _=Load110Definition();
        return Task.CompletedTask;
    }

    private static async Task UseOnlyTransaction()
    {
        if(Load110Definition() is not { } quest)return;
        await using var fixture=await Fixture.Create(definition:quest);
        fixture.Towns.Present=false;
        Check.Equal(1u,fixture.Remaining());
        await fixture.QuestCommand(Echo,LocalGameplayStatus.Rejected);
        await fixture.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);
        await fixture.Use(LocalCommunicatorStatus.Rejected,fixture.Request with {Slot=(ushort)(fixture.Request.Slot+1)});
        var source=fixture.F.Assets.Items.Single();
        await fixture.Use();
        Check.Equal(0u,fixture.Remaining());
        Check.Equal(quest.CommunicatorTarget!.Arrival,await fixture.ReadPositionAsync());
        Check.True(LocalItemRules.Same(source,fixture.F.Assets.Items.Single()));
        var saved=await fixture.ReadFactsAsync();
        await fixture.Use(LocalCommunicatorStatus.Replay);
        Check.Equal(saved,await fixture.ReadFactsAsync());
        await fixture.QuestCommand(Echo,LocalGameplayStatus.Progressed);
        fixture.Recovery=LocalTownRecovery.Empty;
        var complete=new LocalQuestCompleteCommand(Id);
        await fixture.QuestCommand(complete,LocalGameplayStatus.Completed);
        var revision=fixture.F.Assets.Revision;
        await fixture.QuestCommand(complete,LocalGameplayStatus.Completed);
        Check.Equal(revision,fixture.F.Assets.Revision);
        Check.Equal((byte)1,fixture.F.Account.Selected!.Gameplay.Quests.Cleared[Id]);
    }
    private static Task ReceiptlessClear()
    {
        // Use actual resources when configured, but exercise this regression even without PVF files.
        var q=Load110Definition()??Synthetic110Definition();
        var c=new LocalCharacter(1,0,"Communicator",0,104,1,7,new(ImmutableDictionary<string,long>.Empty),
            39,0,2000,240,5,0,new('A',64));
        c=c with {Gameplay=c.Gameplay with {Initialized=true,Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.Add(13595,1).Add(Id,1).Add(12123,1)}}};
        var a=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var empty=new LocalAssetsSnapshot(a.OwnerGuid,a.Epoch,c.Id,c.Revision,[]);
        var itemTemplate=new LocalItemTemplate(10312154,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,93,
            ushort.MaxValue,q.CommunicatorTarget!.ItemHash);
        var assets=LocalAssetsRules.PlanGrant(a,empty,new LocalAssetGrant(itemTemplate,1,new(0,0)));
        var item=assets.Items.Single() with {Slot=112,InstanceId=Guid.NewGuid()};
        assets=assets with {Items=[item]};
        var request=new LocalCommunicatorCommand(item.Slot,0,0,236,0,0);
        var towns=new Towns();
        long now=10000;
        LocalCommunicatorPlan Use(LocalCharacter? selected=null,LocalAssetsSnapshot? snapshot=null,LocalCommunicatorCommand? incoming=null)
            =>LocalCommunicatorRules.Plan(a with {Selected=selected??c},snapshot??assets,q,incoming??request,now,towns);
        var plan=Use();
        LocalCommunicatorRules.ValidatePlan(a,assets,plan);
        Check.Equal(q.CommunicatorTarget.Arrival,LocalTownRules.Point(plan.Character));
        Check.Equal(c.Gameplay.Quests,plan.Character.Gameplay.Quests);
        Check.Equal(c.Gameplay.Progression,plan.Character.Gameplay.Progression);
        Check.True(LocalItemRules.Same(item,plan.Assets.Items.Single()));
        var receipt=plan.Assets.Receipts.Values.Single();
        Check.True(receipt.Grants.IsEmpty&&!plan.Assets.Receipts.ContainsKey("quest:12122"));
        Check.Equal(true,JsonNode.Parse(receipt.Input)!["TransportOnly"]!.GetValue<bool>());

        var ordinary=plan.Assets with {Receipts=plan.Assets.Receipts.SetItem(receipt.Key,receipt with {Revision=c.Revision})};
        var used=LocalCommunicatorRules.RestoreOrigin(plan.Character,c);
        Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.RequireUsed(used,ordinary,q,claimed:true));
        Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.RequireCompleted(used,ordinary,q,towns));
        Check.Throws<InvalidDataException>(()=>Use(used,ordinary)); // Three-second cooldown.
        now+=3000;
        Check.Equal(receipt.Input,Use(used,ordinary).Assets.Receipts[receipt.Key].Input);
        Check.Throws<InvalidDataException>(()=>Use(used,ordinary,request with {Action=239}));
        Check.Throws<InvalidDataException>(()=>Use(incoming:request with {Action=239}));
        Check.Throws<InvalidDataException>(()=>Use(incoming:request with {Slot=(ushort)(item.Slot+1)}));
        Check.Throws<InvalidDataException>(()=>Use(c with {Gameplay=c.Gameplay with {CommunicatorUsedAt=1}}));
        var bogus=new LocalRewardReceipt("quest:12122","{}","{}",c.Revision);
        Check.Throws<InvalidDataException>(()=>Use(snapshot:assets with {Receipts=assets.Receipts.Add(bogus.Key,bogus)}));
        var oldUse=receipt with {Key="communicator:12122:"+new string('D',64),Revision=c.Revision};
        Check.Throws<InvalidDataException>(()=>Use(snapshot:assets with {Receipts=assets.Receipts.Add(oldUse.Key,oldUse)}));
        var active=new LocalActiveQuest(q.Hash,[1],ImmutableHashSet<string>.Empty);
        Check.Throws<InvalidDataException>(()=>Use(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.Add(Id,active)}}}));
        Check.Throws<InvalidDataException>(()=>Use(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.Remove(13595)}}}));
        Check.Throws<InvalidDataException>(()=>Use(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.Remove(12123)}}}));
        Check.Throws<InvalidDataException>(()=>Use(snapshot:assets with {Items=[item with {Template=item.Template with {ResourceHash=new('D',64)}}]}));
        towns.Room=true;
        Check.Throws<InvalidDataException>(()=>Use());
        return Task.CompletedTask;
    }

    private static LocalQuestDefinition Synthetic110Definition()
    {
        var old=Definition();
        return old with {MinimumLevel=93,Client110Verified=true,ObjectiveType="use item",Required=[[13595]],
            Data=[1,10312154,1],NpcRangeTarget=null,CommunicatorTarget=old.CommunicatorTarget! with {PreviousObjectiveHash=new('C',64)}};
    }

    private static async Task ReceiptlessClearTransaction(bool mysql)
    {
        var quest=Load110Definition()??Synthetic110Definition();
        var bootstrap=new Bootstrap();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await Fixture.Create(owner.Id,quest,mysql:mysql);
        var skipped=LocalPastQuestsRules.CompleteActiveQuests(f.F.Account.Selected!);
        await f.F.Save(skipped with {Gameplay=skipped.Gameplay with {Quests=skipped.Gameplay.Quests with
            {Cleared=skipped.Gameplay.Quests.Cleared.Add(12123,1)}}});
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.Quests.Cleared[Id]);
        var flags=f.F.Account.Selected.Gameplay.Quests;
        var item=f.F.Assets.Items.Single();
        await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);
        bootstrap.f=f;
        await owner.SubmitAsync(new ObserveFrameCommand("CommunicatorBootstrap"),default);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>
        {
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=Client110FestivalItemsModule.Routes([]).Single(route=>route.Key.Opcode==507).Value;
        var dto=new LocalQuestTicketDto(item.Slot,0,0,236,0,0);
        WirePacket WireRequest(ushort slot)
        {
            var body=new PacketWriter(19).U16(slot).U8(0).U32(0).U32(236).U32(0).U32(0).Bytes();
            return PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,77,body),
                TransportKind.Game,PacketDirection.ClientToServer);
        }
        var before=await f.F.ReadFactsAsync();
        ushort wrongSlot=(ushort)(dto.Slot+1);
        var denied=await handler.HandleAsync(WireRequest(wrongSlot),context,default);
        Check.Equal("Client110CommunicatorRejected",denied.Outcome);
        Check.Bytes(LocalQuestTicketPackets.Rejected(dto with {Slot=wrongSlot}),frames.Single().Body);
        Check.Equal(before,await f.F.ReadFactsAsync());

        frames.Clear();
        var result=await handler.HandleAsync(WireRequest(dto.Slot),context,default);
        Check.Equal("Client110CommunicatorUsed",result.Outcome);
        Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,23),(0,24)}));
        Check.Bytes(LocalQuestTicketPackets.Accepted(dto),frames[0].Body);
        f.F.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        f.F.Assets=await f.F.AssetsStore.ReadAssetsAsync(f.F.Account,default);
        var saved=await f.F.EntryStore.ReadLocalEntryAsync(owner.Id,f.F.Account.Epoch,default);
        Check.Equal(quest.CommunicatorTarget!.Arrival,LocalTownRules.Point(saved.Selected!));
        Check.True(flags.Cleared.OrderBy(x=>x.Key).SequenceEqual(saved.Selected!.Gameplay.Quests.Cleared.OrderBy(x=>x.Key)));
        Check.True(saved.Selected.Gameplay.Quests.Active.IsEmpty);
        Check.True(LocalItemRules.Same(item,f.F.Assets.Items.Single()));
        Check.True(!f.F.Assets.Receipts.ContainsKey("quest:12122"));
        Check.True(f.F.Assets.Receipts.Values.Single().Grants.IsEmpty);

        var first=await f.F.ReadFactsAsync();
        frames.Clear();
        var replay=await handler.HandleAsync(WireRequest(dto.Slot),context,default);
        Check.Equal("Client110CommunicatorReplay",replay.Outcome);
        Check.Bytes(LocalQuestTicketPackets.Accepted(dto),frames[0].Body);
        Check.Equal(first,await f.F.ReadFactsAsync());
        await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);
        await f.QuestCommand(Echo,LocalGameplayStatus.Rejected);
        Check.Equal(first,await f.F.ReadFactsAsync());
    }

    private static async Task Previous110Claim()
    {
        if(Load110Definition() is not { } quest)return;
        var previous=quest with
        {
            Kind=LocalQuestKind.ClientAction,Hash=quest.CommunicatorTarget!.PreviousObjectiveHash!,CommunicatorTarget=null
        };
        await using var fixture=await Fixture.Create(definition:previous,itemHash:quest.CommunicatorTarget.ItemHash);
        var claim=new LocalQuestCompleteCommand(Id);
        await fixture.QuestCommand(claim,LocalGameplayStatus.Completed);
        long completedRevision=fixture.F.Assets.Revision;
        fixture.Quest=quest;
        fixture.BindExecutor();

        await fixture.QuestCommand(claim,LocalGameplayStatus.Completed);
        Check.Equal(completedRevision,fixture.F.Assets.Revision);
        Check.Equal(1,fixture.F.Assets.Receipts.Count);
        await fixture.Use();
        Check.Equal(2,fixture.F.Assets.Receipts.Count);
        Check.Equal(quest.CommunicatorTarget.Arrival,await fixture.ReadPositionAsync());
        fixture.Recovery=LocalTownRecovery.Empty;
        long usedRevision=fixture.F.Assets.Revision;
        await fixture.QuestCommand(claim,LocalGameplayStatus.Completed);
        Check.Equal(usedRevision,fixture.F.Assets.Revision);
    }
    private static byte[] Body(ushort slot)=>new PacketWriter(19).U16(slot).U8(0).U32(0).U32(239).U32(0).U32(0).Bytes();
    private static Task Wire()
    {
        byte[] known=Convert.FromHexString("69000000000000EF0000000000000000000000");
        var useEcho=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("21005A2F100000"));
        var meetEcho=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("21005A2F200000"));
        Check.True(useEcho.HasExplicitTrigger&&meetEcho.HasExplicitTrigger);Check.Equal((byte)0x10,useEcho.Trigger);Check.Equal((byte)0x20,meetEcho.Trigger);
        Check.Equal(Id,useEcho.Id);Check.Equal(Id,meetEcho.Id);
        Check.Bytes(known,Body(105));var dto=LocalCommunicatorPackets.Read(known);Check.Equal((ushort)105,dto.Slot);
        Check.Bytes(Convert.FromHexString("01690000EF000000"),LocalCommunicatorPackets.Accepted(105));
        Check.Bytes(Convert.FromHexString("000000690000EF000000"),LocalCommunicatorPackets.Rejected(105));
        foreach(byte[] bad in new[]{known[..18],known.Concat(new byte[]{0}).ToArray(),new byte[]{0xfb,1}.Concat(known).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalCommunicatorPackets.Read(bad));
        foreach(int at in new[]{2,3,7,11,15}){var bad=(byte[])known.Clone();bad[at]++;Check.Throws<ProtocolException>(()=>LocalCommunicatorPackets.Read(bad));}
        foreach(string bad in new[]{Text.Replace("10312154","10312155"),Text.Replace("76 0","75 0"),Text.Replace("[sub type]\n1","[sub type]\n-1")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(Id,bad));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12123,Text));return Task.CompletedTask;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool Source=true,Target=true,Present=true,Room=false;
        public bool IsRoom(ushort t,ushort a)=>Room;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>t==76?Target:Source;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public bool HasNpc(LocalCharacter c,LocalQuestNpcRangeTarget t)=>Present&&c.Town==76&&c.Area==0;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public QuestCinematicTests.Fixture F=null!;public LocalQuestDefinition Quest=Definition();public Towns Towns=new();
        public LocalGameplayRulesTests.QuestCatalog Catalog=null!;public ICommandExecutor Executor=null!;public long Now=10000;
        public LocalTownRecovery Recovery=LocalTownRecovery.Empty;public LocalDungeonState Run=LocalDungeonState.Empty;
        public LocalCommunicatorReplay? Replay;
        public LocalCommunicatorCommand Request=>new(F.Assets.Items.Single().Slot,0,0,
            LocalCommunicatorRules.Client110UseOnly(Quest)?236u:239u,0,0);
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account??F.Account)
                .Add(typeof(LocalAssetsSnapshot),assets??F.Assets).Add(typeof(LocalDungeonState),Run).Add(typeof(LocalTownRecovery),Recovery);
            if(Replay is not null)states=states.Add(typeof(LocalCommunicatorReplay),Replay);
            return new(F.Account.OwnerGuid,new(true,0,null,states));
        }
        public async Task<IModuleOutcome> Apply(SessionCommand command)
        {
            var effect=await Executor.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var published=prepared is null?effect:prepared.Commit()??prepared.Success;var result=published.Outcome!;
            foreach(var state in result.StateChanges)switch(state)
            {
                case LocalAccountSnapshot a:F.Account=a;break;
                case LocalAssetsSnapshot a:F.Assets=a;break;
                case LocalTownRecovery r:Recovery=r;break;
                case LocalDungeonState r:Run=r;break;
                case LocalCommunicatorReplay r:Replay=r;break;
            }
            return result;
        }
        public async Task Use(LocalCommunicatorStatus expected=LocalCommunicatorStatus.Used,LocalCommunicatorCommand? request=null)
            =>Check.Equal(expected,((LocalCommunicatorOutcome)await Apply(request??Request)).Result);
        public async Task QuestCommand(SessionCommand command,LocalGameplayStatus expected)
            =>Check.Equal(expected,((LocalGameplayOutcome)await Apply(command)).Result);
        public uint Remaining()=>LocalQuestsRules.Remaining(F.Account.Selected!,F.Assets,Quest,Catalog);
        public async Task<LocalTownPoint> ReadPositionAsync()
        {
            await using var db=await F.OpenMySqlAsync();
            using var sql=db.CreateCommand();
            sql.CommandText="SELECT town,area,x,y,direction FROM local_entry_characters WHERE id=@id";
            sql.Parameters.AddWithValue("@id",F.Account.Selected!.Id);
            await using var row=await sql.ExecuteReaderAsync();
            Check.True(await row.ReadAsync());
            var point=new LocalTownPoint(row.GetUInt16(0),row.GetUInt16(1),row.GetUInt16(2),row.GetUInt16(3),row.GetByte(4));
            Check.True(!await row.ReadAsync());
            return point;
        }
        public async Task<(string Gameplay,LocalTownPoint Position)> ReadFactsAsync()
        {
            var position=await ReadPositionAsync();
            Check.Equal(LocalTownRules.Point(F.Account.Selected!),position);
            return (await F.ReadFactsAsync(),position);
        }
        public static async Task<Fixture> Create(Guid? owner=null,LocalQuestDefinition? definition=null,string? itemHash=null,bool mysql=true)
        {
            var x=new Fixture {Quest=definition??Definition()};
            bool useOnly=LocalCommunicatorRules.Client110UseOnly(x.Quest);
            ushort prerequisite=useOnly?(ushort)13595:(ushort)12121;
            x.F=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner:owner)
                :await QuestCinematicTests.Fixture.Create("communicator",owner);
            try
            {
                var c=x.F.Account.Selected!;
                await x.F.Save(c with {Level=useOnly?(byte)94:(byte)96,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(prerequisite,1)}}});
                var item=new LocalItemTemplate(10312154,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,useOnly?(byte)93:(byte)96,ushort.MaxValue,itemHash??x.Quest.CommunicatorTarget!.ItemHash);
                var next=LocalAssetsRules.PlanGrant(x.F.Account,x.F.Assets,new LocalAssetGrant(item,1,new(0,0)));
                var store=x.F.AssetsStore;
                using(var w=await store.PrepareGameplayChangeAsync(x.F.Account,x.F.Assets,x.F.Account.Selected!,next,default))
                {w.Commit();x.F.Account=w.ProposedAccount;x.F.Assets=w.ProposedAssets;}
                x.BindExecutor();
                await x.QuestCommand(new LocalQuestAcceptCommand(Id),LocalGameplayStatus.Accepted);return x;
            }
            catch { await x.DisposeAsync();throw; }
        }
        public void BindExecutor()
        {
            ushort prerequisite=LocalCommunicatorRules.Client110UseOnly(Quest)?(ushort)13595:(ushort)12121;
            Catalog=new(LocalQuestCatalog.Parse(prerequisite,LocalGameplayRulesTests.MeetNpc),Quest){Award=25};
            var store=F.AssetsStore;
            var quests=new LocalQuestsExecutor(store,Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),Towns);
            Executor=new LocalRevivalExecutor(store,new LocalCommunicatorExecutor(store,Catalog,Towns,quests,()=>Now));
        }
        public ValueTask DisposeAsync()=>F.DisposeAsync();
    }
    private static async Task<HashSet<string>> CharacterUpdateColumns(Func<Task> apply)
    {
        // MySQL row triggers can compare values. Inspect connector command text
        // to distinguish an unchanged value from a column omitted from SET.
        using var scope=new Activity("CommunicatorCharacterUpdate").SetIdFormat(ActivityIdFormat.W3C).Start();
        var trace=scope.TraceId;
        var commands=new ConcurrentQueue<string>();
        using var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> options)=>
                options.TraceId==trace?ActivitySamplingResult.AllData:ActivitySamplingResult.None,
            ActivityStopped=activity=>
            {
                if(activity.TraceId==trace&&activity.OperationName=="Execute"
                    && (activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) is string sql)
                    commands.Enqueue(sql);
            }
        };
        ActivitySource.AddActivityListener(listener);
        await apply();
        var updates=commands.Select(sql=>Regex.Match(sql,@"\A\s*UPDATE\s+`?local_entry_characters`?\s+SET\s+(?<set>.*?)\s+WHERE\b",
            RegexOptions.IgnoreCase|RegexOptions.Singleline|RegexOptions.CultureInvariant)).Where(match=>match.Success).ToArray();
        Check.Equal(1,updates.Length);
        var columns=Regex.Matches(updates[0].Groups["set"].Value,@"(?:\A|,)\s*`?(?<name>[a-zA-Z_][a-zA-Z0-9_]*)`?\s*=")
            .Select(match=>match.Groups["name"].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check.True(columns.Contains("revision")&&columns.Contains("gameplay_json"));
        return columns;
    }
    private static async Task Transaction()
    {
        await using var f=await Fixture.Create();Check.Equal(513U,f.Remaining());
        var original=await f.ReadFactsAsync();var item=f.F.Assets.Items.Single();
        await f.QuestCommand(Echo,LocalGameplayStatus.Rejected);await f.QuestCommand(Meet,LocalGameplayStatus.Rejected);
        await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);Check.Equal(original,await f.ReadFactsAsync());
        var preview=await f.Executor.ExecuteAsync(f.Request,f.Context(),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.Equal(original,await f.ReadFactsAsync());Check.Equal((ushort)39,(await f.F.EntryStore.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default)).Selected!.Town);
        await f.F.ExecuteMySqlAsync("CREATE TRIGGER reject_communicator BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='communicator atomic rollback'");
        try{await f.Use(LocalCommunicatorStatus.PersistenceFailure);}finally{await f.F.ExecuteMySqlAsync("DROP TRIGGER reject_communicator");}
        Check.Equal(original,await f.ReadFactsAsync());Check.True((await f.F.AssetsStore.ReadAssetsAsync(f.F.Account,default)).Receipts.IsEmpty);
        string[] positionColumns=["town","area","x","y","direction"];
        var relocation=await CharacterUpdateColumns(()=>f.Use());
        Check.True(positionColumns.All(relocation.Contains));Check.Equal(f.Quest.CommunicatorTarget!.Arrival,await f.ReadPositionAsync());
        Check.Equal(512U,f.Remaining());Check.True(LocalItemRules.Same(item,f.F.Assets.Items.Single()));
        Check.Equal((ushort)76,f.F.Account.Selected!.Town);Check.Equal(1U,f.F.Account.Selected.Gameplay.Quests.Active[Id].UsedItemCount);
        var saved=await f.ReadFactsAsync();await f.Use(LocalCommunicatorStatus.Replay);Check.Equal(saved,await f.ReadFactsAsync());
        await f.Use(LocalCommunicatorStatus.Rejected,f.Request with {Slot=(ushort)(item.Slot+1)});Check.Equal(saved,await f.ReadFactsAsync());
        var echo=(LocalGameplayOutcome)await f.Apply(Echo);Check.Equal(LocalGameplayStatus.Progressed,echo.Result);Check.Equal(LocalQuestReply.AckOnly,echo.QuestReply);
        Check.True(echo.StateChanges.IsEmpty);Check.Equal(saved,await f.ReadFactsAsync());await f.QuestCommand(Meet,LocalGameplayStatus.Rejected);
        Check.True(((LocalTownRecoveryOutcome)await f.Apply(new LocalTownRecoveryConfirmedCommand())).Restored);
        await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Rejected);
        var old=f.Context();await f.F.Reconnect(Guid.NewGuid());f.Recovery=LocalTownRecovery.Empty;f.Replay=null;
        var stale=await f.Executor.ExecuteAsync(f.Request,old,default);Check.Equal(LocalCommunicatorStatus.LeaseLost,((LocalCommunicatorOutcome)stale.Outcome!).Result);
        LocalCommunicatorRules.RequireUsed(f.F.Account.Selected!,f.F.Assets,f.Quest);Check.Equal(512U,f.Remaining());
        var beforeMeet=await f.ReadPositionAsync();
        var meeting=await CharacterUpdateColumns(()=>f.QuestCommand(Meet,LocalGameplayStatus.Progressed));
        Check.Equal(beforeMeet,await f.ReadPositionAsync());
        Check.Equal("",string.Join(",",positionColumns.Where(meeting.Contains)));
        Check.Equal(0U,f.Remaining());saved=await f.ReadFactsAsync();
        await f.QuestCommand(Meet,LocalGameplayStatus.Progressed);Check.Equal(saved,await f.ReadFactsAsync());
        await f.F.ExecuteMySqlAsync("CREATE TRIGGER reject_communicator_claim BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='communicator claim rollback'");
        try{await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.PersistenceFailure);}
        finally{await f.F.ExecuteMySqlAsync("DROP TRIGGER reject_communicator_claim");}
        Check.Equal(saved,await f.ReadFactsAsync());await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Completed);
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.Quests.Cleared[Id]);Check.Equal(2,f.F.Assets.Receipts.Count);
        saved=await f.ReadFactsAsync();await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Completed);Check.Equal(saved,await f.ReadFactsAsync());
    }
    private static async Task RepeatAfterClaim()
    {
        await using var f=await Fixture.Create();var item=f.F.Assets.Items.Single();await f.Use();await f.Apply(new LocalTownRecoveryConfirmedCommand());
        await f.QuestCommand(Meet,LocalGameplayStatus.Progressed);await f.QuestCommand(new LocalQuestCompleteCommand(Id),LocalGameplayStatus.Completed);
        var receipt=f.F.Assets.Receipts.Single(r=>r.Key.StartsWith("communicator:")).Value;var experience=f.F.Account.Selected!.Gameplay.Progression.Experience;
        await f.F.Position(39,0,2000,240);await f.Use(LocalCommunicatorStatus.Rejected);f.Now+=3000;
        await f.Use();Check.Equal(2,f.F.Assets.Receipts.Count);Check.True(!f.F.Account.Selected!.Gameplay.Quests.Active.ContainsKey(Id));
        Check.Equal(experience,f.F.Account.Selected.Gameplay.Progression.Experience);Check.True(LocalItemRules.Same(item,f.F.Assets.Items.Single()));
        Check.True(LocalItemRules.SameReceipt(receipt,f.F.Assets.Receipts[receipt.Key]));
        await f.F.Reconnect(Guid.NewGuid());f.Recovery=LocalTownRecovery.Empty;f.Replay=null;
        LocalCommunicatorRules.RequireUsed(f.F.Account.Selected!,f.F.Assets,f.Quest,true);
        await f.F.Position(39,0,2000,240);f.Now+=2999;await f.Use(LocalCommunicatorStatus.Rejected);f.Now++;await f.Use();
    }
    private static async Task Rejections()
    {
        await using var f=await Fixture.Create();var c=f.F.Account.Selected!;var a=c.Gameplay.Quests.Active[Id];
        foreach(var bad in new[]{a with {Answer=0},a with {UsedItemCount=1},a with {NpcMet=true},a with {Remaining=[0]}})
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.ValidateActive(f.Quest,bad));
        foreach(var bad in new[]{c with {Level=95},c with {Town=76},c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(12121)}}}})
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.Plan(f.F.Account with {Selected=bad},f.F.Assets,f.Quest,f.Request,f.Now,f.Towns));
        foreach(var changed in new[]{f.Quest with {Hash=new('C',64)},f.Quest with {CommunicatorTarget=f.Quest.CommunicatorTarget! with {ItemHash=new('D',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.Plan(f.F.Account,f.F.Assets,changed,f.Request,f.Now,f.Towns));
        var plan=LocalCommunicatorRules.Plan(f.F.Account,f.F.Assets,f.Quest,f.Request,f.Now,f.Towns);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var _=await f.F.AssetsStore.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,plan.Character,plan.Assets,default);});
        f.Towns.Source=false;
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var _=await f.F.AssetsStore.PrepareCommunicatorAsync(f.F.Account,f.F.Assets,plan,default);});f.Towns.Source=true;
        f.Towns.Target=false;await f.Use(LocalCommunicatorStatus.Rejected);f.Towns.Target=true;
        f.Towns.Room=true;await f.Use(LocalCommunicatorStatus.Rejected);f.Towns.Room=false;
        await f.Use();var saved=f.F.Assets;var pair=saved.Receipts.Single();
        foreach(var bad in new (string Field,JsonNode Value)[]{("Character",JsonValue.Create((ushort)(f.F.Account.Selected!.Id+1))!),
            ("QuestHash",JsonValue.Create(new string('C',64))!),("ItemHash",JsonValue.Create(new string('D',64))!),
            ("SceneHash",JsonValue.Create(new string('E',64))!),("Instance",JsonValue.Create(Guid.Empty)!)})
        {
            var input=JsonNode.Parse(pair.Value.Input)!;input[bad.Field]=bad.Value;
            Check.Throws<InvalidDataException>(()=>LocalCommunicatorRules.RequireUsed(f.F.Account.Selected!,saved with
                {Receipts=saved.Receipts.SetItem(pair.Key,pair.Value with {Input=input.ToJsonString()})},f.Quest));
        }
        f.Replay=f.Replay! with {Instance=Guid.NewGuid()};await f.Use(LocalCommunicatorStatus.Rejected);
        f.Replay=null;await f.Use(LocalCommunicatorStatus.Rejected);
        await f.Apply(new LocalTownRecoveryConfirmedCommand());f.Towns.Present=false;await f.QuestCommand(Meet,LocalGameplayStatus.Rejected);f.Towns.Present=true;
        await f.QuestCommand(Echo with {HasExplicitTrigger=false},LocalGameplayStatus.Rejected);
        await f.QuestCommand(Meet with {Increment=1},LocalGameplayStatus.Rejected);
        await f.QuestCommand(new LocalQuestTriggerCommand(Id,0,0),LocalGameplayStatus.Rejected);
        // Abandon never erases the permanent use fact; a later real use restores
        // only this active objective and does not issue another reward receipt.
        await f.QuestCommand(new LocalQuestAbandonCommand(Id),LocalGameplayStatus.Abandoned);
        await f.QuestCommand(new LocalQuestAcceptCommand(Id),LocalGameplayStatus.Accepted);Check.Equal(513U,f.Remaining());
        await f.F.Position(39,0,2000,240);f.Now+=3000;await f.Use();Check.Equal(512U,f.Remaining());Check.Equal(1,f.F.Assets.Receipts.Count);
    }
    private sealed record BootstrapOutcome(Fixture F):IModuleOutcome
    {public string Status=>"SyntheticCommunicator";public ImmutableArray<IModuleState> StateChanges=>[F.F.Account,F.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture f=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CommunicatorBootstrap"}?ValueTask.FromResult(new CommandEffect("SyntheticCommunicator",new BootstrapOutcome(f)))
                :f.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task Host()
    {
        Fixture? fixture=null;
        try
        {
            var bootstrap=new Bootstrap();await using var session=new GameSession(8,bootstrap);
            var f=await Fixture.Create(session.Id);fixture=f;bootstrap.f=f;
            await session.SubmitAsync(new ObserveFrameCommand("CommunicatorBootstrap"),default);
            var frames=new List<WirePacket>();bool fail=false;
            var context=new RouteContext(session,(bytes,_)=>
            {
                if(fail)throw new IOException("Synthetic send failure after commit");
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var handler=LocalRevivalModule.Routes(LocalCommunicatorModule.Routes([])).Single(x=>x.Key.Opcode==507).Value;
            WirePacket Packet(ushort slot)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,77,Body(slot)),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(Packet((ushort)(f.Request.Slot+1)),context,default);Check.Equal(1,frames.Count);
            Check.Bytes(LocalCommunicatorPackets.Rejected((ushort)(f.Request.Slot+1)),frames[0].Body);frames.Clear();
            fail=true;await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(Packet(f.Request.Slot),context,default));
            var committed=session.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal((ushort)76,committed.Selected!.Town);
            var cold=await f.F.ColdMySqlStoreAsync();
            Check.Equal(1,(await cold.ReadAssetsAsync(committed,default)).Receipts.Count);long revision=committed.Selected.Revision;
            Check.Equal(f.Quest.CommunicatorTarget!.Arrival,await f.ReadPositionAsync());
            fail=false;await handler.HandleAsync(Packet(f.Request.Slot),context,default);
            Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,23),(0,24)}));
            Check.Bytes(LocalCommunicatorPackets.Accepted(f.Request.Slot),frames[0].Body);
            Check.Equal(revision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        }
        finally { if(fixture is not null)await fixture.DisposeAsync(); }
    }
}
