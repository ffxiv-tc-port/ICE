using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using ICE.IPC;
using ICE.Ui;
using ICE.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using TcUiKit;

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
            ImGui.TextUnformatted("Item weights".Loc());
            TcUi.InfoMarker("Configure the weights for each item in the Gamba. Higher weight = more desirable.".Loc());
            ImGui.SameLine(0, TcUi.Px(16f));
            DrawSortButtons();
            foreach (var group in DisplayGroups())
            {
                if (ImGui.TreeNodeEx(group.Header, ImGuiTreeNodeFlags.DefaultOpen))
                {
                    ImGui.Indent();
                    foreach (var row in group.Rows)
                    {
                        var gamba = row.Item;
                        int weight = gamba.Weight;
                        ImGui.SetNextItemWidth(UiScale.Px(120f));
                        if (ImGui.InputInt(row.Label, ref weight))
                        {
                            gamba.Weight = weight;
                            C.Save();
                            displayGroups = null;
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
                if (sortBy == GambaSort.Weight)
                    weightsAtSort = SnapshotWeights();
                displayGroups = null;
            }
        }

        private sealed record GambaRow(Config.Gamba Item, string Label);
        private sealed record GambaGroup(string Header, List<GambaRow> Rows);

        // 契約：每幀只算指紋不配置；排序與列標籤只在指紋變了（清單內容／物件身分、排序方式、市價資料）或被設成 null 時重組。
        // 指紋含物件身分：清單被整份重建時舊列不能留著，否則改的是已經不在清單裡的物件。
        private static List<GambaGroup>? displayGroups;
        private static int displayKey;

        private static List<GambaGroup> DisplayGroups()
        {
            var key = DisplayKey();
            if (displayGroups != null && key == displayKey)
                return displayGroups;
            displayKey = key;
            displayGroups = BuildGroups();
            return displayGroups;
        }

        private static int DisplayKey()
        {
            var list = C.GambaItemWeights;
            var h = new HashCode();
            h.Add(RuntimeHelpers.GetHashCode(list));
            h.Add(list.Count);
            foreach (var g in list)
            {
                h.Add(RuntimeHelpers.GetHashCode(g));
                h.Add(g.ItemId);
                h.Add(g.Type);
            }
            h.Add(sortBy);
            h.Add(sortDescending);
            h.Add(weightsAtSort == null ? 0 : RuntimeHelpers.GetHashCode(weightsAtSort));
            if (sortBy == GambaSort.Market)
            {
                h.Add(TCToolboxMarketIPC.Revision);
                h.Add(C.MarketRecentSaleDays);
            }
            return h.ToHashCode();
        }

        private static List<GambaGroup> BuildGroups()
        {
            var result = new List<GambaGroup>();
            foreach (GambaType type in Enum.GetValues(typeof(GambaType)))
            {
                var itemsType = SortForDisplay(C.GambaItemWeights.Where(x => x.Type == type).OrderBy(x => x.ItemId).ToList());
                if (itemsType.Count == 0) continue;
                var rows = itemsType.Select(g => new GambaRow(g, $"[{g.ItemId}] {ReleasedName(g.ItemId) ?? "(not released on this client)".Loc()}##gamba_weight")).ToList();
                result.Add(new GambaGroup("?? (??)".Loc(type.ToString().Loc(), itemsType.Count) + $"##gamba_type_{type}", rows));
            }
            return result;
        }

        // 排序只影響這頁怎麼畫：轉盤用 FindWeight 依 ID 找權重、不看清單順序 ⇒ 不改 C.GambaItemWeights。
        private enum GambaSort { ItemId, Name, Weight, Market }
        private static GambaSort sortBy = GambaSort.ItemId;
        private static bool sortDescending;
        // 依權重排時用點擊當下的權重：否則一邊改權重、列一邊跳，+／- 按鈕下一下就按到別列。
        private static Dictionary<uint, int>? weightsAtSort;

        private static void DrawSortButtons()
        {
            if (sortBy == GambaSort.Market && !C.GambaUseMarketPrice)
            {
                sortBy = GambaSort.ItemId;
                sortDescending = false;
            }

            ImGui.TextUnformatted("Sort:".Loc());
            SortButton(GambaSort.ItemId, "Item ID".Loc(), null);
            SortButton(GambaSort.Name, "Name".Loc(), "Items not released on this client go last.".Loc());
            SortButton(GambaSort.Weight, "Weight".Loc(), "Uses the weights at the moment you click, so rows do not move while you edit; click again to re-sort (in the other direction).".Loc());
            if (C.GambaUseMarketPrice)
                SortButton(GambaSort.Market, "Market".Loc(), "Sorted by the price shown on each row. Items without a market price (no data, no recent sale, still being looked up) go last.".Loc());
        }

        /// <param name="extra">接在共用說明後面的那一段；說明只在滑鼠指著時才組。</param>
        private static void SortButton(GambaSort kind, string label, string? extra)
        {
            ImGui.SameLine();
            if (sortBy == kind)
                label += sortDescending ? " ▼" : " ▲";
            if (ImGui.SmallButton(label + $"###ICEGambaSort{kind}"))
            {
                if (sortBy == kind)
                    sortDescending = !sortDescending;
                else
                {
                    sortBy = kind;
                    sortDescending = kind is GambaSort.Weight or GambaSort.Market;
                }
                weightsAtSort = sortBy == GambaSort.Weight ? SnapshotWeights() : null;
            }
            if (ImGui.IsItemHovered())
            {
                var common = "Sorts the items inside each type; click again to reverse.\nOnly changes how this list is shown; the Cosmowheel does not use this order.".Loc();
                TcUi.Tooltip(extra == null ? common : common + "\n" + extra);
            }
        }

        private static Dictionary<uint, int> SnapshotWeights()
        {
            var weights = new Dictionary<uint, int>();
            foreach (var g in C.GambaItemWeights)
                weights.TryAdd(g.ItemId, g.Weight);
            return weights;
        }

        /// <param name="byItemId">已依道具編號由小到大排好的一組（回傳新清單，不改它）。</param>
        private static List<Config.Gamba> SortForDisplay(List<Config.Gamba> byItemId)
        {
            // 市價鍵＝市價格顯示的那個值（扣稅淨單價、套同一個 SaleWindow），畫面順序才和看到的價格一致。
            var window = TCToolboxMarketIPC.CurrentSaleWindow;
            Func<Config.Gamba, IComparable?> key = sortBy switch
            {
                GambaSort.Name => g => ReleasedName(g.ItemId),
                GambaSort.Weight => g => weightsAtSort != null && weightsAtSort.TryGetValue(g.ItemId, out var w) ? w : g.Weight,
                GambaSort.Market => g => MarketValueMath.NetUnitPrice(TCToolboxMarketIPC.Quote(g.ItemId), false, window),
                _ => g => g.ItemId,
            };
            return ShoppingSortMath.SortByKey(byItemId, key, sortDescending);
        }

        /// <summary>道具名稱；台服 Item 表對尚未開放的道具保留列但名稱留空，這種回 null。</summary>
        private static string? ReleasedName(uint itemId)
        {
            var name = ExcelItemHelper.GetName(itemId);
            return string.IsNullOrWhiteSpace(name) ? null : name;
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
            var chain = !busy && Utilities.MechaOps.MechaJoinChain.Running;
            var ready = !busy && !chain && Player.Available && Task_Gamba.CanRunManually();

            using (ImRaii.Disabled(!ready))
            {
                if (ImGui.Button("Run the Cosmowheel once now".Loc() + "###ICEGambaRunOnce"))
                    ManualRun.Start("立即執行一次宇宙好運道", Task_Gamba.Enqueue);
            }

            ImGuiEx.HelpMarker("Runs one Cosmowheel session using the weights below, then stops. This does NOT start ICE's mission automation.".Loc());

            if (busy)
                ImGuiEx.Text(ImGuiColors.DalamudYellow, "ICE is already running something; stop it first.".Loc());
            else if (chain)
                ImGuiEx.Text(ImGuiColors.DalamudYellow, ManualRun.ChainRunningText());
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
