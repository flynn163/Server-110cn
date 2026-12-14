using System.Collections.Concurrent;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates : ILocalRidingPotionCatalog
{
    private readonly ConcurrentDictionary<uint,LocalRidingPotionDefinition?> _ridingPotions=new();

    public LocalRidingPotionDefinition? FindRidingPotion(uint template)
    {
        if(!_resources.BudgetPolicy.IsClient110||template==0)return null;
        return _ridingPotions.GetOrAdd(template,LoadRidingPotion);
    }

    private LocalRidingPotionDefinition? LoadRidingPotion(uint template)
    {
        try
        {
            string? path=_resources.TryResolve("stackable",template);
            return path is null?null:LocalRidingPotionRules.TryParse(template,_resources.Text(path));
        }
        catch(InvalidDataException){return null;}
        catch(IOException){return null;}
    }
}
