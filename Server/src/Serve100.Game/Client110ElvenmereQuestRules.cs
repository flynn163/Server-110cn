namespace Serve100.Game;

/// <summary>
/// 艾尔文泪湖外传 <c>[clear elvenmere dungeon]</c>。脚本 int data 是 1 起算的区域编号，
/// 对应 elvenmere.cos 各区域最后一层：1→35、2→60、3→85、4→100。
/// 本周已通关层数达到该层即满足「前往最深处」。
/// </summary>
public static class Client110ElvenmereQuestRules
{
    public const string ObjectiveType = "clear elvenmere dungeon";

    public static int? RequiredFloor(LocalQuestDefinition quest)
    {
        if (!Matches(quest))
            return null;
        return AreaLastFloor(quest.Data[0]);
    }

    public static bool SatisfiedByFloor(LocalQuestDefinition quest, int clearedFloor)
    {
        int? required = RequiredFloor(quest);
        return required is not null && clearedFloor >= required.Value;
    }

    private static bool Matches(LocalQuestDefinition quest)
        => quest.Client110Verified
           && quest.Kind == LocalQuestKind.ClientAction
           && quest.ObjectiveType == ObjectiveType
           && quest.UnsupportedReason is null
           && !quest.HasUnsupportedEligibility
           && quest.Data.Length == 1;

    private static int? AreaLastFloor(int area) => area switch
    {
        1 => 35,
        2 => 60,
        3 => 85,
        4 => 100,
        _ => null
    };
}
