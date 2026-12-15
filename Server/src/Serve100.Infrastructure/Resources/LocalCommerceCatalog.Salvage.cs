namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    public (string Name,int Rarity)? InspectSalvage(uint id)
    {
        if (!_resources.BudgetPolicy.IsClient110 || _resources.TryResolve("equipment",id) is not {} path) return null;
        try
        {
            string text=_resources.Text(path);
            string name=CommerceResourceTexts.Section(text,"name").Trim().Trim('`').Trim();
            var grade=CommerceResourceTexts.Number(text,"rarity",-1);
            if (name.Length is 0 or >96 || name.Any(char.IsControl) || grade is <0 or >6) return null;
            _=FindDisassembly(id,allowIndependent:true); // resolve the recipe without drawing a reward
            return (name,checked((int)grade));
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException or OverflowException or FormatException)
        { return null; }
    }

    public string? SalvageMaterialName(uint id)
    {
        try
        {
            if(_resources.TryResolve("stackable",id) is not {} path)return null;
            var name=CommerceResourceTexts.Section(_resources.Text(path),"name").Trim().Trim('`').Trim();
            return name.Length is >0 and <=96 && !name.Any(char.IsControl) ? name : null;
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException){return null;}
    }
}
