using TcUiKit;

namespace ICE.Utilities.ImGuiTools;

public static partial class ImGui_Tools
{
    /// <summary>
    /// 給停用區段（<c>ImRaii.Disabled</c>）<b>裡面</b>的說明框用：區段把 Style.Alpha 乘上 DisabledAlpha，
    /// 不推回 1 說明框會跟著變淡。依字級在 35 個字高處換行（<c>ImGui.SetTooltip</c> 不換行）。
    /// </summary>
    public static void TooltipInDisabled(ImU8String text)
    {
        using var tip = TcUi.BeginTooltip();
        ImGui.TextUnformatted(text);
    }
}
