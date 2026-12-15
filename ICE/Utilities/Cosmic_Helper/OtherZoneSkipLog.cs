using System;
using System.Collections.Generic;
using System.Linq;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 限定任務連刷「勾了但在別的區域、這次跳過」的除錯摘要：只在（目前區域、被跳過的任務集合）改變時給出一行。
/// </summary>
/// <remarks>
/// 只決定要不要記、記什麼，不參與任何挑選。只在框架執行緒呼叫（不加鎖）。
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// </remarks>
internal sealed class OtherZoneSkipLog
{
    private uint lastTerritory;
    private readonly HashSet<uint> lastSkipped = new();

    /// <summary>回傳要記的那一行；和上次記的狀態相同、或前後都沒有跳過任何任務時回 null。</summary>
    /// <param name="zoneOf">任務所在區域；只在要組訊息時才呼叫。</param>
    public string? Next(uint currentTerritory, IReadOnlyCollection<uint> skipped, Func<uint, uint> zoneOf)
    {
        if (skipped.Count == 0 && lastSkipped.Count == 0)
        {
            lastTerritory = currentTerritory;
            return null;
        }

        if (currentTerritory == lastTerritory && lastSkipped.SetEquals(skipped))
            return null;

        lastTerritory = currentTerritory;
        lastSkipped.Clear();
        lastSkipped.UnionWith(skipped);

        if (skipped.Count == 0)
            return $"No longer skipping any enabled provisional mission due to being in a different zone | Current Zone: {currentTerritory}";

        var byZone = skipped.Distinct()
                            .GroupBy(zoneOf)
                            .OrderBy(g => g.Key)
                            .Select(g => $"Mission Zone {g.Key} ({g.Count()}): {string.Join(",", g.Order())}");
        return $"Skipping {lastSkipped.Count} enabled provisional mission(s) due to being in a different zone | Current Zone: {currentTerritory} | "
               + string.Join(" | ", byZone);
    }
}
