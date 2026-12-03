using ICE.Enums;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// ICE 自己記的金星統計口徑。不分級的任務（資料表銀、金星條件都是 0；台服 7.30 恰好是全部緊急任務）
/// 交件完成就等同拿到最好的結果；有分級的任務只有 <see cref="TurninState.Gold"/> 算金星，與改動前逐筆相同。
/// </summary>
/// <remarks>不碰遊戲的 <c>IsMissionGolded</c> 旗標：緊急任務完成後那個旗標本來就會亮。</remarks>
internal static class MissionGrading
{
    internal static bool IsUngraded(uint silverRequirement, uint goldRequirement)
        => silverRequirement == 0 && goldRequirement == 0;

    /// <summary>金星率的分子。不分級的任務＝生涯交件次數。</summary>
    internal static int GoldCompletions(int goldCompletions, int totalCompletions, bool ungraded)
        => ungraded ? totalCompletions : goldCompletions;

    /// <summary>金星 ÷（交件＋放棄）的百分比；沒有任何嘗試回 0（呼叫端自己判「不知道」）。</summary>
    internal static double GoldRatePercent(int goldCompletions, int totalCompletions, int failedCounters, bool ungraded)
    {
        var attempts = totalCompletions + failedCounters;
        return attempts > 0 ? 100.0 * GoldCompletions(goldCompletions, totalCompletions, ungraded) / attempts : 0;
    }

    /// <summary>一筆保留的交件記錄算不算金星（每小時金星用）。不分級的任務每筆都算，與 <see cref="GoldCompletions"/> 同口徑。</summary>
    internal static bool RecordCountsAsGold(TurninState state, bool ungraded)
        => ungraded || state == TurninState.Gold;

    /// <summary>「連續沒金星」計數用的交件結果：<see cref="TurninState.None"/> 仍是中性（不算拿到也不算失手）。</summary>
    internal static bool TurninCountsAsGold(TurninState state, bool ungraded)
        => state == TurninState.Gold || (ungraded && state != TurninState.None);

    /// <summary>實得成果的倍率，與 <c>Task_TurninMission.UpdateScoreInfo</c> 一致：金 5／銀 4／銅與緊急 1；None 不計。</summary>
    internal static double CreditWeight(TurninState state) => state switch
    {
        TurninState.Gold => 5.0,
        TurninState.Silver => 4.0,
        TurninState.Bronze or TurninState.Critical => 1.0,
        _ => 0.0,
    };
}
