using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using ICE.Utilities.AddonMasters;
using ICE.Utilities.Cosmic_Helper;
using System;
using System.Collections.Generic;
using System.Linq;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    /// <summary>兌換 NPC 選單第 3 項「探索計畫票據」：用票據換「法恩娜探索計畫證書」，換到票據不足 100 為止。</summary>
    /// <remarks>
    /// 只換證書（宇宙滑板不動）。每次換 min(9, 票據÷100) 張；換之前先把票據的分散堆疊合併。
    /// 送出後沒反應（證書與票據都沒變）就這一輪收手、記 Information 並在聊天欄提示，不重送。
    /// </remarks>
    internal static class Task_VoucherExchange
    {
        private const string Handle = "[Task: Voucher Exchange]";

        internal const uint VoucherItemId = VoucherPriority.PhaennaVoucherItemId;
        internal const uint CertificateItemId = 47343;
        private const uint VoucherShopId = 1770974;

        private static PurchaseWatch? Pending;
        private static List<int>? MergeBefore;
        private static long MergeSentAt;
        private static long StepStart;
        private static bool GaveUp;

        private const long MergeTimeoutMs = 3000;
        private const long StepLimitMs = 20000;

        internal static bool ShouldRunAuto()
        {
            PlayerHelper.GetItemCount(VoucherItemId, out var vouchers);
            return VoucherExchangeRules.ShouldExchange(C.VoucherExchangeEnabled, vouchers, C.VoucherExchangeAtAmount);
        }

        /// <summary>現在不能手動換一輪的原因（已在地化）；可以就回 null。</summary>
        internal static string? ManualRunBlockedReason()
        {
            if (SchedulerMain.State != IceState.Idle || P.TaskManager.NumQueuedTasks > 0)
                return "ICE is already running something; stop it before buying.".Loc();
            if (!Player.Available)
                return "Your character is not available right now.".Loc();
            if (!NpcData.TryGetMoonNpc(Player.Territory, NpcData.NpcType.Credit, out _))
                return "Go to a cosmic exploration zone first.".Loc();
            PlayerHelper.GetItemCount(VoucherItemId, out var vouchers);
            if (VoucherExchangeRules.ExchangeAmount(vouchers) == 0)
                return "You have fewer than 100 vouchers.".Loc();
            return null;
        }

        internal static void EnqueueManualRun()
        {
            if (ManualRunBlockedReason() is { } reason)
            {
                IceLogging.Info($"手動換證書沒有開始：{reason}", Handle);
                return;
            }
            ManualRun.Start("立即用票據換一輪證書", Enqueue);
        }

        public static void Enqueue()
        {
            Pending = null;
            MergeBefore = null;
            MergeSentAt = 0;
            StepStart = 0;
            GaveUp = false;
            P.TaskManager.EnqueueMulti
                (
                    new(Task_BuyCosmoItems.PathToCreditVendor, "Pathing to the credit vendor"),
                    new(TalkToNpc, "Talking to the credit NPC for the voucher exchange"),
                    new(SelectVoucherShop, "Selecting the voucher exchange entry"),
                    new(Exchange, "Exchanging vouchers for certificates", Utils.TaskConfig),
                    new(CloseShop, "Closing the voucher exchange window")
                );
        }

        private static bool StepExpired(string what)
        {
            var now = Environment.TickCount64;
            if (StepStart == 0)
            {
                StepStart = now;
                return false;
            }
            if (now - StepStart < StepLimitMs)
                return false;
            StepStart = 0;
            GiveUp($"{what} 等了 {StepLimitMs / 1000} 秒沒有進展", "The voucher exchange window did not open".Loc());
            return true;
        }

        /// <summary>這一輪收手：記一行 Information、聊天欄提示一次。</summary>
        private static void GiveUp(string diag, string why)
        {
            if (GaveUp)
                return;
            GaveUp = true;
            IceLogging.Info($"票據換證書這一輪收手：{diag}；目前開著的相關視窗：{Task_BuyCosmoItems.DescribeOpenAddons()}", Handle);
            Svc.Chat.Print("[ICE] Voucher exchange: stopped this round (??).".Loc(why));
        }

        private static bool? TalkToNpc()
        {
            if (GaveUp)
                return true;

            if (GenericHelpers.TryGetAddonMaster<ShopExchangeItem>("ShopExchangeItem", out var open) && open.IsAddonReady)
            {
                StepStart = 0;
                return true;
            }

            // 點數商店開著（使用者或點數購物留下的）：先關掉，再從選單進票據交換。
            if (GenericHelpers.TryGetAddonMaster<ShopExchangeCurrency>("ShopExchangeCurrency", out var currency) && currency.IsAddonReady)
            {
                if (EzThrottler.Throttle("ICE: voucher close credit shop", 1000))
                    GenericHandlers.FireCallback("ShopExchangeCurrency", true, -1);
                return StepExpired("關掉點數兌換視窗") ? true : false;
            }

            if (GenericHelpers.TryGetAddonMaster<SelectIconString>("SelectIconString", out var menu) && menu.IsAddonReady)
            {
                StepStart = 0;
                return true;
            }

            if (GenericHelpers.TryGetAddonMaster<Talk>("Talk", out var talk) && talk.IsAddonReady)
            {
                if (EzThrottler.Throttle("ICE: voucher npc talk", 100)
                    && AddonPressGuard.TryBeginPress("票據交換 NPC 對話：翻頁", "Talk", talk, "Click", AddonPressGuard.RoutineRePressEscapeFrames))
                    talk.Click();
                return false;
            }

            if (!NpcData.TryGetMoonNpc(Player.Territory, NpcData.NpcType.Credit, out var npcEntry))
            {
                GiveUp($"目前區域 {Player.Territory} 沒有兌換 NPC 的資料", "Not in a cosmic exploration zone".Loc());
                return true;
            }

            if (Utils.TryGetNpcObject(npcEntry, out var npc) && npc != null && EzThrottler.Throttle("ICE: voucher interact npc"))
            {
                Utils.TargetgameObject(npc);
                Utils.InteractWithObject(npc);
            }

            return StepExpired("與兌換 NPC 互動");
        }

        private static bool? SelectVoucherShop()
        {
            if (GaveUp)
                return true;

            if (GenericHelpers.TryGetAddonMaster<ShopExchangeItem>("ShopExchangeItem", out var open) && open.IsAddonReady)
            {
                StepStart = 0;
                return true;
            }

            if (GenericHelpers.TryGetAddonMaster<SelectIconString>("SelectIconString", out var menu) && menu.IsAddonReady
                && EzThrottler.Throttle("ICE: voucher select menu", 1000))
            {
                var entries = menu.Entries;
                var texts = new string[entries.Length];
                for (var i = 0; i < entries.Length; i++)
                    texts[i] = Task_BuyCosmoItems.SafeEntryText(menu, i);

                if (!texts.Any(t => AddonPressGuard.IsTextCorrupt("SelectIconString", t)))
                {
                    var shopName = VoucherShopName();
                    var index = shopName != null
                        ? CosmoShopRules.PickMenuEntry(texts, shopName, Shop_Cosmocredits.CosmocreditShopNames.Append(shopName))
                        : -1;
                    if (index < 0)
                    {
                        // 不猜位置：選錯項會開到點數商店。
                        GiveUp($"選單 {entries.Length} 項（{string.Join(" / ", texts)}）裡找不到「{shopName}」", "The voucher exchange entry was not found in the menu".Loc());
                        return true;
                    }
                    if (AddonPressGuard.TryBeginPress("票據交換：選擇選單", "SelectIconString", menu, AddonPressGuard.BuildPressKey(true, index)))
                    {
                        IceLogging.Info($"商店選單共 {entries.Length} 項（{string.Join(" / ", texts)}），選第 {index} 項「{texts[index]}」。", Handle);
                        entries[index].Select();
                    }
                }
            }

            return StepExpired("等待票據交換視窗開啟");
        }

        private static string? voucherShopName;

        /// <summary>選單上那一項的字＝SpecialShop 1770974 的名稱（台服「探索計畫票據」）；讀不到回 null。</summary>
        private static string? VoucherShopName()
        {
            if (voucherShopName != null)
                return voucherShopName;
            var sheet = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.SpecialShop>();
            if (sheet != null && sheet.TryGetRow(VoucherShopId, out var row))
            {
                var name = row.Name.ExtractText();
                if (!string.IsNullOrWhiteSpace(name))
                    voucherShopName = name;
            }
            return voucherShopName;
        }

        /// <summary>背包裡票據的各疊（容器、格、數量），每次重查、不跨幀保存。</summary>
        private static unsafe List<(InventoryType Container, ushort Slot, int Quantity)> VoucherStacks()
        {
            var list = new List<(InventoryType, ushort, int)>();
            var inv = InventoryManager.Instance();
            if (inv == null)
                return list;
            foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
            {
                var container = inv->GetInventoryContainer(type);
                if (container == null || !container->IsLoaded || container->Items == null)
                    continue;
                for (var i = 0; i < container->Size; i++)
                {
                    var slot = &container->Items[i];
                    if (slot->ItemId == VoucherItemId && slot->Quantity > 0)
                        list.Add((type, (ushort)i, slot->Quantity));
                }
            }
            return list;
        }

        private static unsafe bool? Exchange()
        {
            if (GaveUp)
                return true;

            var now = Environment.TickCount64;
            PlayerHelper.GetItemCount(VoucherItemId, out var vouchers);
            PlayerHelper.GetItemCount(CertificateItemId, out var certificates);

            if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var yesno) && yesno.IsAddonReady)
            {
                // 只有自己送出交換之後才按「是」；不是我們開的確認框不碰，等太久就收手。
                if (Pending == null)
                    return StepExpired("不是交換開的確認框");
                StepStart = 0;
                Pending.NoteDialog(now);
                if (!YesnoPressGuard.IsHeld(yesno) && EzThrottler.Throttle("ICE: voucher yesno", 500)
                    && YesnoPressGuard.MayPress("票據交換：確認", yesno))
                    yesno.Yes();
                return false;
            }

            if (GenericHelpers.TryGetAddonMaster<ShopExchangeItemDialog>("ShopExchangeItemDialog", out var dialog) && dialog.IsAddonReady)
            {
                StepStart = 0;
                Pending?.NoteDialog(now);
                if (EzThrottler.Throttle("ICE: voucher dialog", 500))
                {
                    if (Pending != null)
                    {
                        if (AddonPressGuard.TryBeginPress("票據交換：數量框交換", "ShopExchangeItemDialog", dialog, $"Exchange|{Pending.Amount}"))
                            dialog.Exchange();
                    }
                    else if (AddonPressGuard.TryBeginPress("票據交換：取消不是我們開的數量框", "ShopExchangeItemDialog", dialog, "Cancel"))
                    {
                        dialog.Cancel();
                    }
                }
                return false;
            }

            if (!GenericHelpers.TryGetAddonMaster<ShopExchangeItem>("ShopExchangeItem", out var shop) || !shop.IsAddonReady)
                return StepExpired("等待票據交換視窗");
            StepStart = 0;

            if (Pending != null)
            {
                switch (Pending.Evaluate(now, certificates, vouchers, dialogOpen: false, out var gained))
                {
                    case PurchaseWatchResult.Bought:
                        IceLogging.Info($"換到證書 × {gained}（送出 {Pending.Amount}；證書 {Pending.CountBefore}→{certificates}、票據 {Pending.CreditsBefore}→{vouchers}）。", Handle);
                        Pending = null;
                        break;
                    case PurchaseWatchResult.NoReaction:
                        GiveUp($"送出交換 {Pending.Amount} 張後 {PurchaseWatch.QuietTimeoutMs / 1000} 秒證書 {Pending.CountBefore}→{certificates}、票據 {Pending.CreditsBefore}→{vouchers} 都沒變；{DescribeShop(shop)}",
                            "No response from the exchange".Loc());
                        Pending = null;
                        return true;
                    default:
                        return false;
                }
            }

            var stacks = VoucherStacks();
            var quantities = stacks.Select(s => s.Quantity).ToList();
            if (MergeBefore != null)
            {
                if (VoucherExchangeRules.StacksChanged(MergeBefore, quantities))
                {
                    IceLogging.Info($"票據堆疊合併完成一步：{string.Join("+", MergeBefore)} → {string.Join("+", quantities)}。", Handle);
                    MergeBefore = null;
                }
                else if (now - MergeSentAt >= MergeTimeoutMs)
                {
                    GiveUp($"合併票據堆疊 {MergeTimeoutMs / 1000} 秒後各疊仍是 {string.Join("+", quantities)}", "Could not merge the voucher stacks".Loc());
                    return true;
                }
                else
                {
                    return false;
                }
            }

            var amount = VoucherExchangeRules.ExchangeAmount(vouchers);
            if (amount == 0)
            {
                IceLogging.Info($"票據剩 {vouchers} 張（不足 {VoucherExchangeRules.VouchersPerCertificate}），這一輪換完；證書 {certificates} 張。", Handle);
                return true;
            }

            if (VoucherExchangeRules.PlanMerge(quantities) is { } plan)
            {
                if (GameFunctionGuard.Missing(InventoryManager.MemberFunctionPointers.MoveItemSlot is null, "InventoryManager.MoveItemSlot",
                        "票據換證書無法合併堆疊，這一輪不換。"))
                {
                    GiveUp("找不到遊戲的移動道具函式", "Could not merge the voucher stacks".Loc());
                    return true;
                }

                if (EzThrottler.Throttle("ICE: voucher merge", 500))
                {
                    var src = stacks[plan.Src];
                    var dst = stacks[plan.Dst];
                    IceLogging.Info($"合併票據堆疊：{src.Container}#{src.Slot}（{src.Quantity}）→ {dst.Container}#{dst.Slot}（{dst.Quantity}）。", Handle);
                    // 🔴 第 5 個參數必須是 true：false 只改本機、不送給伺服器（看起來合併了其實沒有）。
                    var inv = InventoryManager.Instance();
                    if (inv != null)
                    {
                        inv->MoveItemSlot(src.Container, src.Slot, dst.Container, dst.Slot, true);
                        MergeBefore = quantities;
                        MergeSentAt = now;
                    }
                }
                return false;
            }

            var rows = shop.Rows;
            var check = VoucherExchangeRules.CheckCertificateRow(rows, CertificateItemId, VoucherItemId, shop.TotalItems, shop.CostAt, out var rowIndex);
            if (check != VoucherRowCheck.Ok)
            {
                GiveUp($"證書那一列檢查不過（{check}）；{DescribeShop(shop)}", "Could not confirm which shop entry it is".Loc());
                return true;
            }

            var row = rows[rowIndex];
            if (EzThrottler.Throttle("ICE: voucher select", 1000)
                && AddonPressGuard.TryBeginPress("票據交換：選購證書", "ShopExchangeItem", shop, $"Select|{CertificateItemId}|{amount}|{row.AbsoluteIndex}", AddonPressGuard.RoutineRePressEscapeFrames))
            {
                IceLogging.Info($"送出交換：證書 × {amount}，送出 (0, {row.AbsoluteIndex}, {amount})（票據 {vouchers}、證書 {certificates}）。", Handle);
                shop.Select(row.AbsoluteIndex, amount);
                Pending = new PurchaseWatch(CertificateItemId, amount, VoucherExchangeRules.VouchersPerCertificate, certificates, vouchers, now, false);
            }
            return false;
        }

        private static string DescribeShop(ShopExchangeItem shop)
            => $"整家道具數 {shop.TotalItems}、本分頁 {shop.NumEntries} 列、AtkValue 總數 {shop.AtkValueCount}、各列（道具@整家序號）：" +
               string.Join(" ", shop.Rows.Select(r => $"{r.ItemId}@{(r.IndexReadable ? r.AbsoluteIndex.ToString() : "?")}")) +
               $"、序號 0 的所需道具 {shop.CostAt(0)?.ItemId}×{shop.CostAt(0)?.Amount}";

        private static bool? CloseShop()
        {
            if (GenericHelpers.TryGetAddonMaster<ShopExchangeItem>("ShopExchangeItem", out var shop) && shop.IsAddonReady)
            {
                if (EzThrottler.Throttle("ICE: voucher close"))
                    GenericHandlers.FireCallback("ShopExchangeItem", true, -1);
                return false;
            }
            return true;
        }
    }
}
