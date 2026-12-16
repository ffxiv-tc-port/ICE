using System.Text;

namespace ICE.Utilities;

/// <summary>
/// 遊戲字串在 ImGui 上顯示（或被正規表示式比對）之前的前處理。
/// </summary>
/// <remarks>
/// 🔴 <b>為什麼需要這個</b>：遊戲的字串常在開頭夾帶私用區（Private Use Area）的圖示字元。
/// </remarks>
internal static class GameTextUtil
{
    /// <summary>私用區（Private Use Area）下界。</summary>
    private const char PrivateUseFirst = '\uE000';

    /// <summary>私用區上界。</summary>
    private const char PrivateUseLast = '\uF8FF';

    /// <summary>
    /// 剝掉字串裡的私用區字元並修掉因此多出來的頭尾空白。
    /// </summary>
    /// <remarks>
    /// 只處理 BMP 的私用區（U+E000..U+F8FF）—— FFXIV 的 <c>SeIconChar</c> 全部落在
    /// U+E020..U+E0DB，補充私用區（U+F0000 以上）遊戲沒在用。
    /// 這支只給「任務面板／任務表來的文字」用。
    /// </remarks>
    internal static string StripGameIcons(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        // 絕大多數字串沒有私用區字元，先掃一遍避免無謂配置。
        var needsWork = false;
        foreach (var c in text)
        {
            if (IsPrivateUse(c))
            {
                needsWork = true;
                break;
            }
        }

        if (!needsWork)
            return text.Trim();

        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!IsPrivateUse(c))
                sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// 診斷傾印用：把私用區字元轉成 <c>\uE0BE</c> 這種看得懂的寫法，其餘原樣保留。
    /// </summary>
    /// <remarks>
    /// 🔑 傾印的用途是<b>拿去回報</b>，所以不能像 <see cref="StripGameIcons"/> 那樣直接剝掉
    /// ——「本來有哪個圖示字元」正是我們要知道的事。畫成「�」也一樣沒有情報。
    /// </remarks>
    internal static string EscapeGameIcons(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (IsPrivateUse(c))
                sb.Append("\\u").Append(((int)c).ToString("X4"));
            else
                sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>去掉所有空白（含全形空白、不斷行空白）；確認框與 Addon 列文字比對前兩邊都先過這支。</summary>
    internal static string StripWhitespace(string s)
    {
        if (string.IsNullOrEmpty(s))
            return string.Empty;

        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            // char.IsWhiteSpace 一併涵蓋全形空白（U+3000）與不斷行空白（U+00A0），
            // ECommons 的 Cleanup() 只處理半形四種。
            if (char.IsWhiteSpace(c))
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary><paramref name="text"/> 去掉空白後是否包含任一筆比對基準（序數比對；基準須已去空白）。</summary>
    internal static bool MatchesAnyMarker(string text, string[] markers)
    {
        var normalized = StripWhitespace(text);
        foreach (var marker in markers)
        {
            if (normalized.Contains(marker, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsPrivateUse(char c) => c >= PrivateUseFirst && c <= PrivateUseLast;

    /// <summary>
    /// 秒數轉 <c>M:SS</c>（超過一小時就 <c>H:MM:SS</c>）。負數一律夾到 0——
    /// 顯示「-0:03」只會讓人以為是 bug。
    /// </summary>
    internal static string FormatDuration(int seconds)
    {
        if (seconds < 0)
            seconds = 0;

        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes}:{span.Seconds:D2}";
    }
}
