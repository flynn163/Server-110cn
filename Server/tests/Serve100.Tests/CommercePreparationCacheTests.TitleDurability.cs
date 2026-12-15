using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommercePreparationCacheTests
{
    private sealed record LegacyTitleTemplatePayload(LocalItemTemplate? Template);

    private static IEnumerable<(string,Func<Task>)> TitleDurabilityCacheCases()
    {
        yield return("PVF title durability cache bypasses legacy 45-point entries and preserves unrelated ordinary templates",TitleDurabilityCache);
    }

    private static Task TitleDurabilityCache()
    {
        const string title="[equipment type]\n`[title name]`\n[grade]\n1\n[usable job]\n`[all]`\n";
        const string coat="[equipment type]\n`[coat]`\n[grade]\n1\n[durability]\n45\n[usable job]\n`[all]`\n";
        const string titlePath="equipment/title.equ",coatPath="equipment/coat.equ";
        string source=ResourceCacheTests.Write("title-durability-cache",
            Entry("list/equipment.lst","20 `equipment/title.equ`\n21 `equipment/coat.equ`\n"),
            Entry(titlePath,title),Entry(coatPath,coat));
        string sourceHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        string titleHash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(title)));
        string coatHash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(coat)));
        var oldTitle=LocalPvfItemTemplates.ParseGm(20,true,title,titleHash)! with {MaximumDurability=45};
        var ordinaryCoat=LocalPvfItemTemplates.ParseGm(21,true,coat,coatHash)!;
        foreach(bool client110 in new[]{false,true})
        {
            string directory=Path.Combine(Program.Work,"title-durability-cache-"+client110);
            string legacyCategory=client110?"ordinary-template-110-v8":"ordinary-template";
            string ordinaryCategory=client110?"ordinary-template-110-v9":legacyCategory;
            PvfResourceProvider Open()=>new(source,null,directory,sourceHash,
                budgetPolicy:client110?ResourceBudgetPolicy.Client110:ResourceBudgetPolicy.Default100);
            // Seed the exact historical payload shape, under unchanged resource identity.
            using(var old=Open())
            {
                old.Cached(legacyCategory,"20|"+titlePath,()=>new LegacyTitleTemplatePayload(oldTitle));
                old.Cached(ordinaryCategory,"21|"+coatPath,()=>new LegacyTitleTemplatePayload(ordinaryCoat));
                old.FlushPreparationCache();
            }
            using(var cold=Open())
            {
                var templates=new LocalPvfItemTemplates(cold);
                Check.Equal(2,templates.Prepare([20,21]));
                Check.Equal((ushort)0,templates.Get(20)!.MaximumDurability);
                Check.Equal((ushort)13,templates.Get(20)!.WornSlot);
                Check.Equal((ushort)45,templates.Get(21)!.MaximumDurability);
                Check.Equal(coatHash,templates.Get(21)!.ResourceHash);
                Check.Equal(1L,cold.PreparationCacheInfo.Hits);
                Check.Equal(1L,cold.PreparationCacheInfo.Misses);
                cold.FlushPreparationCache();
            }
            using(var warm=Open())
            {
                var templates=new LocalPvfItemTemplates(warm);
                Check.Equal(2,templates.Prepare([20,21]));
                Check.Equal((ushort)0,templates.Get(20)!.MaximumDurability);
                Check.Equal((ushort)45,templates.Get(21)!.MaximumDurability);
                Check.Equal(coatHash,templates.Get(21)!.ResourceHash);
                Check.Equal(2L,warm.PreparationCacheInfo.Hits);
                Check.Equal(0L,warm.PreparationCacheInfo.Misses);
                var preserved=warm.Cached<LegacyTitleTemplatePayload>(legacyCategory,"20|"+titlePath,
                    ()=>throw new InvalidOperationException("Historical title cache was unexpectedly rewritten"));
                Check.Equal((ushort)45,preserved.Template!.MaximumDurability);
            }
        }
        return Task.CompletedTask;
    }
}
