namespace ICE.Utilities.MechaOps;

/// <summary>機甲行動視窗與報名通知共用的時間字串：兩處的時刻與倒數必須長得一樣。</summary>
internal static class MechaTimeText
{
    /// <summary>
    /// unix 秒 → 使用者當地時間的「HH:mm」。
    /// 🔴 一定要用 <c>LocalDateTime</c>：<c>UtcDateTime</c> 會整整差一個時區，
    ///    而且畫面上看起來完全正常（台服使用者差 8 小時）。
    /// </summary>
    internal static string FormatClock(int unixSeconds)
    {
        if (unixSeconds <= 0)
            return "?";
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime.ToString("HH:mm");
        }
        catch
        {
            // 垃圾值（超出 DateTimeOffset 範圍）：照樣不要猜，直接說不知道。
            return "?";
        }
    }

    internal static string FormatDuration(long seconds)
    {
        if (seconds < 0)
            seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1d
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
}
