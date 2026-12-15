using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ICE.Utilities.ImGuiTools;
using ICE.Utilities.MechaOps;
using TcUiKit;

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
            DrawMoveStatus();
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

        if (C.MechaHelperAutoMove)
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudGrey, "+ Auto-Move".Loc());
            Tooltip(AutoMoveAbout());
        }
    }

    /// <summary>自動移動那一行：這一場有接手移動（含已退回）時才畫。</summary>
    private static void DrawMoveStatus()
    {
        if (!MechaMoveController.SessionArmed)
            return;
        ImGui.TextUnformatted("Auto-Move".Loc());
        ImGui.SameLine();
        var (text, color) = MoveStatus();
        ImGui.TextColored(color, text);

        var detail = "Hand-ins ?? (?? items) / stepped aside for you ?? times".Loc(
            MechaMoveController.Deliveries, MechaMoveController.Delivered, MechaMoveController.Yields);
        if (MechaMoveController.Phase == MechaMovePhase.Fallback)
            detail = MechaMoveController.FallbackChat(MechaMoveController.FallbackReason) + "\n" + detail;
        Tooltip(detail + "\n\n" + AutoMoveAbout());
    }

    private static (string Text, Vector4 Color) MoveStatus() => MechaMoveController.Phase switch
    {
        MechaMovePhase.Plan => ("Looking for targets".Loc(), ImGuiColors.DalamudGrey),
        MechaMovePhase.Travel when MechaMoveController.PatrollingZone => ("Patrolling areas".Loc(), ImGuiColors.HealerGreen),
        MechaMovePhase.Travel => ("Heading to a stand".Loc(), ImGuiColors.HealerGreen),
        MechaMovePhase.AtStand => ("At the stand".Loc(), ImGuiColors.HealerGreen),
        MechaMovePhase.Align => ("Turning to face targets".Loc(), ImGuiColors.HealerGreen),
        MechaMovePhase.Rooted => ("Rooted after the cast".Loc(), ImGuiColors.DalamudGrey),
        MechaMovePhase.Deliver when MechaMoveController.Detouring => ("Handing in on the way".Loc(), ImGuiColors.TankBlue),
        MechaMovePhase.Deliver => ("Handing in".Loc(), ImGuiColors.TankBlue),
        MechaMovePhase.Yield => ("Stepping aside for you".Loc(), ImGuiColors.DalamudYellow),
        MechaMovePhase.Fallback => ("Fell back to auto-cast only".Loc(), ImGuiColors.DalamudOrange),
        _ => ("Off - auto-cast only".Loc(), ImGuiColors.DalamudGrey3),
    };

    public static string AutoMoveAbout()
        => ("Off by default. Only takes effect after you press Start Auto-Cast, and only for that event.\n" +
            "ICE patrols only the spawn areas nearest to where you start (read from the map; see Patrol Areas) and walks to another of them " +
            "only once it can see enough of your targets there (see Targets Needed to Switch Area) - otherwise it waits where it is. " +
            "It casts only once you stand still with at least " +
            "the minimum number of your targets in range (Min Targets While Moving), turns you to face them (see the auto-face option), " +
            "and hands in at the nearest field probe only once you are nearly full (17 of 20 or more, scaled to the event's own limit), " +
            "and keeps going like this until the event ends.\n" +
            "When it walks to another patrol area and a field probe is on the way (see Hand In on the Way), it hands in there first if you carry 5 of 20 or more; " +
            "otherwise it does not go out of its way to hand in early: handing in only adds to your own contribution, not to the event's progress, " +
            "so the time goes to hitting targets. Whatever you still carry when the event ends is not counted.\n" +
            "It never mounts or dismounts, never changes your game settings, and never touches pilot actions.\n" +
            "Press a movement key, push the stick or hold both mouse buttons and it steps aside; " +
            "1.5 seconds after you stop it carries on from where you are.\n" +
            "If vnavmesh is missing, another plugin takes over movement, it gets stuck 3 times in a row, " +
            "or a hand-in when you are nearly full does not register, it falls back to auto-cast only and says so in chat.").Loc();

    public static string GameFaceAbout()
        => ("On (default): if your game setting 'Face target when using an action' is already on, auto-move goes straight to the stand " +
            "and asks the game to turn you toward your targets, then waits a moment before casting.\n" +
            "ICE only reads that game setting - it never switches it for you.\n" +
            "If the setting is off, or the turn does not take twice in a row (says so in chat once), it walks the last 1.2 m instead so you face them.\n" +
            "Off: always walk the last 1.2 m.").Loc();

    private static string RunningDetail()
        => "Casts ?? / predicted hits ?? / gained ?? / casts that gained nothing within 5 s ??".Loc(
               MechaAutoCast.CastCount, MechaAutoCast.PredictedHits, MechaAutoCast.Gained, MechaAutoCast.EmptyCasts)
           + (MechaAutoCast.TrialSession ? "\n" + "Trial: this event's targets are not verified by recordings yet.".Loc() : "")
           + "\n\n" + About();

    private static string About()
        => ("Casts your ground support tool for you (Phaenna: Cosmic Drill / Cosmic Suction; Sinus Ardorum, as a trial: " +
            "Cosmic Drill / Cosmic Flamethrower), only when one of your own small " +
            "targets is inside the range and nothing else is. You still walk and turn yourself.\n" +
            "It holds off while you are full until you hand in.\n" +
            "It stops on its own when the event ends, you leave, your role changes, ICE is stopped, " +
            "or one of your own targets nearby vanishes while you had not cast.\n" +
            "Press Start again for every event.").Loc()
           + "\n" + "While you are moving it waits for at least ?? of your targets (each cast roots you for about 2 seconds).".Loc(C.MechaHelperMovingMinTargets);

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered())
            TcUi.Tooltip(text);
    }
}
