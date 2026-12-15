using System.Collections.Generic;
using ICE.Ui;
using TcUiKit;

namespace ICE.Utilities.ImGuiTools;

/// <summary>「設定」頁頂端的搜尋：只決定哪些列要畫，不讀也不寫任何設定值。</summary>
/// <remarks>
/// 只在 <see cref="BeginPage"/>～<see cref="EndPage"/> 之間生效；頁外呼叫 <see cref="Row"/> 一律回 true。
/// 搜尋字只放記憶體、不存檔。詞與每列的比對結果只在輸入改變時重算，每幀只查字典、不配置。
/// 搜尋時分節標題改由第一個符合的列補畫（一律展開、不能收），使用者原本的開合狀態不動。
/// 只在繪製執行緒用。
/// </remarks>
internal static class SettingsSearch
{
    private const int MaxBytes = 128;
    private static readonly byte[] Buffer = new byte[MaxBytes];
    private static string lastRaw = string.Empty;
    private static string[] terms = [];
    private static readonly Dictionary<(string? Section, string? Group, string Label, string? Help, string? More), bool> Hits = new();
    private static readonly Dictionary<string, (string Title, string Label)> HeaderLabels = new(StringComparer.Ordinal);

    private static bool inPage;
    private static string? sectionTitle;
    private static string? sectionId;
    private static bool sectionHeaderDrawn;
    private static float sectionStartX;
    private static string? groupTitle;
    private static int visibleRows;

    /// <summary>目前在設定頁裡、而且有輸入搜尋字。</summary>
    public static bool Active => inPage && terms.Length > 0;

    /// <summary>畫搜尋框並開始過濾；一定要配 <see cref="EndPage"/>（放 finally）。</summary>
    public static void BeginPage()
    {
        DrawBox();
        inPage = true;
        sectionTitle = null;
        sectionId = null;
        sectionHeaderDrawn = false;
        groupTitle = null;
        visibleRows = 0;
    }

    public static void EndPage()
    {
        if (Active && visibleRows == 0)
            ImGui.TextDisabled("No settings match the search.".Loc());
        inPage = false;
        sectionTitle = null;
        sectionId = null;
        groupTitle = null;
    }

    /// <summary>沒在搜尋時＝<see cref="ImGui_Tools.PageSection"/>；搜尋時一律回 true，標題等有符合的列才畫。</summary>
    public static bool Section(string title, string id, bool defaultOpen = false)
    {
        groupTitle = null;
        if (!Active)
            return ImGui_Tools.PageSection(title, id, defaultOpen);

        sectionTitle = title;
        sectionId = id;
        sectionHeaderDrawn = false;
        sectionStartX = ImGui.GetCursorPosX();
        return true;
    }

    /// <summary>
    /// 節內子區塊的小標題。回 true＝照常畫小標題與間距；搜尋時回 false，
    /// 小標題只當比對文字（對到它＝整個子區塊的列都顯示）。
    /// </summary>
    public static bool Group(string title)
    {
        if (!Active)
            return true;
        groupTitle = title;
        return false;
    }

    /// <summary>
    /// 一列設定要不要畫。<paramref name="label"/>／<paramref name="help"/> 傳畫面上那份已在地化的字；
    /// <paramref name="more"/> 給同一列裡其他看得到的字（例如附屬的子選項名稱）。
    /// </summary>
    public static bool Row(string label, string? help = null, string? more = null)
    {
        if (!Active)
            return true;

        var key = (sectionTitle, groupTitle, label, help, more);
        if (!Hits.TryGetValue(key, out var hit))
            Hits[key] = hit = SettingsSearchMatch.Matches(terms, label, help, more, groupTitle, sectionTitle);
        if (!hit)
            return false;

        visibleRows++;
        if (!sectionHeaderDrawn && sectionId != null && sectionTitle != null)
        {
            sectionHeaderDrawn = true;
            DrawResultHeader(sectionTitle, sectionId);
        }
        return true;
    }

    /// <summary>
    /// 第一個符合的列可能在節內的縮排或停用區段裡：標題退回分節起點的縮排並全亮，
    /// 才不會跟著那一列縮進去、變淡。Leaf＝沒有箭頭、點了也不收，回傳值不用。
    /// </summary>
    private static void DrawResultHeader(string title, string id)
    {
        var dx = ImGui.GetCursorPosX() - sectionStartX;
        if (dx > 0)
            ImGui.Unindent(dx);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);
        ImGui.CollapsingHeader(ResultHeaderLabel(title, id), ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.Leaf);
        ImGui.PopStyleVar();
        if (dx > 0)
            ImGui.Indent(dx);
    }

    private static string ResultHeaderLabel(string title, string id)
    {
        // 和平常的分節標題用不同 id，搜尋期間不碰使用者記住的開合狀態。
        if (!HeaderLabels.TryGetValue(id, out var cached) || !ReferenceEquals(cached.Title, title))
            HeaderLabels[id] = cached = (title, title + "###" + id + "_Search");
        return cached.Label;
    }

    private static void DrawBox()
    {
        var style = ImGui.GetStyle();
        var clearLabel = "Clear".Loc();
        var clearWidth = ImGui.CalcTextSize(clearLabel).X + style.FramePadding.X * 2;
        ImGui.SetNextItemWidth(Math.Max(UiScale.Px(120f), ImGui.GetContentRegionAvail().X - clearWidth - style.ItemSpacing.X));
        if (ImGui.InputTextWithHint("###ICESettingsSearch", "Search settings by name or description".Loc(), Buffer))
            Apply(ReadBuffer());
        if (ImGui.IsItemHovered())
        {
            TcUi.Tooltip(("Shows only the settings whose name or description contains the text; " +
                              "separate words with spaces to require all of them.\n" +
                              "The search text is not saved.").Loc());
        }

        ImGui.SameLine();
        // 不用 ImRaii.Disabled：它每次停用都配一個結束物件，而空字串是常態。
        var empty = terms.Length == 0;
        if (empty)
            ImGui.BeginDisabled();
        ImGui.PushID("ICESettingsSearchClear");
        var clear = ImGui.Button(clearLabel);
        ImGui.PopID();
        if (empty)
            ImGui.EndDisabled();

        if (clear)
        {
            Array.Clear(Buffer);
            Apply(string.Empty);
        }

        ImGui.Spacing();
    }

    private static string ReadBuffer()
    {
        var length = Array.IndexOf(Buffer, (byte)0);
        if (length < 0)
            length = Buffer.Length;
        return System.Text.Encoding.UTF8.GetString(Buffer, 0, length);
    }

    private static void Apply(string raw)
    {
        if (string.Equals(raw, lastRaw, StringComparison.Ordinal))
            return;
        lastRaw = raw;
        terms = SettingsSearchMatch.Terms(raw);
        Hits.Clear();
    }
}
