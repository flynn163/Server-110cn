using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalExpertJobStallTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert stall placement advances to the declared point and rejects leaving it",()=>Run(Placement));
        yield return("Expert stall disassembly settles customer equipment, shop fee and keeper progression",()=>Run(Disassemble));
        yield return("Expert stall proof rejects stale participants, expired inputs and forged wallet changes",()=>Run(Rejects));
        yield return("Expert stall enchant consumes customer materials for the keeper's attempt and preserves target identity",()=>Run(Enchant));
        yield return("110CN C593 successful and failed enchants refresh only the cargo that supplied materials",()=>Run(EnchantCargo));
        yield return("110CN ExpertJob and Shop C2S zero-padding trims all 11 opcodes and accepts 1B C592 close",()=>Run(Client110TrimAndClose1B));
        yield return("110CN ExpertJob C44 learn, C238 craft and 2P C590/C591/C235/C592 stall emit 188B N14 and N525/N526 broadcasts",Client110ExpertJobAndShopEndToEnd);
    }

    private const long At=1770000000;
    private const uint Fee=50;
    private static Task Run(Action test){test();return Task.CompletedTask;}
    private static readonly string Hash=new('A',64);
    private static readonly LocalItemTemplate Armor=new(700,LocalItemKind.Equipment,9,64,17,1,40,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
    private static readonly LocalItemTemplate Stack=new(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
    private static readonly LocalItemTemplate Card=Stack with {TemplateId=800,MonsterCard=true};
    private static readonly LocalItemTemplate Reagent=Stack with {TemplateId=801};
    private static LocalItemAsset Item(LocalItemTemplate template,ushort slot,uint count=1,byte location=0)
        =>new(Guid.NewGuid(),template,count,location,slot,new(template.Kind==LocalItemKind.Equipment?1U:0U,template.MaximumDurability),new byte[119].ToImmutableArray(),[]);
    private static LocalSocialParticipant Player(ushort id,LocalExpertJobState? job,long gold,params LocalItemAsset[] rows)
    {
        var owner=Guid.NewGuid();
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},ExpertJob=job};
        var character=new LocalCharacter(id,0,"Stall"+id,0,70,0,1,
            new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),38,0,400,300,0,0,Hash)
            {Gameplay=profile,Worn=rows.Where(row=>row.Location==3).ToImmutableArray()};
        var account=new LocalAccountSnapshot($"cloud:{id}",owner,1,LocalEntryPhase.TownReady,[character],character);
        return new(account,new(owner,1,id,1,[]){Gold=gold,Items=rows.ToImmutableArray()});
    }
    private static (LocalSocialParticipant Customer,LocalSocialParticipant Keeper,LocalExpertJobShopState Shop,Resources Catalog) Fixture(
        byte job,long customerGold,long keeperGold,params LocalItemAsset[] rows)
    {
        var customer=Player(11,null,customerGold,rows);
        var keeper=Player(12,new(job,1,0,300,job==1?ImmutableHashSet.Create(812U):ImmutableHashSet<uint>.Empty),keeperGold);
        var resources=new Resources();
        return(customer,keeper,LocalExpertJobShopRules.Open(keeper.Account,job,Fee,410,300,Guid.NewGuid(),resources),resources);
    }
    private static LocalExpertJobShopPlan Plan(LocalSocialParticipant customer,LocalSocialParticipant keeper,LocalExpertJobShopState shop,
        LocalExpertJobCommand request,Resources resources,long position=7)
        =>LocalExpertJobShopRules.Plan(customer,keeper,request,shop,resources,resources,resources,resources,17,At,position);
    private static void Placement()
    {
        var (_,keeper,shop,_)=Fixture(1,0,0);
        shop=shop with {X=463,Y=333};
        var firstStep=AtPosition(401,301);
        var first=shop.AdvancePlacement(firstStep);
        Check.True(first is not null && first.Current(firstStep));
        Check.True(first!.AdvancePlacement(AtPosition(400,301)) is null);
        Check.True(first.AdvancePlacement(AtPosition(402,334)) is null);
        Check.True(first.AdvancePlacement(AtPosition(402,302) with {Epoch=shop.Epoch+1}) is null);
        var deployed=first.AdvancePlacement(AtPosition(463,333));
        Check.True(deployed is not null && deployed.Current(AtPosition(463,333)));
        Check.True(deployed!.AdvancePlacement(AtPosition(462,333)) is null);
        Check.True(deployed.AdvancePlacement(AtPosition(464,334)) is null);

        LocalAccountSnapshot AtPosition(ushort x,ushort y)
        {
            var character=keeper.Account.Selected! with {X=x,Y=y};
            return keeper.Account with {Selected=character,Characters=[character]};
        }
    }

    private static void Disassemble()
    {
        var equipment=Item(Armor,9);var second=Item(Armor,10);
        var (customer,keeper,shop,resources)=Fixture(3,200,10,equipment,second);
        var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Disassemble,Owner:12){SourceSlots=[9]};
        var plan=Plan(customer,keeper,shop,request,resources);
        Check.Equal(150L,plan.Transfer.SenderNext.Assets!.Gold);
        Check.Equal(60L,plan.Transfer.RecipientNext.Assets!.Gold);
        Check.True(plan.Transfer.SenderNext.Character.Gameplay.ExpertJob is null);
        Check.Equal((ushort)297,plan.AfterState.Durability);
        Check.Equal(1U,plan.AfterState.Experience);
        Check.Equal((ushort)1,plan.Result.Successes);
        Check.Equal(7U,plan.Transfer.SenderNext.Assets.Items.Single(row=>row.Template.TemplateId==3037).Count);
        Check.True(!plan.Transfer.SenderNext.Assets.Items.Any(row=>row.InstanceId==equipment.InstanceId));
        Check.True(plan.Transfer.RecipientNext.Assets.Items.IsEmpty);
        Check.Equal(50L,plan.Fee);
        plan.Transfer.Proof.Validate(plan.Transfer,resources);
        var materialized=new Prepared(plan.Transfer);
        plan.Transfer.Proof.ValidateMaterialized(plan.Transfer,materialized);
        var bought=materialized.ProposedSender;
        var owner=materialized.ProposedRecipient;
        Check.Equal(1L,bought.Account.AssetRevision);
        Check.Equal(1L,bought.Assets!.AccountRevision);
        Check.Equal(0L,owner.Account.AssetRevision);
        var continued=Plan(bought,owner,shop,request with {Sequence=8,SourceSlots=[10]},resources,8);
        var originalStack=bought.Assets.Items.Single(row=>row.Template.TemplateId==3037);
        var merged=continued.Transfer.SenderNext.Assets!.Items.Single(row=>row.Template.TemplateId==3037);
        Check.Equal(14U,merged.Count);Check.Equal(originalStack.InstanceId,merged.InstanceId);
        var secondCommit=new Prepared(continued.Transfer);
        continued.Transfer.Proof.ValidateMaterialized(continued.Transfer,secondCommit);
        Check.Equal(2L,secondCommit.ProposedSender.Account.AssetRevision);
        Check.Equal(100L,secondCommit.ProposedSender.Assets!.Gold);
        Check.Equal(110L,secondCommit.ProposedRecipient.Assets!.Gold);
        var batched=Plan(customer,keeper,shop,request with {SourceSlots=[9,10]},resources);
        Check.Equal(100L,batched.Fee);Check.Equal((ushort)2,batched.Result.Successes);
        Check.True(LocalExpertJobShopRules.IsReplay(bought,request,7));
        Check.True(!LocalExpertJobShopRules.IsReplay(materialized.ProposedSender,request,65543));
        Check.Throws<InvalidDataException>(()=>Plan(materialized.ProposedSender,keeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>plan.Transfer.Proof.ValidateMaterialized(plan.Transfer,new Prepared(plan.Transfer,equipment.InstanceId)));
    }
    private static void Rejects()
    {
        var equipment=Item(Armor,9) with {Attributes=new(1,40,ExpiresAt:At+1)};
        var (customer,keeper,shop,resources)=Fixture(3,200,10,equipment);
        var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Disassemble,Owner:12){SourceSlots=[9]};
        var quote=Plan(customer,keeper,shop,request,resources).Transfer;
        var proof=(LocalExpertJobShopProof)quote.Proof;
        proof.RequireUnexpired(quote,At);
        Check.Throws<InvalidDataException>(()=>proof.RequireUnexpired(quote,At+1));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop with {Epoch=shop.Epoch+1},request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop with {Active=false},request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop with {Fee=10001},request,resources));
        Check.Equal((ushort)410,shop.X);Check.Equal((ushort)400,shop.AnchorX);
        var moved=keeper.Account.Selected! with {X=410};
        var movedKeeper=keeper with {Account=keeper.Account with {Selected=moved,Characters=[moved]}};
        Check.Throws<InvalidDataException>(()=>Plan(customer,movedKeeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer with {Assets=customer.Assets! with {Gold=49}},keeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer with {Assets=customer.Assets! with {Items=[equipment with {Attributes=equipment.Attributes with {Locked=true}}]}},keeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop,request with {SourceSlots=[9,9]},resources));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote with {Sender=customer with {Assets=customer.Assets! with {Items=[equipment with {InstanceId=Guid.NewGuid()}]}}},resources));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote with {RecipientNext=quote.RecipientNext with {Assets=quote.RecipientNext.Assets! with {Gold=61}}},resources));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote with {SenderNext=quote.SenderNext with {Character=quote.SenderNext.Character with
            {Gameplay=quote.SenderNext.Character.Gameplay with {ExpertJob=keeper.Account.Selected!.Gameplay.ExpertJob}}}},resources));
        Check.Equal(200L,customer.Assets!.Gold);
        Check.Equal(10L,keeper.Assets!.Gold);
        Check.Equal(equipment.InstanceId,customer.Assets.Items.Single().InstanceId);
    }
    private static void Enchant()
    {
        var target=Item(Armor,17,location:3);
        var card=Item(Card,121,2);
        var material=Item(Reagent,122,4);
        var (customer,keeper,shop,resources)=Fixture(1,200,10,target,card,material);
        var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Enchant,812,SourceSlot:121,TargetList:3,TargetSlot:17,Owner:12);
        var plan=Plan(customer,keeper,shop,request,resources);
        Check.Equal(150L,plan.Transfer.SenderNext.Assets!.Gold);
        Check.Equal(60L,plan.Transfer.RecipientNext.Assets!.Gold);
        Check.Equal((ushort)298,plan.AfterState.Durability);
        Check.Equal(1U,plan.AfterState.Experience);
        Check.True(plan.Transfer.SenderNext.Character.Gameplay.ExpertJob is null);
        Check.Equal(1U,plan.Transfer.SenderNext.Assets.Items.Single(row=>row.InstanceId==card.InstanceId).Count);
        Check.Equal(2U,plan.Transfer.SenderNext.Assets.Items.Single(row=>row.InstanceId==material.InstanceId).Count);
        var changed=plan.Transfer.SenderNext.Assets.Worn.Single();
        Check.Equal(target.InstanceId,changed.InstanceId);
        Check.Equal(Card.TemplateId,changed.Attributes.Enchantment);
        plan.Transfer.Proof.ValidateMaterialized(plan.Transfer,new Prepared(plan.Transfer));
        resources.Success=0;
        var failed=Plan(customer,keeper,shop,request,resources);
        Check.Equal((ushort)0,failed.Result.Successes);
        Check.Equal((ushort)1,failed.Result.Failures);
        Check.True(LocalItemRules.Same(target,failed.Transfer.SenderNext.Assets!.Worn.Single()));
        Check.Equal(150L,failed.Transfer.SenderNext.Assets.Gold);
        Check.Equal(1U,failed.Transfer.SenderNext.Assets.Items.Single(row=>row.InstanceId==card.InstanceId).Count);
        Check.Equal((ushort)298,failed.AfterState.Durability);
        Check.Equal(0U,failed.AfterState.Experience);
    }

    private static void EnchantCargo()
    {
        var context=new RouteContext(null!,null!,null!){Client110Bridge=true};
        foreach(byte location in new byte[]{2,LocalItemRules.ExtendedPersonalCargoLocation,12})
        foreach(byte success in new byte[]{0,100})
        {
            var material=Item(Reagent,0,success==0?2u:4u,location);
            var (customer,keeper,shop,resources)=Fixture(1,200,10,Item(Armor,9),Item(Card,121,2),material);
            var before=customer.Assets! with {PersonalCargoCapacity=8,ExtendedPersonalCargoCapacity=8,AccountCargoCapacity=8};
            resources.Success=success;
            var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Enchant,812,SourceSlot:121,TargetList:0,TargetSlot:9,Owner:12);
            var plan=Plan(customer with {Assets=before},keeper,shop,request,resources);
            plan.Transfer.Proof.Validate(plan.Transfer,resources);
            var after=plan.Transfer.SenderNext.Assets!;
            Check.Equal(material.Count-2,after.Items.SingleOrDefault(row=>row.InstanceId==material.InstanceId)?.Count??0);
            var packets=LocalExpertJobModule.EnchantAssetPackets(context,before,after,customer.Account,0,9).ToArray();
            Check.True(packets.Select(packet=>packet.Opcode).SequenceEqual(new ushort[]{14,Client110EntryPackets.CargoNoticeOpcode}));
            Check.Bytes(Client110AssetsSkillsModule.BuildCargoChangePacket110(before,after,location)!,packets[1].Body);
            Check.True(!LocalExpertJobModule.EnchantAssetPackets(context,after,after,customer.Account,0,9).Any());
        }
    }

    private sealed class Prepared : IPreparedLocalSocialTransferWrite
    {
        public Prepared(LocalSocialTransferPlan plan,Guid? assignedId=null)
        {
            ProposedSender=Materialize(plan.Sender,plan.SenderNext,assignedId);
            ProposedRecipient=Materialize(plan.Recipient,plan.RecipientNext,null);
        }
        public LocalSocialParticipant ProposedSender {get;}
        public LocalSocialParticipant ProposedRecipient {get;}
        public LocalCharacter ProposedSenderCharacter=>ProposedSender.Account.Selected!;
        public LocalCharacter ProposedRecipientCharacter=>ProposedRecipient.Account.Selected!;
        public void Commit()=>throw new NotSupportedException();
        public void Dispose(){}
        private static LocalSocialParticipant Materialize(LocalSocialParticipant old,LocalSocialCharacterChange change,Guid? assignedId)
        {
            var assets=change.Assets!;
            assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=assignedId??Guid.NewGuid()}:row))
                with {Revision=assets.Revision+1};
            var grants=LocalAssetMutations.Granted(old.Assets!,assets);
            assets=LocalReceiptChanges.MapNewReceipts(old.Assets!,assets,receipt=>receipt with {Revision=assets.Revision,Grants=grants});
            if(old.Assets!.Items.Where(LocalSharedMaterialRules.IsShared).Sum(row=>(long)row.Count)
                !=assets.Items.Where(LocalSharedMaterialRules.IsShared).Sum(row=>(long)row.Count))
                assets=assets with {AccountRevision=assets.AccountRevision+1};
            var character=change.Character with {Revision=assets.Revision,Weapon=assets.Equipped,Worn=assets.Worn};
            return new(old.Account with {Selected=character,Characters=[character],AssetRevision=assets.AccountRevision},assets);
        }
    }

    private sealed class Resources : ILocalExpertJobCatalog,ILocalItemTemplates,ILocalCommerceCatalog,ILocalEquipmentCraftCatalog,ILocalPlayerMailPolicy
    {
        public byte Success=100;
        public LocalExpertJobDefinition? FindJob(byte job)=>new(job,501,[new(1,20,20)],[],[],300,[new(1,100,300)],[],[])
            {MaximumShopFee=10000,EnchantDurabilityMinimumLevel=1,EnchantDurabilityReduction=2,MonsterCardExperience=[new(1,[Success],100,1,1)]};
        public LocalExpertJobRecipe? FindRecipe(uint id)=>id==812?new(id,1,1,0,813,1,[new(Reagent.TemplateId,2)]) {IsEnchant=true}:null;
        public LocalExpertJobRecipe? FindRecipe(byte job,uint index)=>null;
        public LocalExpertJobCard? FindCard(uint id)=>id==Card.TemplateId?new(id,0,1,813,812,[0]):null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machineLevel,uint saleGold,byte state,Random random,bool selfService=true)
            =>template==Armor.TemplateId?new([new(Stack.TemplateId,7)],3,1):null;
        public LocalItemTemplate? Get(uint template)=>template==Stack.TemplateId?Stack:null;
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>100;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>ImmutableDictionary<uint,uint>.Empty;
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new NotSupportedException();
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template)=>template==Armor.TemplateId?new(template,Hash,"coat",17,1,1,0):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template)=>template==813?new(813,Card.TemplateId,[0],["coat"],[],[],Hash,Hash):null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
            =>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>throw new NotSupportedException();
        public long GoldCarryLimit(byte level)=>100000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint template)=>null;
    }

    private static void Client110TrimAndClose1B()
    {
        static byte[] Pad(byte[] logical, ushort op)
        {
            int bs = Client110PacketCrypto.BlockSize(op);
            int padded = logical.Length == 0 ? bs : ((logical.Length + bs - 1) / bs) * bs;
            var buf = new byte[padded];
            logical.CopyTo(buf, 0);
            return buf;
        }

        // C235: U16(owner)+U8(0)+U8(2)+U16[2] = 8B
        byte[] c235 = Convert.FromHexString("3412000209000A00");
        Check.Bytes(c235, Client110PacketCodec.TrimKnownC2SPadding(1, 235, Pad(c235, 235)));
        byte[] c235One = Convert.FromHexString("341200010900");
        Check.Bytes(c235One, Client110PacketCodec.TrimKnownC2SPadding(1, 235, Pad(c235One, 235)));

        // C236/C239/C240/C603: 0B empty (also trims all-zero padded block)
        foreach (ushort emptyOp in new ushort[] { 236, 239, 240, 603 })
        {
            Check.Bytes([], Client110PacketCodec.TrimKnownC2SPadding(1, emptyOp, []));
            Check.Bytes([], Client110PacketCodec.TrimKnownC2SPadding(1, emptyOp, new byte[Client110PacketCrypto.BlockSize(emptyOp) - 1]));
        }

        // C238: 8B -> padded to 16B
        byte[] c238 = Convert.FromHexString("785634120200FFFF");
        Check.Bytes(c238, Client110PacketCodec.TrimKnownC2SPadding(1, 238, Pad(c238, 238)));

        // C408: 6B -> padded to 16B
        byte[] c408 = Convert.FromHexString("024100000900");
        Check.Bytes(c408, Client110PacketCodec.TrimKnownC2SPadding(1, 408, Pad(c408, 408)));

        // C590: 16B exact
        byte[] c590 = Convert.FromHexString("000100000001320000009A012C010000");
        Check.Bytes(c590, Client110PacketCodec.TrimKnownC2SPadding(1, 590, Pad(c590, 590)));

        // C591: 2B -> padded to 16B
        byte[] c591 = Convert.FromHexString("0C00");
        Check.Bytes(c591, Client110PacketCodec.TrimKnownC2SPadding(1, 591, Pad(c591, 591)));

        // C592: 110CN writes 1B U8 flag -> padded to 16B
        byte[] c592 = [0x00];
        byte[] trimmed592 = Client110PacketCodec.TrimKnownC2SPadding(1, 592, Pad(c592, 592));
        Check.Bytes(c592, trimmed592);
        LocalExpertJobShopPackets.ReadClose(trimmed592, allowClient110Flag: true);
        LocalExpertJobShopPackets.ReadClose([], allowClient110Flag: true);
        Check.Throws<ProtocolException>(() => LocalExpertJobShopPackets.ReadClose([0], allowClient110Flag: false));

        // C593: 13B -> padded to 16B (bs=8B)
        byte[] c593 = Convert.FromHexString("110099D198000200090000E900");
        Check.Bytes(c593, Client110PacketCodec.TrimKnownC2SPadding(1, 593, Pad(c593, 593)));
    }

    private sealed record Boot110Outcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Boot110";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets, new LocalChannelState(LocalChannelKind.Town) { Ready = true }];
    }

    private sealed class InMemoryExpertShopStore110 : ILocalAssetsStore, ILocalSocialTransferStore
    {
        private readonly Dictionary<ushort, LocalSocialParticipant> _byChar = [];
        public void Put(LocalSocialParticipant p) => _byChar[p.Account.Selected!.Id] = p;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(_byChar[expected.Selected!.Id].Assets!);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, expected.Selected!, next, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareExpertJobAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalExpertJobPlan plan, CancellationToken token)
            => PrepareGameplayChangeAsync(account, before, plan.Character, plan.Assets, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var all = LocalItemRules.All(next);
            var materialized = LocalItemRules.WithItems(next, all.Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r))
                with { Revision = before.Revision + 1 };
            var grants = LocalAssetMutations.Granted(before, materialized);
            materialized = LocalReceiptChanges.MapNewReceipts(before, materialized, receipt => receipt with { Revision = materialized.Revision, Grants = grants });
            var updatedChar = nextCharacter with { Revision = materialized.Revision, Weapon = materialized.Equipped, Worn = materialized.Worn };
            var updatedAcc = expected with { Selected = updatedChar, Characters = [updatedChar], AssetRevision = materialized.AccountRevision };
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new AssetWrite(this, updatedAcc, materialized));
        }
        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token) => Task.FromResult<LocalSocialCharacter?>(null);
        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(_byChar[expected.Selected!.Id]);
        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
            => ValueTask.FromResult<IPreparedLocalSocialTransferWrite>(new TransferWrite(this, plan));

        private sealed class AssetWrite(InMemoryExpertShopStore110 store, LocalAccountSnapshot acc, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => store.Put(new(acc, assets));
            public void Dispose() { }
        }
        private sealed class TransferWrite(InMemoryExpertShopStore110 store, LocalSocialTransferPlan plan) : IPreparedLocalSocialTransferWrite
        {
            private readonly Prepared _inner = new(plan);
            public LocalSocialParticipant ProposedSender => _inner.ProposedSender;
            public LocalSocialParticipant ProposedRecipient => _inner.ProposedRecipient;
            public LocalCharacter ProposedSenderCharacter => _inner.ProposedSenderCharacter;
            public LocalCharacter ProposedRecipientCharacter => _inner.ProposedRecipientCharacter;
            public void Commit()
            {
                store.Put(_inner.ProposedSender);
                store.Put(_inner.ProposedRecipient);
            }
            public void Dispose() { }
        }
    }

    private sealed class Craft110Resources : ILocalExpertJobCatalog, ILocalItemTemplates, ILocalCommerceCatalog, ILocalEquipmentCraftCatalog
    {
        public static readonly LocalItemTemplate RecipeBook = Stack with { TemplateId = 9001 };
        public static readonly LocalItemTemplate CraftMat = Stack with { TemplateId = 9002 };
        public static readonly LocalItemTemplate CraftOut = Stack with { TemplateId = 9003 };
        public LocalExpertJobDefinition? FindJob(byte job) => new(job, 501, [new(1, 100, 20)], [], [], 300, [new(1, 100, 300)], [], [])
        {
            MaximumShopFee = 10000,
            CompoundRates = [new(0, 100, 10, 10)]
        };
        public LocalExpertJobRecipe? FindRecipe(uint id) => id == RecipeBook.TemplateId
            ? new(id, 2, 1, 0, CraftOut.TemplateId, 1, [new(CraftMat.TemplateId, 2)]) : null;
        public LocalExpertJobRecipe? FindRecipe(byte job, uint index) => null;
        public LocalExpertJobCard? FindCard(uint id) => null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template, byte machineLevel, uint saleGold, byte state, Random random, bool selfService = true)
            => template == Armor.TemplateId ? new([new(Stack.TemplateId, 7)], 3, 1) : null;
        public LocalItemTemplate? Get(uint template) => template switch
        {
            3037 => Stack,
            9001 => RecipeBook,
            9002 => CraftMat,
            9003 => CraftOut,
            _ => null
        };
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotSupportedException();
        public uint SalePrice(uint template) => 100;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) => throw new NotSupportedException();
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template) => null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel, LocalEquipmentCraftMethod method) => throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel) => throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character, LocalEquipmentCraftCommand command) => throw new NotSupportedException();
    }

    private sealed record Move110Outcome(LocalAccountSnapshot Account) : IModuleOutcome
    {
        public string Status => "LocalEntryMotionSaved";
        public ImmutableArray<IModuleState> StateChanges => [Account];
    }

    private sealed class Move110Handler(InMemoryExpertShopStore110 store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort x = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(0, 2));
            ushort y = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(2, 2));
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var moved = account.Selected! with { X = x, Y = y };
            var nextAccount = account with { Selected = moved, Characters = [moved] };
            var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            store.Put(new(nextAccount, assets));
            var effect = new CommandEffect("LocalEntryMotionSaved", new Move110Outcome(nextAccount));
            await context.Session.SubmitAsync(new DirectEffectCommand110(effect), token);
            return new("LocalEntryMotionSaved");
        }
    }

    private sealed record DirectEffectCommand110(CommandEffect Effect) : SessionCommand;

    private sealed class BootAndExec110(InMemoryExpertShopStore110 store, LocalSocialParticipant initial, ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is DirectEffectCommand110 direct)
                return ValueTask.FromResult(direct.Effect);
            if (command is ObserveFrameCommand)
            {
                var boundAcc = initial.Account with { OwnerGuid = context.SessionId };
                var boundAssets = initial.Assets! with { Owner = context.SessionId };
                store.Put(new(boundAcc, boundAssets));
                return ValueTask.FromResult(new CommandEffect("Boot110", new Boot110Outcome(boundAcc, boundAssets)));
            }
            return inner.ExecuteAsync(command, context, token);
        }
    }

    private static LocalSocialParticipant Player110(ushort id, LocalExpertJobState? job, long gold, params LocalItemAsset[] rows)
    {
        var baseP = Player(id, job, gold, rows);
        var fullStats = new LocalCharacterStats(
            new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats.Values.SetItem("inventory_limit", 100000));
        var updatedChar = baseP.Account.Selected! with { Stats = fullStats };
        return baseP with { Account = baseP.Account with { Selected = updatedChar, Characters = [updatedChar] } };
    }

    private static async Task Client110ExpertJobAndShopEndToEnd()
    {
        var store = new InMemoryExpertShopStore110();
        var resources = new Craft110Resources();

        // 1. 炼金术师 (job=2) 验证 C44 学配方 + C238 制作均输出 188B N14 + N205（绝不发 153B）
        var alchemistBook = Item(Craft110Resources.RecipeBook, 121, 2);
        var alchemistMat = Item(Craft110Resources.CraftMat, 122, 6);
        var alchemistInit = Player110(21, new(2, 1, 0, 0, ImmutableHashSet<uint>.Empty), 5000, alchemistBook, alchemistMat);
        store.Put(alchemistInit);

        ICommandExecutor alchExec = new BootAndExec110(store, alchemistInit,
            new LocalExpertJobExecutor(store, resources, resources, resources, resources, new FoundationExecutor(),
                () => DateTimeOffset.FromUnixTimeSeconds(At)));
        await using var alchSession = new GameSession(16, alchExec);
        await alchSession.SubmitAsync(new ObserveFrameCommand("Boot110"));

        var alchSent = new List<WirePacket>();
        var alchCtx = new RouteContext(alchSession, (raw, _) =>
        {
            alchSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            NativeRequestIsNew = true
        };
        var festHandlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty, null, () => DateTimeOffset.FromUnixTimeSeconds(At), expertJobs: resources);
        var expertRoutes = LocalExpertJobModule.CommandRoutes(resources).ToDictionary(k => k.Key.Opcode, v => v.Value);

        // C44 学习配方书
        byte[] c44 = new PacketWriter(15).U16(121).U8(0).U32(0x11223344).U32(Craft110Resources.RecipeBook.TemplateId).U32(0).Bytes();
        await festHandlers[44].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 44, 1, c44), TransportKind.Game, PacketDirection.ClientToServer), alchCtx, default);
        Check.Equal((byte)1, alchSent.Single(p => p.Class == 1 && p.Opcode == 44).Body[0]);
        Check.Equal(1, alchSent.Count(p => p.Class == 0 && p.Opcode == 205));
        var learnN14 = alchSent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal(0, (learnN14.Body.Length - 3) % Client110AssetsPackets.ItemRowBytes);
        Check.True(alchSent.All(p => !(p.Class == 0 && p.Opcode == 13 && (p.Body.Length - 5) % Client110AssetsPackets.ItemRowBytes != 0)));

        // C238 制作 1 次
        alchSent.Clear();
        byte[] c238 = new PacketWriter(8).U32(Craft110Resources.RecipeBook.TemplateId).U16(1).U16(unchecked((ushort)(short)-1)).Bytes();
        await expertRoutes[238].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 238, 2, c238), TransportKind.Game, PacketDirection.ClientToServer), alchCtx, default);
        Check.Equal((byte)1, alchSent.Single(p => p.Class == 1 && p.Opcode == 238).Body[0]);
        Check.Equal(1, alchSent.Count(p => p.Class == 0 && p.Opcode == 205));
        var craftN14 = alchSent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal(0, (craftN14.Body.Length - 3) % Client110AssetsPackets.ItemRowBytes);

        // 2. 双人 110CN 城镇摆摊：分解师开摊(C590) -> 广播(N525) -> 顾客进摊(C591) -> 分解(C235 双方收 188B N14) -> 110CN 1B 收摊(C592) -> 广播(N526)
        var buyerEquip = Item(Armor, 9);
        var buyerInit = Player110(31, null, 200, buyerEquip);
        var keeperInit = Player110(32, new(3, 1, 0, 300, ImmutableHashSet<uint>.Empty), 10);
        store.Put(buyerInit);
        store.Put(keeperInit);

        await using var buyerSession = new GameSession(16, new BootAndExec110(store, buyerInit, new FoundationExecutor()));
        await using var keeperSession = new GameSession(16, new BootAndExec110(store, keeperInit, new FoundationExecutor()));
        await buyerSession.SubmitAsync(new ObserveFrameCommand("Boot110"));
        await keeperSession.SubmitAsync(new ObserveFrameCommand("Boot110"));

        var buyerSent = new List<WirePacket>();
        var keeperSent = new List<WirePacket>();
        RouteContext[] peers = [];
        RouteContext buyerCtx = new(buyerSession, (raw, _) => { buyerSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            NativeRequestIsNew = true,
            NativeRequestPosition = 12,
            OnlinePeers = () => peers,
            TrySendProjection = (frames, current, sent) =>
            {
                if (!current()) return false;
                foreach (var f in frames) buyerSent.Add(PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient));
                sent();
                return true;
            }
        };
        RouteContext keeperCtx = new(keeperSession, (raw, _) => { keeperSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            NativeRequestIsNew = true,
            OnlinePeers = () => peers
        };
        peers = [buyerCtx, keeperCtx];

        var shopModule = new LocalExpertJobShopModule(store, resources, resources, resources, resources);
        var baseRoutes = LocalExpertJobModule.CommandRoutes(resources).Concat([
            new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 623), new Move110Handler(store))
        ]);
        var shopRoutes = shopModule.Routes(baseRoutes).ToDictionary(k => k.Key.Opcode, v => v.Value);
        var projection = new LocalExpertJobShopProjection(shopModule);

        // C590 开分解摊（从初始位置 (400,300) 摆到目标落点 (410,300)）
        byte[] c590 = new PacketWriter(16).U8(0).U32(1).U8(1).U32(Fee).U16(410).U16(300).U16(0).Bytes();
        await shopRoutes[590].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 590, 10, c590), TransportKind.Game, PacketDirection.ClientToServer), keeperCtx, default);
        Check.Equal((byte)1, keeperSent.Single(p => p.Class == 1 && p.Opcode == 590).Body[0]);
        Check.Equal(1, keeperSent.Count(p => p.Class == 0 && p.Opcode == 525));

        // 模拟客户端自动走到分解机落位坐标 (405,300) -> (410,300)：不得触发 N526 关摊
        keeperSent.Clear();
        await shopRoutes[623].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 623, 101, new PacketWriter(4).U16(405).U16(300).Bytes()), TransportKind.Game, PacketDirection.ClientToServer), keeperCtx, default);
        await shopRoutes[623].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 623, 102, new PacketWriter(4).U16(410).U16(300).Bytes()), TransportKind.Game, PacketDirection.ClientToServer), keeperCtx, default);
        Check.Equal(0, keeperSent.Count(p => p.Class == 0 && p.Opcode == 526));
        Check.True(keeperSession.Snapshot.Get<LocalExpertJobShopState>() is { Active: true, AnchorX: 410, AnchorY: 300 });

        // 城镇围观广播 N525
        projection.RefreshAll(() => peers);
        Check.Equal(1, buyerSent.Count(p => p.Class == 0 && p.Opcode == 525));

        // 顾客 C591 进摊
        buyerSent.Clear();
        await shopRoutes[591].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 591, 11, new PacketWriter(2).U16(32).Bytes()), TransportKind.Game, PacketDirection.ClientToServer), buyerCtx, default);
        Check.Equal((byte)1, buyerSent.Single(p => p.Class == 1 && p.Opcode == 591).Body[0]);

        // 顾客 C235 摊位分解
        buyerSent.Clear();
        keeperSent.Clear();
        byte[] c235 = new PacketWriter(6).U16(32).U8(0).U8(1).U16(9).Bytes();
        var r235 = await shopRoutes[235].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 235, 12, c235), TransportKind.Game, PacketDirection.ClientToServer), buyerCtx, default);
        Check.True(r235.Outcome == "LocalExpertJobShopServed", $"C235 failed: {r235.Outcome} / {r235.Detail}");
        Check.Equal((byte)1, buyerSent.Single(p => p.Class == 1 && p.Opcode == 235).Body[0]);
        var buyerN14 = buyerSent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal(0, (buyerN14.Body.Length - 3) % Client110AssetsPackets.ItemRowBytes);
        Check.Equal(0, buyerSent.Count(p => p.Class == 0 && p.Opcode == 13));
        Check.Equal(1, keeperSent.Count(p => p.Class == 0 && p.Opcode == 203));
        Check.Equal(1, keeperSent.Count(p => p.Class == 0 && p.Opcode == 531));
        var keeperN14 = keeperSent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal(0, (keeperN14.Body.Length - 3) % Client110AssetsPackets.ItemRowBytes);

        // 摊主发 110CN 1B C592([0]) 收摊
        buyerSent.Clear();
        keeperSent.Clear();
        await shopRoutes[592].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 592, 13, [0x00]), TransportKind.Game, PacketDirection.ClientToServer), keeperCtx, default);
        Check.Equal(1, keeperSent.Count(p => p.Class == 0 && p.Opcode == 526));
        projection.RefreshAll(() => peers);
        Check.Equal(1, buyerSent.Count(p => p.Class == 0 && p.Opcode == 526));

        // 再次开分解摊并落位后，若继续走离目标点 (411,300) 应正常触发 N526 收摊
        keeperSent.Clear();
        await shopRoutes[590].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 590, 14, c590), TransportKind.Game, PacketDirection.ClientToServer), keeperCtx, default);
        Check.Equal((byte)1, keeperSent.Single(p => p.Class == 1 && p.Opcode == 590).Body[0]);
        keeperSent.Clear();
        await shopRoutes[623].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 623, 103, new PacketWriter(4).U16(411).U16(300).Bytes()), TransportKind.Game, PacketDirection.ClientToServer), keeperCtx, default);
        Check.Equal(1, keeperSent.Count(p => p.Class == 0 && p.Opcode == 526));
        Check.True(keeperSession.Snapshot.Get<LocalExpertJobShopState>() is { Active: false });
    }
}
