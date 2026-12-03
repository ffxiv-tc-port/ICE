namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 高難+「中間素材→成品」兩輪製作任務（例：179、314、359）的計分與第二件成品的最低品質。純函式，沒有遊戲狀態。
/// 契約：計分只放在 ICE（Artisan 只收「品質 ≥ N%」）。規則由實機 17 場「製作計分觀測」逐筆吻合：
/// 中間素材成功 +80；成品依品質%（取整）＜60 得 0、60～69 得 100、70～89 得 300、≥90 得 1000 − 30×(100 − 品質%)。
/// </summary>
internal static class FinalQualityTargetRules
{
    internal const int IntermediateScore = 80;
    internal const int MaxItemScore = 1000;

    internal static int ItemScore(int qualityPercent) => qualityPercent switch
    {
        < 60 => 0,
        < 70 => 100,
        < 90 => 300,
        _ => MaxItemScore - 30 * (100 - Math.Min(qualityPercent, 100)),
    };

    /// <summary>
    /// 第二件成品要拿金星需要的最低品質%。
    /// <paramref name="intermediatePending"/>＝第二個中間素材還沒做（照成功 +80 算；失敗的話本來就沒有第二件成品）。
    /// 回傳 0＝不需要第二件（分數已經夠）；-1＝做到 100% 也追不上；否則 60～100。
    /// </summary>
    internal static int MinQualityPercent(long currentScore, long goldScore, bool intermediatePending)
    {
        var remaining = goldScore - currentScore - (intermediatePending ? IntermediateScore : 0);
        if (remaining <= 0)
            return 0;
        for (var q = 60; q <= 100; ++q)
            if (ItemScore(q) >= remaining)
                return q;
        return -1;
    }

    /// <summary>要送給 Artisan 的值：1～99 才送；不需要、追不上、或需要 100%（＝照舊追滿）都回 0（不送／清除）。</summary>
    internal static int TargetToSend(int minQualityPercent) => minQualityPercent is > 0 and < 100 ? minQualityPercent : 0;
}
