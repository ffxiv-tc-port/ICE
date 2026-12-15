using Dalamud.Interface;
using ICE.Utilities.ImGuiTools;

namespace ICE.Ui.MainUi.Settings.Settings_Table
{
    // 「介面與導覽」——「設定」頁裡的一節：哪些側欄一級項要顯示、哪些要藏起來。
    // 🔴 這一節所在的「設定」一級項**永遠不可以**被藏起來（SelectableSidebar 那邊刻意
    //    沒有給它 C.Show_Page_* 條件）：分頁的顯示/隱藏開關本身就住在這裡。
    //    它自己也能被藏的話，使用者就沒有任何辦法把藏掉的分頁叫回來，只能去手改設定檔
    //    —— 等於把人鎖在門外。要動那一段之前先想清楚這件事。
    internal class InterfaceSettings
    {
        public static void Draw()
        {
            if (!SettingsSearch.Active)
            {
                ImGui_Tools.FoldedHelp(("Turn off the sidebar entries you never use. " +
                               "The Settings entry itself can never be hidden - these switches live in it, " +
                               "so there is always a way back.").Loc());
                ImGui.Dummy(new(0, 5));
            }

            var showMissionsLabel = "Show Missions".Loc();
            if (SettingsSearch.Row(showMissionsLabel))
            {
                bool showMissions = C.Show_Page_Missions;
                if (ImGui.Checkbox(showMissionsLabel + "###ICEShowPageMissions", ref showMissions))
                {
                    C.Show_Page_Missions = showMissions;
                    C.Save();
                }
            }

            var showGatheringLabel = "Show Gathering".Loc();
            if (SettingsSearch.Row(showGatheringLabel))
            {
                bool showGathering = C.Show_Page_Gathering;
                if (ImGui.Checkbox(showGatheringLabel + "###ICEShowPageGathering", ref showGathering))
                {
                    C.Show_Page_Gathering = showGathering;
                    C.Save();
                }
            }

            var showHubActivitiesLabel = "Show Hub Activities".Loc();
            if (SettingsSearch.Row(showHubActivitiesLabel))
            {
                bool showHubActivities = C.Show_Page_HubActivities;
                if (ImGui.Checkbox(showHubActivitiesLabel + "###ICEShowPageHubActivities", ref showHubActivities))
                {
                    C.Show_Page_HubActivities = showHubActivities;
                    C.Save();
                }
            }

            var showMechaOpsLabel = "Show Mecha Ops".Loc();
            if (SettingsSearch.Row(showMechaOpsLabel))
            {
                bool showMechaOps = C.Show_Page_MechaOps;
                if (ImGui.Checkbox(showMechaOpsLabel + "###ICEShowPageMechaOps", ref showMechaOps))
                {
                    C.Show_Page_MechaOps = showMechaOps;
                    C.Save();
                }
            }

            var showHelpLabel = "Show Help & Diagnostics".Loc();
            if (SettingsSearch.Row(showHelpLabel))
            {
                bool showHelp = C.Show_Page_Help;
                if (ImGui.Checkbox(showHelpLabel + "###ICEShowPageHelp", ref showHelp))
                {
                    C.Show_Page_Help = showHelp;
                    C.Save();
                }
            }

            // ---- 側欄下半的三個內嵌控件組 ----
            // 上面五個管的是「會切頁」的一級項；這三個管的是直接畫在側欄裡的控件組。
            // 📌 全部預設 true，所以升上來的人版面完全不變。
            var showMoonSelectionLabel = "Show Moon Selection".Loc();
            if (SettingsSearch.Row(showMoonSelectionLabel))
            {
                bool showMoonSelection = C.Show_Side_MoonSelection;
                if (ImGui.Checkbox(showMoonSelectionLabel + "###ICEShowSideMoonSelection", ref showMoonSelection))
                {
                    C.Show_Side_MoonSelection = showMoonSelection;
                    C.Save();
                }
            }

            var showClassSelectionLabel = "Show Class Selection".Loc();
            if (SettingsSearch.Row(showClassSelectionLabel))
            {
                bool showClassSelection = C.Show_Side_ClassSelection;
                if (ImGui.Checkbox(showClassSelectionLabel + "###ICEShowSideClassSelection", ref showClassSelection))
                {
                    C.Show_Side_ClassSelection = showClassSelection;
                    C.Save();
                }
            }

            var showToolRelicXpLabel = "Show Tool Relic XP".Loc();
            if (SettingsSearch.Row(showToolRelicXpLabel))
            {
                bool showToolRelicXp = C.Show_Side_ToolRelicXp;
                if (ImGui.Checkbox(showToolRelicXpLabel + "###ICEShowSideToolRelicXp", ref showToolRelicXp))
                {
                    C.Show_Side_ToolRelicXp = showToolRelicXp;
                    C.Save();
                }
            }

            if (SettingsSearch.Active)
                return;

            ImGui.Dummy(new(0, 5));
            // 📌 這一行講的是「藏起來的東西去哪了」：側欄不留佔位提示，在這裡講一次就好。
            ImGui.TextDisabled(("Hidden entries leave no placeholder in the sidebar - " +
                                "come back here to bring them back.").Loc());
        }
    }
}
