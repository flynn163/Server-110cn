using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;
internal static class LocalExpertJobDisassemblyOperationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert disassembly freezes exact source machine products and only shared souls from commerce",()=>Run(Products));
        yield return("Expert disassembly refunds exactly one MistGear part on personal and stall machines",()=>Run(MistGear));
        yield return("Expert disassembly rejects restricted locked expired modified sources and insufficient durability",()=>Run(Guards));
        yield return("110CN B93 craft personal and stall disassembly require an open equipment slot",()=>Run(EquipmentSlot));
    }
    private static Task Run(Action work){work();return Task.CompletedTask;}
    private static (LocalAssetsSnapshot Assets,LocalExpertJobState State,LocalItemAsset Item) Fixture()
    {
        var template=new LocalItemTemplate(700,LocalItemKind.Equipment,9,64,17,1,40,1,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var item=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(0,40),new byte[119].ToImmutableArray(),[]);
        return(new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[item]},new(3,1,0,300,ImmutableHashSet<uint>.Empty),item);
    }
    private sealed class Expert:ILocalExpertJobCatalog
    {
        public uint ObservedSaleGold;public byte ObservedMachine;
        public LocalExpertJobDefinition? FindJob(byte job)=>null;
        public LocalExpertJobRecipe? FindRecipe(uint id)=>null;
        public LocalExpertJobRecipe? FindRecipe(byte job,uint index)=>null;
        public LocalExpertJobCard? FindCard(uint id)=>null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machine,uint gold,byte state,Random random,bool selfService=true)
        {ObservedSaleGold=gold;ObservedMachine=machine;return new([new(3037,7),new(3033,12)],3,1);}
    }
    private sealed class Commerce:ILocalCommerceCatalog
    {
        public bool Reject;
        public uint? PartCount;
        public LocalProfessionalDisassemblyQuote QuoteProfessionalDisassembly(uint template,Random? random=null)
            => PartCount is {} count
                ? new(true,new Dictionary<uint,uint>{{LocalMistGearRules.MistGearPartTemplateId,count},{3037,2}})
                : new(false,DisassemblyRewards(template,random));
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>1000;
        public uint SalePrice(LocalItemAsset asset)=>0; // A broken instance can sell for zero; profession output uses the resource base.
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)
        {if(Reject)throw new InvalidDataException("independent disassembly unsupported");return new Dictionary<uint,uint>{{3037,999},{3166,999},{10100116,2}};}
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new NotSupportedException();
    }
    private static void Products()
    {
        var(a,s,item)=Fixture();var expert=new Expert();var commerce=new Commerce();
        var plan=LocalExpertJobDisassemblyOperations.Plan(a,s,9,expert,commerce,new Random(1),100);
        Check.Equal(item.InstanceId,plan.Debit.InstanceId);Check.Equal(1u,plan.Debit.Count);Check.Equal(item,plan.Debit.Expected!);
        Check.Equal(7u,plan.Products.Single(p=>p.ItemId==3037).Count);Check.Equal(2u,plan.Products.Single(p=>p.ItemId==10100116).Count);
        Check.True(!plan.Products.Any(p=>p.ItemId==3166));Check.Equal((ushort)3,plan.DurabilityLoss);Check.Equal(1u,plan.Experience);
        var broken=item with {Attributes=item.Attributes with {Durability=0}};
        var brokenPlan=LocalExpertJobDisassemblyOperations.Plan(a with {Items=[broken]},s,9,expert,commerce,new Random(1),100);
        Check.True(plan.Products.SequenceEqual(brokenPlan.Products));Check.Equal(1000u,expert.ObservedSaleGold);Check.Equal((byte)1,expert.ObservedMachine);Check.Equal(item,a.Items.Single());
        var enhanced=item with {Attributes=item.Attributes with {Forge=8,AmplificationType=4,AmplificationValue=300},
            Raw119=item.Raw119.SetItem(0x57,8).SetItem(19,4).SetItem(20,44).SetItem(21,1)};
        var dismantled=LocalExpertJobDisassemblyOperations.Plan(a with {Items=[enhanced]},s,9,expert,commerce,new Random(1),100);
        Check.Equal(enhanced,dismantled.Debit.Expected);Check.True(plan.Products.SequenceEqual(dismantled.Products));
    }
    private static void MistGear()
    {
        var(a,s,item)=Fixture();
        var pure=item with {Attributes=item.Attributes with {Epic110Options=new(IsMistGear:true)}};
        foreach(bool self in new[]{true,false})
        foreach(uint? count in new uint?[]{null,1,2})
        {
            var plan=LocalExpertJobDisassemblyOperations.Plan(a with {Items=[pure]},s,9,new Expert(),
                new Commerce{PartCount=count},new Random(1),100,self);
            Check.Equal(1u,plan.Products.Single(p=>p.ItemId==LocalMistGearRules.MistGearPartTemplateId).Count);
            Check.Equal(count.HasValue?2u:7u,plan.Products.Single(p=>p.ItemId==3037).Count);
        }
    }
    private static void EquipmentSlot()
    {
        var(a,state,item)=Fixture();
        var stock=a with {BagExpansion=0,Items=[item with {Slot=41}]};
        foreach(bool self in new[]{true,false})
        {
            var expert=new Expert();
            LocalExpertJobDisassemblyOperation Plan(LocalAssetsSnapshot assets)=>
                LocalExpertJobDisassemblyOperations.Plan(assets,state,41,expert,new Commerce(),new Random(1),100,self);
            Check.Throws<InvalidDataException>(()=>Plan(stock));
            Check.Equal((byte)0,expert.ObservedMachine);
            Check.Equal(item.InstanceId,Plan(stock with {BagExpansion=8}).Debit.InstanceId);
        }
    }
    private static void Guards()
    {
        var(a,s,item)=Fixture();var expert=new Expert();var commerce=new Commerce();
        void Reject(LocalItemAsset row)=>Check.Throws<InvalidDataException>(()=>LocalExpertJobDisassemblyOperations.Plan(a with {Items=[row]},s,9,expert,commerce,new Random(1),100));
        Reject(item with {Attributes=item.Attributes with {Locked=true}});
        Reject(item with {Attributes=item.Attributes with {ExpiresAt=99}});
        Reject(item with {Template=item.Template with {ResourceExpiration=99}});
        Reject(item with {Attributes=item.Attributes with {DisjointRestricted=true}});
        Reject(item with {Attributes=item.Attributes with {Forge=1}});
        Reject(item with {Raw119=item.Raw119.SetItem(10,1)});
        Reject(item with {Raw119=item.Raw119.SetItem(0x57,1)});
        Reject(item with {Attributes=item.Attributes with {AmplificationType=0x80},Raw119=item.Raw119.SetItem(19,0x80)});
        Reject(item with {Attributes=item.Attributes with {Forge=9},Raw119=item.Raw119.SetItem(0x57,9)});
        Reject(item with {Attributes=item.Attributes with {AmplificationValue=1},Raw119=item.Raw119.SetItem(20,1)});
        Check.Throws<InvalidDataException>(()=>LocalExpertJobDisassemblyOperations.Plan(a,s with {Durability=2},9,expert,commerce,new Random(1),100));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobDisassemblyOperations.Plan(a,s with {Job=1},9,expert,commerce,new Random(1),100));
        commerce.Reject=true;Check.Throws<InvalidDataException>(()=>LocalExpertJobDisassemblyOperations.Plan(a,s,9,expert,commerce,new Random(1),100));
    }
}
