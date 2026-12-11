namespace Serve100.Game;

public static class LocalSeonHiddenQuestRules
{
    public const ushort InventionDistrictDialogue = 21294;
    public const ushort InventionDistrictFollowup = 21632;
    private const string DialogueHash = "B03A681A34C1D230BEB6C963FC796CFF6189D5AE5B4DFADC62FEA420F2684CDE";
    private const string FollowupHash = "FAD4E0FA2566E8A81DF1465D5C6D01F8E7307F96B49F1B4EC10E40BA38945C80";

    private static bool CharacterDialogue(ushort id, string hash)
        => (id, hash) is (InventionDistrictDialogue, DialogueHash) or (InventionDistrictFollowup, FollowupHash);

    public static bool MatchesSource(ushort id, string hash)
        => CharacterDialogue(id, hash) || LocalAccountStoryRules.Client110HiddenSource(id, hash);

    public static bool Supported(LocalQuestDefinition quest)
        => quest is { Client110Verified: true, Grade: "hidden", HasUnsupportedEligibility: false, UnsupportedReason: null }
            && (quest.AccountStory
                ? LocalAccountStoryRules.Client110HiddenSource(quest.Id, quest.Hash)
                : quest.Kind == LocalQuestKind.MeetNpc && CharacterDialogue(quest.Id, quest.Hash));

    internal static bool CanOpen(LocalCharacter character, LocalQuestDefinition quest)
    {
        if (quest.AccountStory || character.Gameplay.Quests.Active.ContainsKey(quest.Id))
            return true;

        byte area = quest.Id == InventionDistrictDialogue ? (byte)2 : (byte)4;
        return character.Town == 168 && character.Area == area;
    }

    internal static bool CanTalk(LocalCharacter character, LocalQuestDefinition quest)
    {
        if (quest.AccountStory)
            return true;

        byte area = quest.Id == InventionDistrictDialogue ? (byte)4 : (byte)2;
        return character.Town == 168 && character.Area == area;
    }
}
