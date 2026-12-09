using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ICE.Utilities.ImGuiTools;
using ICE.Utilities.MechaOps;
using TcUiKit;

namespace ICE.Ui;

/// <summary>
/// 機甲視窗裡「協助員自動參加（整串）」那一列：開始／停止鈕＋目前狀態＋下一場倒數。
/// 只讀 <see cref="MechaJoinChain"/> 與 <see cref="MechaOpsMonitor"/> 的純值，不碰遊戲結構。
/// </summary>
internal static class MechaJoinRow
{
    public static bool ShouldDraw() => C.MechaHelperAutoJoin && (MechaJoinChain.Running || PlayerHelper.IsInCosmicZone());

    public static void Draw()
    {
        ImGui.TextUnformatted("Auto-Join".Loc());
        ImGui.SameLine();

        if (MechaJoinChain.Running)
        {
            if (ImGui.SmallButton("Stop Auto-Join".Loc() + "###ICEMechaJoinStop"))
                MechaJoinChain.Stop("Stopped by you".Loc());
            ImGui.SameLine();
            var phase = MechaJoinChain.Phase;
            var color = phase is MechaJoinPhase.WaitNext or MechaJoinPhase.Leaving ? ImGuiColors.DalamudGrey : ImGuiColors.HealerGreen;
            ImGui.TextColored(color, MechaJoinChain.PhaseText());
            Tooltip(RunningDetail() + "\n\n" + About());

            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudGrey, NextText());
            Tooltip(NextDetail());
            return;
        }

        var canStart = MechaJoinChain.CanStart(out var why);
        using (ImRaii.Disabled(!canStart))
        {
            if (ImGui.SmallButton("Start Auto-Join".Loc() + "###ICEMechaJoinStart"))
                MechaJoinChain.Start();
        }
        if (!canStart && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui_Tools.TooltipInDisabled(why + "\n\n" + About());
        else
            Tooltip(About());

        ImGui.SameLine();
        if (!canStart)
            ImGui.TextColored(ImGuiColors.DalamudGrey3, why);
        else
            ImGui.TextColored(ImGuiColors.DalamudGrey, "Stopped".Loc());
        if (MechaJoinChain.LastStopText.Length > 0)
            Tooltip("Last stop: ??".Loc(MechaJoinChain.LastStopText));
    }

    /// <summary>列上的倒數：「下一場 mm:ss」；伺服器時間取不到就是「?」。</summary>
    private static string NextText()
    {
        var start = MechaJoinChain.TargetStart;
        var now = MechaJoinChain.ServerNow;
        if (start == 0)
            return "Next: ?".Loc();
        if (now <= 0)
            return "Next: ?".Loc();
        var left = start - now;
        return left >= 0 ? "Next in ??".Loc(Clock(left)) : "Started ?? ago".Loc(Clock(-left));
    }

    private static string NextDetail()
    {
        var row = MechaJoinChain.TargetRow;
        var name = row == 0 ? "?" : MechaObjectNames.EventName(row) ?? "?";
        var start = MechaJoinChain.TargetStart;
        var now = MechaJoinChain.ServerNow;
        var window = start == 0 || now <= 0 ? "?" : Clock(Math.Max(0, start - MechaJoinDecision.TeleportWindowLeadSec - now));
        return "Event: ??\nTeleport window opens in about ??\nLate-join limit: ?? s after start".Loc(name, window, C.MechaJoinLateLimitSec);
    }

    private static string RunningDetail()
    {
        var skip = MechaJoinChain.LastSkip == MechaJoinReason.None ? "-" : MechaJoinChain.ReasonText(MechaJoinChain.LastSkip);
        return "Events seen ?? / joined ?? / last skip: ??".Loc(MechaJoinChain.EventsSeen, MechaJoinChain.Joins, skip)
               + (MechaJoinIcePause.PausedByChain ? "\n" + "ICE is paused by auto-join and resumes after the event.".Loc() : "");
    }

    public static string About()
        => ("Off by default. Press Start once and it handles every mecha event as ground support until you press Stop:\n" +
            "before the event it lets ICE finish the current mission and pause (or skips the event if set to join only while idle), " +
            "returns to the base, walks to the mecha ops NPC, picks \"go to the mission site as ground support\" by its text and confirms, " +
            "waits for the start, then starts Ground Support Auto-Cast. After the event it resumes ICE if it paused it.\n" +
            "If you are picked as a pilot it stops and tells you. While your pilot application result is pending it waits.\n" +
            "At the site it presses the duty list's \"Join\" for you once the event starts (setting below; never as a pilot). " +
            "If that is off or does not work, it asks you to press it yourself 5 seconds after the start.\n" +
            "It skips an event (and says why in chat) when it is too late, the NPC text does not match, the teleport does not happen, " +
            "you have a mission of your own in progress, or your job is not a crafter or gatherer.\n" +
            "It stops when you press Stop, you stop ICE (its Stop button, /ice stop, the TCToolbox emergency stop) or ICE stops on an error, you leave the zone, " +
            "log out, or the auto-cast self-check triggers. It keeps going when ICE stops by itself because it has nothing to do (no mission, tool XP full, goal reached). Loading in, changing zone or logging in never starts it.").Loc();

    private static string Clock(long seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1d ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered())
            TcUi.Tooltip(text);
    }
}
