namespace Serve100.Game;

public sealed record LocalExperienceBookCommand(ushort Sequence,ushort Slot):SessionCommand;

// Explicit compatibility policy for the native C30 EXP and SP/TP skill books.
// Their PVF has no increase-status payload; advertised fixed amounts are not parsed from text.
public static class LocalExperienceBookRules
{
    public static uint Amount(uint template)=>template switch
    {1034=>100,1035=>1000,1036=>10000,1037=>100000,1231=>1000000,1232=>10000000,_=>0};

    public static uint SkillPointAmount(uint template)=>template switch
    {1031=>5,1038=>20,_=>0};

    public static uint TraitPointAmount(uint template)=>template switch
    {1204=>1,1205=>5,_=>0};
}
