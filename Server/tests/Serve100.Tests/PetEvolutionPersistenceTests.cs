using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PetEvolutionPersistenceTests
{
    private const uint Stone=490708637, Input=400990573, Output=400990575;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN B122 converter reports the stack that grew after a full one", () => ConverterDestination(10, 123));
        yield return ("110CN B122 converter proof rejects a redirected result slot or list", () => ConverterDestination(7, 122, verify: true));
        yield return ("110CN B122 converter still reports the first stack when it can merge", () => ConverterDestination(7, 122));
        yield return ("110CN B121 transformation refuses a voucher outside current capacity", () => ConverterSlots(97, 121));
        yield return ("110CN B121 transformation refuses a target outside current capacity", () => ConverterSlots(3, 153));
        yield return ("110CN B121 transformation refuses unknown source and target cores", () => ConverterSlots(3, 121, opaque: true));
        yield return ("110CN B121 transformation accepts open page ends and quick vouchers", () => ConverterSlots(3, 152, allow: true));
        yield return ("110CN B121 transformation accepts both slots after expansion", () => ConverterSlots(97, 153, allow: true, expansion: 8));
        if (Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is { Length: > 0 } pvf &&
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is { Length: > 0 } profile)
            yield return ("110CN C874 Autumn aura ticket consumes only the selected avatar and grants one box atomically",
                () => AutumnAura(pvf, profile));
        yield return("Item transformation native C874 TCP SQLite rejection rollback replay result slot and cold restore",()=>NativeFlow(false));
        yield return("Item transformation native C874 shared scene refuses without disconnect or asset change",()=>NativeFlow(false,true));
        yield return("Pet evolution C507 SQLite rolls back atomically and refreshes worn pet on replay",()=>Flow(false));
        yield return("Pet evolution native C874 SQLite rollback replay and bag projection",()=>Flow(false,true));
        yield return("Item transformation registers native C874 instead of leaving the client pending",()=>
        {
            Check.True(LocalPetEvolutionModule.Routes([],Catalog()).Any(route=>route.Key.Opcode==874));
            var frame=LocalItemTransformationPackets.Read(Convert.FromHexString("00090077DBF9056F00"));
            Check.Equal(new LocalItemTransformationDto(0,9,100260727,111),frame);
            Check.Bytes([1,0,0,9,0],LocalItemTransformationPackets.Succeeded(0,9));
            Check.Bytes([0,22,0],LocalItemTransformationPackets.Rejected());
            return Task.CompletedTask;
        });
        yield return("Item transformation native C874 falls back to authoritative store when session snapshot is missing or stale",MissingOrStaleSessionSnapshotFallback);
        yield return("110CN C874 refuses to truncate grouped transformation inputs and weighted outputs",GroupIntegrity110);
    }

    private sealed class StackConverter : ILocalPetEvolutionCatalog
    {
        internal static LocalItemTemplate Template(uint id, ushort first) =>
            new(id, LocalItemKind.Stackable, first, (ushort)(first + 55), ushort.MaxValue, 10, 0, 1, ushort.MaxValue, new string('C', 64))
            { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        internal static readonly LocalItemTemplate Voucher = Template(490714212, 65);
        internal static readonly LocalItemTemplate Target = Template(71001, 121);
        internal static readonly LocalItemTemplate Reward = Template(71002, 121);
        public LocalPetEvolutionDefinition? GetEvolution(uint id) => id != Voucher.TemplateId ? null
            : new(Voucher, ImmutableDictionary<uint,uint>.Empty, false)
            {
                EquipmentInputs = [Target.TemplateId, Reward.TemplateId],
                EquipmentOutputs = [(Reward.TemplateId, 1)]
            };
        public LocalPetEvolutionTarget? GetTarget(uint id) => null;
        public LocalItemTemplate? GetEquipmentTemplate(uint id) => id == Reward.TemplateId ? Reward : null;
        internal static LocalItemAsset Row(LocalItemTemplate template, ushort slot, uint count = 1) =>
            new(Guid.NewGuid(), template, count, 0, slot, new(0, 0), new byte[119].ToImmutableArray(), []);
    }

    private static Task ConverterSlots(ushort voucherSlot, ushort targetSlot, bool opaque = false, bool allow = false, ushort expansion = 0)
    {
        var (account, empty) = AvatarServiceTestSeed.Empty();
        var voucher = StackConverter.Row(StackConverter.Voucher, voucherSlot);
        var target = StackConverter.Row(StackConverter.Target, targetSlot);
        var assets = empty with { Items = [voucher, target], BagExpansion = expansion };
        var command = new LocalPetEvolutionCommand(1, voucherSlot, 0, 0, 146, 0, targetSlot)
            { ExpectedTargetTemplate = target.Template.TemplateId };
        LocalPetEvolutionPlan Plan(LocalAssetsSnapshot before) =>
            LocalPetEvolutionRules.Plan(account, before, command, new StackConverter(), 1_800_000_000);
        LocalAssetsRules.Validate(assets, account);
        if (opaque)
        {
            foreach (var row in assets.Items)
            {
                var changed = row with { Raw119 = row.Raw119.SetItem(78, 1) };
                var unknown = assets with { Items = assets.Items.Replace(row, changed) };
                LocalAssetsRules.Validate(unknown, account);
                Check.Throws<InvalidDataException>(() => Plan(unknown));
            }
        }
        else if (!allow) Check.Throws<InvalidDataException>(() => Plan(assets));
        else
        {
            var plan = Plan(assets);
            var received = plan.Assets.Items.Single();
            Check.Equal(StackConverter.Reward.TemplateId, received.Template.TemplateId);
            Check.Equal(received.Slot, plan.TargetSlot);
            Check.Equal(1u, received.Count);
            LocalPetEvolutionRules.ValidatePlan(account, assets, plan);
        }
        Check.Equal(2, assets.Items.Length);
        return Task.CompletedTask;
    }

    private static Task ConverterDestination(uint first, ushort expected, bool verify = false)
    {
        var (account, empty) = AvatarServiceTestSeed.Empty();
        var earlier = StackConverter.Row(StackConverter.Reward, 122, first);
        var later = StackConverter.Row(StackConverter.Reward, 123, 2);
        var before = empty with { Items = [StackConverter.Row(StackConverter.Voucher, 3),
            StackConverter.Row(StackConverter.Target, 121), earlier, later] };
        var plan = LocalPetEvolutionRules.Plan(account, before, new(3, 3, 0, 0, 146, 0, 121),
            new StackConverter(), 1_800_000_000);
        Check.Equal((byte)0, plan.TargetLocation);
        Check.Equal(expected, plan.TargetSlot);
        Check.Equal(2, plan.Assets.Items.Length);
        foreach (var old in new[] { earlier, later })
        {
            var row = plan.Assets.Items.Single(x => x.InstanceId == old.InstanceId);
            Check.Equal(old.Count + (old.Slot == expected ? 1u : 0u), row.Count);
        }
        LocalPetEvolutionRules.ValidatePlan(account, before, plan);
        if (verify)
        {
            Check.Throws<InvalidDataException>(() => LocalPetEvolutionRules.ValidatePlan(account, before, plan with { TargetSlot = 123 }));
            Check.Throws<InvalidDataException>(() => LocalPetEvolutionRules.ValidatePlan(account, before, plan with { TargetLocation = 7 }));
        }
        return Task.CompletedTask;
    }

    private static Task GroupIntegrity110()
    {
        const string source = """
            [usable job]
            `[all]`
            [/usable job]
            [minimum level]
            1
            [attach type]
            `[account]`
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 400990573
            [/transformation input]
            [transformation input]
            2 400990574
            [/transformation input]
            [transformation output]
            1 400990575 1000
            [/transformation output]
            [transformation output]
            2 400990576 1000
            [/transformation output]
            """;
        string hash = new('A', 64);
        var verified = LocalPetEvolutionCatalog.ParseSource(Stone, source, hash, isClient110: true);
        Check.Equal(Output, verified.Replacements[Input]);
        Check.Equal(400990576u, verified.Replacements[400990574]);
        foreach (string ambiguous in new[]
        {
            source.Replace("1 400990573", "1 400990573 400990574", StringComparison.Ordinal),
            source.Replace("1 400990575 1000", "1 400990575 500 400990576 500", StringComparison.Ordinal),
            source.Replace("2 400990574", "1 400990574", StringComparison.Ordinal),
            source.Replace("2 400990574", "2 400990573", StringComparison.Ordinal),
            source.Replace("1 400990575 1000", "1 400990575 0", StringComparison.Ordinal)
        })
            Check.Throws<InvalidDataException>(() => LocalPetEvolutionCatalog.ParseSource(Stone, ambiguous, hash, isClient110: true));
        return Task.CompletedTask;
    }

    private static async Task AutumnAura(string pvf, string profile, bool mysql = false)
    {
        const uint ticket = 490713704, aura = 401590233, box = 490713667;
        bool previous = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalPetEvolutionCatalog(provider);
            foreach (uint id in new uint[] { aura, 401590234, 401590235, 401590236 })
            {
                catalog.PrepareAny(ticket, id);
                Check.True(catalog.GetTarget(id)?.Template is { Kind: LocalSpecialItemKind.Avatar, WornSlot: 9 });
            }
            await using var f = mysql ? await QuestCinematicTests.Fixture.CreateMySql()
                : await QuestCinematicTests.Fixture.Create("110-autumn-aura");
            var c = f.Account.Selected!;
            var now = DateTimeOffset.UtcNow;
            var avatar = LocalGiftSpecialRewards.Avatar(new(catalog.GetTarget(aura)!.Template,
                ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue)), 0, now, 1234567);
            await f.Save(c with { Gameplay = LocalSpecialAssetsRules.PlanGrant(c.Gameplay, [avatar, avatar]) });
            var source = catalog.GetEvolution(ticket)!.Source;
            var next = LocalAssetsRules.PlanGrant(f.Account, f.Assets, LocalGiftBoxRules.Grant(source, 2, now));
            using (var seed = await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, next, default))
            {
                seed.Commit();
                f.Account = seed.ProposedAccount;
                f.Assets = seed.ProposedAssets;
            }
            c = f.Account.Selected!;
            var state = c.Gameplay.SpecialAssets;
            var selected = state.Items.Single(x => x.Slot == 1);
            var stack = f.Assets.Items.First(x => x.Template.TemplateId == ticket);
            var command = new LocalPetEvolutionCommand(12, stack.Slot, 0, 0, 0, 1, 1) { ExpectedTargetTemplate = aura };
            LocalPetEvolutionPlan Plan(LocalPetEvolutionCommand request, LocalAccountSnapshot? account = null, LocalAssetsSnapshot? assets = null)
                => LocalPetEvolutionRules.Plan(account ?? f.Account, assets ?? f.Assets, request, catalog, now.ToUnixTimeSeconds());
            Check.Throws<InvalidDataException>(() => Plan(command with { Argument0 = 0 }));
            Check.Throws<InvalidDataException>(() => Plan(command with { Argument1 = 2 }));
            Check.Throws<InvalidDataException>(() => Plan(command with { ExpectedTargetTemplate = 401590234 }));
            var locked = state with { Items = state.Items.Replace(selected, selected with { Attributes = selected.Attributes with { Locked = true } }) };
            Check.Throws<InvalidDataException>(() => Plan(command, f.Account with
                { Selected = c with { Gameplay = c.Gameplay with { SpecialAssets = locked } } }));
            // The second ticket keeps the source slot occupied. Include the six usable quick slots.
            Check.Equal(2u, stack.Count);
            var occupied = Enumerable.Range(65, LocalItemRules.BagLastSlot(source, f.Assets) - 64).Concat(Enumerable.Range(3, 6))
                .Where(slot => !f.Assets.Items.Any(x => x.Location == 0 && x.Slot == slot))
                .Select(slot => stack with { InstanceId = Guid.NewGuid(), Slot = (ushort)slot });
            var full = f.Assets with { Items = f.Assets.Items.AddRange(occupied) };
            LocalAssetsRules.Validate(full, f.Account);
            Check.Throws<InvalidDataException>(() => Plan(command, assets: full));
            string facts = await f.ReadFactsAsync();
            var plan = Plan(command);
            Check.Equal((byte)0, plan.TargetLocation);
            Check.Equal(box, plan.Assets.Items.Single(x => x.Location == 0 && x.Slot == plan.TargetSlot).Template.TemplateId);
            using (var rollback = await f.AssetsStore.PreparePetEvolutionAsync(f.Account, f.Assets, plan, default)) { }
            Check.Equal(facts, await f.ReadFactsAsync());
            using (var write = await f.AssetsStore.PreparePetEvolutionAsync(f.Account, f.Assets, plan, default))
            {
                write.Commit();
                f.Account = write.ProposedAccount;
                f.Assets = write.ProposedAssets;
            }
            var after = await f.AssetsStore.ReadAssetsAsync(f.Account, default);
            Check.Equal(1u, after.Items.Single(x => x.Template.TemplateId == ticket).Count);
            Check.Equal(1u, after.Items.Single(x => x.Template.TemplateId == box).Count);
            Check.Equal(state.Items.Single(x => x.Slot == 0).InstanceId, f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().InstanceId);
            Check.Throws<InvalidDataException>(() => Plan(command));
        }
        finally { LocalFixedExpirationPolicy.DisableFixedExpirations = previous; }
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        if (Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is { Length: > 0 } pvf &&
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is { Length: > 0 } profile)
            yield return ("110CN C874 Autumn aura ticket MySQL rollback and bag verification",
                () => AutumnAura(pvf, profile, mysql: true));
        yield return("Item transformation native C874 TCP MySQL rejection rollback replay result slot and cold restore",()=>NativeFlow(true));
        yield return("Pet evolution C507 MySQL rolls back stone and pet together and survives reconnect",()=>Flow(true));
        yield return("Pet evolution native C874 MySQL rollback replay and bag projection",()=>Flow(true,true));
    }

    private static LocalPetEvolutionCatalog Catalog()
    {
        const string input="[name]\n`Before`\n[equipment type]\n`[creature]` 0\n[sub type]\n0\n[attach type]\n`[account]`\n";
        const string stone="""
            [name]
            `Evolution stone`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 400990573
            [/transformation input]
            [transformation output]
            1 400990575 1000
            [/transformation output]
            """;
        var catalog=new LocalPetEvolutionCatalog(new CommerceResourceTexts(new Dictionary<string,string>
        {
            ["stone.stk"]=stone,["before.equ"]=input,["after.equ"]=input.Replace("Before","After",StringComparison.Ordinal)
        },new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["stackable"]=new Dictionary<long,string>{{Stone,"stone.stk"}},
            ["equipment"]=new Dictionary<long,string>{{Input,"before.equ"},{Output,"after.equ"}}
        }));
        catalog.Prepare(Stone,Input);
        return catalog;
    }

    private static async Task Flow(bool mysql,bool native=false)
    {
        ushort opcode=native?(ushort)874:(ushort)507;
        var catalog=Catalog();
        var bootstrap=new Bootstrap(catalog);
        await using var owner=new GameSession(8,bootstrap);
        await using var fixture=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner.Id)
            :await QuestCinematicTests.Fixture.Create("pet-evolution-persistence",owner.Id);
        bootstrap.Fixture=fixture;
        var target=catalog.GetTarget(Input)!;
        var character=fixture.Account.Selected!;
        var initial=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            [LocalGiftSpecialRewards.Pet(target.Template,DateTimeOffset.UtcNow,target.Name)]);
        await fixture.Save(character with {Gameplay=initial});
        character=fixture.Account.Selected!;
        var worn=character.Gameplay.SpecialAssets.Items.Single();
        byte targetList=native?(byte)7:(byte)3;ushort targetSlot=native?(ushort)0:(ushort)26;
        worn=worn with {Location=targetList,Slot=targetSlot};
        await fixture.Save(character with {Gameplay=character.Gameplay with
        {SpecialAssets=character.Gameplay.SpecialAssets with {Items=[worn]}}});

        var grant=LocalGiftBoxRules.Grant(catalog.GetEvolution(Stone)!.Source,2,DateTimeOffset.UtcNow);
        var next=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,grant);
        using(var seed=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default))
        {
            seed.Commit();
            fixture.Account=seed.ProposedAccount;
            fixture.Assets=seed.ProposedAssets;
        }
        var stack=fixture.Assets.Items.Single(x=>x.Template.TemplateId==Stone);
        var command=new LocalPetEvolutionCommand(12,stack.Slot,0,0,0,targetList,targetSlot);
        var plan=LocalPetEvolutionRules.Plan(fixture.Account,fixture.Assets,command,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {
            using var forged=await fixture.AssetsStore.PreparePetEvolutionAsync(fixture.Account,fixture.Assets,
                plan with {Character=plan.Character with {Level=99}},default);
        });

        string originalFacts=await fixture.ReadFactsAsync();
        long revision=fixture.Assets.Revision;
        await owner.SubmitAsync(new ObserveFrameCommand("PetEvolutionBootstrap"));
        KeyValuePair<RouteKey,IFrameHandler> fallback=new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new UnexpectedFallback());
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalPetEvolutionModule.Routes([fallback],catalog)),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);

        await LocalEntryTests.Send(socket,opcode,Request(7,159),10);
        await Rejection(10);
        await Unchanged();
        if(mysql)await fixture.ExecuteMySqlAsync("CREATE TRIGGER reject_evolution BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='evolution rollback'");
        else fixture.Sql("CREATE TRIGGER reject_evolution BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'evolution rollback'); END;");
        try
        {
            await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),11);
            await Rejection(11);
            await Unchanged();
        }
        finally
        {
            if(mysql)await fixture.ExecuteMySqlAsync("DROP TRIGGER reject_evolution");
            else fixture.Sql("DROP TRIGGER reject_evolution;");
        }

        await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),12);
        await Success(true);
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(revision+1,assets.Revision);
        Check.Equal(1u,assets.Items.Single(x=>x.InstanceId==stack.InstanceId).Count);
        var evolved=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(Output,evolved.Template.TemplateId);
        Check.Equal(worn.InstanceId,evolved.InstanceId);
        Check.Equal(worn.Pet! with {Name="After",Level=1,Exp=0},evolved.Pet);
        string committedFacts=await fixture.ReadFactsAsync();

        await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),12);
        await Success(false);
        Check.Equal(committedFacts,await fixture.ReadFactsAsync());
        Check.Equal(revision+1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);

        await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),13);
        await Rejection(13);
        Check.Equal(committedFacts,await fixture.ReadFactsAsync());
        await server.StopAsync();
        await fixture.Reconnect(Guid.NewGuid());
        Check.True(LocalSpecialAssetsRules.Same(evolved,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single()));
        Check.Equal(1u,fixture.Assets.Items.Single(x=>x.InstanceId==stack.InstanceId).Count);

        byte[] Request(uint list,uint slot)=>native?new PacketWriter(9).U8((byte)list).U16((ushort)slot).U32(Input).U16(stack.Slot).Bytes():new PacketWriter(19).U16(stack.Slot).U8(0).U32(0).U32(0).U32(list).U32(slot).Bytes();
        byte[] Ack(bool success)=>success?[1,(byte)stack.Slot,(byte)(stack.Slot>>8),0,0,0,0,0]
            :[0,0,0,(byte)stack.Slot,(byte)(stack.Slot>>8),0,0,0,0,0];
        async Task Rejection(ushort sequence)
        {
            Check.Bytes(native?[0,22,0]:Ack(false),(await LocalEntryTests.ReadExpected(socket,1,opcode,sequence)).Body);
            if(!native)await LocalEntryTests.ReadExpected(socket,0,LocalServerNoticePackets.Opcode,sequence);
        }
        async Task Unchanged()
        {
            Check.Equal(originalFacts,await fixture.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(fixture.Assets,await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default)));
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        }
        async Task Success(bool first)
        {
            if(!native)Check.Bytes(Ack(first),(await LocalEntryTests.ReadExpected(socket,1,opcode,12)).Body);
            await Projection();
            if(native)Check.Bytes([1,0,targetList,(byte)targetSlot,0],(await LocalEntryTests.ReadExpected(socket,1,opcode,12)).Body);
        }
        async Task Projection()
        {
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,12)).Body[0]);
            if(!native)Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,2,12)).Body[0]);
            Check.Equal((byte)7,(await LocalEntryTests.ReadExpected(socket,0,13,12)).Body[0]);
            var current=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            if(!native)Check.Bytes(LocalSpecialAssetsModule.PetWornPacket(current),(await LocalEntryTests.ReadExpected(socket,0,14,12)).Body);
            var details=(await LocalEntryTests.ReadExpected(socket,0,105,12)).Body;
            Check.True(details.AsSpan().IndexOf("After"u8)>=0);
            if(!native)Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,2,12)).Body[0]);
        }
    }

    private sealed record InitialState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,bool SharedProjection=false):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>SharedProjection
            ?[Account,Assets,new LocalDungeonState(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,LocalDungeonPhase.Selecting,1,[],null,0)
                {SharedPartyGeneration=Guid.NewGuid()}]:[Account,Assets];
    }

    private sealed class Bootstrap(LocalPetEvolutionCatalog catalog):ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public bool SharedProjection {get;init;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PetEvolutionBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("PetEvolutionBootstrap",new InitialState(Fixture.Account,Fixture.Assets,SharedProjection)))
                :new LocalPartyDungeonGuardExecutor(new LocalPetEvolutionExecutor(Fixture.AssetsStore,catalog,new FoundationExecutor())).ExecuteAsync(command,context,token);
    }

    private sealed class UnexpectedFallback:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Pet evolution escaped its C507 route");
    }
    private sealed record AccountOnlyBoot(LocalAccountSnapshot Account,LocalAssetsSnapshot? StaleAssets):IModuleOutcome
    {
        public string Status=>"AccountOnlyBoot";
        public ImmutableArray<IModuleState> StateChanges=>StaleAssets is null?[Account]:[Account,StaleAssets];
    }
    private sealed class AccountOnlyBootstrap(LocalPetEvolutionCatalog catalog,QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public LocalAssetsSnapshot? Stale {get;set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"AccountOnlyBoot"}
                ?ValueTask.FromResult(new CommandEffect("AccountOnlyBoot",new AccountOnlyBoot(f.Account,Stale)))
                :new LocalPetEvolutionExecutor(f.AssetsStore,catalog,new FoundationExecutor()).ExecuteAsync(command,context,token);
    }
    private static async Task MissingOrStaleSessionSnapshotFallback()
    {
        foreach(bool staleSnapshot in new[]{false,true})
        {
            var catalog=Catalog();
            await using var f=await QuestCinematicTests.Fixture.Create("pet-evo-fallback-"+staleSnapshot);
            var target=catalog.GetTarget(Input)!;
            var character=f.Account.Selected!;
            var initial=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
                [LocalGiftSpecialRewards.Pet(target.Template,DateTimeOffset.UtcNow,target.Name)]);
            await f.Save(character with {Gameplay=initial});
            var grant=LocalGiftBoxRules.Grant(catalog.GetEvolution(Stone)!.Source,1,DateTimeOffset.UtcNow);
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grant);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var stoneRow=f.Assets.Items.Single(x=>x.Template.TemplateId==Stone);
            var bootstrap=new AccountOnlyBootstrap(catalog,f);
            await using var liveSession=new GameSession(8,bootstrap);
            await f.Reconnect(liveSession.Id);
            if(staleSnapshot)bootstrap.Stale=f.Assets with {Items=[]};
            await liveSession.SubmitAsync(new ObserveFrameCommand("AccountOnlyBoot"));
            var handler=LocalPetEvolutionModule.Routes([],catalog,f.AssetsStore).Single(r=>r.Key.Opcode==874).Value;
            var frames=new List<WirePacket>();
            var ctx=new RouteContext(liveSession,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            byte[] body=new PacketWriter(9).U8(7).U16(0).U32(Input).U16(stoneRow.Slot).Bytes();
            var result=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,874,77,false,body,[]),ctx,default);
            Check.Equal("LocalItemTransformationUsed",result.Outcome);
            Check.Bytes([1,0,7,0,0],frames.Last().Body);
            var updated=liveSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(Output,updated.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
        }
    }
}
