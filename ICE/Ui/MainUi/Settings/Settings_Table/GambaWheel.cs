using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using ICE.IPC;
using ICE.Ui;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ICE.Ui.SettingTabs
{
    internal class GambaWheel
    {
        // 📌 widget 的值一律「在使用點當場讀 C」，不要用 `private static x = C.某鍵;` 當暫存：
        //    static 初始化器一輩子只跑一次，畫出來的可能是設定載入／遷移之前的舊值，使用者一動控件就把舊值寫回去。

        public static void Draw()
        {
            DrawManualRun();
            ImGui.Separator();

            bool gambaEnabled = C.GambaEnabled;
            if (ImGui.Checkbox("Enable Auto Gamba".Loc() + "###ICEEnableAutoGamba", ref gambaEnabled))
            {
                C.GambaEnabled = gambaEnabled;
                C.Save();
            }
            ImGuiEx.HelpMarker("If you want to let it auto select the wheels and gamba, enable this. When enabled, opening the gamble wheel window starts it automatically. If you want to not auto run when you're running the gamble wheel, disable this.".Loc());
            var gambaCreditsMinimum = C.GambaCreditsMinimum;
            ImGui.SetNextItemWidth(UiScale.Px(150));
            if (ImGui.SliderInt("Mininum credits to keep".Loc() + "###ICEGambaCreditsMinimum", ref gambaCreditsMinimum, 0, 10000))
            {
                C.GambaCreditsMinimum = gambaCreditsMinimum;
                C.SaveDebounced();
            }
            bool gambaBetween = C.GambaBetweenRuns;
            if (ImGui.Checkbox("Gamble Between Runs".Loc() + "###ICEGambaBetweenRuns", ref gambaBetween))
            {
                C.GambaBetweenRuns = gambaBetween;
                C.Save();
            }
            ImGui.SameLine();
            GambaSlider();
            var gambaDelay = C.GambaDelay;
            ImGui.SetNextItemWidth(UiScale.Px(150));
            if (ImGui.SliderInt("Gamba Delay".Loc() + "###ICEGambaDelay", ref gambaDelay, 50, 2000))
            {
                C.GambaDelay = gambaDelay;
                C.SaveDebounced();
            }

            bool gambaPreferSmallerWheel = C.GambaPreferSmallerWheel;
            if (ImGui.Checkbox("Prefer smaller wheel".Loc() + "###ICEGambaPreferSmallerWheel", ref gambaPreferSmallerWheel))
            {
                C.GambaPreferSmallerWheel = gambaPreferSmallerWheel;
                C.Save();
            }
            ImGuiEx.HelpMarker("This will make the Gamba prefer wheels with less items.".Loc());
            DrawWeightSource();
            ImGui.Separator();
            ImGui.TextUnformatted("Configure the weights for each item in the Gamba. Higher weight = more desirable.".Loc());
            ImGui.Spacing();
            foreach (GambaType type in Enum.GetValues(typeof(GambaType)))
            {
                var itemsType = C.GambaItemWeights.Where(x => x.Type == type).OrderBy(x => x.ItemId).ToList();
                if (itemsType.Count == 0) continue;
                if (ImGui.TreeNodeEx("?? (??)".Loc(type.ToString().Loc(), itemsType.Count) + $"##gamba_type_{type}", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    ImGui.Indent();
                    foreach (var gamba in itemsType)
                    {
                        var itemName = ExcelItemHelper.GetName(gamba.ItemId);
                        // 台服的 Item 表對「尚未開放的道具」會保留列但把 Name 留成空字串；
                        // ExcelItemHelper.GetName 只處理「找不到列」的情況會回 #id，
                        // 名稱為空時會原樣回傳空字串，UI 上就變成「[47973] 」後面一片空白。
                        if (string.IsNullOrWhiteSpace(itemName))
                            itemName = "(not released on this client)".Loc();
                        int weight = gamba.Weight;
                        ImGui.SetNextItemWidth(UiScale.Px(120f));
                        if (ImGui.InputInt($"[{gamba.ItemId}] {itemName}##gamba_weight", ref weight))
                        {
                            gamba.Weight = weight;
                            C.Save();
                        }
                        if (C.GambaUseMarketPrice)
                        {
                            ImGui.SameLine();
                            MarketPriceCell.Draw(gamba.ItemId);
                        }
                    }
                    ImGui.Unindent();
                    ImGui.TreePop();
                }
            }
            if (ImGui.Button("Reset Weights".Loc() + "###ICEResetGambaWeights"))
            {
                Task_Gamba.EnsureGambaWeightsInitialized(true);
            }
        }

        /// <summary>權重來源（手動／市價）。市價模式只改「怎麼比兩邊」，手動權重照樣保留、可編輯。</summary>
        private static void DrawWeightSource()
        {
            ImGui.TextUnformatted("Weight source:".Loc());
            ImGui.SameLine();
            var market = C.GambaUseMarketPrice;
            if (ImGui.RadioButton("Manual".Loc() + "###ICEGambaWeightManual", !market))
            {
                C.GambaUseMarketPrice = false;
                C.Save();
            }
            ImGui.SameLine();
            if (ImGui.RadioButton("Market price".Loc() + "###ICEGambaWeightMarket", market))
            {
                C.GambaUseMarketPrice = true;
                C.Save();
            }
            ImGuiEx.HelpMarker(("Market price: pick the wheel whose average prize is worth more Gil on your home world (prices come from TCToolbox, which looks them up on Universalis).\n" +
                                "Items that cannot be traded, have no market data, or are still being looked up use your manual weight times the Gil-per-point value below, so they are never dropped.\n" +
                                "If TCToolbox is not available, your manual weights are used and a chat message tells you once.").Loc());

            if (!C.GambaUseMarketPrice)
                return;

            TCToolboxMarketIPC.Request(C.GambaItemWeights.Select(x => x.ItemId));

            var gilPerWeight = C.GambaGilPerWeight;
            ImGui.SetNextItemWidth(UiScale.Px(120f));
            if (ImGui.InputInt("Gil per manual weight point".Loc() + "###ICEGambaGilPerWeight", ref gilPerWeight, 100))
            {
                C.GambaGilPerWeight = Math.Max(0, gilPerWeight);
                C.SaveDebounced();
            }
            ImGuiEx.HelpMarker("Only for items without a market price: a manual weight of 25 counts as 25 times this many Gil.".Loc());
            MarketPriceCell.DrawRecentSaleDays("ICEGambaRecentSaleDays");

            if (!TCToolboxMarketIPC.Available)
                ImGuiEx.Text(ImGuiColors.DalamudOrange, "Market prices unavailable (??); manual weights are used.".Loc(TCToolboxMarketIPC.UnavailableReason));
        }

        /// <summary>
        /// 手動觸發一次轉盤（不必打開 <c>GambaEnabled</c>）。
        /// 🔴 <c>GambaEnabled</c> 會在 WKSLottery 出現時呼叫 <c>SchedulerMain.EnablePlugin()</c>
        /// 把整套 ICE 任務排程叫起來（<c>GenericManager.DelayedTick</c>），完全不是同一件事。
        /// 這裡直接走 <see cref="Task_Gamba.Enqueue"/>：排一串轉盤專用的任務，跑完就回 Idle。
        /// </summary>
        private static void DrawManualRun()
        {
            var busy = SchedulerMain.State != IceState.Idle || P.TaskManager.NumQueuedTasks > 0;
            var ready = !busy && Player.Available && Task_Gamba.CanRunManually();

            using (ImRaii.Disabled(!ready))
            {
                if (ImGui.Button("Run the Cosmowheel once now".Loc() + "###ICEGambaRunOnce"))
                    ManualRun.Start("立即執行一次宇宙好運道", Task_Gamba.Enqueue);
            }

            ImGuiEx.HelpMarker("Runs one Cosmowheel session using the weights below, then stops. This does NOT start ICE's mission automation.".Loc());

            if (busy)
                ImGuiEx.Text(ImGuiColors.DalamudYellow, "ICE is already running something; stop it first.".Loc());
            else if (!ready)
                ImGuiEx.Text(ImGuiColors.DalamudGrey, "Go to a cosmic exploration zone (or open the Cosmowheel) first.".Loc());
        }

        private static int[] allowedValues = { 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000, 10000 };
        private static void GambaSlider()
        {
            int currentIndex = Array.IndexOf(allowedValues, C.GambaAtAmount);
            if (currentIndex == -1)
            {
                currentIndex = 0;
                C.GambaAtAmount = allowedValues[0];
                C.SaveDebounced();
            }

            ImGui.SetNextItemWidth(UiScale.Px(150));
            if (ImGui.SliderInt("Start Gambling @".Loc() + "###ICEGambaAtAmount", ref currentIndex, 0, allowedValues.Length - 1,
                allowedValues[currentIndex].ToString()))
            {
                C.GambaAtAmount = allowedValues[currentIndex];
                C.SaveDebounced();
            }
        }
    }
}
