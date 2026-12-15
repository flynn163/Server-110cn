using Serve100.Infrastructure.Resources;
using Serve100.Game;
namespace Serve100.Tests;
internal static class LocalExpertJobDisassemblyResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert disassembly uses machine-specific PVF multipliers, weighted rows and frozen random progression",()=>{Rules();return Task.CompletedTask;});
        yield return("Expert disassembly prepares over 32768 equipment entries through its bounded PVF index",()=>{LargeIndex();return Task.CompletedTask;});
    }
    internal const string Text="[base const]\n150\n[additional const]\n10\n[endurance reduce]\n1 3\n[gain exp]\n0 1\n[disjoint self service]\n80 400 1\n[disjoint result]\n0 1 0 3037 0.99 1 1 9 6 1 0 3037 1.62 1 1 9\n[/disjoint result]\n[additional result]\n1 0 200 3033 2500 7.8 1 0 200 3034 7500 7.8\n[/additional result]\n[big win result]\n1 0 200 3033 10000 0.29\n[/big win result]";
    private static void Rules()
    {
        var rules=LocalExpertJobCatalog.ParseDisassembly(Text);
        var equipment=LocalExpertJobCatalog.ParseDisassemblyEquipment(100,"[rarity]\n1\n[grade]\n90\n[minimum level]\n85");
        var low=LocalExpertJobCatalog.RollDisassembly(rules,equipment,1,13680,0,new MaximumRandom());
        Check.Equal(99u,low.Materials.Single(m=>m.ItemId==3037).Count);Check.Equal(11u,low.Materials.Single(m=>m.ItemId==3034).Count);
        Check.Equal((ushort)3,low.DurabilityLoss);Check.Equal(1u,low.Experience);
        var high=LocalExpertJobCatalog.RollDisassembly(rules,equipment,7,13680,0,new MaximumRandom());Check.Equal(162u,high.Materials.Single(m=>m.ItemId==3037).Count);
        var critical=LocalExpertJobCatalog.RollDisassembly(rules,equipment,7,13680,0,new MinimumRandom());Check.Equal(310u,critical.Materials.Single(m=>m.ItemId==3033).Count);
        Check.Equal((ushort)1,critical.DurabilityLoss);Check.Equal(0u,critical.Experience);
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.RollDisassembly(rules,equipment,1,13680,1,new MinimumRandom()));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseDisassemblyEquipment(100,"[rarity]\n1\n[minimum level]\n85\n[cannot disjoint]\n1"));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseDisassembly(Text.Replace("0.99","NaN")));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobCatalog.ParseDisassembly(Text.Replace("6 1 0","0 1 0")));
        var rare=equipment with {Rarity=2};var rareRules=rules with {Rows=[new(0,2,0,3037,0.06m,0,0,0)]};
        var self=LocalExpertJobCatalog.RollDisassembly(rareRules,rare,1,1000,0,new MinimumRandom());Check.Equal(1u,self.Materials.Single(m=>m.ItemId==400).Count);
        var customer=LocalExpertJobCatalog.RollDisassembly(rareRules,rare,1,1000,0,new MinimumRandom(),selfService:false);
        Check.True(customer.Materials.All(m=>m.ItemId!=400));
        Check.Equal(self.Materials.Single(m=>m.ItemId==3037).Count,customer.Materials.Single(m=>m.ItemId==3037).Count);
    }
    private static void LargeIndex()
    {
        const int total=32770;
        const uint broken=16384;
        var ids=Enumerable.Range(1,total).Select(id=>(uint)id).ToArray();
        var equipment=ids.ToDictionary(id=>(long)id,id=>id==broken?"broken.equ":"ordinary.equ");
        var jobFiles=new Dictionary<string,string>
        {
            ["character/expertjob.etc"]="[expertjob level limit]\n1 20\n[/expertjob level limit]"
        };
        string[] jobs=["enchanter","alchemist","disjointer","doll_controller"];
        for(int i=0;i<jobs.Length;i++)
            jobFiles.Add($"character/expertjob/{jobs[i]}.exj",
                $"[skill]\n{LocalExpertJobSkills.SkillId((byte)(i+1))} 1\n[/skill]\n[expertness exp]\n20 0 `first`\n[/expertness exp]");

        int reads=0;
        string Read(string path)
        {
            if(jobFiles.TryGetValue(path,out var text))return text;
            Interlocked.Increment(ref reads);
            return path switch
            {
                "ordinary.equ"=>"[rarity]\n1\n[minimum level]\n85",
                "broken.equ"=>"[rarity]\ninvalid",
                _=>throw new InvalidOperationException("Only indexed equipment files may be read")
            };
        }
        var catalog=new LocalExpertJobCatalog(Read,new Dictionary<long,string>(),equipment);

        Check.Equal(32767,catalog.PrepareDisassembly(ids.Take(32768).Append(uint.MaxValue)));
        Check.Equal(total-1,catalog.PrepareDisassembly(ids.Skip(32768).Append((uint)total)));
        Check.Equal(total,Volatile.Read(ref reads));
        Check.Equal((uint)total,catalog.FindDisassemblyEquipment((uint)total)!.TemplateId);
        Check.True(catalog.FindDisassemblyEquipment(broken) is null);
        Check.Equal(broken,catalog.UnsupportedDisassemblyEquipment.Keys.Single());
        Check.True(catalog.FindDisassemblyEquipment(uint.MaxValue) is null);
        Check.Equal(total-1,catalog.PrepareDisassembly(ids.Reverse().Append(uint.MaxValue)));
        Check.Equal(total,Volatile.Read(ref reads));
    }
    private sealed class MinimumRandom:Random {public override int Next(int maximum)=>0;}
    private sealed class MaximumRandom:Random {public override int Next(int maximum)=>maximum-1;}
}
