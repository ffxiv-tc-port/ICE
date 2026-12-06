using System;
using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>「ICE 跑的時候 AutoRetainer 的探險逾期了」提醒的判斷。</summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 時間單位：探險結束時刻與 now 是 Unix 秒；提醒時刻是 <c>Environment.TickCount64</c> 毫秒，0＝還沒提醒過。
/// </remarks>
internal static class ArOverdueRules
{
    /// <summary>逾期超過這麼久的探險當成不在 AutoRetainer 的輪替裡（停用的角色、很久沒登入的），不算。</summary>
    internal const long StaleSec = 24 * 3600;

    /// <summary>提醒過一次之後，至少隔這麼久才再提醒。</summary>
    internal const int CooldownMin = 30;

    internal const int MinThresholdMin = 10;
    internal const int MaxThresholdMin = 180;

    /// <param name="Ventures">有探險的僱員數（含還沒到期的）。</param>
    /// <param name="Overdue">已到期、逾期不超過 <see cref="StaleSec"/> 的僱員數。</param>
    /// <param name="OldestMin">上面那些裡逾期最久的分鐘數（無條件捨去）；沒有＝0。</param>
    /// <param name="Stale">逾期超過 <see cref="StaleSec"/>、不算的僱員數。</param>
    internal readonly record struct Summary(int Ventures, int Overdue, int OldestMin, int Stale);

    internal static Summary Summarize(IEnumerable<(bool HasVenture, long EndsAt)> retainers, long nowUnix)
    {
        int ventures = 0, overdue = 0, stale = 0;
        long oldest = 0;
        foreach (var (hasVenture, endsAt) in retainers)
        {
            if (!hasVenture || endsAt <= 0)
                continue;
            ventures++;
            var late = nowUnix - endsAt;
            if (late <= 0)
                continue;
            if (late > StaleSec)
            {
                stale++;
                continue;
            }
            overdue++;
            oldest = Math.Max(oldest, late);
        }
        return new(ventures, overdue, (int)(oldest / 60), stale);
    }

    internal static int ClampThreshold(int minutes) => Math.Clamp(minutes, MinThresholdMin, MaxThresholdMin);

    /// <param name="arBusy">AutoRetainer 的多角色模式已開、已有一趟「跑一輪就回來」在進行，或已經按了在等 ICE 停。</param>
    internal static bool ShouldRemind(Summary s, int thresholdMin, long nowMs, long lastRemindMs, bool arBusy)
        => !arBusy && s.Overdue > 0 && s.OldestMin >= ClampThreshold(thresholdMin)
           && (lastRemindMs == 0 || nowMs - lastRemindMs >= CooldownMin * 60_000L);
}
