using Dalamud.Interface.Colors;
using ICE.Utilities.ImGuiTools;
using ICE.IPC;
using ICE.Sounds;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ICE.Ui.MainUi.Settings.Settings_Table
{
    internal class StopWhen
    {
        public static void Draw()
        {
            var stopAfterCurrentLabel = "Stop after current mission".Loc();
            if (SettingsSearch.Row(stopAfterCurrentLabel))
                ImGui.Checkbox(stopAfterCurrentLabel + "###ICEStopWhenStopAfterCurrent", ref Mission_Settings.StopAfterCurrent);

            #region CosmoCredits

            var stopCosmicLabel = "Stop at Cosmic Credits".Loc();
            if (SettingsSearch.Row(stopCosmicLabel))
            {
                bool stopCosmic = C.StopOnceHitCosmoCredits;
                if (ImGui.Checkbox(stopCosmicLabel + "###ICEStopAtCosmicCredits", ref stopCosmic))
                {
                    C.StopOnceHitCosmoCredits = stopCosmic;
                    C.Save();
                }

                ImGui.SameLine();
                int cosmicCap = C.CosmoCreditsCap;
                ImGui.SetNextItemWidth(UiScale.Px(200));
                if (ImGui.SliderInt("##CosmicStop", ref cosmicCap, 0, 30_000))
                {
                    if (cosmicCap > 30000)
                        cosmicCap = 30000;
                    else if (cosmicCap < 0)
                        cosmicCap = 0;

                    C.CosmoCreditsCap = cosmicCap;
                    C.SaveDebounced();
                }
            }

            #endregion

            #region Planet Credits

            var stopLunarLabel = "Stop at Planetary Credit Amount".Loc();
            if (SettingsSearch.Row(stopLunarLabel))
            {
                bool stopLunar = C.StopOnceHitLunarCredits;
                if (ImGui.Checkbox(stopLunarLabel + "###ICEStopAtPlanetaryCredits", ref stopLunar))
                {
                    C.StopOnceHitLunarCredits = stopLunar;
                    C.Save();
                }

                ImGui.SameLine();

                int lunarCap = C.LunarCreditsCap;
                ImGui.SetNextItemWidth(UiScale.Px(200));
                if (ImGui.SliderInt("##LunarStop", ref lunarCap, 0, 10_000))
                {
                    C.LunarCreditsCap = lunarCap;
                    C.SaveDebounced();
                }
            }

            #endregion

            #region Cosmic Score

            var stopScoreLabel = "Stop at Cosmic Score".Loc();
            if (SettingsSearch.Row(stopScoreLabel))
            {
                bool stopScore = C.StopOnceHitCosmicScore;
                if (ImGui.Checkbox(stopScoreLabel + "###ICEStopAtCosmicScore", ref stopScore))
                {
                    C.StopOnceHitCosmicScore = stopScore;
                    C.BuyItems = false;
                    C.SaveUrgent();
                }

                ImGui.SameLine();

                int scoreCap = C.CosmicScoreCap;
                ImGui.SetNextItemWidth(UiScale.Px(200));
                if (ImGui.InputInt("###ScoreStop", ref scoreCap, 10_000, 500_000))
                {
                    C.CosmicScoreCap = scoreCap >= 0 ? scoreCap : 0;
                    C.Save();
                }
            }

            #endregion

            #region Level

            var stopWhenLevelLabel = "Stop at Level".Loc();
            if (SettingsSearch.Row(stopWhenLevelLabel))
            {
                bool stopWhenLevel = C.StopWhenLevel;
                if (ImGui.Checkbox(stopWhenLevelLabel + "###ICEStopAtLevel", ref stopWhenLevel))
                {
                    C.StopWhenLevel = stopWhenLevel;
                    C.Save();
                }

                ImGui.SameLine();

                int targetLevel = C.TargetLevel;
                ImGui.SetNextItemWidth(UiScale.Px(200));
                if (ImGui.SliderInt("##Level", ref targetLevel, 10, 100))
                {
                    C.TargetLevel = targetLevel;
                    C.SaveDebounced();
                }
            }

            #endregion

            #region Relic Completed

            var relicStopLabel = "Stop @ Relic Complete".Loc();
            if (SettingsSearch.Row(relicStopLabel))
            {
                bool relicStop = C.StopOnceRelicFinished;
                if (ImGui.Checkbox(relicStopLabel + "###ICEStopAtRelicComplete", ref relicStop))
                {
                    C.StopOnceRelicFinished = relicStop;
                    C.Save();
                }
            }

            #endregion

            #region Standard Missions Golded

            var stopStandardGoldLabel = "Stop when all standard missions golded".Loc();
            var stopStandardGoldHelp = "Stops once every standard mission for the currently selected job in the current zone has a gold rating.\nCritical and provisional (timed/weather/sequential) missions are not counted.".Loc();
            if (SettingsSearch.Row(stopStandardGoldLabel, stopStandardGoldHelp))
            {
                bool stopStandardGold = C.StopOnceStandardMissionsGolded;
                if (ImGui.Checkbox(stopStandardGoldLabel + "###ICEStopWhenStandardMissionsGolded", ref stopStandardGold))
                {
                    C.StopOnceStandardMissionsGolded = stopStandardGold;
                    C.Save();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(stopStandardGoldHelp);
                }
            }

            #endregion

            #region Sound Alert

            var playSoundAlertLabel = "Play Sound Alert on Stop".Loc();
            if (SettingsSearch.Row(playSoundAlertLabel))
            {
                bool playSoundAlert = C.PlaySoundAlert;
                if (ImGui.Checkbox(playSoundAlertLabel + "###ICEPlaySoundAlertOnStop", ref playSoundAlert))
                {
                    C.PlaySoundAlert = playSoundAlert;
                    C.Save();
                }
                if (playSoundAlert)
                {
                    var soundVolume = C.SoundVolume;
                    ImGui.Text("Sound Volume".Loc());
                    ImGui.SetNextItemWidth(UiScale.Px(200));
                    if (ImGui.SliderFloat("##Sound Volume", ref soundVolume, 0f, 1f, "%.2f"))
                    {
                        C.SoundVolume = soundVolume;
                        C.SaveDebounced();
                    }
                    if (ImGui.Button("Test Sound Alert".Loc() + "###ICETestSoundAlert"))
                    {
                        _ = SoundPlayer.PlaySoundAsync();
                    }
                }
            }

            #endregion

            #region Tataru Praise

            // 📌 純通知：對方沒安裝就完全靜默（IPC 擲 IpcNotReadyError 被 TataruPraiseIPC 接掉），
            //    也永遠不會影響排程。一輪自動化最多說一句，去重在 TataruPraiseIPC 那一側。
            var praiseOnStopLabel = "Have Tataru say a line when ICE stops (requires TataruPraise)".Loc();
            var praiseOnStopHelp = "Said once per run, when ICE stops because one of the stop conditions above was met, or because you chose to stop after the current mission.\nUses TataruPraise's \"宇宙停止\" category. That category is new, so its voice lines have not been synthesised yet - nothing is said until you synthesise them once in TataruPraise.\nDoes nothing at all when TataruPraise is not installed, and never affects scheduling.".Loc();
            if (SettingsSearch.Row(praiseOnStopLabel, praiseOnStopHelp))
            {
                bool praiseOnStop = C.PraiseOnAutomationStopped;
                if (ImGui.Checkbox(praiseOnStopLabel + "###ICEPraiseOnAutomationStopped", ref praiseOnStop))
                {
                    C.PraiseOnAutomationStopped = praiseOnStop;
                    C.Save();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(praiseOnStopHelp);
                }
            }

            var praiseOnStuckLabel = "Have Tataru call for help when ICE gets stuck (requires TataruPraise)".Loc();
            var praiseOnStuckHelp = "Said once per run, but only when ICE had to stop for a reason you did not ask for: it kept rerolling and still found no mission, or the current job has no runnable mission in this zone.\nUses TataruPraise's existing \"需要幫忙\" category, so this one works right away.\nDoes nothing at all when TataruPraise is not installed, and never affects scheduling.".Loc();
            if (SettingsSearch.Row(praiseOnStuckLabel, praiseOnStuckHelp))
            {
                bool praiseOnStuck = C.PraiseOnAutomationStuck;
                if (ImGui.Checkbox(praiseOnStuckLabel + "###ICEPraiseOnAutomationStuck", ref praiseOnStuck))
                {
                    C.PraiseOnAutomationStuck = praiseOnStuck;
                    C.Save();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(praiseOnStuckHelp);
                }
            }

            #endregion

            #region Notification Master

            bool toastOnStop = C.NotifyToastOnStop;
            var toastLabel = "Show a Windows notification when ICE stops (requires NotificationMaster)".Loc();
            var toastHelp = "Sent once per run, for the same stops as the Tataru lines above (stop conditions, stop after current mission, or getting stuck). The notification text says why ICE stopped.\nDoes nothing at all when NotificationMaster is not installed or not loaded, and never affects scheduling.".Loc();
            var toastRow = SettingsSearch.Row(toastLabel, toastHelp);
            if (toastRow)
            {
                if (ImGui.Checkbox(toastLabel + "###ICENotifyToastOnStop", ref toastOnStop))
                {
                    C.NotifyToastOnStop = toastOnStop;
                    C.Save();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(toastHelp);
                }
            }

            bool flashOnStop = C.NotifyFlashTaskbarOnStop;
            var flashLabel = "Flash the taskbar icon when ICE stops (requires NotificationMaster)".Loc();
            var flashHelp = "Sent once per run, for the same stops as the Windows notification above.\nDoes nothing at all when NotificationMaster is not installed or not loaded, and never affects scheduling.".Loc();
            var flashRow = SettingsSearch.Row(flashLabel, flashHelp);
            if (flashRow)
            {
                if (ImGui.Checkbox(flashLabel + "###ICENotifyFlashTaskbarOnStop", ref flashOnStop))
                {
                    C.NotifyFlashTaskbarOnStop = flashOnStop;
                    C.Save();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(flashHelp);
                }
            }
            // 狀態提示跟著看得到的那一列走；兩列都被搜尋藏掉時才不畫。
            if ((toastRow || flashRow) && (toastOnStop || flashOnStop) && !Utils.HasPlugin(NotificationMasterIPC.Name))
            {
                ImGui.SameLine();
                ImGuiEx.Text(ImGuiColors.DalamudGrey, "(NotificationMaster is not loaded)".Loc());
            }

            #endregion
        }
    }
}
