using System.Collections.Generic;
using TcUiKit;

namespace ICE.Utilities.ImGuiTools;

public static partial class ImGui_Tools
{
    // 單段展開只放記憶體：重開遊戲回到收起。只在繪製執行緒用。
    private static readonly HashSet<string> ExpandedHelp = new(StringComparer.Ordinal);

    /// <summary>
    /// 固定說明收成一行「說明圖示＋說明」：滑鼠移上看全文，點圖示或字一下展開成原本的換行文字、再點收起。
    /// 只給不會變的說明用；狀態、警告類的字是要掃視的，照舊直接畫，不要包進來。
    /// </summary>
    /// <param name="text">已在地化的全文；同時當展開狀態的鍵。</param>
    public static void FoldedHelp(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var open = ExpandedHelp.Contains(text);
        var hovered = TcUi.InfoMarker(sameLine: false, clickable: true);
        var clicked = ImGui.IsItemClicked();
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.TextDisabled(open ? "Hide help".Loc() : "Help".Loc());
        if (TcUi.Hovered())
        {
            hovered = true;
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        clicked |= ImGui.IsItemClicked();

        if (hovered && !open)
            WrappedTooltip(text);

        if (clicked)
        {
            if (open)
                ExpandedHelp.Remove(text);
            else
                ExpandedHelp.Add(text);
            open = !open;
        }

        if (open)
            ImGui.TextWrapped(text);
    }

    /// <summary>有寬度上限（35 個字高）的說明框；呼叫端自己判 hover。停用區段裡也全亮。</summary>
    public static void WrappedTooltip(string text) => TcUi.Tooltip(text);
}
