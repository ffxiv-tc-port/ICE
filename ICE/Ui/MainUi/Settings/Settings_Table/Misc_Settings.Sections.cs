using TcUiKit;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using ICE.Config;
using ICE.Utilities.Cosmic_Helper;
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
        private static void AutoUse()
        {
            var autoUseTitle = "Auto-Use".Loc();
            if (SettingsSearch.Group(autoUseTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.PersonRays, autoUseTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            // 📌 英文鍵刻意維持 "Auto-Use Moon Sprint" 不改：那是 ini 的查找鍵，
            //    改掉會讓既有的繁中條目與上游合併同時失配。中文譯名（官方術語「宇宙衝刺」）在 ini 那一側。
            var moonSprintLabel = "Auto-Use Moon Sprint".Loc();
            var moonSprintHelp = ("In a Cosmic Exploration zone, keeps Stellar Sprint up while you are moving.\n" +
                                  "Crafters and gatherers get Stellar Sprint (the 1-second-recast one). " +
                                  "Any other job falls back to the ordinary Sprint, exactly as before.\n" +
                                  "It never fires while mounted, casting, gathering, crafting, in a cutscene, or between areas.\n" +
                                  "It also pauses while you are taking part in a mecha event, or whenever ICE cannot tell whether you are.").Loc();
            if (SettingsSearch.Row(moonSprintLabel, moonSprintHelp))
            {
                bool AutoMoonSprint = C.MoonSprint;
                if (ImGui.Checkbox(moonSprintLabel + "###ICEAutoMoonSprint", ref AutoMoonSprint))
                {
                    C.MoonSprint = AutoMoonSprint;
                    C.Save();
                }
                ImGui.SameLine();
                TcUi.InfoMarker(sameLine: false);
                if (ImGui.IsItemHovered())
                    TcUi.Tooltip(moonSprintHelp);
            }

            var removeStellarLabel = "Auto-Remove Stellar Status".Loc();
            if (SettingsSearch.Row(removeStellarLabel))
            {
                bool DisableLunarAura = C.RemoveStellarStatus;
                if (ImGui.Checkbox(removeStellarLabel + "###ICEAutoRemoveStellarStatus", ref DisableLunarAura))
                {
                    C.RemoveStellarStatus = DisableLunarAura;
                    C.Save();
                }
            }

            var redAlertPathingLabel = "Disable Pathfinding to Red Alerts".Loc();
            if (SettingsSearch.Row(redAlertPathingLabel))
            {
                bool DisableRedAlertPathing = C.DisablePathfindingToRedAlert;
                if (ImGui.Checkbox(redAlertPathingLabel + "###ICEDisableRedAlertPathing", ref DisableRedAlertPathing))
                {
                    C.DisablePathfindingToRedAlert = DisableRedAlertPathing;
                    C.Save();
                }
            }

            var criticalFirstLabel = "Take critical missions first during a red alert".Loc();
            var criticalFirstHelp = ("While a red alert is on (the Critical tab of the mission board lists critical missions), every mode first takes a critical mission, before its own picks: this overrides the mission type order and Provisional Grind's waiting, gap filling and regular missions.\nOrder: missions checked in the mission table first, then un-golded, then the current job, then job priority. A mission of another job switches job once (gearset needed) and switches back after the turn-in as usual (Provisional Grind does not switch back).\nSkipped: missions set to manual, missions ICE cannot run, and missions the game refused. Mecha operations are never automated. Return to base and the turn-in work as for any critical mission; if the alert ends first, the usual time-out handling applies.\nWhile Provisional Grind is waiting, it stops waiting when the weather turns into a red alert weather.\nOff: unchanged - only the existing rules pick critical missions (checked ones in Provisional Grind are still taken).").Loc();
            if (SettingsSearch.Row(criticalFirstLabel, criticalFirstHelp))
            {
                bool criticalFirst = C.CriticalFirstDuringAlert;
                if (ImGui.Checkbox(criticalFirstLabel + "###ICECriticalFirstDuringAlert", ref criticalFirst))
                {
                    C.CriticalFirstDuringAlert = criticalFirst;
                    C.Save();
                }
                ImGuiEx.HelpMarker(criticalFirstHelp);
            }

            var returnAfterCriticalLabel = "Return to base when a red alert is over".Loc();
            var returnAfterCriticalHelp = ("After doing critical missions in a red alert, once ICE can no longer take another one (the alert is over, or none is left that it can do), it uses Duty Action I to return to base once, then picks up the next mission as usual. While another critical mission can still be taken, it takes that one instead of returning.\n" +
                                "If it cannot get back within 30 seconds (action unavailable, mecha event, not in a known zone), it gives up and carries on; the reason is written to the log.\n" +
                                "Not done when ICE is about to stop (e.g. Stop after current mission).").Loc();
            if (SettingsSearch.Row(returnAfterCriticalLabel, returnAfterCriticalHelp))
            {
                bool returnAfterCritical = C.ReturnToBaseAfterCritical;
                if (ImGui.Checkbox(returnAfterCriticalLabel + "###ICEReturnToBaseAfterCritical", ref returnAfterCritical))
                {
                    C.ReturnToBaseAfterCritical = returnAfterCritical;
                    C.Save();
                }
                ImGuiEx.HelpMarker(returnAfterCriticalHelp);
            }

            var viaHubLabel = "Return to base first when it is faster".Loc();
            var viaHubHelp = ("Before flying to the next gathering or fishing mission, ICE compares flying there directly with using Duty Action I to return to base and flying from there. It returns first only when the direct flight is predicted to take more than 1.2 times as long.\n" +
                              "Always flies directly when already mounted or moving, already at base, during a mecha event, or in a zone without a known base. Each return adds one teleport screen.\n" +
                              "If the return fails or does not reach base within 30 seconds, ICE flies directly and says so in chat. Each choice and the arrival time are written to the log.").Loc();
            if (SettingsSearch.Row(viaHubLabel, viaHubHelp))
            {
                bool viaHub = C.TravelViaHubWhenFaster;
                if (ImGui.Checkbox(viaHubLabel + "###ICETravelViaHubWhenFaster", ref viaHub))
                {
                    C.TravelViaHubWhenFaster = viaHub;
                    C.Save();
                }
                ImGuiEx.HelpMarker(viaHubHelp);
            }
        }

        private static void RepairSettings()
        {
            var repairTitle = "Repair Settings".Loc();
            if (SettingsSearch.Group(repairTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.Hammer, repairTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            // 下面兩個自行修理的停用條件吃這個值，所以先讀出來，不跟著列一起被搜尋藏掉。
            bool repairAtVendor = C.RepairAtVendor;
            var repairAtVendorLabel = "Repair at Vendor".Loc();
            if (SettingsSearch.Row(repairAtVendorLabel))
            {
                if (ImGui.Checkbox(repairAtVendorLabel + "###ICERepairAtVendor", ref repairAtVendor))
                {
                    C.RepairAtVendor = repairAtVendor;
                    C.Save();
                }
            }

            using (ImRaii.Disabled(repairAtVendor))
            {
                var selfRepairGatherLabel = "Self Repair Gather".Loc();
                if (SettingsSearch.Row(selfRepairGatherLabel))
                {
                    bool selfRepairGather = C.SelfRepairGather;
                    if (ImGui.Checkbox(selfRepairGatherLabel + "###ICESelfRepairGather", ref selfRepairGather))
                    {
                        C.SelfRepairGather = selfRepairGather;
                        C.Save();
                    }
                }

                var selfRepairCrafterLabel = "Self Repair Crafter".Loc();
                if (SettingsSearch.Row(selfRepairCrafterLabel))
                {
                    bool selfRepairCrafter = C.SelfRepairCrafter;
                    if (ImGui.Checkbox(selfRepairCrafterLabel + "###ICESelfRepairCrafter", ref selfRepairCrafter))
                    {
                        C.SelfRepairCrafter= selfRepairCrafter;
                        C.Save();
                    }
                }
            }

            // 修理門檻滑桿沒有可見標籤，搜尋時靠小標題「修理設定」找到。
            if (SettingsSearch.Row(repairTitle))
            {
                float repairAmount = C.RepairPercent;
                ImGui.SetNextItemWidth(UiScale.Px(150));
                if (ImGui.SliderFloat("###Repair %", ref repairAmount, 0f, 99f, "%.0f%%"))
                {
                    if (C.RepairPercent != repairAmount)
                    {
                        C.RepairPercent = (int)repairAmount;
                        C.SaveDebounced();
                    }
                }
            }
        }

        private static void AutoRetainerSettings()
        {
            var arTitle = "AutoRetainer".Loc();
            if (SettingsSearch.Group(arTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.UserClock, arTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            var remindLabel = "Remind me when AutoRetainer ventures are overdue while ICE runs".Loc();
            var remindHelp = ("Off by default. While ICE is running, ICE reads AutoRetainer's venture timers once a minute. When the retainer that has waited longest finished its venture at least this many minutes ago, it says so once in chat with a [Run once and return] link, then not again for 30 minutes.\n" +
                              "The link and the button below ask AutoRetainer to run its own \"Run once and return\". If ICE is running, ICE first ticks \"Stop after current mission\" and starts AutoRetainer only after ICE stops normally; untick it, press Stop or use the emergency stop to cancel.\n" +
                              "ICE never switches to AutoRetainer by itself. Ventures that finished more than a day ago are ignored (characters outside AutoRetainer's rotation). Start ICE again yourself when you are back.").Loc();
            if (SettingsSearch.Row(remindLabel, remindHelp))
            {
                bool remind = C.ArOverdueReminder;
                if (ImGui.Checkbox(remindLabel + "###ICEArOverdueReminder", ref remind))
                {
                    C.ArOverdueReminder = remind;
                    C.Save();
                }
                ImGuiEx.HelpMarker(remindHelp);

                int minutes = ArOverdueRules.ClampThreshold(C.ArOverdueReminderMinutes);
                ImGui.SetNextItemWidth(UiScale.Px(150));
                if (ImGui.SliderInt("Overdue minutes".Loc() + "###ICEArOverdueMinutes", ref minutes, ArOverdueRules.MinThresholdMin, ArOverdueRules.MaxThresholdMin)
                    && minutes != C.ArOverdueReminderMinutes)
                {
                    C.ArOverdueReminderMinutes = minutes;
                    C.SaveDebounced();
                }

                ImGui.SameLine();
                if (AutoRetainerOverdue.Last is { } s)
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "Last check: ?? overdue, oldest ?? min".Loc(s.Overdue, s.OldestMin));
                else
                    ImGui.TextColored(ImGuiColors.DalamudGrey3, "Last check: ?".Loc());

                var canRequest = AutoRetainerOverdue.CanRequest(out var why);
                using (ImRaii.Disabled(!canRequest))
                {
                    if (ImGui.Button("Run once and return".Loc() + " (AutoRetainer)###ICEArRoundTrip"))
                        AutoRetainerOverdue.Request("設定頁按鈕");
                }
                if (!canRequest && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui_Tools.TooltipInDisabled(why);
                if (!canRequest)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudGrey3, why);
                }
            }
        }

        private static void TimeRecords()
        {
            var recordsTitle = "Record Settings".Loc();
            if (SettingsSearch.Group(recordsTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.Clock, recordsTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            var timeHistoryLabel = "Average Time History to keep".Loc();
            var timeHistoryHelp = ("Anything below 0 to keep all logs\n" +
                                 "Above 0 to keep a set limit").Loc();
            if (!SettingsSearch.Row(timeHistoryLabel, timeHistoryHelp))
                return;

            int TimeHistory = C.TimeHistoryLimit;
            ImGui.SetNextItemWidth(UiScale.Px(100));
            if (ImGui.InputInt(timeHistoryLabel + "###ICETimeHistoryLimit", ref TimeHistory))
            {
                C.TimeHistoryLimit = TimeHistory;
                C.Save();
            }
            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered())
                TcUi.Tooltip(timeHistoryHelp);
        }

        private static bool visualizeRadius = false;
        private static bool visualizeDismountRadius = false;
        private static Dictionary<uint, string> availableMounts = new();

        private static string mountSearchText = "";
        private static int mountDisplayOffset = 0;
        private static int mountItemsPerPage = 10;

        private static unsafe void MountSelection()
        {
            bool mountOutsideMission = C.UseMountOutsideMission;
            bool mountInMission = C.UseMountInMission;
            float minMountRange = C.MountRadius;
            float dismountRange = C.DismountRadius;

            var mountTitle = "Mount Settings".Loc();
            if (SettingsSearch.Group(mountTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.Feather, mountTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            // 只藏按鈕那一列；下面的彈出視窗照常每幀處理，開著時不會因為搜尋字變了就被切掉一半。
            var selectMountLabel = "Select Mounting Option".Loc();
            var mountNameLine = "Mount: ??".Loc(C.MountName.Loc());
            if (SettingsSearch.Row(selectMountLabel, mountNameLine))
            {
                if (ImGui.Button(selectMountLabel + "###ICESelectMountingOption"))
                {
                    availableMounts.Clear();
                    availableMounts[0] = "Mount Roulette";

                    var mountSheet = Svc.Data.GetExcelSheet<Mount>();

                    foreach (var mountItem in Utils.MountUnlockQueryMissing() ? Enumerable.Empty<Mount>() : mountSheet)
                    {
                        //Checking to see if the current mount is unlocked
                        if (!PlayerState.Instance()->IsMountUnlocked(mountItem.RowId)) continue;

                        string mountName = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(mountItem.Singular.ToString().ToLower());
                        uint id = mountItem.RowId;

                        availableMounts[id] = mountName;
                    }

                    mountSearchText = "";
                    mountDisplayOffset = 0;

                    ImGui.OpenPopup("Mount Options");
                }
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.Text(mountNameLine);
            }

            if (ImGui.BeginPopup("Mount Options"))
            {
                // Search box
                ImGui.InputText("Search".Loc() + "###ICEMountSearch", ref mountSearchText, 100);

                // Filter mounts based on search
                var filteredMounts = availableMounts
                    .Where(kvp => string.IsNullOrEmpty(mountSearchText) ||
                                  kvp.Value.Contains(mountSearchText, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // Calculate page count here, just to peeps know how many pages there are
                int totalItems = filteredMounts.Count;
                int maxOffset = Math.Max(0, totalItems - mountItemsPerPage);
                mountDisplayOffset = Math.Min(mountDisplayOffset, maxOffset);

                // Display current page of mounts
                var displayMounts = filteredMounts
                    .Skip(mountDisplayOffset)
                    .Take(mountItemsPerPage);

                foreach (var mount in displayMounts)
                {
                    if (ImGui.Selectable($"{mount.Value.Loc()}##{mount.Key}"))
                    {
                        C.MountId = mount.Key;
                        C.MountName = mount.Value;
                        C.Save();
                        ImGui.CloseCurrentPopup();
                    }
                }

                // Navigation buttons
                ImGui.Separator();

                if (ImGui.Button("Previous".Loc() + "###ICEMountPrev") && mountDisplayOffset > 0)
                {
                    mountDisplayOffset = Math.Max(0, mountDisplayOffset - mountItemsPerPage);
                }

                ImGui.SameLine();
                ImGui.Text("??-?? of ??".Loc(mountDisplayOffset + 1, Math.Min(mountDisplayOffset + mountItemsPerPage, totalItems), totalItems));

                ImGui.SameLine();
                if (ImGui.Button("Next".Loc() + "###ICEMountNext") && mountDisplayOffset < maxOffset)
                {
                    mountDisplayOffset = Math.Min(maxOffset, mountDisplayOffset + mountItemsPerPage);
                }

                ImGui.EndPopup();
            }

            var mountOutsideLabel = "Use mount outside mission".Loc();
            if (SettingsSearch.Row(mountOutsideLabel))
            {
                if (ImGui.Checkbox(mountOutsideLabel + "###ICEUseMountOutsideMission", ref mountOutsideMission))
                {
                    C.UseMountOutsideMission = mountOutsideMission;
                    C.Save();
                }
            }

            var mountInLabel = "Use mount in mission".Loc();
            if (SettingsSearch.Row(mountInLabel))
            {
                if (ImGui.Checkbox(mountInLabel + "###ICEUseMountInMission", ref mountInMission))
                {
                    C.UseMountInMission = mountInMission;
                    C.Save();
                }
            }

            var minMountRangeLabel = "Minimum Mounting Range".Loc();
            var visualizeRadiusLabel = "Visualize radius".Loc();
            if (SettingsSearch.Row(minMountRangeLabel, more: visualizeRadiusLabel))
            {
                ImGui.SetNextItemWidth(UiScale.Px(100));
                if (ImGui.DragFloat(minMountRangeLabel + "###ICEMinMountRange", ref minMountRange, 1))
                {
                    C.MountRadius = minMountRange;
                    C.Save();
                }
                ImGui.SameLine();
                ImGui.Checkbox(visualizeRadiusLabel + "###ICEVisualizeMountRadius", ref visualizeRadius);
            }

            var dismountRangeLabel = "Dismount Target Range".Loc();
            var visualizeDismountLabel = "Visualize Dismount Radius".Loc();
            if (SettingsSearch.Row(dismountRangeLabel, more: visualizeDismountLabel))
            {
                ImGui.SetNextItemWidth(UiScale.Px(100));
                if (ImGui.DragFloat(dismountRangeLabel + "###ICEDismountRange", ref dismountRange, 1))
                {
                    C.DismountRadius = dismountRange;
                    C.Save();
                }
                ImGui.SameLine();
                ImGui.Checkbox(visualizeDismountLabel + "###ICEVisualizeDismountRadius", ref visualizeDismountRadius);
            }

            using (var drawList = PictoService.Draw())
            {
                if (drawList == null)
                    return;

                var playerPos = Player.Position;

                if (visualizeRadius)
                    PictoService.VfxRenderer.AddCircle("Mount_Radius Circle", playerPos, C.MountRadius, Utils.FromUintABGR(2616716297));
                if (visualizeDismountRadius)
                    PictoService.VfxRenderer.AddCircle("Dismount_Radius Circle", playerPos, C.DismountRadius, Utils.FromUintABGR(2601121571));
            }
        }

        // 任務預設組：儲存目前啟用的任務組合，載入時只切各任務的
        //    Enabled，不動優先順序或個別任務設定。
        private static string playlistName = string.Empty;

        private static void MissionPlaylists()
        {
            const string playlistTitle = "任務預設";
            const string playlistIntro = "儲存目前啟用的任務組合。載入預設會關閉未列入的任務，但不會改變任務優先順序或個別任務設定。";
            // 搜尋判斷放在補空集合之前：被搜尋藏掉的節不該連帶動到設定物件。
            if (!SettingsSearch.Row(playlistTitle, playlistIntro))
                return;

            C.MissionPlaylists ??= new();

            if (!SettingsSearch.Active)
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.List, playlistTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }
            ImGui_Tools.FoldedHelp(playlistIntro);

            ImGui.SetNextItemWidth(UiScale.Px(220));
            ImGui.InputText("預設名稱", ref playlistName, 100);
            ImGui.SameLine();

            var normalizedName = playlistName.Trim();
            using (ImRaii.Disabled(normalizedName.Length == 0))
            {
                if (ImGui.Button("儲存目前啟用項目"))
                {
                    C.MissionPlaylists[normalizedName] = C.MissionConfig
                        .Where(entry => entry.Value.Enabled)
                        .Select(entry => entry.Key)
                        .Distinct()
                        .Order()
                        .ToList();
                    playlistName = string.Empty;
                    C.Save();
                }
            }

            if (C.MissionPlaylists.Count == 0)
            {
                ImGui.TextDisabled("尚未建立任務預設。");
                return;
            }

            string? deletePlaylist = null;
            foreach (var (name, missionIds) in C.MissionPlaylists)
            {
                var savedMissionIds = missionIds ?? [];
                ImGui.PushID(name);
                var knownMissionCount = savedMissionIds.Distinct().Count(C.MissionConfig.ContainsKey);
                ImGui.Text($"{name}（{knownMissionCount} 個任務）");
                ImGui.SameLine();
                if (ImGui.Button("載入"))
                {
                    var selected = savedMissionIds.ToHashSet();
                    foreach (var (missionId, settings) in C.MissionConfig)
                        settings.Enabled = selected.Contains(missionId);
                    C.Save();
                }
                ImGui.SameLine();
                if (ImGuiEx.IconButton(FontAwesomeIcon.Trash, "刪除"))
                    deletePlaylist = name;
                ImGui.PopID();
            }

            if (deletePlaylist != null)
            {
                C.MissionPlaylists.Remove(deletePlaylist);
                C.Save();
            }
        }

        // 📌 顯示／隱藏分頁的開關在 InterfaceSettings.Draw()，這裡不畫。

        /// <summary>交件拿到金評時請 TataruPraise 誇一句。純通知，不影響交件流程。</summary>
        private static void TurninPraiseSettings()
        {
            var announcementsTitle = "Mission Complete Announcements".Loc();
            if (SettingsSearch.Group(announcementsTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.Comment, announcementsTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            var praiseOnGoldLabel = "Have Tataru praise you on a gold turn-in (requires TataruPraise)".Loc();
            var praiseOnGoldHelp = ("Calls TataruPraise once per mission that is turned in with a gold rating.\n" +
                                  "Does nothing at all when TataruPraise is not installed, and never affects turn-in or scheduling.\n" +
                                  "TataruPraise also has to have its own master switch on, be off cooldown, and have voiced lines in the \"宇宙\" category.").Loc();
            if (!SettingsSearch.Row(praiseOnGoldLabel, praiseOnGoldHelp))
                return;

            bool praiseOnGold = C.PraiseOnGoldTurnin;
            if (ImGui.Checkbox(praiseOnGoldLabel + "###ICEPraiseOnGoldTurnin", ref praiseOnGold))
            {
                C.PraiseOnGoldTurnin = praiseOnGold;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(praiseOnGoldHelp);
        }

        private static void PostMissionCommands()
        {
            var postMissionTitle = "Post Mission Commands".Loc();
            if (SettingsSearch.Group(postMissionTitle))
            {
                ImGuiEx.IconWithText(FontAwesomeIcon.Play, postMissionTitle);
                ImGui.Dummy(new Vector2(0, 5));
            }

            var postMissionIntro = ("Input below a list of commands that you would like to run after a run has been completed. \n" +
                              "This is kind of my way of letting you somewhat script/set up a sequence of other things that you would like to do that might not be included in the plugin itself. \n" +
                              "If you want something more complex, just make an SND script at that point. And have this run that script post lol.").Loc();
            if (!SettingsSearch.Row(postMissionTitle, postMissionIntro))
                return;

            ImGui_Tools.FoldedHelp(postMissionIntro);

            if (ImGui.Button("Add New Command".Loc() + "###ICEAddNewCommand"))
            {
                C.PostMissionCommands.Add(new Config.MissionCommand 
                { 
                    command = "", 
                    Delay = 0,
                });
                C.Save();
            }

            MissionCommand? toRemove = null;
            int entryCounter = 0;

            if (ImGui.BeginTable("Mission Commands", 3, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Borders))
            {
                ImGui.TableSetupColumn("Command".Loc());
                ImGui.TableSetupColumn("Delay".Loc());
                ImGui.TableSetupColumn("Remove".Loc());

                ImGui.TableHeadersRow();

                foreach (var entry in C.PostMissionCommands)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.SetNextItemWidth(UiScale.Px(200));

                    ImGui.PushID($"{entryCounter}_MissionCommand");
                    string command = entry.command;
                    if (ImGui.InputText("##Command", ref command))
                    {
                        entry.command = command;
                        C.SaveDebounced();
                    }

                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(UiScale.Px(100));
                    int delay = entry.Delay;
                    if (ImGui.InputInt("###Delay", ref delay))
                    {
                        entry.Delay = delay;
                        C.SaveDebounced();
                    }

                    ImGui.TableNextColumn();
                    if (ImGuiEx.IconButton(FontAwesomeIcon.Trash, $"remove{C.PostMissionCommands.IndexOf(entry)}"))
                    {
                        toRemove = entry;
                    }
                    ImGui.PopID();
                    entryCounter += 1;
                }

                if (toRemove != null)
                {
                    C.PostMissionCommands.Remove(toRemove);
                    C.Save();
                }

                ImGui.EndTable();
            }
        }

        private static void Separator()
        {
            if (SettingsSearch.Active)
                return;
            ImGui.Dummy(new Vector2(0, 5));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0, 5));
        }
    }
}
