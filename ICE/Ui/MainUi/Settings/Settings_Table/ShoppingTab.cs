using TcUiKit;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using ECommons;
using ICE.Config;
using ICE.IPC;
using ICE.Ui;
using ICE.Utilities.Cosmic_Helper;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace ICE.Ui.MainUi.Settings.Settings_Table
{
    internal class ShoppingTab
    {
        private static string ItemSearch = string.Empty;

        // 已回報過的無效採購項目，避免在繪製路徑上每幀重複寫 log。
        private static readonly HashSet<uint> ReportedBadShoppingItems = [];

        public static unsafe void Draw()
        {
            bool BuyItems = C.BuyItems;

            if (ImGui.Checkbox("Buy Items".Loc() + "###ICEBuyItems", ref BuyItems))
            {
                C.BuyItems = BuyItems;
                C.StopOnceHitCosmoCredits = false;
                C.SaveUrgent();
            }

            int buyAtAmount = C.CosmoBuyAtAmount;
            ImGui.SetNextItemWidth(UiScale.Px(150));
            if (ImGui.InputInt("Go buy items when you reach".Loc() + "###ICECosmoBuyAtAmount", ref buyAtAmount, 1))
            {
                if (buyAtAmount < 0)
                    buyAtAmount = 0;
                if (buyAtAmount > 30000)
                    buyAtAmount = 30000;
                C.CosmoBuyAtAmount = buyAtAmount;
                C.SaveUrgent();
            }

            DrawAlreadyLearnedPromptOption();

            CheckConfigState();
            if (Task_BuyCosmoItems.CanPurchaseAnyItem())
            {
                ImGui.Text("You can buy cosmocredit items from the list!".Loc());
            }
            else
            {
                ImGui.Text("You can't buy any items with your current credit value/items (tis fine, this just a test)".Loc());
            }

            DrawManualRun();

            DrawVoucherExchange();

            if (ImGui.Button("Add Items to List".Loc() + "###ICEAddItemsToList"))
            {
                ImGui.OpenPopup("CosmocreditMateriaPopup");
            }

            ImGui.SetNextWindowSize(new Vector2(UiScale.Px(400), 0), ImGuiCond.Appearing);

            if (ImGui.BeginPopup("CosmocreditMateriaPopup"))
            {
                ImGui.SetNextItemWidth(UiScale.Px(380));
                ImGui.InputText("##Item Search", ref ItemSearch, 256);

                ImGui.Spacing();

                // Remove BeginChild and use table scrolling instead
                if (ImGui.BeginTable("Cosmo Materia Shop", 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg, new Vector2(0, UiScale.Px(250))))
                {
                    ImGui.TableSetupColumn("Icons", ImGuiTableColumnFlags.WidthFixed, UiScale.Px(20));
                    ImGui.TableSetupColumn("Names", ImGuiTableColumnFlags.WidthStretch);

                    foreach (var item in Shop_Cosmocredits.CosmocreditShop)
                    {
                        var id = item.Key;
                        if (Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out var itemInfo))
                        {
                            var name = itemInfo.Name.ToString();

                            if (!ItemSearch.IsNullOrWhitespace() && !name.ToLower().Contains(ItemSearch.ToLower()))
                            {
                                continue;
                            }

                            ImGui.TableNextRow();
                            ImGui.TableSetColumnIndex(0);
                            ImGui.PushID(id);
                            if (itemInfo.Icon is { } itemIcon && Svc.Texture.TryGetFromGameIcon((int)itemIcon, out var texture))
                            {
                                ImGui.Image(texture.GetWrapOrEmpty().Handle, UiScale.Px(20, 20));
                            }
                            ImGui.TableNextColumn();
                            ImGui.Text($"{itemInfo.Name}");
                            if (ImGui.IsItemHovered() && ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            {
                                AddItem(id);
                                C.Save();
                            }
                            ImGui.PopID();
                        }
                    }
                    ImGui.EndTable();
                }

                ImGui.EndPopup();
            }

            ImGui.Text("Order Count ??".Loc(C.CosmoShoppingOrder.Count));

            var marketRank = DrawMarketSortOption();

            if (ImGui.BeginTable("Current Shopping List", 13, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders))
            {
                ImGui.TableSetupColumn("#");
                ImGui.TableSetupColumn("Up".Loc());
                ImGui.TableSetupColumn("Down".Loc());
                ImGui.TableSetupColumn("Name".Loc());
                ImGui.TableSetupColumn("Have".Loc());
                ImGui.TableSetupColumn("Cost".Loc());
                ImGui.TableSetupColumn("Market".Loc());
                ImGui.TableSetupColumn("Kind".Loc());
                ImGui.TableSetupColumn("Keep".Loc());
                ImGui.TableSetupColumn("Buy".Loc());
                ImGui.TableSetupColumn("Keep Buying".Loc());
                ImGui.TableSetupColumn("Skip If Learned".Loc());
                ImGui.TableSetupColumn("Remove".Loc());

                DrawSortableHeaders(marketRank != null);

                for (int i = 0; i < C.CosmoShoppingOrder.Count; i++)
                {
                    uint itemId = C.CosmoShoppingOrder[i];

                    // CosmoShoppingOrder／CosmoShopping 都來自設定檔（使用者可編輯、也可能是別的版本或別的服留下來的）：
                    // 兩者可能不同步，道具 id 也可能不存在於台服的 Item 表。字典索引子擲 KeyNotFoundException、
                    // GetRow() 擲 ArgumentOutOfRangeException，而這裡在繪製路徑上 —— 所以兩邊都用 Try 版本。
                    if (!C.CosmoShopping.TryGetValue(itemId, out var setting) ||
                        !Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var itemInfo))
                    {
                        if (ReportedBadShoppingItems.Add(itemId))
                            IceLogging.Info($"採購清單：略過項目 {itemId}（設定檔沒有對應設定，或台服 Item 表查無此列）。", "[ShoppingTab]");

                        continue;
                    }

                    ImGui.TableNextRow();

                    ImGui.PushID(itemId);

                    // 實際購買順位：依市價排序生效時取市價順位，否則就是這一列的位置。
                    ImGui.TableSetColumnIndex(0);
                    var buyPosition = marketRank != null && marketRank.TryGetValue(itemId, out var rank) ? rank : i + 1;
                    if (buyPosition != i + 1)
                        ImGui.TextColored(ImGuiColors.ParsedGold, $"{buyPosition}");
                    else
                        ImGui.TextUnformatted($"{buyPosition}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(BuyPositionTooltip(marketRank != null));

                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(i == 0))
                    {
                        if (ImGuiEx.IconButton(FontAwesomeIcon.ArrowUp, $"##drag_{itemId}"))
                        {
                            MoveItemUp(itemId);
                            sortColumn = -1;
                            C.Save();
                        }
                    }

                    ImGui.TableNextColumn();
                    if (ImGuiEx.IconButton(FontAwesomeIcon.ArrowDown, $"##drag_{itemId}"))
                    {
                        MoveItemDown(itemId);
                        sortColumn = -1;
                        C.Save();
                    }

                    // Name
                    ImGui.TableNextColumn();
                    if (itemInfo.Icon is { } itemIcon && Svc.Texture.TryGetFromGameIcon((int)itemIcon, out var texture))
                    {
                        ImGui.Image(texture.GetWrapOrEmpty().Handle, new Vector2(24, 24));
                        ImGui.SameLine();
                    }
                    ImGui.Text($"{itemInfo.Name}");

                    ImGui.TableNextColumn();
                    PlayerHelper.GetItemCount(itemId, out var count);
                    ImGui.Text($"{count}");
                    DrawUnlockTag(itemId, setting);

                    // Cost
                    ImGui.TableNextColumn();
                    if (Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var shopInfo))
                    {
                        ImGui.Text($"{shopInfo.Cost}");
                    }

                    // Market：只在市價排序開著時畫，關著的人表格內容與原本相同（多一欄空白）。
                    ImGui.TableNextColumn();
                    if (C.CosmoShoppingSortByMarket)
                        MarketPriceCell.Draw(itemId, Task_BuyCosmoItems.ValuePerCredit(itemId));

                    // 種類＝兌換視窗的分頁；滑過看是 NPC 選單哪一家。
                    ImGui.TableNextColumn();
                    if (shopInfo != null && shopInfo.Category != 0)
                    {
                        ImGui.Text(Task_BuyCosmoItems.CategoryName(shopInfo.Category));
                        if (ImGui.IsItemHovered() && Shop_Cosmocredits.ShopNameById.TryGetValue(shopInfo.ShopId, out var shopName))
                            ImGui.SetTooltip(shopName);
                    }
                    else
                    {
                        ImGui.TextDisabled("?");
                    }

                    // Keep Amount
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(UiScale.Px(80));
                    var keepAmount = setting.KeepAmount;
                    if (ImGui.InputInt($"##keep_{itemId}", ref keepAmount))
                    {
                        setting.KeepAmount = keepAmount;
                        C.SaveUrgent();
                    }

                    // Buy Amount
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(UiScale.Px(80));
                    var buyAmount = setting.BuyAmount;
                    if (ImGui.InputInt($"##buy_{itemId}", ref buyAmount))
                    {
                        setting.BuyAmount = buyAmount;
                        C.SaveUrgent();
                    }

                    // Keep Buying
                    ImGui.TableNextColumn();
                    var keepBuying = setting.KeepBuying;
                    if (ImGui.Checkbox($"##keepbuying_{itemId}", ref keepBuying))
                    {
                        foreach (var enabled in C.CosmoShopping)
                        {
                            enabled.Value.KeepBuying = false;
                        }

                        setting.KeepBuying = keepBuying;
                        C.SaveUrgent();
                    }

                    // Skip If Learned
                    // 逐項而不是全域：這幾件道具是**可交易**的，有人買來就是要賣掉。
                    // 全域開關表達不出「擋樂譜、但別擋我要轉賣的那件」。
                    ImGui.TableNextColumn();
                    var skipIfUnlocked = setting.SkipIfUnlocked;
                    if (ImGui.Checkbox($"##skiplearned_{itemId}", ref skipIfUnlocked))
                    {
                        setting.SkipIfUnlocked = skipIfUnlocked;
                        C.SaveUrgent();
                    }
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(("On: stop buying this item once the game reports that you have already learned it.\n" +
                                          "Orchestrion rolls and emote manuals disappear from your bags when learned, so Keep can never be reached and Keep Buying would drain your credits.\n" +
                                          "Leave this off if you buy this item in order to resell it.").Loc());
                    }

                    // Remove Button
                    ImGui.TableNextColumn();
                    if (ImGuiEx.IconButton(Dalamud.Interface.FontAwesomeIcon.Trash, "##Remove Item"))
                    {
                        RemoveItem(itemId);
                        C.SaveUrgent();
                    }

                    ImGui.PopID();
                }

                ImGui.EndTable();
            }
        }
        /// <summary>手動買一輪（不必打開 Buy Items、不看信用點門檻），比照轉盤分頁的「立即執行一次宇宙好運道」。</summary>
        /// <remarks>主視窗的停止鈕在排程 Idle 時是停用的，所以跑的時候這裡另給一顆，走同一個 <see cref="SchedulerMain.DisablePlugin"/>。</remarks>
        private static void DrawManualRun()
        {
            var running = ManualRun.Active;
            var blocked = running ? null : Task_BuyCosmoItems.ManualRunBlockedReason();
            using (ImRaii.Disabled(running || blocked != null))
            {
                if (ImGui.Button("Buy one round from the list now".Loc() + "###ICECosmoBuyOnce"))
                    Task_BuyCosmoItems.EnqueueManualRun();
            }

            ImGuiEx.HelpMarker(("Goes to the credit vendor and buys from the list once (Keep, Buy and Keep Buying, in the actual buying order), then stops.\n" +
                                "Buy Items does not need to be on, and the credit threshold above is ignored. This does NOT start ICE's mission automation.\n" +
                                "To stop it midway, use the Stop button that appears here, /ice stop, or the emergency stop.").Loc());

            if (running)
            {
                ImGui.SameLine();
                if (ImGui.Button("Stop".Loc() + "###ICECosmoBuyOnceStop"))
                    SchedulerMain.DisablePlugin(StopReasons.User, byUser: true);
            }
            else if (blocked != null)
            {
                ImGuiEx.Text(ImGuiColors.DalamudGrey, blocked);
            }
        }

        /// <summary>探索計畫票據換證書：自動開關、門檻、立即換一輪（走 ManualRun，期間暫停 YesAlready）。</summary>
        private static void DrawVoucherExchange()
        {
            ImGui.Separator();
            PlayerHelper.GetItemCount(Task_VoucherExchange.VoucherItemId, out var vouchers);
            PlayerHelper.GetItemCount(Task_VoucherExchange.CertificateItemId, out var certificates);

            var enabled = C.VoucherExchangeEnabled;
            if (ImGui.Checkbox("Exchange vouchers for certificates".Loc() + "###ICEVoucherExchange", ref enabled))
            {
                C.VoucherExchangeEnabled = enabled;
                C.SaveUrgent();
            }
            ImGuiEx.HelpMarker(("When returning to base, trade Phaenna exploration vouchers for certificates (NPC menu: exploration vouchers).\n" +
                                "100 vouchers per certificate, at most 9 per trade; trades until fewer than 100 vouchers are left.\n" +
                                "Split voucher stacks are merged first. Other items in that shop are never bought.").Loc());

            var at = C.VoucherExchangeAtAmount;
            ImGui.SetNextItemWidth(UiScale.Px(150));
            if (ImGui.InputInt("Exchange when vouchers reach".Loc() + "###ICEVoucherExchangeAt", ref at, 100))
            {
                C.VoucherExchangeAtAmount = Math.Clamp(at, 100, 9999);
                C.SaveUrgent();
            }

            ImGui.TextUnformatted("Vouchers: ??  Certificates: ??".Loc(vouchers, certificates));

            var running = ManualRun.Active;
            var blocked = running ? null : Task_VoucherExchange.ManualRunBlockedReason();
            using (ImRaii.Disabled(running || blocked != null))
            {
                if (ImGui.Button("Exchange one round now".Loc() + "###ICEVoucherExchangeOnce"))
                    Task_VoucherExchange.EnqueueManualRun();
            }
            ImGuiEx.HelpMarker(("Goes to the credit vendor and trades vouchers for certificates once, then stops.\n" +
                                "The switch and threshold above are ignored. This does NOT start ICE's mission automation.").Loc());
            if (!running && blocked != null)
                ImGuiEx.Text(ImGuiColors.DalamudGrey, blocked);
            ImGui.Separator();
        }

        private const int NameColumn = 3;
        private const int MarketColumn = 6;
        private static readonly string[] HeaderLabels =
            ["#", "Up", "Down", "Name", "Have", "Cost", "Market", "Kind", "Keep", "Buy", "Keep Buying", "Skip If Learned", "Remove"];

        // 最後一次點標題排序的欄位與方向（只用來畫箭頭與決定下一次點擊的方向）；-1＝目前不是照某欄排的。
        private static int sortColumn = -1;
        private static bool sortDescending;

        /// <summary>自畫標題列：可排序的欄位點一下就依該欄重排手動順序並存檔，再點同一欄反過來。</summary>
        /// <remarks>只在點擊的那一下排一次，之後上下箭頭照樣能微調；不用 ImGui 內建排序（它在表格初次出現時也會報「要排序」）。</remarks>
        private static void DrawSortableHeaders(bool marketShown)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            for (var col = 0; col < HeaderLabels.Length; col++)
            {
                ImGui.TableSetColumnIndex(col);
                var key = SortKey(col, marketShown);
                var label = col == 0 ? HeaderLabels[col] : HeaderLabels[col].Loc();
                if (key != null && col == sortColumn)
                    label += sortDescending ? " ▼" : " ▲";
                ImGui.TableHeader(label + $"###ICECosmoHeader{col}");

                if (col == 0 && ImGui.IsItemHovered())
                    ImGui.SetTooltip(BuyPositionTooltip(marketShown));
                if (key == null)
                    continue;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(("Click to sort the list by this column; click again to reverse.\n" +
                                      "This rewrites your manual order (the arrows still fine-tune it). Items without a value go last.").Loc());
                if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                    ApplySort(col, key);
            }
        }

        private static void ApplySort(int col, Func<uint, IComparable?> key)
        {
            if (sortColumn == col)
                sortDescending = !sortDescending;
            else
            {
                sortColumn = col;
                sortDescending = col != NameColumn;
            }

            var sorted = ShoppingSortMath.SortByKey(C.CosmoShoppingOrder, key, sortDescending);
            C.CosmoShoppingOrder.Clear();
            C.CosmoShoppingOrder.AddRange(sorted);
            C.Save();
        }

        /// <summary>欄位的排序鍵；null＝這一欄不能排。鍵回 null 的道具排最後。</summary>
        private static Func<uint, IComparable?>? SortKey(int col, bool marketShown) => col switch
        {
            NameColumn => id => Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out var row) ? row.Name.ToString() : null,
            4 => id => PlayerHelper.GetItemCount(id, out var have) ? have : null,
            5 => id => Shop_Cosmocredits.CosmocreditShop.TryGetValue(id, out var shop) ? shop.Cost : null,
            MarketColumn when marketShown => id => Task_BuyCosmoItems.ValuePerCredit(id),
            8 => id => C.CosmoShopping.TryGetValue(id, out var s) ? s.KeepAmount : null,
            9 => id => C.CosmoShopping.TryGetValue(id, out var s) ? s.BuyAmount : null,
            10 => id => C.CosmoShopping.TryGetValue(id, out var s) ? s.KeepBuying : null,
            11 => id => C.CosmoShopping.TryGetValue(id, out var s) ? s.SkipIfUnlocked : null,
            _ => null,
        };

        private static string BuyPositionTooltip(bool byMarket) => byMarket
            ? ("Actual buying position. Items with a market price are bought by value per credit, so their position can differ from the row (shown in gold);\n" +
               "items without a market price, or with no recent sale, keep their row position.").Loc()
            : "Actual buying position: the row order.".Loc();

        /// <summary>市價排序開關；開著且連得上時回「道具 → 實際購買順位（1 起算）」，否則 null。</summary>
        /// <remarks>上下箭頭仍然編輯手動順序（存檔的是手動順序）；沒市價的道具在實際順序裡留在手動原位。</remarks>
        private static Dictionary<uint, int>? DrawMarketSortOption()
        {
            var sortByMarket = C.CosmoShoppingSortByMarket;
            if (ImGui.Checkbox("Sort by market value per credit".Loc() + "###ICECosmoSortByMarket", ref sortByMarket))
            {
                C.CosmoShoppingSortByMarket = sortByMarket;
                C.SaveUrgent();
            }
            ImGuiEx.HelpMarker(("Buys first the items that are worth the most Gil per credit on your home world (prices come from TCToolbox, which looks them up on Universalis).\n" +
                                "Your list, amounts and manual order are kept; the arrows still edit the manual order.\n" +
                                "Items without a market price stay at their manual position. If TCToolbox is not available, the manual order is used and a chat message tells you once.").Loc());

            if (!sortByMarket)
                return null;

            MarketPriceCell.DrawRecentSaleDays("ICECosmoRecentSaleDays");
            var order = Task_BuyCosmoItems.EffectiveShoppingOrder(out var byMarket);
            if (!byMarket)
            {
                ImGuiEx.Text(ImGuiColors.DalamudOrange, "Market prices unavailable (??); the manual order is used.".Loc(TCToolboxMarketIPC.UnavailableReason));
                return null;
            }

            var rank = new Dictionary<uint, int>();
            for (var i = 0; i < order.Count; i++)
                rank.TryAdd(order[i], i + 1);
            return rank;
        }

        /// <summary>
        /// 全域開關：遇到遊戲自己的「你已經學會這個了」確認框要不要放棄該件。
        /// </summary>
        /// <remarks>
        /// 做成全域而不是逐項，是因為這個判斷的依據是**遊戲跳出來的那句話**，
        /// 不是採購清單上的某一列 —— 它連沒被列進清單的道具都擋得到。
        /// 只想擋特定幾件的人請用清單裡的「已學會就不買」欄。
        /// </remarks>
        private static void DrawAlreadyLearnedPromptOption()
        {
            bool heedLearned = C.HeedAlreadyLearnedPrompt;
            if (ImGui.Checkbox("Heed the game's already-learned warning".Loc() + "###ICEHeedAlreadyLearned", ref heedLearned))
            {
                C.HeedAlreadyLearnedPrompt = heedLearned;
                C.SaveUrgent();
            }
            ImGui.SameLine();
            TcUi.InfoMarker(sameLine: false);
            if (ImGui.IsItemHovered())
            {
                TcUi.Tooltip(("Off (default): ICE answers Yes to every shop confirmation, including the game's own warning that you have already learned the item.\n" +
                                  "On: that warning is answered No instead, and the item is skipped for the rest of this shopping trip.\n" +
                                  "Leave this off if you deliberately buy already-learned items to resell them - the per-item Skip If Learned column blocks only the items you pick.").Loc());
            }

            // 🔴 「這個選項現在是廢的」必須在列上看得見，不能只藏在 tooltip 裡：
            //    比對基準是從遊戲的 Addon 表讀來的，讀不到的話這個勾選框會靜默無效。
            if (heedLearned && !Task_BuyCosmoItems.AlreadyLearnedPromptDetectable)
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudOrange, "!");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The game data does not have the confirmation text this option matches against, so it will do nothing.".Loc());
            }
        }

        /// <summary>
        /// 採購清單的「已學會」狀態標記。
        /// </summary>
        /// <remarks>
        /// 只在這一項開了「已學會就不買」時才畫 —— 沒開的人本來就不該感覺到差別。
        /// ⚠️ 「不知道」要畫成 <c>?</c>，不能什麼都不畫：那會讓「還沒學會」與
        /// 「問不到答案」長得一模一樣，而後者代表這個開關現在不會生效。
        /// </remarks>
        private static void DrawUnlockTag(uint itemId, CosmoShoppingList setting)
        {
            if (!setting.SkipIfUnlocked)
                return;

            switch (PlayerHelper.GetItemUnlockState(itemId))
            {
                case PlayerHelper.ItemUnlockState.Unlocked:
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "Learned".Loc());
                    break;
                case PlayerHelper.ItemUnlockState.NotApplicable:
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "n/a".Loc());
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("This item has nothing to learn, so Skip If Learned will never stop buying it.".Loc());
                    break;
                case PlayerHelper.ItemUnlockState.Unknown:
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "?");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("The game has not answered whether this item is learned yet, so it will be bought as usual.".Loc());
                    break;
            }
        }

        private static void AddItem(uint itemId)
        {
            if (C.CosmoShopping.ContainsKey(itemId))
                return;


            C.CosmoShopping[itemId] = new CosmoShoppingList();
            C.CosmoShoppingOrder.Add(itemId);
            sortColumn = -1;
        }

        private static void RemoveItem(uint itemId)
        {
            C.CosmoShopping.Remove(itemId);
            C.CosmoShoppingOrder.Remove(itemId);
        }

        public static void MoveItemUp(uint itemId)
        {
            int index = C.CosmoShoppingOrder.IndexOf(itemId);
            if (index > 0)
            {
                C.CosmoShoppingOrder.RemoveAt(index);
                C.CosmoShoppingOrder.Insert(index - 1, itemId);
            }
        }

        public static void MoveItemDown(uint itemId)
        {
            int index = C.CosmoShoppingOrder.IndexOf(itemId);
            if (index >= 0 && index < C.CosmoShoppingOrder.Count - 1)
            {
                C.CosmoShoppingOrder.RemoveAt(index);
                C.CosmoShoppingOrder.Insert(index + 1, itemId);
            }
        }

        private static void MoveItemToTop(uint itemId)
        {
            int index = C.CosmoShoppingOrder.IndexOf(itemId);
            if (index > 0)
            {
                C.CosmoShoppingOrder.RemoveAt(index);
                C.CosmoShoppingOrder.Insert(0, itemId);
            }
        }

        public static void CheckConfigState()
        {
            if (C.CosmoShopping == null)
            {
                C.CosmoShopping = new();
                C.Save();
            }
            if (C.CosmoShoppingOrder == null)
            {
                C.CosmoShoppingOrder = new();
                C.Save();
            }
        }
    }
}