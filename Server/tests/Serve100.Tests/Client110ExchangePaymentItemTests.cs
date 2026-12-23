using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110ExchangePaymentItemTests
{
    private static readonly string Hash = new('E', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B103 exchange rejects an unopened spring package",()=>PaymentSlots(153,0,false));
        yield return ("110CN B103 exchange rejects a mix of open and unopened packages",()=>PaymentSlots(153,0,true));
        yield return ("110CN B103 exchange converts expanded and ordinary stacks together",()=>PaymentSlots(153,8,true));
        yield return ("110CN B103 exchange retains usable quick slots",()=>PaymentSlots(4,0,false));
        yield return ("110CN B12 trade spring exchange accepts equivalent reloaded character facts",()=>PaymentProof(0));
        yield return ("110CN B12 trade spring exchange rejects unrelated wallet changes",()=>PaymentProof(1));
        yield return ("110CN B12 trade spring exchange rejects replaced source identities",()=>PaymentProof(2));
        yield return ("110CN B12 trade spring exchange rejects a changed destination owner",()=>PaymentProof(3));
        yield return ("110CN C2100/ACK2100 exchange payment item packet round-trip, padding trim, and rejection validation",
            PacketRoundTripAndValidationAsync);
        yield return ("110CN ExchangePaymentItem parses PVF table, enables Event 2687, debits bag slots and grants common-inventory reward atomically",
            PlanAndValidateAtomicExchangeAsync);
        yield return ("110CN real PVF loads Event 2687 ExchangePaymentItemEvent.cos with reward 490714283 (common inventory) and 4 spring packages",
            RealPvfVerificationAsync);
    }

    private static LocalItemTemplate StackTemplate(uint id, bool commonInventory = false)
        => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999_999u, 0, 1, ushort.MaxValue, Hash)
        {
            AccountCommonInventory = commonInventory
        };

    private static byte[] BuildC2100Body(params (int Slot, int Count)[] entries)
    {
        byte[] raw = new byte[64]; // 53B logical + 11B zero block padding (slot 0 bs=16)
        // 前 13B 模拟未初始化栈头
        for (int i = 0; i < 13; i++) raw[i] = (byte)(0xA0 + i);
        for (int i = 0; i < 5; i++)
        {
            int slot = i < entries.Length ? entries[i].Slot : -1;
            int count = i < entries.Length ? entries[i].Count : 0;
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(13 + i * 8, 4), slot);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(17 + i * 8, 4), count);
        }
        return raw;
    }

    private static Task PacketRoundTripAndValidationAsync()
    {
        Check.True(LocalServerActivities.IsActive(Client110FestivalItemsPackets.ExchangePaymentItemEventId, isClient110: true));
        Check.True(!LocalServerActivities.IsActive(Client110FestivalItemsPackets.ExchangePaymentItemEventId, isClient110: false));

        byte[] padded = BuildC2100Body((9, 2), (12, 1));
        var req = Client110FestivalItemsPackets.ReadExchangePaymentItem110(padded);
        Check.Equal(2, req.Slots.Length);
        Check.Equal((ushort)9, req.Slots[0].Slot);
        Check.Equal(2u, req.Slots[0].Count);
        Check.Equal((ushort)12, req.Slots[1].Slot);
        Check.Equal(1u, req.Slots[1].Count);

        byte[] exact53 = padded[..53];
        var req2 = Client110FestivalItemsPackets.ReadExchangePaymentItem110(exact53);
        Check.Equal(2, req2.Slots.Length);

        // 空槽全部 (-1, 0) 必须拒绝
        bool emptyRejected = false;
        try { _ = Client110FestivalItemsPackets.ReadExchangePaymentItem110(BuildC2100Body()); }
        catch (ProtocolException) { emptyRejected = true; }
        Check.True(emptyRejected, "Empty C2100 must throw ProtocolException");

        // 重复槽位必须拒绝
        bool dupRejected = false;
        try { _ = Client110FestivalItemsPackets.ReadExchangePaymentItem110(BuildC2100Body((9, 1), (9, 1))); }
        catch (ProtocolException) { dupRejected = true; }
        Check.True(dupRejected, "Duplicate slot in C2100 must throw ProtocolException");

        // ACK2100 5B 成功 / 3B 失败
        byte[] ok = Client110FestivalItemsPackets.ExchangePaymentItemAccepted5(13u);
        Check.Equal(5, ok.Length);
        Check.Equal((byte)1, ok[0]);
        Check.Equal(13u, BinaryPrimitives.ReadUInt32LittleEndian(ok.AsSpan(1, 4)));

        byte[] fail = Client110FestivalItemsPackets.ExchangePaymentItemRejected3(Client110ExchangePaymentItemRules.BagFullErrorCode);
        Check.Equal(3, fail.Length);
        Check.Equal((byte)0, fail[0]);
        Check.Equal((ushort)105, BinaryPrimitives.ReadUInt16LittleEndian(fail.AsSpan(1, 2)));

        return Task.CompletedTask;
    }

    private static Task PlanAndValidateAtomicExchangeAsync()
    {
        const string cos = """
            [reward item index] 490714283
            [item shop index] 400001499
            [exchange table]
             490714219 5
             490714222 3
             490714218 2
             490714224 2
            [/exchange table]
            """;

        var rewardTemplate = StackTemplate(490714283u, commonInventory: true);
        var boxPet = StackTemplate(490714219u);
        var boxBead = StackTemplate(490714222u);
        var unrelated = StackTemplate(490719999u);

        var catalog = Client110ExchangePaymentItemResourceCatalog.Parse(cos, id =>
        {
            Check.Equal(490714283u, id);
            return rewardTemplate;
        });
        Check.Equal(400001499u, catalog.ShopId);
        Check.Equal(4, catalog.Rates.Count);
        Check.Equal(5u, catalog.Rates[490714219u]);
        Check.Equal(3u, catalog.Rates[490714222u]);

        var owner = Guid.NewGuid();
        var character = new LocalCharacter(1001, 0, "ExchTester", 0, 110, 1700000000, 5,
            new(ImmutableDictionary<string, long>.Empty), 140, 2, 565, 234, 0, 0, Hash)
        {
            Gameplay = new([], new(0, 50, 0, 1, 156, 156, 20261206, 10000, 55000), LocalQuestState.Empty, Initialized: true)
        };
        var account = new LocalAccountSnapshot("cloud:exch", owner, 1, LocalEntryPhase.TownReady, [character], character);

        var item1 = new LocalItemAsset(Guid.NewGuid(), boxPet, 3u, 0, 121, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var item2 = new LocalItemAsset(Guid.NewGuid(), boxBead, 2u, 0, 122, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var itemBad = new LocalItemAsset(Guid.NewGuid(), unrelated, 1u, 0, 123, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var before = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, [])
        {
            Items = [item1, item2, itemBad],
            AccountRevision = 10
        };

        var now = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
        // 兑换 2 个宠物盒(2*5=10) + 2 个宝珠盒(2*3=6) = 16 个梦境结晶
        var cmd = new Client110ExchangePaymentItemCommand(7, [new(121, 2u), new(122, 2u)]);
        var plan = Client110ExchangePaymentItemRules.Plan(account, before, cmd, catalog, now);

        Check.Equal(16u, plan.TotalRewardCount);
        Client110ExchangePaymentItemRules.ValidatePlan(account, before, plan, catalog);

        // 槽 121 剩 1 个，槽 122 已耗尽，共用库存 (Location=45) 新增 16 个 490714283
        var slot121After = plan.Assets.Items.Single(i => i.Location == 0 && i.Slot == 121);
        Check.Equal(1u, slot121After.Count);
        Check.True(!plan.Assets.Items.Any(i => i.Location == 0 && i.Slot == 122));
        var commonReward = plan.Assets.Items.Single(i => i.Location == LocalItemRules.CommonInventoryLocation && i.Template.TemplateId == 490714283u);
        Check.Equal(16u, commonReward.Count);

        // 不在兑换表里的道具必须拒绝
        bool rejected = false;
        try { _ = Client110ExchangePaymentItemRules.Plan(account, before, new Client110ExchangePaymentItemCommand(8, [new(123, 1u)]), catalog, now); }
        catch (InvalidDataException) { rejected = true; }
        Check.True(rejected, "Unlisted item must be rejected");

        return Task.CompletedTask;
    }

    private static readonly Client110ExchangePaymentItemCatalog SpringCatalog = new(
        StackTemplate(490714283u, true),400001499u,ImmutableDictionary<uint,uint>.Empty.Add(490714219u,5),Hash);

    private static async Task<Client110ExchangePaymentItemCommand> SeedPayment(QuestCinematicTests.Fixture f)
    {
        var grant=LocalGiftBoxRules.Grant(StackTemplate(490714219u),6,DateTimeOffset.UtcNow);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[grant],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {
            write.Commit();
            f.Account=write.ProposedAccount;
            f.Assets=write.ProposedAssets;
        }
        return new(7,[new(f.Assets.Items.Single(i=>i.Template.TemplateId==490714219u).Slot,2)]);
    }

    private static async Task PaymentSlots(ushort slot,ushort expansion,bool mixed)
    {
        await using var f=await QuestCinematicTests.Fixture.Create("spring-exchange-slots");
        await SeedPayment(f);
        var source=f.Assets.Items.Single(i=>i.Template.TemplateId==490714219u) with{Slot=slot};
        var first=source with{InstanceId=Guid.NewGuid(),Slot=121,Count=1};
        var before=f.Assets with{BagExpansion=expansion,Items=mixed?[first,source]:[source]};
        LocalAssetsRules.Validate(before,f.Account);
        var request=new Client110ExchangePaymentItemCommand(7,mixed?[new(121,1),new(slot,2)]:[new(slot,2)]);
        var now=DateTimeOffset.UtcNow;
        if(slot==153&&expansion==0)
            Check.Throws<InvalidDataException>(()=>Client110ExchangePaymentItemRules.Plan(f.Account,before,request,SpringCatalog,now));
        else
        {
            var plan=Client110ExchangePaymentItemRules.Plan(f.Account,before,request,SpringCatalog,now);
            Client110ExchangePaymentItemRules.ValidatePlan(f.Account,before,plan,SpringCatalog);
            Check.Equal(mixed?15u:10u,plan.TotalRewardCount);
            Check.True(LocalItemRules.Same(source with{Count=4},plan.Assets.Items.Single(i=>i.Location==0)));
            Check.Equal(plan.TotalRewardCount,plan.Assets.Items.Single(i=>i.Location==LocalItemRules.CommonInventoryLocation).Count);
        }
    }

    private static async Task PaymentProof(int variant)
    {
        await using var f=await QuestCinematicTests.Fixture.Create("spring-exchange-proof");
        var command=await SeedPayment(f);
        var plan=Client110ExchangePaymentItemRules.Plan(f.Account,f.Assets,command,SpringCatalog,DateTimeOffset.UtcNow);
        Client110ExchangePaymentItemRules.ValidatePlan(f.Account,f.Assets,plan,SpringCatalog);
        if(variant==0)
        {
            var current=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await f.AssetsStore.ReadAssetsAsync(current,default);
            Check.True(!ReferenceEquals(f.Account.Selected,current.Selected));
            Check.True(LocalAssetsRules.SameAccountFacts(f.Account,current));
            Client110ExchangePaymentItemRules.ValidatePlan(current,assets,plan,SpringCatalog);
            Check.Throws<InvalidDataException>(()=>Client110ExchangePaymentItemRules.ValidatePlan(current,assets,
                plan with {Character=plan.Character with {Revision=plan.Character.Revision+1}},SpringCatalog));
            return;
        }
        var forged=variant switch
        {
            1=>plan.Assets with {Cera=plan.Assets.Cera+1},
            2=>plan.Assets with {Items=plan.Assets.Items.Select(row=>row.Location==0
                ?row with {InstanceId=Guid.NewGuid()}:row).ToImmutableArray()},
            _=>plan.Assets with {Owner=Guid.NewGuid()}
        };
        Check.Throws<InvalidDataException>(()=>Client110ExchangePaymentItemRules.ValidatePlan(
            f.Account,f.Assets,plan with {Assets=forged},SpringCatalog));
    }

    internal static async Task PaymentMySql()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var request=await SeedPayment(f);
        var store=(MySqlStateStore)f.AssetsStore;
        store.SetClient110ExchangePaymentItemCatalog(SpringCatalog);
        var executor=new Client110ExchangePaymentItemExecutor(store,SpringCatalog,new FoundationExecutor());
        var context=f.Context();
        async Task Exchange(Client110ExchangePaymentItemCommand command,uint remaining,uint received)
        {
            var result=await executor.ExecuteAsync(command,context,default);
            var outcome=(Client110ExchangePaymentItemOutcome)result.Outcome!;
            Check.True(outcome.Accepted,outcome.Reason??"Spring exchange refused");
            Check.Equal(command.Slots.Single().Count*5u,outcome.TotalRewardCount);
            var modules=context.Snapshot.Modules!;
            foreach(var state in outcome.StateChanges)modules=modules.SetItem(state.GetType(),state);
            context=context with {Snapshot=context.Snapshot with {Modules=modules}};
            f.Account=outcome.Account!;
            f.Assets=outcome.Assets!;
            var saved=await store.ReadAssetsAsync(f.Account,default);
            Check.Equal(remaining,saved.Items.SingleOrDefault(i=>i.Template.TemplateId==490714219u)?.Count??0u);
            Check.Equal(received,saved.Items.Single(i=>i.Location==45&&i.Template.TemplateId==490714283u).Count);
        }
        var slot=request.Slots[0].Slot;
        await Exchange(request,4,10);
        long revision=f.Assets.Revision;
        await Exchange(new(7,[new(slot,2)]),4,10);
        Check.Equal(revision,f.Assets.Revision);
        await Exchange(new(8,[new(slot,2)]),2,20);
        await Exchange(new(8,[new(slot,1)]),1,25);
        await Exchange(new(9,[new(slot,1)]),0,30);
        await Exchange(new(9,[new(slot,1)]),0,30);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(30u,f.Assets.Items.Single(i=>i.Template.TemplateId==490714283u).Count);
        Check.True(f.Assets.Items.All(i=>i.Template.TemplateId!=490714219u));
    }

    private sealed class ExchangeBootstrap : ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ExchangeBootstrap"}
                ? ValueTask.FromResult(new CommandEffect("ExchangeBootstrap",
                    new LocalSocialOutcome("Seeded",[Fixture.Account,Fixture.Assets,Fixture.Replay])))
                : new Client110ExchangePaymentItemExecutor(Fixture.AssetsStore,SpringCatalog,Fixture.Executor())
                    .ExecuteAsync(command,context,token);
    }

    internal static async Task PaymentHostReplay(bool wrap,bool conflictingRetry=false)
    {
        var bootstrap=new ExchangeBootstrap();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);
        bootstrap.Fixture=f;
        var request=await SeedPayment(f);
        ((MySqlStateStore)f.AssetsStore).SetClient110ExchangePaymentItemCatalog(SpringCatalog);
        await owner.SubmitAsync(new ObserveFrameCommand("ExchangeBootstrap"));
        var sequence=new NativeRequestSequence();
        var handler=Client110ExchangePaymentItemModule.CommandHandler();
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,
            Client110FestivalItemsPackets.ExchangePaymentItemOpcode,request.Sequence,false,
            BuildC2100Body((request.Slots[0].Slot,2))[..53],[]);
        async Task Exchange(WirePacket frame,uint reward=10)
        {
            var position=sequence.Observe(frame.Sequence);
            var replies=new List<WirePacket>();
            var route=new RouteContext(owner,(bytes,_)=>
                {
                    replies.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },(_,_)=>ValueTask.CompletedTask)
                {NativeRequestPosition=position,NativeRequestIsNew=sequence.IsNew};
            var result=await handler.HandleAsync(frame,route,default);
            Check.Equal(reward==0?"Client110ExchangePaymentItemRejected":"Client110ExchangePaymentItemApplied",result.Outcome);
            var ack=replies.First();
            Check.True(ack.Class==1&&ack.Opcode==2100&&ack.Sequence==frame.Sequence);
            f.Sync(owner);
            if(reward==0)
            {
                Check.Bytes([0,1,0],ack.Body);
                Check.Equal(1,replies.Count);
                return;
            }
            Check.Equal(5,ack.Body.Length);
            Check.Equal((byte)1,ack.Body[0]);
            Check.Equal(reward,BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1)));
            var inventories=replies.Where(r=>r.Class==0&&r.Opcode==13&&r.Sequence==frame.Sequence).ToArray();
            Check.Bytes(Client110AssetsSkillsModule.OrdinaryBagPacket110(f.Assets),inventories.Single(r=>r.Body[0]==0).Body);
            Check.Bytes(Client110AssetsSkillsModule.BuildCommonInventoryChangePacket110(null,f.Assets,force:true)!,
                inventories.Single(r=>r.Body[0]==45).Body);
        }
        await Exchange(packet);
        Check.Equal(4u,f.Assets.Items.Single(i=>i.Template.TemplateId==490714219u).Count);
        long revision=f.Assets.Revision;
        if(conflictingRetry)
        {
            var changed=packet with {Body=BuildC2100Body((request.Slots[0].Slot,1))[..53]};
            await Exchange(changed,0);
            Check.Equal(revision,f.Assets.Revision);
            await Exchange(packet);
            Check.Equal(revision,f.Assets.Revision);
            await Exchange(changed with {Sequence=(ushort)(packet.Sequence+1)},5);
            Check.Equal(revision+1,f.Assets.Revision);
            await Exchange(packet,0);
            Check.Equal(revision+1,f.Assets.Revision);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(3u,f.Assets.Items.Single(i=>i.Template.TemplateId==490714219u).Count);
            Check.Equal(15u,f.Assets.Items.Single(i=>i.Template.TemplateId==490714283u).Count);
            return;
        }
        if(wrap)
        {
            for(int i=1;i<=ushort.MaxValue;i++)sequence.Observe(unchecked((ushort)(request.Sequence+i)));
        }
        else
        {
            sequence.Observe((ushort)(request.Sequence+1));
            await owner.SubmitAsync(new LocalQuestAcceptCommand(3158));
            f.Sync(owner);
            Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3158)&&f.Assets.Revision>revision);
            revision=f.Assets.Revision;
        }
        await Exchange(packet);
        Check.Equal(wrap?revision+1:revision,f.Assets.Revision);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(wrap?2u:4u,f.Assets.Items.Single(i=>i.Template.TemplateId==490714219u).Count);
        Check.Equal(wrap?20u:10u,f.Assets.Items.Single(i=>i.Template.TemplateId==490714283u).Count);
        if(!wrap)Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3158));
    }

    private static Task RealPvfVerificationAsync()
    {
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (string.IsNullOrWhiteSpace(pvf) || string.IsNullOrWhiteSpace(profile) || !File.Exists(pvf) || !File.Exists(profile))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var templates = new LocalPvfItemTemplates(provider);
        var catalog = Client110ExchangePaymentItemResourceCatalog.Load(provider, templates);

        Check.Equal(490714283u, catalog.RewardItem.TemplateId);
        Check.True(catalog.RewardItem.AccountCommonInventory, "Reward 490714283 must target account common inventory");
        Check.Equal(400001499u, catalog.ShopId);
        Check.Equal(4, catalog.Rates.Count);
        Check.Equal(5u, catalog.Rates[490714219u]);
        Check.Equal(3u, catalog.Rates[490714222u]);
        Check.Equal(2u, catalog.Rates[490714218u]);
        Check.Equal(2u, catalog.Rates[490714224u]);

        return Task.CompletedTask;
    }
}
