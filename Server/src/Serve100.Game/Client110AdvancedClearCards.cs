namespace Serve100.Game;

/// <summary>
/// 110CN 高级地下城翻牌奖励、Boss 专属掉落与结算返回城镇按钮规则。
/// </summary>
public static class Client110AdvancedClearCards
{
    public const uint MeisterPhase1DungeonId = 400001561u;
    public const uint MeisterPhase2DungeonId = 400001392u;
    public const uint DcodDungeonId = 100002627u;
    public const uint NoblesseSemiDungeonId = 100003315u;
    public const uint WhiteCloudValleyDungeonId = 100003312u;
    public const uint SolidarisDungeonId = 100003318u;
    public const uint UnknownForestNormalDungeonId = 100003392u;
    public const uint UnknownForestEvilDungeonId = 100003393u;

    /// <summary>启用真实 4 选 1 专属通关翻牌的五大周常高级地下城（最终通关图）。</summary>
    public static bool SupportsClearCards(uint dungeonId) => dungeonId is
        MeisterPhase2DungeonId
        or DcodDungeonId
        or NoblesseSemiDungeonId
        or WhiteCloudValleyDungeonId
        or SolidarisDungeonId;

    /// <summary>遵循「普通小怪零掉落，仅 Boss（及暮色中路 4 领主）掉落 105 史诗/材料 + 统一通关翻牌」的高级地下城。</summary>
    public static bool IsBossOnlyDropDungeon(uint dungeonId) => dungeonId is
        MeisterPhase1DungeonId
        or MeisterPhase2DungeonId
        or DcodDungeonId
        or NoblesseSemiDungeonId
        or WhiteCloudValleyDungeonId
        or SolidarisDungeonId;

    /// <summary>
    /// PVF 原生声明 [set enable eplp button] (0=0, 1=0, 2=1) 按钮表的周常高级地下城。
    /// DNF.exe RefreshResultButtons (0x5647d60) 仅在收到 N261([9]) 时进入 0x145648160 -> 0x1456481b0
    /// 逐一读取 PVF 按钮表（自动灰掉 F10 再次挑战 / F11 选择其他地下城，并显式点亮 F12 返回城镇）。
    /// </summary>
    public static bool UsesPvfEplpButtonMap(uint dungeonId) => dungeonId is
        MeisterPhase2DungeonId
        or DcodDungeonId
        or NoblesseSemiDungeonId;

    /// <summary>
    /// 通关后禁止直接再挑战、仅允许返回城镇的 110CN 高级地下城。
    /// 其中 PVF 配有 [set enable eplp button] 的 3 图通过 N261([9]) 走 PVF 表亮起 F12，其余图通过 N261([5]) 禁掉 F10 并点亮 F12。
    /// </summary>
    public static bool SupportsReturnToTownOnlyRechallenge(uint dungeonId) => dungeonId is
        MeisterPhase1DungeonId
        or MeisterPhase2DungeonId
        or DcodDungeonId
        or NoblesseSemiDungeonId
        or WhiteCloudValleyDungeonId
        or SolidarisDungeonId
        or UnknownForestNormalDungeonId
        or UnknownForestEvilDungeonId
        or 100003220u or 100003221u or 100003294u // 风暴逆鳞（每周）
        or 100003321u or 100003322u or 100003323u or 100003324u or 100003325u or 100003420u // 代号：盖波加
        or (>= 400001974u and <= 400002065u); // 贵族机要（原版 35 张棋盘副本）
}

/// <summary>
/// 110CN 周常高级地下城专属通关翻牌规划器（构造带高词条 105 史诗与专属材料的免费翻牌）。
/// </summary>
public interface IClient110AdvancedClearCardPlanner
{
    LocalDungeonCardRewardPlan? Plan(LocalDungeonState run, LocalCharacter character);

    /// <summary>
    /// 为风暴逆鳞（每周 100003221/100003220/100003294）在保留原有普通翻牌（含 ×4 金币）的基础上，
    /// 追加 PVF etc/dungeonspecialreward.etc 定义的特殊翻牌材料（黑暗之眼储能器 + 高效黑暗之眼储能器）。
    /// </summary>
    LocalDungeonCardRewardPlan? AppendStormWrathSpecialReward(
        LocalDungeonState run,
        LocalCharacter character,
        LocalDungeonCardRewardPlan? existing) => existing;
}
