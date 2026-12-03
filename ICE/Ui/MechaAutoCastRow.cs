using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ICE.Utilities.ImGuiTools;
using ICE.Utilities.MechaOps;

namespace ICE.Ui;

/// <summary>
/// 機甲視窗裡「協助員自動施放」那一列：開始／停止鈕＋狀態。
/// 只讀 <see cref="MechaAutoCast"/> 與 <see cref="MechaOpsMonitor"/> 的純值狀態，不碰遊戲結構。
/// </summary>
internal static class MechaAutoCastRow
{
    /// <summary>總開關開著、在宇宙區域，而且正在執行或身分是協助員／有事件時才畫。</summary>
    public static bool ShouldDraw()
        => C.MechaHelperAutoCast
        && PlayerHelper.IsInCosmicZone()
        && (MechaAutoCast.Running
            || MechaOpsMonitor.Role == MechaRole.GroundSupport
            || MechaOpsMonitor.EventDetail != null);

    public static void Draw()
    {
        ImGui.TextUnformatted("Auto-Cast".Loc());
        ImGui.SameLine();

        if (MechaAutoCast.Running)
        {
            if (ImGui.SmallButton("Stop Auto-Cast".Loc() + "###ICEMechaAutoStop"))
                MechaAutoCast.Stop("Stopped by you".Loc());
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.HealerGreen, "Running".Loc());

            var reason = MechaAutoCast.LastReason;
            if (reason != MechaAutoReason.None)
            {
                ImGui.SameLine();
                var color = reason == MechaAutoReason.PersonalProgressFull ? ImGuiColors.DalamudOrange : ImGuiColors.DalamudGrey;
                ImGui.TextColored(color, MechaAutoCast.ReasonText(reason));
            }
            Tooltip(RunningDetail());
            return;
        }

        var canStart = MechaAutoCast.CanStart(out var why);
        using (ImRaii.Disabled(!canStart))
        {
            if (ImGui.SmallButton("Start Auto-Cast".Loc() + "###ICEMechaAutoStart"))
                MechaAutoCast.Start();
        }
        if (!canStart && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui_Tools.TooltipInDisabled(why);

        ImGui.SameLine();
        if (!canStart)
        {
            // 「不知道／不能」要在列上看得見：灰字原因，長說明在 tooltip。
            ImGui.TextColored(ImGuiColors.DalamudGrey3, why);
        }
        else
        {
            ImGui.TextColored(ImGuiColors.DalamudGrey, "Stopped".Loc());
        }

        if (MechaAutoCast.LastStopText.Length > 0)
            Tooltip("Last stop: ??".Loc(MechaAutoCast.LastStopText) + "\n\n" + About());
        else
            Tooltip(About());
    }

    private static string RunningDetail()
        => "Casts ?? / predicted hits ?? / gained ?? / casts that gained nothing within 5 s ??".Loc(
               MechaAutoCast.CastCount, MechaAutoCast.PredictedHits, MechaAutoCast.Gained, MechaAutoCast.EmptyCasts)
           + "\n\n" + About();

    private static string About()
        => ("Casts Cosmic Drill / Cosmic Suction for you as ground support, only when one of your own small " +
            "targets is inside the range and nothing else is. You still walk and turn yourself.\n" +
            "It holds off while you are full (20) until you hand in.\n" +
            "It stops on its own when the event ends, you leave, your role changes, ICE is stopped, " +
            "or one of your own targets nearby vanishes while you had not cast.\n" +
            "Press Start again for every event.").Loc()
           + "\n" + "While you are moving it waits for at least ?? of your targets (each cast roots you for about 2 seconds).".Loc(C.MechaHelperMovingMinTargets);

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(text);
    }
}
