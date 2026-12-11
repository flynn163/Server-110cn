using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class InventoryDiscardTests
{
    internal sealed class Items : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>new CommerceIntegrationTests.Items().Get(id);
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} item?new(id,item.ResourceHash):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Inventory discard independent native18 protobuf request and deletion callback",Wire);
        yield return("110CN title drop matches its same-resource historical box template", BoxTitleDiscard);
        yield return("110CN C26 parses the observed 21 pet artifacts with isolated list range", PetArtifactWire);
        yield return("Inventory discard separates native equipment material operation3 without discard announcement",MaterialRouting);
        yield return("Inventory discard preserves explicit restrictions and admits known account-bound lifetimes",ResourceRules);
        yield return("Inventory discard missing attach field requires the complete account-after-trade source",DefaultTradeAttachment);
        yield return("Inventory discard admits legacy stackable compass with account-after-trade limit",LegacyMainBagCompassDiscard);
        yield return("Inventory discard admits 110CN trade-only-auction one-trade stackables without attach type",TradeOnlyAuctionDiscardPolicy);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Inventory discard exact UID partial stack batch rollback and reconnect",Storage);
        yield return("Inventory discard bound timed gift partial stack persists and zero sale works above gold limit",GiftStorage);
        yield return("Inventory discard real TCP18 Fate wrapper replay rejection SQL rollback and reconnect",CommerceIntegrationTests.InventoryDiscardTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Inventory discard actual PVF gift-registered weapon binder coupons and zero sale values",Actual);}
    private static Task PetArtifactWire()
    {
        var frame = new PacketWriter().U8(7).U16(ushort.MaxValue).U32(100001747).U8(21);
        for (ushort slot = 160; slot <= 180; slot++)
            frame.U16(slot);
        byte[] body = frame.Bytes();
        var parsed = Client110FestivalItemsPackets.ReadDisassembly110(body);
        Check.Equal(50, body.Length);
        Check.Equal((byte)7, parsed.List);
        Check.True(parsed.Slots.SequenceEqual(Enumerable.Range(160, 21).Select(i => (ushort)i)));
        Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadDisassembly(body));
        foreach (ushort slot in new ushort[]{159,216,271})
        {
            byte[] invalid = new PacketWriter().U8(7).U16(ushort.MaxValue).U32(100001747).U8(1).U16(slot).Bytes();
            Check.Throws<ProtocolException>(() => Client110FestivalItemsPackets.ReadDisassembly110(invalid));
        }
        return Task.CompletedTask;
    }

    private sealed class TitleItems(LocalItemTemplate title, bool canDiscard = true) : ILocalItemTemplates, ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id) => id == title.TemplateId ? title : null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)
            => canDiscard && id == title.TemplateId ? new(id, title.ResourceHash) : null;
    }

    private static Task BoxTitleDiscard()
    {
        var title = new LocalItemTemplate(400330537, LocalItemKind.Equipment, 9, 64, 13, 1, 0, 1,
            ushort.MaxValue, "DF3294A8383D128E405BC941E57E25257136C199CDF5CDE40BB9DE603F5B844D")
            { WornSlotIsNative = true, WeaponQualification = LocalWeaponQualification.None };
        var character = new LocalCharacter(1, 0, "TEST", 0, 1, 0, 0, new(ImmutableDictionary<string,long>.Empty), 38, 0, 0, 0, 0, 0, "");
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character, 0);
        var saved = title with { PvfGiftItem = true, MaximumDurability = 45, WeaponQualification = LocalWeaponQualification.Unknown };
        var row = new LocalItemAsset(Guid.NewGuid(), saved, 1, 0, 57, new(0, 0), new byte[119].ToImmutableArray(), []);
        var before = LocalItemRules.WithItems(new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, character.Id, character.Revision, []), [row]);
        LocalInventoryDiscardCommand discard = new(19, 0, 0, 0, [new(1, 57, title.TemplateId, 1)]) { AllowClient110Lists = true };
        var changed = LocalInventoryDiscardRules.Plan(account, before, discard, new TitleItems(title));
        Check.True(!LocalItemRules.All(changed).Any());
        Check.Throws<InvalidDataException>(() => LocalInventoryDiscardRules.Plan(account, before, discard, new TitleItems(title, false)));
        foreach (var unrelated in new[]{title with { ResourceHash = new('B', 64) }, title with { WornSlot = 14 }, title with { MinimumLevel = 10 }})
            Check.Throws<InvalidDataException>(() => LocalInventoryDiscardRules.Plan(account, before, discard, new TitleItems(unrelated)));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        byte[] body=Convert.FromHexString("1200000010001A0C0801102B18CFD5E9BE012001200000");
        var request=LocalInventoryDiscardPackets.Read(body);Check.Equal(0u,request.List);Check.Equal(0u,request.Context);Check.Equal((byte)0,request.State);
        Check.Equal(new LocalDiscardRow(1,43,400190159,1),request.Rows.Single());
        Check.Bytes(Convert.FromHexString("010C00000008001206082B100118011800"),LocalInventoryDiscardPackets.Accepted(request.Rows));
        Check.Bytes(Convert.FromHexString("0000000400000008001800"),LocalInventoryDiscardPackets.Rejected());
        for(int i=0;i<body.Length;i++){byte[] shortBody=body[..i];Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(shortBody));}
        foreach(string hex in new[]{"040000001000200000","1000000010001A0A0801102B18CFD5E9BE01200000",
            "1000000010001A0A0801102B180120012001200000","130000001080001A0C0801102B18CFD5E9BE012001200000",
            "1200000010001A0C0801102B18FFD5E9BE112001200000"})
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(Convert.FromHexString(hex)));
        foreach(string protobuf in new[]{"100010001A0C0801102B18CFD5E9BE0120012000",
            "10001A0E08010801102B18CFD5E9BE0120012000","100028001A0C0801102B18CFD5E9BE0120012000",
            "10001A0E0801102B18CFD5E9BE01200128002000","1080"})
        {
            byte[] bytes=Convert.FromHexString(protobuf),frame=new byte[bytes.Length+5];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame,(uint)bytes.Length);bytes.CopyTo(frame,4);
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(frame));
        }
        return Task.CompletedTask;
    }
    private sealed class RejectingCommerceExecutor:ICommandExecutor
    {
        public List<SessionCommand> Commands {get;}=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            Commands.Add(command);
            return ValueTask.FromResult(new CommandEffect("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.Rejected,
                LocalAccountSnapshot.Empty(context.SessionId),null,Reason:"Commerce requires a ready town or qualified dungeon merchant")));
        }
    }
    private static async Task MaterialRouting()
    {
        var executor=new RejectingCommerceExecutor();await using var session=new GameSession(8,executor);
        var frames=new List<WirePacket>();
        var handler=LocalCommerceModule.Routes().Single(route=>route.Key.Opcode==18).Value;
        var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        async Task Send(string hex)
        {
            frames.Clear();executor.Commands.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,18,290,Convert.FromHexString(hex)),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,context,default);
            Check.Equal("LocalCommerceRejected",result.Outcome);
            Check.Bytes(Convert.FromHexString("0000000400000008001800"),frames[0].Body);
            Check.Equal((ushort)18,frames[0].Opcode);Check.Equal((ushort)290,frames[0].Sequence);
        }
        // Native operation3/state0 observed on the live server, 2026-11-12.
        // It belongs to equipment effects, independently of skill and manual discard.
        await Send("1000000010001A0A080310EF0218DD172001200000");
        Check.Equal("LocalEquipmentMaterialConsumeCommand",executor.Commands.SingleOrDefault()?.GetType().Name);
        Check.Equal(1,frames.Count);
        await Send("1000000010001A0A080310EF0218DD172001200001");
        Check.Equal("LocalEquipmentMaterialConsumeCommand",executor.Commands.SingleOrDefault()?.GetType().Name);
        Check.Equal(1,frames.Count);
        foreach(string hex in new[]{"1000000010001A0A080310EF0218DD172001200002",
            "1C00000010001A0A080110EF0218DD1720011A0A080210EF0218DD172001200000"})
        {
            await Send(hex);Check.Equal(1,frames.Count);Check.Equal(0,executor.Commands.Count);
            Check.True(session.Snapshot.Get<LocalAssetsSnapshot>() is null);
        }
        await Send("1000000010001A0A080210EF0218DD172001200001");
        Check.True(executor.Commands.Single() is LocalSkillMaterialConsumeCommand);Check.Equal(1,frames.Count);
        await Send("1200000010001A0C0801102B18CFD5E9BE012001200000");
        Check.True(executor.Commands.Single() is LocalInventoryDiscardCommand);Check.Equal(2,frames.Count);
        Check.Equal(LocalServerNoticePackets.Opcode,frames[1].Opcode);
    }
    private static Task ResourceRules()
    {
        var template=new Items().Get(20)!;const string plain="[attach type]\n`[free]`\n";
        Check.Equal(new LocalInventoryDiscardDefinition(20,template.ResourceHash),LocalPvfInventoryDiscard.Parse(template,plain)!);
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryDiscard.Parse(template,plain+plain));
        Check.True(LocalPvfInventoryDiscard.Parse(template,plain+plain,isClient110:true) is not null);
        string trade=plain.Replace("[free]","[trade]",StringComparison.Ordinal);
        Check.True(LocalPvfInventoryDiscard.Parse(template,trade) is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(new Items().Get(10)!,trade) is not null);
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryDiscard.Parse(template,trade+trade));
        string conflicting=plain+plain.Replace("[free]","[account]");
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryDiscard.Parse(template,conflicting));
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryDiscard.Parse(template,conflicting,isClient110:true));
        foreach(string restriction in new[]{"[cant delete]\n1","[drop permission]\n0","[quest]\n1","[lock]\n1","[usable period]\n1"})
            Check.True(LocalPvfInventoryDiscard.Parse(template,plain+restriction) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(template,"[attach type]\n`[sealing]`\n") is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(template,trade+"[cant delete]\n1") is null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {PvfGiftItem=true},plain) is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {RelativeLifetimeSeconds=60},plain+"[usable period]\n1") is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {ResourceExpiration=1922997600},"[attach type]\n`[account]`\n[expiration date]\n`2030-12-09 06:00:00`") is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(new Items().Get(10)! with {FirstBagSlot=177,LastBagSlot=232},plain) is null);
        return Task.CompletedTask;
    }
    private static Task DefaultTradeAttachment()
    {
        const string source="[grade]\n1\n[rarity]\n3\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
            +"[stackable type]\n`[etc]` 1\n[usable period]\n30\n[trade limit]\n1 `[account]`\n[stack limit]\n1\n"
            +"[equipment amplify reinforcement ticket]\n7 30 `fixed` -1\n";
        var template=LocalPvfGiftItemTemplates.Parse(9900575,false,source,new string('A',64));
        Check.True(template.AccountAfterFirstTrade&&template.TradePolicy is {Limit:1,AccountAfterTrade:true});
        Check.True(LocalPvfInventoryDiscard.Parse(template,source) is not null,"A complete one-trade timed voucher must remain discardable");
        foreach(var changed in new[]{template with {TradePolicy=null},template with {AccountAfterFirstTrade=false},
            template with {TradePolicy=template.TradePolicy! with {Limit=2}},
            template with {TradePolicy=template.TradePolicy! with {ResourceHash=new string('B',64)}}})
            Check.True(LocalPvfInventoryDiscard.Parse(changed,source) is null);
        foreach(string changed in new[]{source.Replace("1 `[account]`","2 `[account]`"),source.Replace("[trade limit]\n1 `[account]`\n",""),
            source+"[cant delete]\n1\n",source+"[drop permission]\n0\n",source+"[attach type]\n"})
            Check.True(LocalPvfInventoryDiscard.Parse(template,changed) is null);
        string duplicate=source+"[trade limit]\n1 `[account]`\n";
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryDiscard.Parse(template,duplicate));
        Check.True(LocalPvfInventoryDiscard.Parse(template,duplicate,isClient110:true) is not null);
        var request=LocalInventoryDiscardPackets.Read(Convert.FromHexString("1200000010001A0C0801105818DFBCFEE9012001200000"));
        Check.Equal(new LocalDiscardRow(1,88,490708575,1),request.Rows.Single());
        return Task.CompletedTask;
    }
    private static Task TradeOnlyAuctionDiscardPolicy()
    {
        const string source="[grade]\n1\n[rarity]\n2\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
            +"[stackable type]\n`[booster]` 0\n[fatiguetime monthly delete]\n[trade limit]\n1 `[account]`\n[stack limit]\n1000\n[trade only auction]\n";
        var hash=new string('C',64);
        var template=new LocalItemTemplate(490711283,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,hash)
            {AccountAfterFirstTrade=true,FatigueTimeMonthlyDeletion=true};
        var parsed=LocalPvfInventoryDiscard.Parse(template,source);
        Check.True(parsed is not null&&parsed.Template==490711283&&parsed.ResourceHash==hash);
        return Task.CompletedTask;
    }
    private sealed class GiftItems(LocalItemTemplate template) : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} t?new(t.TemplateId,t.ResourceHash):null;
    }
    private static async Task GiftStorage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await f.Position(38,0,100,100);
        var template=new Items().Get(10)! with {PvfGiftItem=true,ResourceExpiration=1922997600};
        var items=new GiftItems(template);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(template,5,DateTimeOffset.UtcNow)],new(Gold:500));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single();
        var catalog=CommerceTests.FixtureCatalog(change:(texts,_)=>texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("[value]\n10\n","").Replace("[price]\n5\n",""));
        catalog.PreheatItem(10);
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,items,new FoundationExecutor());
        var effect=await executor.ExecuteAsync(new LocalInventoryDiscardCommand(1,0,0,0,[new(1,source.Slot,10,2)]),f.Context(),default);
        using(var prepared=effect.Prepared)
        {Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;f.Account=result.Account;f.Assets=result.Assets!;}
        var remaining=LocalItemRules.All(f.Assets).Single();Check.Equal(3u,remaining.Count);Check.Equal(source.InstanceId,remaining.InstanceId);
        Check.Equal(source.Attributes,remaining.Attributes);Check.Bytes(source.Raw119.ToArray(),remaining.Raw119.ToArray());
        // A zero-price sale is a debit, not a positive gold credit. It remains
        // possible even when the inherited balance is above the carry limit.
        var high=f.Assets with {CarryLimits=new(new ZeroGoldPolicy(),long.MaxValue)};
        var plan=LocalAssetMutations.PlanChange(f.Account,high,[new(remaining.InstanceId,1,remaining)],[],new(Gold:catalog.SalePrice(10)));
        Check.Equal(high.Gold,plan.Gold);
        var sold=await executor.ExecuteAsync(new LocalSellCommand(2,1,2,[new(0,remaining.Slot,1)]),f.Context(),default);
        using(var prepared=sold.Prepared)
        {Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.Sold,result.Result);f.Account=result.Account;f.Assets=result.Assets!;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(2u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(500L,f.Assets.Gold);
    }
    private sealed class ZeroGoldPolicy : ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>0;public long ItemWeight(uint id)=>0;}
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(items.Get(10)!,5,new(0,0)),new(items.Get(20)!,1,new(123,10))],new(Gold:500));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;var stack=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);var weapon=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==20);
        LocalInventoryDiscardCommand Request(params LocalInventoryDiscardLine[] rows)=>new(1,0,0,0,rows.ToImmutableArray());
        var command=Request(new(1,stack.Slot,10,2),new(1,weapon.Slot,20,1));
        var plan=LocalInventoryDiscardRules.Plan(f.Account,before,command,items);var remaining=LocalItemRules.All(plan).Single();
        Check.Equal(stack.InstanceId,remaining.InstanceId);Check.Equal(3u,remaining.Count);Check.Equal(stack.Attributes,remaining.Attributes);
        Check.Bytes(stack.Raw119.ToArray(),remaining.Raw119.ToArray());Check.Equal(before.Gold,plan.Gold);Check.Equal(before.Cera,plan.Cera);
        Check.True(LocalItemRules.SameAssets(plan,LocalInventoryDiscardRules.Plan(f.Account,before,command with {State=1},items)));
        Check.True(LocalItemRules.SameAssets(plan,LocalInventoryDiscardRules.Plan(f.Account,before,command with {Context=1},items)));
        foreach(var invalid in new[]{command with {List=3},command with {State=2},command with {Rows=default},
            Request(new LocalInventoryDiscardLine(2,stack.Slot,10,1)),Request(new LocalInventoryDiscardLine(1,stack.Slot,11,1)),Request(new LocalInventoryDiscardLine(1,stack.Slot,10,6)),
            Request(new(1,stack.Slot,10,1),new(1,stack.Slot,10,1)),Request(new(1,stack.Slot,10,2),new(1,64,20,1))})
            Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,before,invalid,items));
        var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==weapon.InstanceId?r with {Attributes=r.Attributes with {Locked=true}}:r));
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,locked,command,items));
        var moved=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==weapon.InstanceId?r with {Location=3,Slot=12}:r));
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,moved,command,items));
        var executor=new LocalCommerceExecutor(f.AssetsStore,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
        var abandoned=await executor.ExecuteAsync(command,f.Context(),default);using(abandoned.Prepared){}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_discard BEFORE DELETE ON local_weapon_assets FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='discard rollback'
            """);
        try
        {
            var failed=await executor.ExecuteAsync(command,f.Context(),default);
            Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
            Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_discard");}
        var effect=await executor.ExecuteAsync(command,f.Context(),default);using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.InventoryDiscarded,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(0,f.Assets.Receipts.Count-before.Receipts.Count);
        var old=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(3u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(stack.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
        var stale=await executor.ExecuteAsync(command,f.Context(old),default);Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
    }
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([27601,400190159,1107,101040192]);
        foreach(uint id in new uint[]{27601,400190159,1107})
        {Check.True(items.Get(id) is not null);Check.True(items.GetDiscard(id) is {} allowed && allowed.Template==id && allowed.ResourceHash==items.Get(id)!.ResourceHash);}
        // Gift registration precedes the ordinary startup pass. Previously it
        // populated Get(), causing Prepare() to skip the deletion permission.
        var gifts=new LocalPvfItemTemplates(provider);
        gifts.RegisterGiftTemplates([items.Get(101040192)!]);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        foreach(uint id in new uint[]{21,490709569,490709586,490706390,490709585,490708575})
        {
            string path=provider.ReadCommerceIndex("stackable").Entries[id];
            var template=LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadCommerceText(path),provider.Probe(path).Sha256);
            gifts.RegisterGiftTemplates([template]);commerce.PreheatItem(id);
            Check.Equal(0u,commerce.SalePrice(id));Check.True(gifts.GetDiscard(id) is not null);
        }
        gifts.Prepare([101040192,21]);Check.True(gifts.GetDiscard(101040192) is not null);
        var wisdomItems=new LocalPvfItemTemplates(provider);
        var wisdom=new LocalWisdomEquipmentCatalog(provider,wisdomItems,new LocalOculusBossEquipmentCatalog(provider,wisdomItems));
        wisdom.Prepare();
        var stoneTemplate=wisdomItems.Get(490020105)!;
        Check.Equal((byte?)4,stoneTemplate.WeeklyDeletionDay);
        Check.True(stoneTemplate.PvfGiftItem&&wisdomItems.GetDiscard(490020105) is not null);
        var now=DateTimeOffset.UtcNow;
        var stoneGrant=LocalGiftBoxRules.Grant(stoneTemplate,2,now);
        var character=new LocalCharacter(1,0,"DISCARD",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var emptyAssets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var withStone=LocalAssetMutations.PlanGrant(account,emptyAssets,stoneGrant);
        var stoneRow=LocalItemRules.All(withStone).Single();
        var discardedStone=LocalInventoryDiscardRules.Plan(account,withStone,new(1,0,0,0,[new(1,stoneRow.Slot,490020105,1)]),wisdomItems);
        Check.Equal(1u,LocalItemRules.All(discardedStone).Single().Count);
        var compassItems=new LocalPvfItemTemplates(provider);compassItems.Prepare([490015755]);
        Check.True(compassItems.GetDiscard(490015755) is not null);
        return Task.CompletedTask;
    }
    private static Task LegacyMainBagCompassDiscard()
    {
        const string compass="[name]\n`1阶司南`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
            +"[stackable type]\n`[compass]` 1\n[miang devil palace floor]\n1\n[trade limit]\n1 `[account]`\n[stack limit]\n1\n";
        string hash=new('C',64);
        var discard=LocalPvfInventoryDiscard.ParseLegacyMainBagCompass(490015755,compass,hash);
        Check.True(discard is {LegacyMainBagCompass:true,Template:490015755});
        Check.True(LocalPvfInventoryDiscard.ParseLegacyMainBagCompass(490015755,
            compass.Replace("[trade limit]\n1 `[account]`\n",""),hash) is {LegacyMainBagCompass:true});
        foreach(string invalid in new[]{compass.Replace("1 `[account]`","2 `[account]`"),
            compass.Replace("[miang devil palace floor]\n1\n",""),compass+"[cant delete]\n1\n"})
            Check.True(LocalPvfInventoryDiscard.ParseLegacyMainBagCompass(490015755,invalid,hash) is null);
        var character=new LocalCharacter(1,0,"COMPASS",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var legacyTemplate=new LocalItemTemplate(490015755,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,100,ushort.MaxValue,hash);
        var legacyRow=new LocalItemAsset(Guid.NewGuid(),legacyTemplate,1,0,79,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[legacyRow]};
        var after=LocalInventoryDiscardRules.Plan(account,before,new(1,0,0,0,[new(1,79,490015755,1)]),new LegacyCompassCatalog(discard!));
        Check.True(after.Items.IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(account,
            before with {Items=[legacyRow with {Template=legacyTemplate with {ResourceHash=new string('D',64)}}]},
            new(2,0,0,0,[new(1,79,490015755,1)]),new LegacyCompassCatalog(discard!)));
        return Task.CompletedTask;
    }
    private sealed class LegacyCompassCatalog(LocalInventoryDiscardDefinition discard):ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>id==discard.Template?discard:null;
    }
}
