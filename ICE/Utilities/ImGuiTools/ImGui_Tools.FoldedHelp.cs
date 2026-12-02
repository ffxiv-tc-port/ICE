using System.Collections.Generic;
using Dalamud.Interface.Utility.Raii;
using ICE.Ui;

namespace ICE.Utilities.ImGuiTools;

public static partial class ImGui_Tools
{
    // 單段展開只放記憶體：重開遊戲回到收起。只在繪製執行緒用。
    private static readonly HashSet<string> ExpandedHelp = new(StringComparer.Ordinal);

    /// <summary>
    /// 固定說明收成一行「(?) 說明」：滑鼠移上看全文，點一下展開成原本的換行文字、再點收起。
    /// 只給不會變的說明用；狀態、警告類的字是要掃視的，照舊直接畫，不要包進來。
    /// </summary>
    /// <param name="text">已在地化的全文；同時當展開狀態的鍵。</param>
    public static void FoldedHelp(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var open = ExpandedHelp.Contains(text);
        ImGui.TextDisabled(open ? "(?) Hide details".Loc() : "(?) Details".Loc());
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            if (!open)
                WrappedTooltip(text);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        if (ImGui.IsItemClicked())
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

    /// <summary>有寬度上限的說明框；呼叫端自己判 hover。停用區段裡也全亮。</summary>
    public static void WrappedTooltip(string text)
    {
        using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, 1f))
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(UiScale.Px(420f));
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }
}
