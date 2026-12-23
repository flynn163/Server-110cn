using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private sealed class SaleBootstrap : ICommandExecutor,ILocalItemTemplates
    {
        public QuestCinematicTests.Fixture Fixture=null!;
        public ICommandExecutor Commerce=null!;
        public LocalItemTemplate Get(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64));
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SeedSale"}
                ?ValueTask.FromResult(new CommandEffect("SeedSale",new LocalSocialOutcome("Seeded",[Fixture.Account,Fixture.Assets,Fixture.Replay])))
                :Commerce.ExecuteAsync(command,context,token);
    }

    private static Task ReturnCapacity(ushort expansion,bool full,ushort originalSlot=153)
    {
        var original=LocalPlayerTradeTests.Item(6,originalSlot);
        var open=LocalPlayerTradeTests.Item(4,121);
        var owner=LocalPlayerTradeTests.Participant(1,"buyer",500,original,open);
        var before=owner.Assets! with {BagExpansion=expansion};
        if(full)before=before with {Items=Enumerable.Range(121,32)
            .Select(s=>LocalPlayerTradeTests.Item(100,(ushort)s)).Append(original).ToImmutableArray()};
        LocalAssetsRules.Validate(before,owner.Account);
        var entry=new Client110RepurchaseEntry(1,2,50,original with {Count=2,Slot=121});
        if(full)
        {
            Check.Throws<InvalidDataException>(()=>Client110RepurchaseLedger.PlanReturn(owner.Account,before,entry));
            Check.Equal(500L,before.Gold);
            Check.True(LocalItemRules.Same(original,before.Items.Single(x=>x.InstanceId==original.InstanceId)));
            return Task.CompletedTask;
        }
        var next=Client110RepurchaseLedger.PlanReturn(owner.Account,before,entry);
        var target=expansion==0&&originalSlot==153?open:original;
        var other=target==original?open:original;
        Check.Equal(450L,next.Gold);
        Check.True(LocalItemRules.Same(target with {Count=target.Count+2},next.Items.Single(x=>x.InstanceId==target.InstanceId)));
        Check.True(LocalItemRules.Same(other,next.Items.Single(x=>x.InstanceId==other.InstanceId)));
        Client110RepurchaseLedger.ValidateReturn(before,next,[new(target.InstanceId,110,0,target.Slot,2)],entry);
        return Task.CompletedTask;
    }
    private static Task ReturnProof()
    {
        var stack=LocalPlayerTradeTests.Item(6,153);
        var before=LocalPlayerTradeTests.Participant(1,"buyer",500,stack).Assets! with {BagExpansion=0};
        var entry=new Client110RepurchaseEntry(1,2,50,stack with {Count=2,Slot=121});
        var proposed=before with {Gold=450,Items=[stack with {Count=8}]};
        var grant=new LocalAssetGrantResult(stack.InstanceId,110,0,153,2);
        Client110RepurchaseLedger.ValidateReturn(before with {BagExpansion=8},proposed with {BagExpansion=8},[grant],entry);
        Check.Throws<InvalidDataException>(()=>Client110RepurchaseLedger.ValidateReturn(before,proposed,[grant],entry));
        Check.Throws<InvalidDataException>(()=>Client110RepurchaseLedger.ValidateReturn(before,proposed,[grant with {Slot=121}],entry));
        return Task.CompletedTask;
    }
    internal enum SaleLayout { Ordinary,Partial,Split,Weapon }
    internal static async Task RepurchaseFlow(bool mysql,bool failure,bool single=false,SaleLayout layout=SaleLayout.Ordinary,bool sortLock=false)
    {
        var bootstrap=new SaleBootstrap();
        await using var session=new GameSession(8,bootstrap);
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql(session.Id)
            :await QuestCinematicTests.Fixture.Create("repurchase",session.Id);
        await f.Position(38,0,100,100);
        bool weapon=layout==SaleLayout.Weapon;
        var catalog=CommerceTests.FixtureCatalog(equipment:weapon,budgetPolicy:ResourceBudgetPolicy.Client110,change:(texts,indices)=>
        {
            ((Dictionary<long,string>)indices["stackable"])[11]="stackable/material.stk";
            texts["stackable/material.stk"]="[stackable type]\n`[material]` 0\n[value]\n400\n";
            if(single)texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("[value]\n10\n","[value]\n1000\n");
        });
        byte[] raw=new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),5);
        ImmutableArray<LocalAssetGrant> seed=[new(bootstrap.Get(10),5,new(0,0),raw.ToImmutableArray()),new(bootstrap.Get(11),1,new(0,0))];
        if(layout is SaleLayout.Partial or SaleLayout.Split)seed=[new(bootstrap.Get(10),1005,new(0,0),raw.ToImmutableArray())];
        if(weapon)
        {
            raw[10]=4;
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),12345);
            seed=[new(new CommerceIntegrationTests.Items().Get(20)!,1,new(123456,45,Reinforcement:4,Enchantment:12345),raw.ToImmutableArray())];
        }
        var seeded=LocalAssetMutations.PlanPurchase(f.Account,f.Assets,[],seed,new(Gold:1000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        if(layout is SaleLayout.Partial or SaleLayout.Split)
        {
            var full=f.Assets.Items.Single(i=>i.Count==1000);
            var partial=LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(full.InstanceId,1,full)],[],new());
            using var trim=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,partial,default);
            trim.Commit();f.Account=trim.ProposedAccount;f.Assets=trim.ProposedAssets;
        }
        long original=f.Assets.Gold;
        bootstrap.Fixture=f;
        bootstrap.Commerce=new LocalCommerceExecutor(f.AssetsStore,catalog,bootstrap,new FoundationExecutor());
        if(sortLock)bootstrap.Commerce=new LocalAssetsExecutor(f.AssetsStore,bootstrap.Commerce);
        await session.SubmitAsync(new ObserveFrameCommand("SeedSale"));
        var handlers=Client110QuestsCommerceModule.BuildCommandHandlers(f.Catalog);
        var sequence=new NativeRequestSequence();
        var sent=new List<WirePacket>();
        async Task<byte[]> Send(ushort opcode,ushort seq,byte[] body)
        {
            sent.Clear();
            var position=sequence.Observe(seq);
            var route=new RouteContext(session,(bytes,_)=>
            {
                sent.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){NativeRequestPosition=position,NativeRequestIsNew=sequence.IsNew,Client110Bridge=true};
            await handlers[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,seq,false,body,[]),route,default);
            f.Sync(session);
            return sent.Single(p=>p.Class==1&&p.Opcode==opcode&&p.Sequence==seq).Body;
        }
        byte[] List()=>sent.Single(p=>p.Class==0&&p.Opcode==292).Body;
        byte[] Buyback(uint npc=1)=>new PacketWriter(5).U8(0).U32(npc).Bytes();
        if(layout!=SaleLayout.Ordinary)
        {
            var source=LocalItemRules.All(f.Assets).Single(i=>i.Count==(weapon?1u:5u));
            uint count=layout==SaleLayout.Partial?2u:source.Count;
            if(sortLock)
            {
                var result=await session.SubmitAsync(new LocalClient110BagSortLockCommand(0,source.Slot,true));
                Check.True(result.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.Projected});
                f.Sync(session);
                var locked=LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==source.InstanceId);
                Check.Equal((byte)1,locked.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);
                var ledger=Client110RepurchaseLedger.Current(session.Snapshot,f.Account);
                var saleInput=new LocalSellCommand(40,0,2,[new(0,source.Slot,count)]);
                Check.True(ledger.Add(f.Account,saleInput,locked with {Attributes=locked.Attributes with {Locked=true}},count,1).Entries.IsEmpty);
                Check.True(ledger.Add(f.Account,saleInput,locked with
                    {Raw119=locked.Raw119.SetItem(LocalInventorySortRules.Client110BagSortLockOffset,2)},count,1).Entries.IsEmpty);
            }
            var line=new PacketWriter(20).U32(0).U32(2).U8(1).U8(0).U16(source.Slot).U32(count).U32((source.Slot+count)*2).Bytes();
            Check.Equal((byte)1,(await Send(22,40,line))[0]);
            Check.Equal(original+(long)catalog.SalePrice(source)*count,f.Assets.Gold);
            if(sortLock)Check.Equal((byte)1,List()[0]);
            if(!weapon)Check.Equal(count,BinaryPrimitives.ReadUInt32LittleEndian(List().AsSpan(11)));
            ushort returnSeq=41;
            if(layout==SaleLayout.Split)
            {
                async Task ChangeBag(LocalAssetsSnapshot next)
                {
                    using var change=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
                    change.Commit();f.Account=change.ProposedAccount;f.Assets=change.ProposedAssets;
                    await session.SubmitAsync(new ObserveFrameCommand("SeedSale"));
                }
                var filler=bootstrap.Get(11) with {NativeStackLimit=1};
                var slots=LocalItemQuickSlots.AcquisitionSlots(filler,f.Assets).Count(n=>f.Assets.Items.All(i=>i.Location!=0||i.Slot!=n));
                await ChangeBag(LocalAssetMutations.PlanPurchase(f.Account,f.Assets,[],[new(filler,(uint)slots,new(0,0))],new()));
                long soldRevision=f.Assets.Revision;
                Check.Bytes(Client110CommercePackets.RepurchaseRejected(4),await Send(310,returnSeq++,Buyback()));
                var unchanged=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
                Check.Equal(soldRevision,unchanged.Revision);
                Check.Equal(original+10,unchanged.Gold);
                Check.Equal(999u,unchanged.Items.Single(i=>i.Template.TemplateId==10).Count);
                var free=unchanged.Items.First(i=>i.Template.TemplateId==11&&i.Slot>=65);
                await ChangeBag(LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(free.InstanceId,1,free)],[],new()));
            }
            var response=await Send(310,returnSeq,Buyback());
            Check.Equal((byte)1,response[0]);
            var slot=BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(1));
            Check.Bytes(Client110AssetsSkillsModule.OrdinaryBagPacket110(f.Assets),sent.Single(p=>p.Opcode==13).Body);
            Check.Bytes([0],List());
            long committed=f.Assets.Revision;
            Check.Bytes(response,await Send(310,returnSeq,Buyback()));
            Check.Equal(committed,f.Assets.Revision);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(original,f.Assets.Gold);
            if(weapon)
            {
                var returnedWeapon=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==20);
                Check.True(source.InstanceId!=returnedWeapon.InstanceId);
                Check.True(LocalItemRules.Same(source with {Slot=slot,InstanceId=returnedWeapon.InstanceId},returnedWeapon));
            }
            else
            {
                var stacks=f.Assets.Items.Where(i=>i.Template.TemplateId==10).OrderBy(i=>i.Slot).ToArray();
                Check.Equal(2,stacks.Length);
                Check.Equal(layout==SaleLayout.Partial?source.Slot:stacks[0].Slot,slot);
                Check.Equal(layout==SaleLayout.Partial?999u:1000u,stacks[0].Count);
                Check.Equal(layout==SaleLayout.Partial?5u:4u,stacks[1].Count);
                Check.Equal(layout==SaleLayout.Partial,source.InstanceId==stacks[1].InstanceId);
                if(sortLock)Check.Equal((byte)1,stacks[1].Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);
            }
            return;
        }
        var first=f.Assets.Items.Single(i=>i.Template.TemplateId==10);
        var second=f.Assets.Items.Single(i=>i.Template.TemplateId==11);
        var sale=new PacketWriter(31).U32(1).U32(2).U8(2)
            .U8(0).U16(first.Slot).U32(2).U32((first.Slot+2u)*2)
            .U8(0).U16(second.Slot).U32(1).U32((second.Slot+1u)*2).Bytes();
        if(single){sale=sale[..20];sale[8]=1;}
        var soldAck=await Send(22,40,sale);
        Check.Equal((byte)1,soldAck[0]);
        Check.Equal(original+(single?400:84),f.Assets.Gold);
        Check.Equal((uint)f.Assets.Gold,BinaryPrimitives.ReadUInt32LittleEndian(soldAck.AsSpan(1)));
        Check.Bytes(Client110AssetsSkillsModule.OrdinaryBagPacket110(f.Assets),sent.Single(p=>p.Opcode==13).Body);
        Check.Equal(single?(byte)1:(byte)2,List()[0]);
        Check.Equal(1+List()[0]*Client110CommercePackets.RepurchaseEntryBytes,List().Length);
        Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(List().AsSpan(7)));
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(List().AsSpan(11)));
        if(failure)
        {
            var sold=f.Account;
            f.Account=sold with {Selected=sold.Selected! with {Id=(ushort)(sold.Selected.Id+1)}};
            await session.SubmitAsync(new ObserveFrameCommand("SeedSale"));
            Check.Equal((byte)0,(await Send(310,41,Buyback()))[0]);
            f.Account=sold;
            await session.SubmitAsync(new ObserveFrameCommand("SeedSale"));
            Check.Equal((byte)0,(await Send(310,42,Buyback(99)))[0]);
            f.Sql("CREATE TRIGGER reject_return BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'repurchase rollback'); END;");
            try{Check.Equal((byte)0,(await Send(310,43,Buyback()))[0]);}
            finally{f.Sql("DROP TRIGGER reject_return");}
            Check.Equal(original+84,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Gold);
        }
        else
        {
            var list=List();
            Check.Equal(single?400u:4u,BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(1)));
            if(!single)Check.Equal(80u,BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(1+Client110CommercePackets.RepurchaseEntryBytes)));
        }
        ushort seq=failure?(ushort)44:(ushort)41;
        var ack=await Send(310,seq,Buyback());
        Check.Equal((byte)1,ack[0]);
        Check.Equal(3,ack.Length);
        Check.Equal(original+(single?0:80),f.Assets.Gold);
        var returned=f.Assets.Items.Single(i=>i.Template.TemplateId==10);
        Check.Equal(first.InstanceId,returned.InstanceId);
        Check.Equal(5u,returned.Count);
        Check.Equal(returned.Slot,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(1)));
        Check.Equal(single?(byte)0:(byte)1,List()[0]);
        Check.Bytes(Client110AssetsSkillsModule.OrdinaryBagPacket110(f.Assets),sent.Single(p=>p.Opcode==13).Body);
        long revision=f.Assets.Revision;
        Check.Bytes(ack,await Send(310,seq,Buyback()));
        Check.Equal(revision,f.Assets.Revision);
        if(!single)
        {
            Check.Equal((byte)1,List()[0]);
            Check.Equal((byte)1,(await Send(310,++seq,Buyback()))[0]);
        }
        Check.Bytes([0],List());
        Check.Equal((byte)0,(await Send(310,(ushort)(seq-1),Buyback()))[0]);
        Check.Bytes(Client110CommercePackets.RepurchaseRejected(3),await Send(310,++seq,Buyback()));
        Check.Bytes(Client110CommercePackets.RepurchaseRejected(0),await Send(310,++seq,new byte[4]));
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(original,f.Assets.Gold);
        Check.Equal(5u,f.Assets.Items.Single(i=>i.Template.TemplateId==10).Count);
        var restored=f.Assets.Items.Single(i=>i.Template.TemplateId==11);
        Check.True(restored.InstanceId!=Guid.Empty&&(single?restored.InstanceId==second.InstanceId:restored.InstanceId!=second.InstanceId)&&restored.Count==1);
    }
}
