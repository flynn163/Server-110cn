namespace Serve100.Game;

/// <summary>Oculus lobby admission and transient channel projection only.</summary>
public static class LocalOculusLobbyRules
{
    public const byte MinimumLevel=100,ProjectionDirection=5;
    public const ushort RequiredQuestId=12167;

    public static bool Eligible(LocalCharacter character,bool relaxedClient110=false)=>relaxedClient110
        ? character.Gameplay.Initialized&&!LocalTutorialRules.Pending(character)&&character.Level>=1
        : character.Level==MinimumLevel&&character.Gameplay.Initialized&&character.Gameplay.Quests.Cleared.ContainsKey(RequiredQuestId);

    public static LocalTownPoint? RecruitPoint(ILocalOculusCatalog? catalog)
        =>Point(catalog?.Get(0)?.Rules.RecruitingArea,1);

    public static LocalTownPoint? WaitingPoint(ILocalOculusCatalog? catalog,ushort mode)
        =>Point(catalog?.Get(mode)?.Rules.WaitingArea,2);

    private static LocalTownPoint? Point(LocalOculusAreaPosition? source,byte expectedArea)
        =>source is {} point&&point.Town==81&&point.Area==expectedArea
            ?new(point.Town,point.Area,point.X,point.Y,ProjectionDirection):null;
}
