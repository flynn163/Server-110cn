using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AvatarCloneMoveTests
{
    private static readonly string Hash=new('A',64);
    private sealed class Catalog:ILocalAvatarCloneCatalog
    {
        public Dictionary<uint,LocalAvatarCloneTemplate> Rows=new uint[]{100,201,202,203}.ToDictionary(x=>x,x=>new LocalAvatarCloneTemplate(x,Hash,0,x!=100));
        public LocalAvatarCloneTemplate? Get(uint id)=>Rows.GetValueOrDefault(id);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B124 avatar can wear a clone with a suppressed fixed deadline",()=>LegacyClone(false,false));
        yield return("110CN B124 avatar copies the appearance of a donor exempt from fixed expiry",()=>LegacyClone(true,false));
        yield return("110CN B124 avatar can wear a relative item under full expiry suppression",()=>LegacyClone(false,true,true));
        yield return("110CN B124 avatar still rejects an expired relative clone",()=>LegacyClone(false,true));
        yield return("110CN B124 avatar can replace but never copy a truly expired donor",()=>LegacyClone(true,true));
        yield return("Avatar clone three grades eight parts copy visual only and preserve native actor and suffix fields",Rules);
        yield return("Native aurora avatar resource permits wear and removal without losing complete identity",AuraMoves);
        yield return("110CN slot 10 weapon clone preserves appearance in roster, town and detail rows",WeaponClone110);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Avatar clone exact proof SQLite rollback forgery stale owner replay and cold restoration",Storage);
        yield return("Avatar clone real TCP wear ACK authoritative bags actor appearance and committed send failure",Tcp);
        yield return("Expired worn avatar TCP removal preserves the saved instance and deadline after reconnect",ExpiredWornTcp);
        yield return("Avatar clone uncertain commit retires original owner and reconnect reads durable appearance",UnknownCommit);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF ordinary rare and artifact clone categories share native same-part appearance rules",Actual);}
    private static LocalAssetMove Move(uint id=201,ushort slot=1,uint target=100,ushort sequence=10)
        =>new(sequence,1,slot,id,1,3,0,target,0,uint.MaxValue,0,0);
    private static Task WeaponClone110()
    {
        const uint donor=401600004,clone=401600055;
        var catalog=new Catalog();
        catalog.Rows.Clear();
        catalog.Rows.Add(donor,new(donor,Hash,10,false));
        catalog.Rows.Add(clone,new(clone,Hash,10,true));
        var (account,_)=AvatarServiceTestSeed.Empty();
        var character=account.Selected!;
        var state=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            Grants(catalog).Select(g=>g with {Template=g.Template with {WornSlot=10}}).ToImmutableArray())
            .MaterializeSpecialAssets(Guid.NewGuid,()=>throw new InvalidOperationException());
        character=character with {Gameplay=state};
        account=account with {Selected=character,Characters=[character]};
        ushort BagSlot(uint id)=>state.SpecialAssets.Items.Single(x=>x.Template.TemplateId==id).Slot;
        var first=LocalAvatarCloneMoveRules.Plan(account,Move(donor,BagSlot(donor),0) with {DestinationSlot=10},catalog);
        account=account with {Selected=first.Character,Characters=[first.Character]};
        var next=LocalAvatarCloneMoveRules.Plan(account,Move(clone,BagSlot(clone),donor,11) with {DestinationSlot=10},catalog);
        var item=next.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3);
        Check.Equal(donor,item.Avatar!.Option);
        var view=LocalSpecialAssetsModule.EquipmentView(item);
        var summary=Client110EntryPackets.EquipmentSummary35(view);
        Check.Equal(35,summary.Length);
        var writer=new PacketWriter(256);
        Client110EntryPackets.WriteMode1WornItem(writer,view);
        foreach(var (bytes,offset) in new[]{(summary,22),(writer.Bytes(),24)})
        {
            Check.Equal((byte)10,bytes[0]);
            Check.Equal(clone,BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(1)));
            Check.Equal(donor,BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)));
        }
        return Task.CompletedTask;
    }
    private static Task AuraMoves()
    {
        var rule=LocalAvatarCloneCatalog.Parse(100,"[equipment type]\n`[aurora avatar]` 0\n",Hash);
        Check.Equal((ushort)9,rule.Slot);Check.True(!rule.IsClone);
        var catalog=new Catalog();catalog.Rows.Clear();catalog.Rows.Add(100,rule);
        var (account,_)=AvatarServiceTestSeed.Empty();var character=account.Selected!;
        var state=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            Grants(catalog).Select(g=>g with {Template=g.Template with {WornSlot=9}}).ToImmutableArray())
            .MaterializeSpecialAssets(Guid.NewGuid,()=>throw new InvalidOperationException());
        character=character with {Gameplay=state};account=account with {Selected=character,Characters=[character]};
        var original=state.SpecialAssets.Items.Single();
        var wear=LocalAvatarCloneMoveRules.Plan(account,Move(100,original.Slot,0) with {DestinationSlot=9},catalog);
        var worn=wear.Character.Gameplay.SpecialAssets.Items.Single();
        Check.True(LocalSpecialAssetsRules.Same(original with {Location=3,Slot=9},worn));
        account=account with {Selected=wear.Character,Characters=[wear.Character]};
        var remove=LocalAvatarCloneMoveRules.Plan(account,new(11,3,9,100,1,1,original.Slot,0,0,uint.MaxValue,0,0),catalog);
        Check.True(LocalSpecialAssetsRules.Same(original,remove.Character.Gameplay.SpecialAssets.Items.Single()));
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var catalog=new Catalog();
            var c=f.Account.Selected!;
            await f.Save(c with {Gameplay=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,Grants(catalog))});
            var initial=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected!.Gameplay,Move(100,0,0));
            await f.Save(f.Account.Selected with {Gameplay=initial.Next});
            return(f,catalog);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static ImmutableArray<LocalSpecialAssetGrant> Grants(Catalog catalog)
        =>catalog.Rows.Keys.Select(id=>new LocalSpecialAssetGrant(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:id),
            new(1234567,37),new byte[153].ToImmutableArray(),Avatar:new(Guid.Empty,[],[],0))).ToImmutableArray();
    private static Task LegacyClone(bool donor,bool relative,bool all=false)
    {
        var (account,assets)=AvatarServiceTestSeed.Empty();
        var catalog=new Catalog();
        var character=account.Selected!;
        var inventory=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,Grants(catalog))
            .MaterializeSpecialAssets(Guid.NewGuid,()=>throw new InvalidOperationException());
        var worn=LocalSpecialMoveRules.Plan(account,inventory,Move(100,0,0)).Next;
        var old=worn.SpecialAssets.Items.Single(row=>row.Template.TemplateId==(donor?100u:201u));
        var legacy=old with
        {
            Template=relative?old.Template with {RelativeLifetimeSeconds=3600}:old.Template with {ResourceExpiration=1},
            Attributes=old.Attributes with {ExpiresAt=1},Core153=old.Core153.SetItem(56,1)
        };
        character=character with {Gameplay=worn with {SpecialAssets=worn.SpecialAssets with
            {Items=worn.SpecialAssets.Items.Replace(old,legacy)}}};
        account=account with {Selected=character,Characters=[character]};
        bool fixedBefore=LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool allBefore=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=all;
            LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
            if(!donor&&relative&&!all)
                Check.Throws<InvalidDataException>(()=>LocalAvatarCloneMoveRules.Plan(account,Move(),catalog));
            else
            {
                var plan=LocalAvatarCloneMoveRules.Plan(account,Move(),catalog);
                var rows=plan.Character.Gameplay.SpecialAssets.Items;
                Check.Equal(relative&&!all?0u:100u,rows.Single(x=>x.Location==3).Avatar!.Option);
                var saved=rows.Single(x=>x.InstanceId==legacy.InstanceId);
                Check.Equal(1L,saved.Attributes.ExpiresAt!.Value);
                Check.Bytes(legacy.Core153.ToArray(),saved.Core153.ToArray());
                LocalAvatarCloneMoveRules.ValidatePlan(account,assets,plan);
            }
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedBefore;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allBefore;
        }
        return Task.CompletedTask;
    }

    private static Task Rules()
    {
        var catalog=new Catalog();
        var (initial,_)=AvatarServiceTestSeed.Empty();
        var character=initial.Selected!;
        var granted=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,Grants(catalog))
            .MaterializeSpecialAssets(Guid.NewGuid,()=>throw new InvalidOperationException("An avatar seed cannot allocate a pet serial."));
        var worn=LocalSpecialMoveRules.Plan(initial,granted,Move(100,0,0)).Next;
        character=character with {Gameplay=worn};
        var initialAccount=initial with {Selected=character,Characters=[character]};
        for(ushort part=0;part<8;part++)foreach(uint id in new uint[]{201,202,203})
        {
            var rows=character.Gameplay.SpecialAssets.Items.Select(x=>x with {Slot=x.Location==3?part:x.Slot,
                Template=x.Template with {WornSlot=part}}).ToImmutableArray();
            var account=initialAccount with {Selected=character with {Gameplay=character.Gameplay with {SpecialAssets=new(rows)}}};
            var rules=new Catalog();foreach(uint key in rules.Rows.Keys.ToArray())rules.Rows[key]=rules.Rows[key] with {Slot=part};
            var clone=rows.Single(x=>x.Template.TemplateId==id);
            var request=Move(id,clone.Slot) with {DestinationSlot=part};
            var plan=LocalAvatarCloneMoveRules.Plan(account,request,rules);
            var changed=plan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==clone.InstanceId);
            Check.Equal(100u,changed.Avatar!.Option);
            var projected=LocalSpecialAssetsModule.EquipmentView(changed);
            Check.Equal(100u,projected.LinkedTemplateId);
            Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(LocalEquipmentPackets.ActorRow(projected).AsSpan(12)));
            Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(LocalEquipmentPackets.Summary(projected).AsSpan(10)));
            Check.True(LocalSpecialAssetsRules.Same(clone with {Location=3,Slot=part,Avatar=clone.Avatar! with {Option=100}},changed));
            Check.True(plan.Character.Gameplay.SpecialAssets.Items.Any(x=>x.Template.TemplateId==100&&x.Location==1&&x.Slot==clone.Slot));
        }
        foreach(int grade in new[]{2,3,4})
        {
            var parsed=LocalAvatarCloneCatalog.Parse(201,$"[grade]\n{grade}\n[equipment type]\n`[hat avatar]` 0\n[item category]\n`clear avatar`\n[/item category]\n",Hash);
            Check.True(parsed.IsClone);
        }
        var first=LocalAvatarCloneMoveRules.Plan(initialAccount,Move(),catalog);
        var originalCharacter=initialAccount.Selected!;
        var expiredOutfit=originalCharacter.Gameplay.SpecialAssets with {Items=originalCharacter.Gameplay.SpecialAssets.Items.Select(row=>row.Location==3
            ?row with {Attributes=row.Attributes with {ExpiresAt=1}}:row).ToImmutableArray()};
        var expiredAccount=initialAccount with {Selected=originalCharacter with {Gameplay=originalCharacter.Gameplay with {SpecialAssets=expiredOutfit}}};
        var replaced=LocalAvatarCloneMoveRules.Plan(expiredAccount,Move(),catalog);
        Check.Equal(0u,replaced.Character.Gameplay.SpecialAssets.Items.Single(row=>row.Location==3).Avatar!.Option);
        var nextAccount=initialAccount with {Selected=first.Character};
        var second=LocalAvatarCloneMoveRules.Plan(nextAccount,Move(202,2,201),catalog);
        Check.Equal(100u,second.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
        var empty=nextAccount with {Selected=first.Character with {Gameplay=first.Character.Gameplay with {SpecialAssets=new(first.Character.Gameplay.SpecialAssets.Items.Where(x=>x.Location!=3).ToImmutableArray())}}};
        Check.Equal(0u,LocalAvatarCloneMoveRules.Plan(empty,Move(202,2,0),catalog).Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
        var broken=new Catalog();broken.Rows[201]=broken.Rows[201] with {Hash=new('B',64)};
        Check.Throws<InvalidDataException>(()=>LocalAvatarCloneMoveRules.Plan(initialAccount,Move(),broken));
        var row=first.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3);var view=LocalSpecialAssetsModule.EquipmentView(row);
        Check.Equal(0u,LocalSpecialAssetsModule.EquipmentView(row with {Avatar=row.Avatar! with {Option=uint.MaxValue}}).LinkedTemplateId);
        Check.Equal(0u,LocalSpecialAssetsModule.EquipmentView(row with {Slot=11,Template=row.Template with {WornSlot=11}}).LinkedTemplateId);
        Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(LocalEquipmentPackets.ActorRow(view).AsSpan(12)));
        Check.Bytes(Convert.FromHexString("00C90000000000000000640000000000000000"),LocalEquipmentPackets.Summary(view));
        var bag=LocalSpecialAssetsPackets.AvatarBag([LocalSpecialAssetsModule.ItemView(row with {Location=1,Slot=0})]);
        Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(bag.Length-4)));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var fixture=f;var plan=LocalAvatarCloneMoveRules.Plan(f.Account,Move(),c);string facts=await f.ReadFactsAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,f.Assets,default);});
        var forged=plan with {Character=plan.Character with {Name="Forged"}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareAvatarCloneMoveAsync(f.Account,f.Assets,forged,default);});
        var worn=plan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3);
        var wrong=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with
            {Items=plan.Character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==worn.InstanceId?x with {Avatar=x.Avatar! with {Option=999}}:x).ToImmutableArray()}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareAvatarCloneMoveAsync(f.Account,f.Assets,plan with {Character=wrong},default);});
        await f.ExecuteMySqlAsync("CREATE TRIGGER clone_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='clone rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.AssetsStore.PrepareAvatarCloneMoveAsync(f.Account,f.Assets,plan,default);write.Commit();});
        Check.Equal(facts,await f.ReadFactsAsync());await f.ExecuteMySqlAsync("DROP TRIGGER clone_rollback");
        var old=f.Account;
        using(var write=await f.AssetsStore.PrepareAvatarCloneMoveAsync(f.Account,f.Assets,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(100u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(100u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
        var outcome=await new LocalSpecialAssetsExecutor(f.AssetsStore,new FoundationExecutor(),c).ExecuteAsync(new LocalSpecialAssetsMoveCommand(Move()),f.Context(old),default);
        Check.Equal(LocalSpecialAssetsStatus.LeaseLost,((LocalSpecialAssetsOutcome)outcome.Outcome!).Result);
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"CloneBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"CloneBoot"}?ValueTask.FromResult(new CommandEffect("CloneBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static byte[] Request()=>new PacketWriter().U8(1).U16(1).U32(201).U32(1).U8(3).U16(0).U32(100).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
    private static async Task ExpiredWornTcp()
    {
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        var offers=CashAvatarPeriodTests.Catalog();offers.Prepare();
        var character=fixture.Account.Selected!;
        var offer=offers.Resolve(character,CashAvatarPeriodTests.SevenDay,0,2,1);
        var grant=LocalCashAvatarRules.Grant(offer,DateTimeOffset.UtcNow.AddDays(-8),1234567);
        await fixture.Save(character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant])});
        character=fixture.Account.Selected!;
        var saved=character.Gameplay.SpecialAssets.Items.Single();
        // Seed the durable shape of an item equipped before expiry, then open a new owner.
        await fixture.Save(character with {Gameplay=character.Gameplay with {SpecialAssets=new([saved with {Location=3,Slot=0}])}});
        var catalog=new Catalog();catalog.Rows.Add(saved.Template.TemplateId,new(saved.Template.TemplateId,saved.Template.ResourceHash,0,false));
        await using var owner=new GameSession(8,new Bootstrap(fixture,new LocalSpecialAssetsExecutor(fixture.AssetsStore,new FoundationExecutor(),catalog)));
        await fixture.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CloneBoot"));
        var routes=new RouteRegistry(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([]),_=>{}));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},routes,new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);using var cancel=timeout.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        var request=new PacketWriter().U8(3).U16(0).U32(saved.Template.TemplateId).U32(1).U8(1).U16(ushort.MaxValue).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await LocalEntryTests.Send(socket,19,request,12);await LocalEntryTests.ReadExpected(socket,1,19,12);
        await LocalEntryTests.ReadExpected(socket,0,13,12);
        var bag=(await LocalEntryTests.ReadExpected(socket,0,13,12)).Body;
        Check.Equal((byte)1,bag[0]);Check.Equal(saved.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(7,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(bag.AsSpan(11,4)));
        Check.Equal(saved.Attributes.ExpiresAt!.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(bag.AsSpan(61,4)));
        foreach(ushort opcode in new ushort[]{14,2,2})await LocalEntryTests.ReadExpected(socket,0,opcode,12);
        Check.True(LocalSpecialAssetsRules.Same(saved,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single()));
        await server.StopAsync();await fixture.Reconnect(Guid.NewGuid());
        Check.True(LocalSpecialAssetsRules.Same(saved,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single()));
    }
    private static async Task Tcp()
    {
        var(f,c)=await Create();await using var fixture=f;await using var owner=new GameSession(8,new Bootstrap(f,new LocalSpecialAssetsExecutor(f.AssetsStore,new FoundationExecutor(),c)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CloneBoot"));
        var routes=new RouteRegistry(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([]),_=>{}));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},routes,new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,19,Request(),10);await LocalEntryTests.ReadExpected(socket,1,19,10);
        foreach(var opcode in new ushort[]{13,13,14,2,2})
        {
            var notice=await LocalEntryTests.ReadExpected(socket,0,opcode,10);
            if(opcode!=2)continue;
            // Independent native row prefixes retain template201 and borrowed appearance100.
            byte[] expected=Convert.FromHexString(notice.Body[0]==1?"00C90000000000000000250064000000":"00C90000000000000000640000000000000000");
            Check.True(notice.Body.AsSpan().IndexOf(expected)>=0,"Committed clone appearance must reach both full actor and town summary notices");
        }
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(100u,account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
        string facts=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,19,Request(),10);await LocalEntryTests.ReadExpected(socket,1,19,10);
        foreach(var opcode in new ushort[]{13,13,14,2,2})await LocalEntryTests.ReadExpected(socket,0,opcode,10);
        Check.Equal(facts,await f.ReadFactsAsync());
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,19),out var handler));
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,19,10,Request()),TransportKind.Game,PacketDirection.ClientToServer),
            new(owner,(_,_)=>throw new IOException("synthetic send failure"),(_,_)=>ValueTask.CompletedTask),default));
        Check.Equal(facts,await f.ReadFactsAsync());await server.StopAsync();await f.Reconnect(Guid.NewGuid());
        Check.Equal(100u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();await using var fixture=f;var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalSpecialAssetsExecutor(store,new FoundationExecutor(),c)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CloneBoot"));
            await Check.ThrowsAsync<IOException>(async()=>await owner.SubmitAsync(new LocalSpecialAssetsMoveCommand(Move())));
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));Check.Equal(1,store.Disposals);
            Check.True(!owner.Snapshot.Active);await f.Reconnect(Guid.NewGuid());
            var worn=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3);
            Check.Equal(fault==PotionTests.Fault.After?201u:100u,worn.Template.TemplateId);
            Check.Equal(fault==PotionTests.Fault.After?100u:0u,worn.Avatar!.Option);
        }
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAvatarCloneCatalog(provider);catalog.Prepare([1690000,1690008,405550180,405550179]);
        foreach(uint id in new uint[]{1690000,1690008,405550180}){Check.True(catalog.Get(id)!.IsClone);Check.Equal((ushort)0,catalog.Get(id)!.Slot);Check.Equal(64,catalog.Get(id)!.Hash.Length);}
        Check.True(!catalog.Get(405550179)!.IsClone);
        catalog.Prepare([401590138,401590136,401590092]);
        foreach(uint id in new uint[]{401590138,401590136,401590092})
        {Check.Equal((ushort)9,catalog.Get(id)!.Slot);Check.True(!catalog.Get(id)!.IsClone);}
        return Task.CompletedTask;
    }
}
