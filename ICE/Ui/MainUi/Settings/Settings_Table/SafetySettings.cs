using Dalamud.Interface.Colors;
using ICE.Utilities.ImGuiTools;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ICE.Ui.MainUi.Settings.Settings_Table
{
    internal class SafetySettings
    {
        // 📌 widget 的值一律「在使用點當場讀 C」，不要用 `private static x = C.某鍵;` 當暫存：
        //    static 初始化器**一輩子只跑一次**（型別第一次被碰到的那一刻），不保證在設定載入／遷移之後。
        //    症狀是「顯示舊值」：使用者一動控件就把那個舊值寫回設定，已經遷移好的值被靜默還原。

        public static void Draw()
        {
            var maxRerollsLabel = "Stop after this many failed rerolls".Loc();
            var maxRerollsHelp = ("Stops the plugin after this many consecutive rerolls that found no mission. 0 disables the limit.\n" +
                "Without it an empty candidate pool makes the plugin reroll forever with no indication at all - " +
                "the usual cause is 'disable mission after gold' combined with every currently available mission " +
                "already being golded.\n" +
                "Consider 'Prioritize missions without a gold star' instead: it only reorders, it never removes " +
                "missions from the pool.").Loc();
            if (SettingsSearch.Row(maxRerollsLabel, maxRerollsHelp))
            {
                var maxRerolls = C.MaxConsecutiveRerolls;
                ImGui.SetNextItemWidth(UiScale.Px(120f));
                if (ImGui.InputInt(maxRerollsLabel + "###ICEMaxRerolls", ref maxRerolls))
                {
                    if (maxRerolls < 0) maxRerolls = 0;
                    C.MaxConsecutiveRerolls = maxRerolls;
                    C.Save();
                }
                ImGuiEx.HelpMarker(maxRerollsHelp);
            }

            var autoSwitchJobLabel = "Switch class instead of stopping".Loc();
            var autoSwitchJobHelp = ("When the reroll limit above is reached, look for the next class in your class priority order \n" +
                "that still has missions without a gold star and switch to it, instead of stopping right away. \n" +
                "Stopping is still what happens once every class has been tried.\n" +
                "It only switches to a class you own a gear set for whose main hand weapon is actually on you - \n" +
                "anything else is skipped with a line in the log.\n" +
                "This equips gear, so it is off by default.").Loc();
            if (SettingsSearch.Row(autoSwitchJobLabel, autoSwitchJobHelp))
            {
                bool autoSwitchJob = C.AutoSwitchJobWhenPoolEmpty;
                if (ImGui.Checkbox(autoSwitchJobLabel + "###ICEAutoSwitchJob", ref autoSwitchJob))
                {
                    C.AutoSwitchJobWhenPoolEmpty = autoSwitchJob;
                    C.Save();
                }
                ImGuiEx.HelpMarker(autoSwitchJobHelp);
            }

            var rejectUnknownLabel = "Ignore non-Cosmic prompts".Loc();
            var rejectUnknownHelp = ("Warning! This is a safety feature to avoid joining random parties!\n" +
                "If you you uncheck this, YOU WILL JOIN random party invites.\n" +
                "You have been warned. Disable at your own risk.").Loc();
            if (SettingsSearch.Row(rejectUnknownLabel, rejectUnknownHelp))
            {
                bool rejectUnknownYesNo = C.RejectUnknownYesno;
                if (ImGui.Checkbox(rejectUnknownLabel + "###ICEIgnoreNonCosmicPrompts", ref rejectUnknownYesNo))
                {
                    C.RejectUnknownYesno = rejectUnknownYesNo;
                    C.Save();
                }
                ImGuiEx.HelpMarker(rejectUnknownHelp);
            }

            DrawUnexpectedYesnoSetting();
            var delayGrabLabel = "Add delay to mission menu".Loc();
            var delayGrabHelp = ("This is here for safety! If you want to decrease the delay between missions be my guest.\n" +
                "Safety is around... 250? If you're having animation locks you can absolutely increase it higher\n" +
                "Or if you're feeling daredevil. Lower it. I'm not your dad (will tell dad jokes though.").Loc();
            if (SettingsSearch.Row(delayGrabLabel, delayGrabHelp))
            {
                bool delayGrabMission = C.DelayGrabMission;
                if (ImGui.Checkbox(delayGrabLabel + "###ICEAddDelayMissionMenu", ref delayGrabMission))
                {
                    C.DelayGrabMission = delayGrabMission;
                    C.Save();
                }
                ImGuiEx.HelpMarker(delayGrabHelp);
                if (delayGrabMission)
                {
                    var delayAmount = C.DelayIncrease;
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    ImGui.SameLine();
                    if (ImGui.SliderInt("ms".Loc() + "###Mission", ref delayAmount, 0, 1000))
                    {
                        if (C.DelayIncrease != delayAmount)
                        {
                            C.DelayIncrease = delayAmount;
                            C.SaveDebounced();
                        }
                    }
                }
            }
            var delayCraftLabel = "Add delay to crafting menu".Loc();
            var delayCraftHelp = ("This is here for safety! If you want to decrease the delay before turnin be my guest.\n" +
                "Safety is around... 2500? If you're having animation locks you can absolutely increase it higher\n" +
                "Or if you're feeling daredevil. Lower it. I'm not your dad (will tell dad jokes though.").Loc();
            // 子選項「同一任務後續製作縮短延遲」算這一列的一部分：對到它的名字也顯示整列。
            if (SettingsSearch.Row(delayCraftLabel, delayCraftHelp, ShortMidLabel))
            {
                bool delayCraft = C.DelayCraft;
                if (ImGui.Checkbox(delayCraftLabel + "###ICEAddDelayCraftingMenu", ref delayCraft))
                {
                    C.DelayCraft = delayCraft;
                    C.Save();
                }
                ImGuiEx.HelpMarker(delayCraftHelp);
                if (delayCraft)
                {
                    var delayCraftAmount = C.DelayCraftIncrease;
                    ImGui.SetNextItemWidth(UiScale.Px(150));
                    ImGui.SameLine();
                    if (ImGui.SliderInt("ms".Loc() + "###Crafting", ref delayCraftAmount, 500, 5000))
                    {
                        if (C.DelayCraftIncrease != delayCraftAmount)
                        {
                            C.DelayCraftIncrease = delayCraftAmount;
                            C.SaveDebounced();
                        }
                    }

                    DrawCraftMidMissionDelay();
                }
            }

            // 「剩餘材料算不到金星就收手」。破壞性動作，所以預設是「關閉」，而且中間留了
            // 「只提示」這一檔 —— 判定依賴的計分模型只能靠實機才驗得完，先讓使用者用
            // 「只提示」對一個晚上的記錄檔，確認判斷準了再交給它真的收手。
            var goldUnreachableLabel = "When gold is no longer possible".Loc();
            var goldUnreachableHelp = ("Crafting missions hand you a fixed, limited amount of materials. Once a few crafts have come out " +
                "poorly the gold star can already be out of reach, and the plugin will still keep crafting until the " +
                "materials are gone.\n" +
                "This estimates the best score still reachable: current rating + (crafts you can still afford) x " +
                "(the highest rating a single item can be worth, which is the gold threshold divided by the number of " +
                "items the mission asks for).\n" +
                "It only applies while the only thing you are still waiting for is gold, i.e. 'Auto turnin' or " +
                "'Turnin at gold' is on for that mission.\n" +
                "Anything it cannot work out (rating not readable, teleporting, critical or time-graded missions) " +
                "counts as 'still possible' and nothing happens.\n" +
                "'Stop the mission' hands over to the routine the plugin already uses when materials run out. " +
                "Be aware of what that routine actually does: it clicks 'Report results' once and then abandons on " +
                "the next tick if the mission is still running, so a silver or bronze you had already earned can " +
                "still be thrown away.").Loc();
            if (SettingsSearch.Row(goldUnreachableLabel, goldUnreachableHelp))
            {
                var goldUnreachable = (int)C.CraftGoldUnreachable;
                string[] goldUnreachableOptions =
                [
                    "Off (keep crafting until materials run out)".Loc(),
                    "Notify only".Loc(),
                    "Stop the mission".Loc(),
                ];
                ImGui.SetNextItemWidth(UiScale.Px(320f));
                if (ImGui.Combo(goldUnreachableLabel + "###ICECraftGoldUnreachable",
                                ref goldUnreachable, goldUnreachableOptions, goldUnreachableOptions.Length))
                {
                    C.CraftGoldUnreachable = (GoldUnreachableAction)goldUnreachable;
                    C.Save();
                }
                ImGuiEx.HelpMarker(goldUnreachableHelp);
            }

            // 宇宙製作要用哪個求解器。透過 Artisan 的「臨時求解器」IPC 指定，
            // 不會寫進使用者的 Artisan 設定檔。
            // 🔴 這裡**只改設定、不呼叫 CosmicSolverOverride**：IPC 一律留在排程那一側，不放進繪製回呼。
            //    設定改動由 ICE.Tick 的 CosmicSolverOverride.SyncMission() 在下一幀處理。
            var craftSolverLabel = "Cosmic craft solver".Loc();
            var craftSolverHelp = ("Cosmic recipes are all expert recipes, but unless you assign a solver yourself Artisan picks " +
                "whichever one has the highest priority for that recipe, which is not always the expert solver.\n" +
                "This is applied through Artisan's temporary solver IPC: it is never written into your Artisan " +
                "settings, and it is handed back when the mission ends, when ICE stops and when the plugin unloads.\n" +
                "If your Artisan is too old to offer that IPC, or that solver is not available for the recipe, " +
                "the craft runs exactly as it did before and one line is written to the log.").Loc();
            if (SettingsSearch.Row(craftSolverLabel, craftSolverHelp))
            {
                var craftSolver = (int)C.CraftSolverOverride;
                string[] craftSolverOptions =
                [
                    "Default (do not override)".Loc(),
                    "Expert solver".Loc(),
                    "Raphael",
                ];
                ImGui.SetNextItemWidth(UiScale.Px(320f));
                if (ImGui.Combo(craftSolverLabel + "###ICECosmicCraftSolver",
                                ref craftSolver, craftSolverOptions, craftSolverOptions.Length))
                {
                    C.CraftSolverOverride = (CosmicCraftSolver)craftSolver;
                    C.Save();
                }
                ImGuiEx.HelpMarker(craftSolverHelp);
            }
            var jumpIfStuckLabel = "Jump if stuck during nav movement".Loc();
            var jumpIfStuckHelp = ("If you get stuck while navmesh moving, this will allow you to jump after a certain time has passed (3s currently)\n" +
                "NOTE: THIS IS EXPERIMENTAL. IT WORKS, BUT IT STILL LOOKS SUS. IF YOU SEE A POINT AND YOUR STUCK, REPORT IT PLEASE\n" +
                "through the logs function, and give info about it so we can fix it.").Loc();
            if (SettingsSearch.Row(jumpIfStuckLabel, jumpIfStuckHelp))
            {
                bool jumpIfStuck = C.JumpIfStuck;
                if (ImGui.Checkbox(jumpIfStuckLabel + "###ICEJumpIfStuck", ref jumpIfStuck))
                {
                    C.JumpIfStuck = jumpIfStuck;
                    C.Save();
                }
                ImGuiEx.HelpMarker(jumpIfStuckHelp);
            }
        }

        private static string ShortMidLabel => "Shorter delay for later crafts in the same mission".Loc();

        /// <summary>「製作選單延遲」的子選項：同一任務第二次起改短等待，出錯本場自動退回。</summary>
        private static void DrawCraftMidMissionDelay()
        {
            var shortMidLabel = ShortMidLabel;
            var shortMidHelp = ("The delay above is still used before the first craft of every mission.\n" +
                                "Later crafts in the same mission (Artisan just finished, the recipe window is still open) wait only this long.\n" +
                                "If anything goes wrong after a short wait (Artisan makes nothing, or the game reports a failed craft), " +
                                "the plugin goes back to the full delay above for the rest of this session and writes one line to the log.\n" +
                                "Off: unchanged - every craft waits the full delay.").Loc();
            bool shortMid = C.CraftShortDelayMidMission;
            if (ImGui.Checkbox(shortMidLabel + "###ICECraftShortDelayMidMission", ref shortMid))
            {
                C.CraftShortDelayMidMission = shortMid;
                C.Save();
            }
            ImGuiEx.HelpMarker(shortMidHelp);
            if (!shortMid)
                return;

            ImGui.SameLine();
            var shortMs = C.CraftMidMissionDelayMs;
            ImGui.SetNextItemWidth(UiScale.Px(150f));
            if (ImGui.SliderInt("ms".Loc() + "###CraftingMidMission", ref shortMs, 0, 1000))
            {
                if (C.CraftMidMissionDelayMs != shortMs)
                {
                    C.CraftMidMissionDelayMs = shortMs;
                    C.SaveDebounced();
                }
            }

            if (CraftSendPacing.FellBack)
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudGrey, "(back to full delay this session)".Loc());
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("A craft failed after a short wait, so the full delay is used until the plugin reloads. The log has the details.".Loc());
            }
        }

        /// <summary>
        /// 「其他確認框」的三檔開關。
        /// </summary>
        /// <remarks>
        /// 🔴 分成獨立的三檔而不是併進上面那個核取方塊：那個核取方塊<b>預設就是開的</b>，
        /// 把新檢查掛上去等於未經同意改掉所有既有使用者的行為。
        /// </remarks>
        private static void DrawUnexpectedYesnoSetting()
        {
            var unexpectedYesnoLabel = "Other confirmation dialogs".Loc();
            var unexpectedYesnoHelp = ("The option above only covers taking and abandoning missions. Everywhere else the plugin " +
                "presses Yes on a confirmation dialog by itself: repairing, switching gear sets, collectables " +
                "while fishing, the Cosmic Fortune wheel and handing in research materials. This decides what " +
                "happens when the dialog's text is not the one expected there.\n" +
                "'Always confirm' is how the plugin used to behave - the dialog text is not even read, so it " +
                "costs nothing. If you saved your settings before 'Cancel anything unrecognised' became the " +
                "default, you are still on this one; switch here if you want the check.\n" +
                "'Log the text only' changes nothing at all. It still presses Yes, it just writes the text of " +
                "every dialog it did not recognise into the log, so you can check the matching is right before " +
                "you let it act on it.\n" +
                "'Cancel anything unrecognised' (the default) presses No instead, and writes a line into the log. Pressing No " +
                "rather than doing nothing is deliberate: a stray dialog left open would block the plugin " +
                "forever.\n" +
                "What counts as 'expected' is read from the game's own text data, so it follows your client " +
                "language automatically.").Loc();
            if (!SettingsSearch.Row(unexpectedYesnoLabel, unexpectedYesnoHelp))
                return;

            var unexpectedYesno = (int)C.UnexpectedYesno;
            string[] unexpectedYesnoOptions =
            [
                "Always confirm (does not read the text)".Loc(),
                "Log the text only".Loc(),
                "Cancel anything unrecognised (default)".Loc(),
            ];
            ImGui.SetNextItemWidth(UiScale.Px(320f));
            if (ImGui.Combo(unexpectedYesnoLabel + "###ICEUnexpectedYesno",
                            ref unexpectedYesno, unexpectedYesnoOptions, unexpectedYesnoOptions.Length))
            {
                C.UnexpectedYesno = (UnexpectedYesnoAction)unexpectedYesno;
                C.Save();
            }
            ImGuiEx.HelpMarker(unexpectedYesnoHelp);

            if (C.UnexpectedYesno == UnexpectedYesnoAction.AlwaysConfirm)
                return;

            // 「不知道」本身要在列上看得見：某個情境沒有比對基準時，這一檔對它就是沒有作用，
            // 而那件事只藏在 tooltip 裡的話跟「有在保護」長得一模一樣。
            var unguarded = new List<string>();
            foreach (var situation in Enum.GetValues<YesnoSituation>())
            {
                if (!YesnoGuard.HasMarkers(situation))
                    unguarded.Add(SituationLabel(situation));
            }

            if (unguarded.Count > 0)
            {
                ImGuiEx.TextWrapped(ImGuiColors.DalamudOrange,
                    "No text to match against for: ??. Those are only logged, never cancelled.".Loc(string.Join("、", unguarded)));
            }
        }

        private static string SituationLabel(YesnoSituation situation) => situation switch
        {
            YesnoSituation.Repair => "Repairing".Loc(),
            YesnoSituation.GearsetMainHand => "Gear set switching".Loc(),
            YesnoSituation.FishingCollect => "Collectables".Loc(),
            YesnoSituation.Lottery => "Cosmic Fortune".Loc(),
            YesnoSituation.RelicTurnin => "Research material handover".Loc(),
            _ => situation.ToString(),
        };
    }
}
