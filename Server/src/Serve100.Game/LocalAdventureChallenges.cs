using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdventureChallenge(ushort Id,ushort Category,byte Type,uint? RequiredAdventureLevel)
{
    public uint? RequiredMaxLevelCharacters {get;init;}
    public uint Progress(int level,int maxLevelCharacters=0)=>RequiredAdventureLevel.HasValue?checked((uint)level):
        RequiredMaxLevelCharacters.HasValue?checked((uint)maxLevelCharacters):0;
    public bool Complete(int level,int maxLevelCharacters=0)=>(RequiredAdventureLevel??RequiredMaxLevelCharacters) is {} required
        &&Progress(level,maxLevelCharacters)>=required;
}

public sealed partial record LocalAccountSnapshot
{
    public int MaxLevelCharacterCount=>Characters.Count(character=>character.Level>=LocalProgressionRules.MaximumLevel);
}

public sealed partial record LocalAdventureState
{
    public ushort SelectedChallengeCategory {get;init;}
}

public sealed partial class LocalAdventureDirectory
{
    public ImmutableArray<LocalAdventureChallenge> Challenges {get;init;}=[];
    public ushort[] UnlockedCategories(int level,int maxLevelCharacters=0)=>Challenges.GroupBy(row=>row.Category)
        .Where(group=>group.All(row=>row.Complete(level,maxLevelCharacters)))
        .OrderBy(group=>group.Max(row=>row.RequiredAdventureLevel)).ThenBy(group=>group.Key).Select(group=>group.Key).ToArray();
}
