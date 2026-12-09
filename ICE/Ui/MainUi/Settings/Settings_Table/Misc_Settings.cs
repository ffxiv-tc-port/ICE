using TcUiKit;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using ICE.Config;
using ICE.Ui.DebugWindowTabs;
using ICE.Utilities.ImGuiTools;
using ICE.Utilities.MechaOps;
using Lumina.Excel.Sheets;
using Pictomancy;
using System.Collections.Generic;

namespace ICE.Ui.MainUi.Settings.Settings_Table
{
    internal partial class Misc_Settings
    {
        // 🔴 這一頁**永遠不可以**被藏起來（側欄那邊刻意沒有 C.Show_Page_* 條件）：
        //    分頁顯示／隱藏的開關本身就住在「介面與導覽」這一節裡。它自己也能被藏的話，
        //    使用者就沒有任何辦法把藏掉的東西叫回來，只能去手改設定檔 —— 等於把人鎖在門外。
        // ⚠️ 每個 PageSection 的第二個參數是不翻譯的唯一 id：ImGui 記收合狀態是用控制項 id，
        //    而 id 預設就是標籤本身 —— 兩節翻成同一個字串會靜默共用開合狀態。
        internal static void DrawSettingsPage()
        {
            SettingsSearch.BeginPage();
            try
            {
                DrawSettingsSections();
            }
            finally
            {
                SettingsSearch.EndPage();
            }
        }

        private static void DrawSettingsSections()
        {
            if (SettingsSearch.Section("Stop When...".Loc(), "ICESecStopWhen", defaultOpen: true))
                StopWhen.Draw();

            if (SettingsSearch.Section("Safety Settings".Loc(), "ICESecSafety"))
                SafetySettings.Draw();

            // 自動使用道具與自動修理併成一節：各自的小標題留著當子標題，中間的 Separator() 也保留。
            if (SettingsSearch.Section("Automation".Loc(), "ICESecAutomation"))
            {
                AutoUse();
                Separator();
                RepairSettings();
                Separator();
                AutoRetainerSettings();
            }

            if (SettingsSearch.Section("Mount Settings".Loc(), "ICESecMount"))
                MountSelection();

            // 「交件之後會發生什麼事」都收在這一節（與上面 Automation 節同形狀：
            // 子區塊各自帶小標題，中間用 Separator 分開）。
            if (SettingsSearch.Section("Post Mission Commands".Loc(), "ICESecPostMission"))
            {
                TurninPraiseSettings();
                Separator();
                PostMissionCommands();
            }

            if (SettingsSearch.Section("Mission Playlists".Loc(), "ICESecMissionPlaylists"))
                MissionPlaylists();

            if (SettingsSearch.Section("Overlay Window".Loc(), "ICESecOverlay"))
                OverlaySettings();

            if (SettingsSearch.Section("Interface & Navigation".Loc(), "ICESecInterface"))
                InterfaceSettings.Draw();

            if (SettingsSearch.Section("Record Settings".Loc(), "ICESecRecords"))
                TimeRecords();
        }


        private static void OverlaySettings()
        {
            var overlayTitle = "Overlay Window".Loc();
            if (SettingsSearch.Group(overlayTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.WindowMaximize, overlayTitle);
                ImGui.Dummy(new (0, 5));
            }

            // 下面三個子項的停用條件吃這個值，所以先讀出來，不跟著列一起被搜尋藏掉。
            bool showOverlay = C.ShowOverlay;
            var showOverlayLabel = "Show Overlay".Loc();
            if (SettingsSearch.Row(showOverlayLabel))
            {
                if (ImGui.Checkbox(showOverlayLabel + "###ICEShowOverlay", ref showOverlay))
                {
                    C.ShowOverlay = showOverlay;
                    C.Save();
                }
            }

            var showSecondsLabel = "Show Seconds".Loc();
            if (SettingsSearch.Row(showSecondsLabel))
            {
                bool ShowSeconds = C.ShowSeconds;
                if (ImGui.Checkbox(showSecondsLabel + "###ICEShowSeconds", ref ShowSeconds))
                {
                    C.ShowSeconds = ShowSeconds;
                    C.Save();
                }
            }

            var showExpLabel = "Show Experience Bars on Overlay".Loc();
            if (SettingsSearch.Row(showExpLabel))
            {
                bool showExpOverlay = C.ShowExpBars;
                if (ImGui.Checkbox(showExpLabel + "###ICEShowExpBars", ref showExpOverlay))
                {
                    C.ShowExpBars = showExpOverlay;
                    C.Save();
                }
            }

            var showTotalScoreLabel = "Show Total Score".Loc();
            if (SettingsSearch.Row(showTotalScoreLabel))
            {
                bool showTotalScore = C.ShowTotalScore;
                if (ImGui.Checkbox(showTotalScoreLabel + "###ICEShowTotalScore", ref showTotalScore))
                {
                    C.ShowTotalScore = showTotalScore;
                    C.Save();
                }
            }

            // ---- 疊加層各區塊 ----
            // ⚠️ 三個都預設開＝現行版面零改變；這一組解決的是「我不想看這一塊」。
            //    刻意縮排在「顯示疊加層」底下：它們全都只在疊加層開著時才有意義。
            using (ImRaii.Disabled(!showOverlay))
            {
                ImGui.Indent();

                var showWeatherLabel = "Show Weather Forecast".Loc();
                var showWeatherHelp = ("The weather line on the overlay: what it is now, what comes next, and how long " +
                                      "until it changes.\nOn by default - turning it off only hides the line.").Loc();
                if (SettingsSearch.Row(showWeatherLabel, showWeatherHelp))
                {
                    bool showWeather = C.ShowOverlayWeather;
                    if (ImGui.Checkbox(showWeatherLabel + "###ICEShowOverlayWeather", ref showWeather))
                    {
                        C.ShowOverlayWeather = showWeather;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui_Tools.TooltipInDisabled(showWeatherHelp);
                }

                var showTimedLabel = "Show Timed Missions".Loc();
                var showTimedHelp = ("The job icons for the missions available this hour and the next one.\n" +
                                      "On by default - turning it off only hides the line.").Loc();
                if (SettingsSearch.Row(showTimedLabel, showTimedHelp))
                {
                    bool showTimed = C.ShowOverlayTimedMissions;
                    if (ImGui.Checkbox(showTimedLabel + "###ICEShowOverlayTimedMissions", ref showTimed))
                    {
                        C.ShowOverlayTimedMissions = showTimed;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui_Tools.TooltipInDisabled(showTimedHelp);
                }

                var showJobScoreLabel = "Show Job Score Bars".Loc();
                var showJobScoreHelp = ("The relic tool score bar for the job of your current mission.\n" +
                                      "This is a different line from 'Show Total Score' above, which is the combined one.\n" +
                                      "On by default - turning it off only hides the bars.").Loc();
                if (SettingsSearch.Row(showJobScoreLabel, showJobScoreHelp))
                {
                    bool showJobScore = C.ShowOverlayJobScore;
                    if (ImGui.Checkbox(showJobScoreLabel + "###ICEShowOverlayJobScore", ref showJobScore))
                    {
                        C.ShowOverlayJobScore = showJobScore;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui_Tools.TooltipInDisabled(showJobScoreHelp);
                }

                ImGui.Unindent();
            }
        }

        /// <summary>
        /// 一個機甲技能的形狀維度滑桿組（矩形：最遠距離＋最寬範圍；扇形：距離＋角度；圓形：半徑）。
        /// 🔑 <b>「預設」與「已覆蓋」必須在畫面上分得出來</b>：滑桿本身只看得到一個數字，
        /// 看不出那是遊戲資料的原值還是自己拉出來的。所以已覆蓋的維度後面掛一個
        /// 橘色的 <c>*</c>，tooltip 講預設值是多少，並且只有真的有覆蓋時才出現「重設」。
        /// ⚠️ 滑桿上限用 <c>max(常數上限, 該技能的預設值)</c>：42037 的預設距離是 60，
        /// 若上限比預設值小，使用者一旦動過就再也拉不回預設（而且是靜默的）。
        /// </summary>
        private static void DrawSkillShapeSliders(uint actionId, MechaAoeShape shape, bool enabled)
        {
            using var disabled = ImRaii.Disabled(!enabled);
            ImGui.Indent();
            ImGui.PushID((int)actionId);

            var hasDefault = MechaActionShapes.TryResolveDefault(actionId, out var def, out _);
            C.MechaShapeOverrides.TryGetValue(actionId, out var ov);

            var kindLabel = shape.Kind switch
            {
                MechaAoeKind.Rect => "Rectangle".Loc(),
                MechaAoeKind.Cone => "Cone".Loc(),
                MechaAoeKind.SelfCircle => "Circle".Loc(),
                _ => "Range ring".Loc(),
            };
            ImGui.TextDisabled(kindLabel);

            var primaryLabel = shape.Kind switch
            {
                MechaAoeKind.Rect => "Max distance".Loc(),
                MechaAoeKind.Cone => "Cone distance".Loc(),
                _ => "Radius".Loc(),
            };

            var defPrimary = hasDefault ? def.Primary : shape.Primary;
            if (Dim(primaryLabel, "P", shape.Primary, defPrimary,
                    MechaActionShapes.PrimaryMin, MechaActionShapes.PrimaryMax,
                    ov?.Primary != null, out var newPrimary))
            {
                Ensure().Primary = newPrimary;
                C.SaveDebounced();
            }

            if (shape.Kind == MechaAoeKind.Rect)
            {
                var defHalf = hasDefault ? def.HalfWidth : shape.HalfWidth;
                if (Dim("Max width (half)".Loc(), "W", shape.HalfWidth, defHalf,
                        MechaActionShapes.HalfWidthMin, MechaActionShapes.HalfWidthMax,
                        ov?.HalfWidth != null, out var newHalf))
                {
                    Ensure().HalfWidth = newHalf;
                    C.SaveDebounced();
                }
            }

            if (shape.Kind == MechaAoeKind.Cone)
            {
                var current = MechaActionShapes.ConeAngleFor(actionId);
                var defAngle = MechaActionShapes.DefaultConeAngleFor(actionId);
                if (Dim("Cone angle".Loc(), "A", current, defAngle,
                        MechaActionShapes.ConeAngleMin, MechaActionShapes.ConeAngleMax,
                        ov?.AngleDeg != null, out var newAngle))
                {
                    Ensure().AngleDeg = newAngle;
                    C.SaveDebounced();
                }
            }

            if (ov is { IsEmpty: false })
            {
                if (ImGui.SmallButton("Reset to default".Loc() + "###ICEMechaShapeReset"))
                {
                    // 整筆移除而不是把三個維度設回 null：留一個空物件在 yaml 裡只是噪音。
                    C.MechaShapeOverrides.Remove(actionId);
                    C.Save();
                }
            }

            ImGui.PopID();
            ImGui.Unindent();

            // 需要寫入時才建立字典項目——沒動過的技能不該在 yaml 裡留下痕跡。
            MechaShapeOverride Ensure()
            {
                if (!C.MechaShapeOverrides.TryGetValue(actionId, out var existing) || existing == null)
                {
                    existing = new MechaShapeOverride();
                    C.MechaShapeOverrides[actionId] = existing;
                }
                return existing;
            }

            static bool Dim(string label, string tag, float current, float defaultValue,
                            float min, float max, bool overridden, out float value)
            {
                // 上限至少要容得下預設值，否則「拉回預設」這件事做不到。
                var hi = MathF.Max(max, defaultValue);
                value = Math.Clamp(current, min, hi);
                ImGui.SetNextItemWidth(UiScale.Px(140));
                var changed = ImGui.SliderFloat(label + "###ICEMechaShape" + tag, ref value, min, hi, "%.1f");

                ImGui.SameLine();
                if (overridden)
                    ImGui.TextColored(ImGuiColors.DalamudOrange, "*");
                else
                    ImGui.TextDisabled("=");

                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(overridden
                        ? ("You changed this. Default: ??").Loc(defaultValue.ToString("F1"))
                        : ("Currently the default: ??").Loc(defaultValue.ToString("F1")));
                }

                return changed;
            }
        }

        /// <summary>
        /// 「這一列要不要畫」的核取方塊。機甲行動區塊底下的逐列開關都走這一個，
        /// 免得同一段十行樣板複製七次（複製到第三次就會有一個忘記 <c>C.Save()</c>）。
        /// </summary>
        /// <param name="tooltip">需要額外說明時才給；多數列的標題本身就說完了。</param>
        private static void RowToggle(string label, string id, bool current, Action<bool> setter, string? tooltip = null)
        {
            var value = current;
            if (ImGui.Checkbox(label + "###" + id, ref value))
            {
                setter(value);
                C.Save();
            }

            if (tooltip == null)
                return;

            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui_Tools.TooltipInDisabled(tooltip);
        }

        /// <summary>
        /// 「機甲行動」一級項（Utilities/MechaOps）。純顯示、零自動化。
        /// </summary>
        /// <remarks>
        /// ⚠️ 每一節的內容各自重新開一次 <c>ImRaii.Disabled(!showMechaAoe)</c>：
        /// ImGui 的 disabled 是一個堆疊，push/pop 必須在同一幀內配對，跨不了收合標題的邊界。
        /// </remarks>
        internal static void DrawMechaOpsPage()
        {
            ImGuiEx.IconWithText(FontAwesomeIcon.Crosshairs, "Mecha Skill Range Hints".Loc());
            ImGui.Dummy(new Vector2(0, 5));

            bool showMechaAoe = C.ShowMechaAoeOverlay;
            if (ImGui.Checkbox("Show Mecha Skill Ranges".Loc() + "###ICEShowMechaAoe", ref showMechaAoe))
            {
                C.ShowMechaAoeOverlay = showMechaAoe;
                C.Save();
            }
            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered())
            {
                TcUi.Tooltip(("Draws range hints on the ground for mecha event skills while piloting or assisting.\n" +
                                  "Display only - never casts skills or moves for you.").Loc());
            }

            // ---- 報名視窗開啟通知 ----
            // ⚠️ 刻意留在頁首、**不套** ImRaii.Disabled(!showMechaAoe)：它跟「有沒有畫技能範圍」
            //    無關（取樣路徑 ReadEventFlags 本來就與總開關無關），而且「只要通知、不要疊加層」
            //    是成立的組合——收進任何一節都會變成「勾了沒反應」。
            bool notifySignup = C.NotifyMechaSignupOpen;
            if (ImGui.Checkbox("Notify When Mecha Sign-up Opens".Loc() + "###ICENotifyMechaSignupOpen", ref notifySignup))
            {
                C.NotifyMechaSignupOpen = notifySignup;
                C.Save();
            }
            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered())
            {
                TcUi.Tooltip(("Off by default. Prints one chat line when the mecha ops pilot sign-up window opens, " +
                                  "with the event name and the sign-up deadline.\n" +
                                  "Notification only - it never signs you up, and there is deliberately no button here " +
                                  "that would. Open the game's own mecha ops panel and sign up yourself.\n" +
                                  "It is said once per event, and only while you are in a cosmic zone.\n" +
                                  "This one works whether or not the range overlay above is on.").Loc());
            }

            using (ImRaii.Disabled(!showMechaAoe))
            {
                // ---- 版面：併進主視窗 vs 獨立視窗 ----
                bool mechaInOverlay = C.ShowMechaInOverlay;
                if (ImGui.Checkbox("Show Mecha Ops In The ICE Overlay".Loc() + "###ICEShowMechaInOverlay", ref mechaInOverlay))
                {
                    C.ShowMechaInOverlay = mechaInOverlay;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("On (default): the mecha ops status becomes a collapsible section inside the ICE " +
                                      "overlay window, next to the relic tool XP one - one window less to arrange.\n" +
                                      "Off: it gets its own small window again, which can be pinned and clicked through.\n" +
                                      "The two are never shown at the same time. If the ICE overlay itself is turned off, " +
                                      "the separate window takes over automatically, so this never hides mecha ops.").Loc());
                }

                // ---- 身份分流 ----
                // ⚠️ 刻意放在目標點位與目的指示**兩組之前**、而且不縮排：它同時管兩邊。
                //    縮進任何一組底下都會讓人以為只對那一組有效。
                bool showOtherRole = C.MechaShowOtherRoleTargets;
                if (ImGui.Checkbox("Show The Other Role's Targets".Loc() + "###ICEMechaShowOtherRoleTargets", ref showOtherRole))
                {
                    C.MechaShowOtherRoleTargets = showOtherRole;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Off (default): only your own role's targets are drawn - as ground support you no " +
                                      "longer see the pilot's giant target, and the other way round.\n" +
                                      "Shared objects such as the field probe are always drawn for both roles.\n" +
                                      "When your role cannot be worked out (before you board, or outside an event), or " +
                                      "when a target cannot be attributed to either role, everything is drawn as before.\n" +
                                      "On: draws every mecha event target again, whichever role it belongs to.").Loc());
                }
            }

            // ── ① 技能範圍 ────────────────────────────────────────────────────
            //    技能形狀是 per-skill 的，所以這一節就是「哪些技能要畫、畫多大」。
            if (ImGui_Tools.PageSection("Skill Ranges".Loc(), "ICEMechaSecRanges", defaultOpen: true))
            {
                using var sectionDisabled = ImRaii.Disabled(!showMechaAoe);

                // 兩個舊的全域滑桿（扇形角度／鑽頭長度）已由 per-skill 滑桿取代，下面這一行只是指路。
                ImGui.TextDisabled("Skill shapes are now per skill - see 'Per-skill Toggles' below.".Loc());

                // 📌 刻意保留外面那層 TreeNode：技能數 × 三個滑桿展開後很長，
                //    收合標題預設展開時直接攤開會把這一節撐爆。
                if (ImGui.TreeNode("Per-skill Toggles".Loc() + "###ICEMechaSkillToggles"))
                {
                    // 保底清單（離線驗證過的六技）＋執行期在 PetHotbar 上發現的新技能。
                    var ids = new List<uint>(MechaActionShapes.BaselineActionIds);
                    foreach (var candidate in MechaOpsMonitor.ActiveCandidates)
                    {
                        if (!ids.Contains(candidate.ActionId))
                            ids.Add(candidate.ActionId);
                    }

                    foreach (var id in ids)
                    {
                        var hasShape = MechaActionShapes.TryResolve(id, out var shape, out var name);
                        bool enabled = !C.MechaAoeSkillToggles.TryGetValue(id, out var v) || v;
                        if (ImGui.Checkbox($"{name}###ICEMechaSkill{id}", ref enabled))
                        {
                            C.MechaAoeSkillToggles[id] = enabled;
                            C.Save();
                        }

                        if (hasShape)
                            DrawSkillShapeSliders(id, shape, enabled);
                    }
                    ImGui.TreePop();
                }
            }

            // ── ② 目標點位 ────────────────────────────────────────────────────
            if (ImGui_Tools.PageSection("Target Markers".Loc(), "ICEMechaSecTargets"))
            {
                using var sectionDisabled = ImRaii.Disabled(!showMechaAoe);

                bool showTargets = C.ShowMechaTargets;
                if (ImGui.Checkbox("Show Target Markers".Loc() + "###ICEShowMechaTargets", ref showTargets))
                {
                    C.ShowMechaTargets = showTargets;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Marks where the targets actually are, and colours them by whether your skill range " +
                                      "currently covers them: green = covered, red = not covered.\n" +
                                      "The circle is the target's hitbox, the dot is its exact position.\n" +
                                      "Display only - it never targets, casts or moves for you.").Loc());
                }

                using (ImRaii.Disabled(!showTargets))
                {
                    ImGui.Indent();

                    bool showHitbox = C.ShowMechaTargetHitbox;
                    if (ImGui.Checkbox("Draw Hitbox Circles".Loc() + "###ICEShowMechaTargetHitbox", ref showHitbox))
                    {
                        C.ShowMechaTargetHitbox = showHitbox;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("The game decides a hit against the target's hitbox, not against its centre point, " +
                                          "so a big target can be hit while its centre is outside your range.\n" +
                                          "Turn this off if you only want the centre dots.").Loc());
                    }

                    bool useHitbox = C.MechaCoverageUseHitbox;
                    if (ImGui.Checkbox("Count Hitbox As Covered".Loc() + "###ICEMechaCoverageUseHitbox", ref useHitbox))
                    {
                        C.MechaCoverageUseHitbox = useHitbox;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("On: a target counts as covered as soon as its hitbox touches the shape - " +
                                          "this matches how the game itself is understood to work.\n" +
                                          "Off: only the centre point counts, which is the stricter reading.\n" +
                                          "If what you see in game disagrees with the colours, try flipping this.").Loc());
                    }

                    bool showNames = C.ShowMechaTargetNames;
                    if (ImGui.Checkbox("Show Target Names".Loc() + "###ICEShowMechaTargetNames", ref showNames))
                    {
                        C.ShowMechaTargetNames = showNames;
                        C.Save();
                    }

                    float targetRadius = C.MechaTargetRadius;
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderFloat("Marker Range".Loc() + "###ICEMechaTargetRadius", ref targetRadius, 10f, 120f, "%.0f"))
                    {
                        C.MechaTargetRadius = targetRadius;
                        C.SaveDebounced();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("How far out to look for targets, in yalms.\n" +
                                          "60 is the longest mecha skill range, so the default already covers " +
                                          "everything you could possibly hit.").Loc());
                    }

                    bool targetableOnly = C.MechaTargetsTargetableOnly;
                    if (ImGui.Checkbox("Targetable Objects Only".Loc() + "###ICEMechaTargetableOnly", ref targetableOnly))
                    {
                        C.MechaTargetsTargetableOnly = targetableOnly;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("This filter no longer applies to mission objectives: anything an objective " +
                                          "marker has matched, and anything of the same kind, is always listed even if " +
                                          "it cannot be targeted and has no name at all.\n" +
                                          "Turn this off only if some ordinary object you can clearly attack is still " +
                                          "missing - it then shows every nearby object instead.").Loc());
                    }

                    // 只有在上面那項關掉時才有意義：那個開關一關，過濾就只剩這一道。
                    using (ImRaii.Disabled(targetableOnly))
                    {
                        ImGui.Indent();

                        bool hideNoise = C.MechaTargetsHideSceneryAndNpcs;
                        if (ImGui.Checkbox("Hide Scenery And NPCs".Loc() + "###ICEMechaHideSceneryAndNpcs", ref hideNoise))
                        {
                            C.MechaTargetsHideSceneryAndNpcs = hideNoise;
                            C.Save();
                        }
                        ImGui.SameLine();
                        TcUi.InfoMarker(sameLine: false);
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            ImGui_Tools.TooltipInDisabled(("Only matters while 'Targetable Objects Only' is off.\n" +
                                              "On (default): still hides things that are never a target - NPCs, aetherytes, " +
                                              "gathering points, housing, area and cutscene objects, and unnamed scenery " +
                                              "you cannot target.\n" +
                                              "Mission objectives are never hidden by this, even when they have no name.\n" +
                                              "Off: shows literally every object nearby.").Loc());
                        }

                        ImGui.Unindent();
                    }

                    bool includePlayers = C.MechaTargetsIncludePlayers;
                    if (ImGui.Checkbox("Include Other Players".Loc() + "###ICEMechaIncludePlayers", ref includePlayers))
                    {
                        C.MechaTargetsIncludePlayers = includePlayers;
                        C.Save();
                    }

                    ImGui.Unindent();
                }
            }

            // ── ③ 目的指示 ────────────────────────────────────────────────────
            if (ImGui_Tools.PageSection("Objective Markers".Loc(), "ICEMechaSecObjectives"))
            {
                using var sectionDisabled = ImRaii.Disabled(!showMechaAoe);

                bool showObjectives = C.ShowMechaObjectives;
                if (ImGui.Checkbox("Show Objective Markers".Loc() + "###ICEShowMechaObjectives", ref showObjectives))
                {
                    C.ShowMechaObjectives = showObjectives;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Draws the mecha event's own objective markers in the world: an outlined ring where " +
                                      "the objective is, plus a short arrow at your feet pointing at it.\n" +
                                      "Useful as ground support too, where you have no mecha skills at all.\n" +
                                      "Display only - it never moves you and never picks a target.").Loc());
                }

                using (ImRaii.Disabled(!showObjectives))
                {
                    ImGui.Indent();

                    bool requireObjectTable = C.MechaObjectiveRequireObjectTable;
                    if (ImGui.Checkbox("Only Confirmed Objectives".Loc() + "###ICEMechaObjectiveRequireObjectTable", ref requireObjectTable))
                    {
                        C.MechaObjectiveRequireObjectTable = requireObjectTable;
                        C.Save();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("On (recommended): only draws a marker once a real object has been found at that " +
                                          "spot in the game's object table, and then follows that object as it moves.\n" +
                                          "Off: also draws markers that matched nothing, in grey, at the raw marker position. " +
                                          "Those can be stale or simply wrong.\n" +
                                          "Leaving this on also means that if a future patch shifts the fields ICE reads, " +
                                          "the overlay quietly shows nothing instead of scattering wrong rings on the ground.").Loc());
                    }

                    float matchRadius = C.MechaObjectiveMatchRadius;
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderFloat("Objective Match Radius".Loc() + "###ICEMechaObjectiveMatchRadius", ref matchRadius, 1f, 30f, "%.0f"))
                    {
                        C.MechaObjectiveMatchRadius = matchRadius;
                        C.SaveDebounced();
                    }
                    ImGui.SameLine();
                    TcUi.InfoMarker(sameLine: false);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("How close an object has to be to a marker to count as that objective, in yalms.\n" +
                                          "There is no official value for this - 5 is a guess. Raise it if objectives are " +
                                          "never confirmed, lower it if the wrong thing gets marked.").Loc());
                    }

                    bool showDirection = C.ShowMechaObjectiveDirection;
                    if (ImGui.Checkbox("Show Direction Arrow".Loc() + "###ICEShowMechaObjectiveDirection", ref showDirection))
                    {
                        C.ShowMechaObjectiveDirection = showDirection;
                        C.Save();
                    }

                    bool showObjectiveNames = C.ShowMechaObjectiveNames;
                    if (ImGui.Checkbox("Show Objective Names".Loc() + "###ICEShowMechaObjectiveNames", ref showObjectiveNames))
                    {
                        C.ShowMechaObjectiveNames = showObjectiveNames;
                        C.Save();
                    }

                    // 視窗裡那一列（「目的指示 2/5」＋事件名＋你的指示），跟地上的圈分開控制。
                    RowToggle("Objectives Row In The Status Block".Loc(), "ICEShowMechaRowObjectives",
                        C.ShowMechaRowObjectives, v => C.ShowMechaRowObjectives = v,
                        ("Only hides that line in the mecha ops block. The rings drawn in the world are the " +
                         "'Show Objective Markers' option above and stay as they are.").Loc());

                    // 🔴🔴 部署閘門下的選用路徑。這是這一組設定裡唯一一個「開了可能讓遊戲
                    //      直接關閉」的開關，所以警告不藏 tooltip —— 打開之後在列下面用紅字講。
                    bool useVector = C.MechaObjectiveUseMarkerVector;
                    if (ImGui.Checkbox("Use the game's own marker list".Loc() + "###ICEMechaObjectiveUseMarkerVector", ref useVector))
                    {
                        C.MechaObjectiveUseMarkerVector = useVector;
                        C.Save();
                    }
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudRed, "!");
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    {
                        ImGui_Tools.TooltipInDisabled(("Off (default, recommended): ICE scans every marker slot. It never follows a " +
                                          "game pointer it cannot verify first, so this can never crash - but the list " +
                                          "may include leftovers from an earlier stage. Those are drawn faded, with a " +
                                          "'?' next to them.\n\n" +
                                          "On: ICE reads the list the game itself keeps of which markers are live. " +
                                          "That list is exact and never stale.\n" +
                                          "The catch is that the list lives in the game's heap, and there is no way for " +
                                          "ICE to check that memory is still valid before reading it. If that assumption " +
                                          "ever stops holding, the failure is an access violation, which cannot be " +
                                          "caught - the game closes on the spot.\n\n" +
                                          "Only turn this on if stale markers are actually getting in your way.").Loc());
                    }

                    if (useVector)
                    {
                        ImGui.Indent();
                        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + UiScale.Px(360f));
                        // 完整原因在上面「!」的說明裡；列上只留後果與建議。
                        ImGui.TextColored(ImGuiColors.DalamudRed,
                            "If this ever breaks, the game closes on the spot. Turn it back off unless stale markers get in your way.".Loc());
                        ImGui.PopTextWrapPos();
                        ImGui.Unindent();
                    }

                    ImGui.Unindent();
                }
            }

            // ── ④ 狀態與進度 ──────────────────────────────────────────────────
            //    技能冷卻／觸發提示／報名狀態／事件進度／下一場時間／駕駛申請書／紅色警報，
            //    也就是「機甲行動狀態」那個區塊要顯示哪幾列。
            if (ImGui_Tools.PageSection("Status & Progress".Loc(), "ICEMechaSecStatus"))
            {
                using var sectionDisabled = ImRaii.Disabled(!showMechaAoe);

                bool showCooldowns = C.ShowMechaCooldowns;
                if (ImGui.Checkbox("Show Mecha Skill Cooldowns".Loc() + "###ICEShowMechaCooldowns", ref showCooldowns))
                {
                    C.ShowMechaCooldowns = showCooldowns;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Shows a small window with the remaining cooldown of each mecha skill.\n" +
                                      "Only appears while mecha skills are actually available.").Loc());
                }

                bool showProcAlert = C.ShowMechaProcAlert;
                if (ImGui.Checkbox("Show Mecha Proc Alerts".Loc() + "###ICEShowMechaProcAlert", ref showProcAlert))
                {
                    C.ShowMechaProcAlert = showProcAlert;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Highlights when a mecha skill becomes usable through a proc\n" +
                                      "(on TC that is Carrot Clearance, which enables Carrot Cannon Overload).").Loc());
                }

                bool showEventStatus = C.ShowMechaEventStatus;
                if (ImGui.Checkbox("Show Mecha Event Status".Loc() + "###ICEShowMechaEventStatus", ref showEventStatus))
                {
                    C.ShowMechaEventStatus = showEventStatus;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Shows how far along the pilot sign-up flow you are: applied, selected, cutscene, joined.").Loc());
                }

                bool showEventProgress = C.ShowMechaEventProgress;
                if (ImGui.Checkbox("Show Mecha Event Progress".Loc() + "###ICEShowMechaEventProgress", ref showEventProgress))
                {
                    C.ShowMechaEventProgress = showEventProgress;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Shows the event and personal progress bars, your contribution, and the remaining time.\n" +
                                      "Display only - it never signs you up and never acts for you.\n" +
                                      "The values are read only after the game's event pointer passes a range check; " +
                                      "if it does not, nothing is shown at all.").Loc());
                }

                // 進度區塊底下的逐列開關。
                // ⚠️ 縮排掛在上面那個總開關底下，而且總開關關著時一併 disable——
                //    否則使用者會在一組「勾了也沒反應」的核取方塊上打轉。
                using (ImRaii.Disabled(!showEventProgress))
                {
                    ImGui.Indent();

                    RowToggle("Event Progress Bar".Loc(), "ICEShowMechaRowEventProgress",
                        C.ShowMechaRowEventProgress, v => C.ShowMechaRowEventProgress = v);
                    RowToggle("Personal Progress Bar".Loc(), "ICEShowMechaRowPersonalProgress",
                        C.ShowMechaRowPersonalProgress, v => C.ShowMechaRowPersonalProgress = v);
                    RowToggle("Contribution Row".Loc(), "ICEShowMechaRowContribution",
                        C.ShowMechaRowContribution, v => C.ShowMechaRowContribution = v);
                    RowToggle("Event Time Remaining".Loc(), "ICEShowMechaRowEventEnd",
                        C.ShowMechaRowEventEnd, v => C.ShowMechaRowEventEnd = v);
                    RowToggle("Sign-up Deadline".Loc(), "ICEShowMechaRowSignupEnd",
                        C.ShowMechaRowSignupEnd, v => C.ShowMechaRowSignupEnd = v);
                    RowToggle("Teleport Deadline".Loc(), "ICEShowMechaRowTeleportEnd",
                        C.ShowMechaRowTeleportEnd, v => C.ShowMechaRowTeleportEnd = v);

                    ImGui.Unindent();
                }

                bool showSchedule = C.ShowMechaSchedule;
                if (ImGui.Checkbox("Show Next Mecha Event Time".Loc() + "###ICEShowMechaSchedule", ref showSchedule))
                {
                    C.ShowMechaSchedule = showSchedule;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Shows when the next mecha event starts, as a clock time and a countdown.\n" +
                                      "The game's own panel tells you there is a next event but never says when.\n" +
                                      "The start time is readable well before the event begins (measured: 19 minutes " +
                                      "ahead), and the countdown runs off the game's server clock, not your PC clock.\n" +
                                      "Display only - it never signs you up.").Loc());
                }

                bool showPilotTicket = C.ShowMechaPilotTicket;
                if (ImGui.Checkbox("Show Pilot Application".Loc() + "###ICEShowMechaPilotTicket", ref showPilotTicket))
                {
                    C.ShowMechaPilotTicket = showPilotTicket;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui_Tools.TooltipInDisabled(("Shows whether you are carrying a pilot application - you can only hold one, " +
                                      "and it is what lets you sign up as the mecha pilot.\n" +
                                      "It is not an inventory item, so the game only shows it inside its own mecha " +
                                      "ops panel; this puts it where you can see it before the sign-up window opens.\n" +
                                      "Display only - it never signs you up and never buys anything.").Loc());
                }

                bool showEmergency = C.ShowMechaEmergency;
                if (ImGui.Checkbox("Show Red Alert (Emergency) Events".Loc() + "###ICEShowMechaEmergency", ref showEmergency))
                {
                    C.ShowMechaEmergency = showEmergency;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    // 🔴 這個 tooltip 必須誠實說出「這一項還沒有實機驗證過」——
                    //    它是部署閘門，不是一般的顯示開關。
                    ImGui_Tools.TooltipInDisabled(("Shows the current Red Alert (magnetic storm / meteor shower / spore mist): " +
                                      "which one it is and how long is left.\n\n" +
                                      "OFF BY DEFAULT ON PURPOSE. This one reads a game structure whose size we could " +
                                      "not verify offline on the TC client. If the layout differs there, the read goes " +
                                      "out of bounds and that crashes the game outright - it cannot be caught.\n" +
                                      "Everything else in this window has been verified offline; this has not. " +
                                      "Turn it on only if you are willing to hit that.").Loc());
                }

            }

            // ── 協助員自動施放 ────────────────────────────────────────────────
            // 不套 ImRaii.Disabled(!showMechaAoe)：它和「有沒有畫技能範圍」無關。
            if (ImGui_Tools.PageSection("Ground Support Auto-Cast".Loc(), "ICEMechaSecAutoCast"))
            {
                bool autoCast = C.MechaHelperAutoCast;
                if (ImGui.Checkbox("Enable Ground Support Auto-Cast".Loc() + "###ICEMechaHelperAutoCast", ref autoCast))
                {
                    C.MechaHelperAutoCast = autoCast;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                {
                    TcUi.Tooltip(("Off by default. When on, the mecha ops window gets a Start button while you are " +
                                      "ground support in a mecha event (Phaenna's two events; Sinus Ardorum's two events as a trial).\n" +
                                      "After you press Start, ICE presses the event's ground support tool for you whenever one " +
                                      "of your own small targets is in range - those are spawned for you alone, so nobody " +
                                      "else can lose them to you. If anything else is in range (a pilot's target, or " +
                                      "anything it cannot identify) it holds off.\n" +
                                      "It never moves you, turns you, hands in, signs up, or does anything as a pilot.\n" +
                                      "It stops by itself when the event ends, when you leave or your role changes, when ICE " +
                                      "is stopped by you (Stop button, /ice stop, the TCToolbox emergency stop) or stops on an error, or when one of your targets " +
                                      "nearby vanishes while you had not cast - and says so in chat.\n" +
                                      "Loading in, changing zone or logging in never starts it; press Start for every event.").Loc());
                }

                int movingMin = C.MechaHelperMovingMinTargets;
                ImGui.SetNextItemWidth(UiScale.Px(150));
                if (ImGui.SliderInt("Min Targets While Moving".Loc() + "###ICEMechaHelperMovingMin", ref movingMin,
                        MechaAutoDecision.MinMovingMinTargets, MechaAutoDecision.MaxMovingMinTargets))
                {
                    C.MechaHelperMovingMinTargets = Math.Clamp(movingMin, MechaAutoDecision.MinMovingMinTargets, MechaAutoDecision.MaxMovingMinTargets);
                    C.SaveDebounced();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                {
                    TcUi.Tooltip("Each cast roots you for about 2 seconds, so while you are moving it holds off until this many of your targets are in range (1 = cast for a single target even while moving).".Loc());
                }

                bool autoMove = C.MechaHelperAutoMove;
                using (ImRaii.Disabled(!C.MechaHelperAutoCast))
                {
                    if (ImGui.Checkbox("Auto-Move (patrol areas + auto hand-in)".Loc() + "###ICEMechaHelperAutoMove", ref autoMove))
                    {
                        C.MechaHelperAutoMove = autoMove;
                        C.Save();
                    }
                }
                if (!C.MechaHelperAutoCast && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled("Turn on Ground Support Auto-Cast first.".Loc());
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(MechaAutoCastRow.AutoMoveAbout());

                var moveOn = C.MechaHelperAutoCast && C.MechaHelperAutoMove;
                bool gameFace = C.MechaHelperGameFace;
                using (ImRaii.Disabled(!moveOn))
                {
                    if (ImGui.Checkbox("Turn with the game's auto-face (when your game setting is on)".Loc() + "###ICEMechaHelperGameFace", ref gameFace))
                    {
                        C.MechaHelperGameFace = gameFace;
                        C.Save();
                    }
                }
                if (!moveOn && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled("Turn on Auto-Move first.".Loc());
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(MechaAutoCastRow.GameFaceAbout());

                int patrolZones = C.MechaHelperPatrolZones;
                using (ImRaii.Disabled(!moveOn))
                {
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderInt("Patrol Areas (nearest)".Loc() + "###ICEMechaHelperPatrolZones", ref patrolZones,
                            MechaMovePlanner.MinPatrolZones, MechaMovePlanner.MaxPatrolZones))
                    {
                        C.MechaHelperPatrolZones = Math.Clamp(patrolZones, MechaMovePlanner.MinPatrolZones, MechaMovePlanner.MaxPatrolZones);
                        C.SaveDebounced();
                    }
                }
                if (!moveOn && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled("Turn on Auto-Move first.".Loc());
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(("Auto-move only patrols this many spawn areas - the ones nearest to you when you press Start - and only " +
                                      "goes after targets inside them. If you take over and stop closer to another area, it picks again from there.").Loc());

                int zoneMin = C.MechaHelperZoneMinTargets;
                using (ImRaii.Disabled(!moveOn))
                {
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderInt("Targets Needed to Switch Area".Loc() + "###ICEMechaHelperZoneMin", ref zoneMin,
                            MechaMovePlanner.MinZoneTargets, MechaMovePlanner.MaxZoneTargets,
                            zoneMin <= 0 ? "Same as moving".Loc() : "%d"))
                    {
                        C.MechaHelperZoneMinTargets = Math.Clamp(zoneMin, MechaMovePlanner.MinZoneTargets, MechaMovePlanner.MaxZoneTargets);
                        C.SaveDebounced();
                    }
                }
                if (!moveOn && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled("Turn on Auto-Move first.".Loc());
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(("Auto-move only walks to another patrol area once it can see at least this many of your targets there; " +
                                      "until then it waits in the area it is in. 0 = same as Min Targets While Moving.").Loc());

                int zoneLead = C.MechaHelperZoneLead;
                using (ImRaii.Disabled(!moveOn))
                {
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderInt("Switch Area When Ahead By".Loc() + "###ICEMechaHelperZoneLead", ref zoneLead,
                            MechaMovePlanner.MinZoneLead, MechaMovePlanner.MaxZoneLead,
                            zoneLead <= 0 ? "Off".Loc() : "%d"))
                    {
                        C.MechaHelperZoneLead = Math.Clamp(zoneLead, MechaMovePlanner.MinZoneLead, MechaMovePlanner.MaxZoneLead);
                        C.SaveDebounced();
                    }
                }
                if (!moveOn && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled("Turn on Auto-Move first.".Loc());
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(("A second way to switch area: auto-move also walks to another patrol area when it can see at least this many more " +
                                      "of your targets there than in the area you are in - even if there are still targets where you are. " +
                                      "Either this or Targets Needed to Switch Area is enough. Until it has walked into that area it only goes after " +
                                      "targets there, and for 10 seconds after arriving it prefers that area and does not switch again this way. 0 = off.").Loc());

                int detour = C.MechaHelperDetourHandIn;
                using (ImRaii.Disabled(!moveOn))
                {
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderInt("Hand In on the Way (max detour, m)".Loc() + "###ICEMechaHelperDetourHandIn", ref detour,
                            MechaMovePlanner.MinDetourMeters, MechaMovePlanner.MaxDetourMeters,
                            detour <= 0 ? "Off".Loc() : "%d"))
                    {
                        C.MechaHelperDetourHandIn = Math.Clamp(detour, MechaMovePlanner.MinDetourMeters, MechaMovePlanner.MaxDetourMeters);
                        C.SaveDebounced();
                    }
                }
                if (!moveOn && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled("Turn on Auto-Move first.".Loc());
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(("When auto-move sets off for another patrol area and a field probe is close to the way there, it hands in at that probe " +
                                      "first if going past it adds no more than this many meters to the walk and you carry 5 of 20 or more (scaled to the event's own limit). " +
                                      "If the hand-in does not go through it carries on to that area as planned, says so in chat once, and skips that probe for 60 seconds. " +
                                      "Hand-ins when you are nearly full work as before. 0 = off.").Loc());

                // 協助員自動參加（整串）：自己的總開關，預設關；細項只在開著時可改。
                bool autoJoin = C.MechaHelperAutoJoin;
                if (ImGui.Checkbox("Enable Ground Support Auto-Join (whole chain)".Loc() + "###ICEMechaHelperAutoJoin", ref autoJoin))
                {
                    C.MechaHelperAutoJoin = autoJoin;
                    C.Save();
                    if (!autoJoin)
                        MechaJoinChain.Stop("Turned off in settings".Loc());
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(MechaJoinRow.About());

                using (ImRaii.Disabled(!C.MechaHelperAutoJoin))
                {
                    int late = C.MechaJoinLateLimitSec;
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    if (ImGui.SliderInt("Latest Join After Start (seconds)".Loc() + "###ICEMechaJoinLate", ref late, 0, MechaJoinDecision.MaxLateLimitSec))
                    {
                        C.MechaJoinLateLimitSec = MechaJoinDecision.ClampLateLimit(late);
                        C.SaveDebounced();
                    }
                    JoinHint(("The NPC sends ground support until the event ends. Its time limit is 600 seconds after the start, but it ends early once its progress is full " +
                              "(as soon as about 90 seconds after the start). Later than this, the event is skipped. " +
                              "After the start, an event whose progress shows it will be over before you could get there is skipped as well (said in chat).").Loc());

                    bool pauseIce = C.MechaJoinPauseIce;
                    if (ImGui.Checkbox("When ICE Is Running: Pause After the Current Mission".Loc() + "###ICEMechaJoinPauseIce", ref pauseIce))
                    {
                        C.MechaJoinPauseIce = pauseIce;
                        C.Save();
                    }
                    JoinHint(("On (default): about 3 minutes before an event ICE finishes the mission it is on and pauses, then auto-join takes you there. " +
                              "If that mission is not done in time, the event is skipped.\nOff: auto-join only goes while ICE is not running; otherwise it skips the event.").Loc());

                    using (ImRaii.Disabled(!C.MechaJoinPauseIce))
                    {
                        bool extra = C.MechaJoinExtraMission;
                        if (ImGui.Checkbox("One More Mission While Waiting".Loc() + "###ICEMechaJoinExtraMission", ref extra))
                        {
                            C.MechaJoinExtraMission = extra;
                            C.Save();
                        }
                        JoinHint(("On (default): when ICE finishes a mission before an event, it estimates how long one more mission takes " +
                                  "(75th percentile of your last 10 mission times, plus about 30 seconds to get there) and keeps going if you would still land " +
                                  "no later than the allowed lateness below; otherwise it pauses there as before. It never pauses ICE earlier than before.\n" +
                                  "After the start it also stops doing more once the event's progress shows you would land less than about 90 seconds " +
                                  "(the time needed for gold) before it ends.\n" +
                                  "If that mission runs long it still goes while the event is on and within the late-join limit; " +
                                  "if the event has already ended, ICE just keeps going. Skipping an event because of this is said in chat.\n" +
                                  "Off: ICE pauses after the mission it is on, as before.").Loc());

                        int extraLate = C.MechaJoinExtraLateSec;
                        ImGui.SetNextItemWidth(UiScale.Px(150));
                        if (ImGui.SliderInt("Allowed Lateness for It (seconds)".Loc() + "###ICEMechaJoinExtraLate", ref extraLate, 0, MechaJoinDecision.MaxLateLimitSec))
                        {
                            C.MechaJoinExtraLateSec = MechaJoinDecision.ClampExtraLate(extraLate);
                            C.SaveDebounced();
                        }
                        JoinHint(("How late after the start you may land when ICE does one more mission (capped by the late-join limit). " +
                                  "Some events end about 90 seconds after the start, and ground support needs up to about 90 seconds after landing for gold; " +
                                  "after the start the event's progress is also checked (see above).").Loc());
                    }

                    bool resumeIce = C.MechaJoinResumeIce;
                    if (ImGui.Checkbox("Resume ICE After the Event".Loc() + "###ICEMechaJoinResumeIce", ref resumeIce))
                    {
                        C.MechaJoinResumeIce = resumeIce;
                        C.Save();
                    }
                    JoinHint("Only when auto-join was the one that paused ICE. If you stopped ICE yourself it stays stopped.".Loc());

                    bool returnToBase = C.MechaJoinReturnToBase;
                    if (ImGui.Checkbox("Return to the Base After the Event (Cosmic Return)".Loc() + "###ICEMechaJoinReturnToBase", ref returnToBase))
                    {
                        C.MechaJoinReturnToBase = returnToBase;
                        C.Save();
                    }
                    JoinHint(static () => ("On (default): after an event, it uses Cosmic Return to go back to the base, and only then resumes ICE. " +
                              "Only for events auto-join teleported you to; never as a pilot. It waits while you are moving or casting, " +
                              "and skips it if you are already at the base or the next event starts within ?? seconds (getting to the NPC for that one returns anyway).\n" +
                              "If it cannot return within 30 seconds, it says why in chat and leaves you where you are.").Loc(MechaJoinDecision.ReturnHandOverSec));

                    bool autoPress = C.MechaJoinAutoPress;
                    if (ImGui.Checkbox("Press \"Join\" Automatically at the Site".Loc() + "###ICEMechaJoinAutoPress", ref autoPress))
                    {
                        C.MechaJoinAutoPress = autoPress;
                        C.Save();
                    }
                    JoinHint((MechaJoinPress.Available
                                 ? "On (default): once the event starts and the game lets you join, it does what the duty list's \"Join\" does (up to 3 tries, 3 seconds apart); never as a pilot. " +
                                   "If it cannot, it says why in chat and asks you to press it.\nOff: it only reminds you to press it."
                                 : "Not available: the game's join function was not found (the game may have been updated). It will remind you to press \"Join\" yourself.").Loc());
                }
            }

            // ── ⑤ 診斷與錄製 ──────────────────────────────────────────────────
            // ⚠️ 這一節整節**不套** ImRaii.Disabled(!showMechaAoe)：右鍵選單、角色名遮蔽
            //    與錄製器都跟「有沒有畫技能範圍」無關，總開關關著時它們照樣有作用
            //    （錄製器自己會強制取樣），所以也必須照樣改得到。
            if (ImGui_Tools.PageSection("Diagnostics & Recording".Loc(), "ICEMechaSecDiagnostics"))
            {
                bool showContextMenu = C.ShowMechaContextMenu;
                if (ImGui.Checkbox("Mecha Right-click Menu".Loc() + "###ICEShowMechaContextMenu", ref showContextMenu))
                {
                    C.ShowMechaContextMenu = showContextMenu;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                {
                    TcUi.Tooltip(("Adds ICE entries to the right-click menu while you are in a cosmic zone: mark an object " +
                                      "in the mecha overlay, and copy the mecha event diagnostics.\n" +
                                      "Display only - nothing there acts for you.").Loc());
                }

                bool showFullNames = C.MechaShowFullPlayerNames;
                if (ImGui.Checkbox("Show Full Player Names".Loc() + "###ICEMechaShowFullPlayerNames", ref showFullNames))
                {
                    C.MechaShowFullPlayerNames = showFullNames;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                {
                    TcUi.Tooltip(("Off (default): other players' character names are shortened to initials both on the " +
                                      "overlay and in ICE's own log history.\n" +
                                      "Mecha ops is group content, so the log - which has a 'copy to clipboard' button - " +
                                      "would otherwise carry other people's character names out of the game with it.\n" +
                                      "Your own name is never shortened.").Loc());
                }

                ImGui.Dummy(new Vector2(0, 5));
                ImGui.Separator();
                ImGui.Dummy(new Vector2(0, 5));

                // 📌 這是 Ui_MechaRecorder.Draw 的**第二個呼叫點**（另一個在 /ice d 偵錯視窗的分頁 26），不是複製 ——
                //    兩邊讀寫的是 MechaEventRecorder 上同一組記憶體內靜態旗標，不會不同步。
                //    放進主視窗是為了讓使用者交機甲行動的診斷時不必先找到偵錯視窗的分頁。
                // 📌 錄製旗標刻意不寫進設定檔（見 Ui_MechaRecorder 的註解），重開遊戲一律回到關閉。
                Ui_MechaRecorder.Draw();
            }
        }

        /// <summary>自動參加細項的說明圖示；停用中也看得到。</summary>
        private static void JoinHint(string text)
        {
            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui_Tools.TooltipInDisabled(text);
        }

        /// <summary>說明要帶參數組字時用這個：只在滑鼠指著時才組，不每幀配置。</summary>
        private static void JoinHint(Func<string> text)
        {
            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui_Tools.TooltipInDisabled(text());
        }
    }
}
