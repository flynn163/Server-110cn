using Serve100.Game;
using Serve100.Infrastructure.Resources;
using System.Collections.Immutable;
namespace Serve100.Tests;
internal static class LocalExpertJobExtractionResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert extraction uses profession-specific base and weighted quantity with exact tool ownership",()=>{Rules();return Task.CompletedTask;});
        yield return("Expert extraction retains its tool and rejects locked expired or foreign profession tools",()=>{Operation();return Task.CompletedTask;});
        yield return("110CN B93 craft extraction checks the equipment slot independently of the tool",()=>{Operation(checkSlot:true);return Task.CompletedTask;});
    }
    private static void Rules()
    {
        const string text="[extraction result]\n501 2 0 601 0.5 2 3 0\n[/extraction result]\n[additional result]\n2 0 200 602 10000 0.1\n[/additional result]\n[big win result]\n3 0 200 603 10000 0.2\n[/big win result]";
        var ordinary=LocalExpertJobCatalog.ParseExtraction(2,text);
        var tool=new LocalExpertJobExtractor(501,2,1,0,1);
        var equipment=new LocalExpertJobDisassemblyEquipment(701,2,50,false);
        var result=LocalExpertJobCatalog.RollExtraction(ordinary,tool,equipment,10000,0,new Random(1));
        Check.Equal(25u,result.Materials.Single(r=>r.ItemId==601).Count);Check.Equal(5u,result.Materials.Single(r=>r.ItemId==602).Count);
        Check.True(result.Experience<=1);
        var enchanted=LocalExpertJobCatalog.ParseExtraction(1,text+"\n[enchanter extraction result item]\n601 500\n[/enchanter extraction result item]");
        Check.Equal(10u,LocalExpertJobCatalog.RollExtraction(enchanted,tool with {Job=1},equipment,10000,0,new Random(1)).Materials.Single(r=>r.ItemId==601).Count);
        var critical=LocalExpertJobCatalog.ParseExtraction(2,text.Replace("0.5 2 3 0","0.5 2 3 100"));
        Check.Equal(10u,LocalExpertJobCatalog.RollExtraction(critical,tool,equipment,10000,0,new Random(1)).Materials.Single(r=>r.ItemId==603).Count);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.RollExtraction(ordinary,tool with {Job=4},equipment,10000,0,new Random(1)));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.RollExtraction(ordinary,tool,equipment,10000,1,new Random(1)));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseExtraction(2,text.Replace("10000 0.1","9999 0.1")));
    }
    private sealed class Catalog:ILocalExpertJobExtractionCatalog
    {
        public LocalExpertJobExtractor? FindExtractor(uint id)=>id==501?new(501,2,3,0,1):null;
        public LocalExpertJobExtractionQuote? QuoteExtraction(byte job,uint tool,uint equipment,uint saleGold,byte state,Random random)
            =>saleGold==1000?new([new(601,2)],1):throw new InvalidDataException("Expected resource base price");
    }
    private sealed class Commerce:ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>1000;
        public uint SalePrice(LocalItemAsset asset)=>0; // A broken instance can sell for zero; profession output uses the resource base.
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>new Dictionary<uint,uint>{{3037,999},{10100116,2}};
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new NotSupportedException();
    }
    private static void Operation(bool checkSlot=false)
    {
        var equipment=new LocalItemTemplate(701,LocalItemKind.Equipment,9,64,17,1,40,1,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var source=new LocalItemAsset(Guid.NewGuid(),equipment,1,0,9,new(0,40),new byte[119].ToImmutableArray(),[]);
        var tool=new LocalItemAsset(Guid.NewGuid(),new(501,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('B',64)),1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[source,tool]};
        var state=new LocalExpertJobState(2,3,133,0,ImmutableHashSet<uint>.Empty);
        if(checkSlot)
        {
            var stock=before with {BagExpansion=0,Items=[source with {Slot=41},tool]};
            LocalExpertJobExtractionOperation Extract(LocalAssetsSnapshot assets)=>
                LocalExpertJobExtractionOperations.Plan(assets,state,41,65,new Catalog(),new Commerce(),new Random(1),100);
            Check.Throws<InvalidDataException>(()=>Extract(stock));
            Check.Equal(source.InstanceId,Extract(stock with {BagExpansion=8}).Debit.InstanceId);
            return;
        }
        var result=LocalExpertJobExtractionOperations.Plan(before,state,9,65,new Catalog(),new Commerce(),new Random(1),100);
        Check.Equal(source.InstanceId,result.Debit.InstanceId);Check.Equal(1u,result.Debit.Count);Check.Equal(601u,result.Products.Single().ItemId);
        var broken=source with {Attributes=source.Attributes with {Durability=0}};
        var brokenPlan=LocalExpertJobExtractionOperations.Plan(before with {Items=[broken,tool]},state,9,65,new Catalog(),new Commerce(),new Random(1),100);
        Check.True(result.Products.SequenceEqual(brokenPlan.Products));
        var upgraded=source with {Attributes=source.Attributes with {Forge=2,AmplificationType=2,AmplificationValue=43},
            Raw119=source.Raw119.SetItem(0x57,2).SetItem(19,2).SetItem(20,43)};
        var extracted=LocalExpertJobExtractionOperations.Plan(before with {Items=[upgraded,tool]},state,9,65,new Catalog(),new Commerce(),new Random(1),100);
        Check.Equal(upgraded,extracted.Debit.Expected);Check.True(extracted.Products.SequenceEqual(result.Products));
        Check.Equal(tool,before.Items[1]);Check.Equal(1u,result.Experience);
        void Reject(LocalItemAsset item,LocalExpertJobState status)=>Check.Throws<InvalidDataException>(()=>LocalExpertJobExtractionOperations.Plan(before with {Items=[source,item]},status,9,65,new Catalog(),new Commerce(),new Random(1),100));
        Reject(tool,state with {Job=1});Reject(tool,state with {Level=2});Reject(tool with {Attributes=tool.Attributes with {Locked=true}},state);
        Reject(tool with {Attributes=tool.Attributes with {ExpiresAt=99}},state);Reject(tool with {Count=0},state);
    }
}
