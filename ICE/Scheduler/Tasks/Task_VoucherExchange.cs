using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ICE.Scheduler.Handlers;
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
    /// 只換證書（宇宙滑板不動）。一輪＝點證書那一列（帶張數）→「交換」對話框按交換 →「任務需求」視窗叫出選單、
    /// 選一疊 ≥ 100×張數 的票據 → 交給。張數＝min(9, 總數÷100, 最大一疊÷100)；換之前先把票據的分散堆疊合併。
    /// 送出後沒反應（證書與票據都沒變）：連對話框都沒出現且張數 &gt; 1 就改成 1 再試一次（聊天欄提示），
    /// 否則這一輪收手、記 Information 並在聊天欄提示，不重送。
    /// 「任務需求」視窗 TextAdvance 也會自動填／交：它沒在暫停中就不碰，等到逾時收手。
    /// </remarks>
    internal static class Task_VoucherExchange
    {
        private const string Handle = "[Task: Voucher Exchange]";

        internal const uint VoucherItemId = VoucherPriority.PhaennaVoucherItemId;
        internal const uint CertificateItemId = 47343;
        private const uint VoucherShopId = 1770974;

        private enum Stage { None, AwaitDialog, AwaitRequest, AwaitMenu, AwaitHandOver, AwaitResult }

        private static PurchaseWatch? Pending;
        private static Stage CurrentStage;
        private static bool SawDialog;
        private static bool RetriedWithOne;
        private static bool ForceOne;
        private static bool RequestIsOurs;
        private static int MenuOpenSends;
        private static long MenuSentAt;
        private static long ShopReadySince;
        private static long RequestReadySince;
        private static long TalkBlockSince;
        private static List<int>? MergeBefore;
        private static long MergeSentAt;
        private static long StepStart;
        private static bool GaveUp;
        private static readonly HashSet<string> ReportedPrompts = [];

        /// <summary>這次啟動已經收手過一輪（<see cref="ResetRunState"/> 清掉）：排程不再自動回基地換，免得每個任務後都重跑。</summary>
        internal static bool GaveUpThisRun { get; private set; }

        private const long MergeTimeoutMs = 3000;
        private const long StepLimitMs = 20000;
        // 選單一出現就送會落在開窗動畫中；比照 TextAdvance 交納前先等幾幀，商店則等它穩定一秒。
        private const long ShopSettleMs = 1000;
        private const long RequestSettleMs = 150;
        private const long MenuRetryMs = 1500;
        private const int MaxMenuOpenSends = 3;

        internal static bool ShouldRunAuto()
        {
            PlayerHelper.GetItemCount(VoucherItemId, out var vouchers);
            return VoucherExchangeRules.ShouldRunAuto(C.VoucherExchangeEnabled, vouchers, C.VoucherExchangeAtAmount, GaveUpThisRun);
        }

        /// <summary>票據到門檻、卻因這次啟動收手過而不回基地換（給狀態判斷記 log 用）。</summary>
        internal static bool HeldBackByGiveUp()
        {
            if (!GaveUpThisRun)
                return false;
            PlayerHelper.GetItemCount(VoucherItemId, out var vouchers);
            return VoucherExchangeRules.ShouldExchange(C.VoucherExchangeEnabled, vouchers, C.VoucherExchangeAtAmount);
        }

        internal static void ResetRunState() => GaveUpThisRun = false;

        /// <summary>現在不能手動換一輪的原因（已在地化）；可以就回 null。</summary>
        internal static string? ManualRunBlockedReason()
        {
            if (ManualRun.CommonBlockedReason() is { } common)
                return common;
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
            ResetRunState();
            ManualRun.Start("立即用票據換一輪證書", Enqueue);
        }

        public static void Enqueue()
        {
            Pending = null;
            CurrentStage = Stage.None;
            SawDialog = false;
            RetriedWithOne = false;
            ForceOne = false;
            RequestIsOurs = false;
            MenuOpenSends = 0;
            MenuSentAt = 0;
            ShopReadySince = 0;
            RequestReadySince = 0;
            TalkBlockSince = 0;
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
            var auto = !ManualRun.Active;
            GaveUpThisRun = true;
            IceLogging.Info($"票據換證書這一輪收手：{diag}；票據各疊 {DescribeStacks()}；目前開著的相關視窗：{Task_BuyCosmoItems.DescribeOpenAddons()}"
                            + (auto ? "；這次啟動不再自動回基地換（重新開始 ICE 後再試）" : ""), Handle);
            Svc.Chat.Print(auto
                ? "[ICE] Voucher exchange: stopped (??). It will not run again until ICE is restarted.".Loc(why)
                : "[ICE] Voucher exchange: stopped this round (??).".Loc(why));
        }

        /// <summary>一次交換結束（換到或改量重試）：回到「選列」之前，商店重新等穩定。</summary>
        private static void ResetRound(long now)
        {
            Pending = null;
            CurrentStage = Stage.None;
            SawDialog = false;
            MenuOpenSends = 0;
            MenuSentAt = 0;
            RequestReadySince = 0;
            RequestIsOurs = false;
            ShopReadySince = now;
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

        private static string DescribeStacks()
        {
            var stacks = VoucherStacks();
            return stacks.Count == 0 ? "（沒有）" : string.Join("、", stacks.Select(s => $"{s.Container}#{s.Slot}:{s.Quantity}"));
        }

        private static unsafe bool AddonUp(string name, out AtkUnitBase* addon)
            => GenericHelpers.TryGetAddonByName(name, out addon) && addon != null && addon->IsVisible && GenericHelpers.IsAddonReady(addon);

        /// <summary>這一輪自己開出來、還沒走完的視窗有沒有任何一扇還在（含未就緒）。</summary>
        private static unsafe bool AnyExchangeWindowPresent()
        {
            foreach (var name in new[] { "ShopExchangeItemDialog", "Request", "SelectYesno" })
            {
                if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var a) && a != null)
                    return true;
            }
            return GenericHelpers.TryGetAddonByName<AtkUnitBase>("ContextIconMenu", out var m) && m != null && m->IsVisible;
        }

        private static unsafe bool? Exchange()
        {
            if (GaveUp)
                return true;

            var now = Environment.TickCount64;
            PlayerHelper.GetItemCount(VoucherItemId, out var vouchers);
            PlayerHelper.GetItemCount(CertificateItemId, out var certificates);

            if (Pending != null)
            {
                switch (Pending.Evaluate(now, certificates, vouchers, AnyExchangeWindowPresent(), out var gained))
                {
                    case PurchaseWatchResult.Bought:
                        IceLogging.Info($"換到證書 × {gained}（送出 {Pending.Amount}；證書 {Pending.CountBefore}→{certificates}、票據 {Pending.CreditsBefore}→{vouchers}）。", Handle);
                        ResetRound(now);
                        return false;
                    case PurchaseWatchResult.NoReaction:
                        if (VoucherExchangeRules.ShouldRetryWithOne(Pending.Amount, SawDialog, RetriedWithOne))
                        {
                            IceLogging.Info($"送出交換 {Pending.Amount} 張後 {PurchaseWatch.QuietTimeoutMs / 1000} 秒連「交換」對話框都沒出現，改成 1 張再試一次；{DescribeRound()}", Handle);
                            Svc.Chat.Print("[ICE] Voucher exchange: no response for ?? certificates; retrying with 1.".Loc(Pending.Amount));
                            RetriedWithOne = true;
                            ForceOne = true;
                            ResetRound(now);
                            return false;
                        }
                        GiveUp($"送出交換 {Pending.Amount} 張後證書 {Pending.CountBefore}→{certificates}、票據 {Pending.CreditsBefore}→{vouchers} 都沒變（停在 {CurrentStage}、看過對話框 {SawDialog}）；{DescribeRound()}",
                            "No response from the exchange".Loc());
                        Pending = null;
                        return true;
                }
            }

            if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var yesno) && yesno.IsAddonReady)
            {
                // 只有自己送出交換之後才按「是」；不是我們開的確認框不碰，等太久就收手。
                if (Pending == null)
                    return StepExpired("不是交換開的確認框");
                StepStart = 0;
                Pending.NoteDialog(now);
                if (!YesnoPressGuard.IsHeld(yesno) && EzThrottler.Throttle("ICE: voucher yesno", 500))
                {
                    // 先只記文字（台服這個確認框的句型還沒有樣本），收到樣本再登記成 YesnoSituation 比對。
                    var text = yesno.Text;
                    if (!AddonPressGuard.IsTextCorrupt("SelectYesno", text) && ReportedPrompts.Count < 16 && ReportedPrompts.Add(text))
                        IceLogging.Info($"交換送出後出現確認框，照常按「是」。文字：「{text}」", Handle);
                    if (YesnoPressGuard.MayPress("票據交換：確認", yesno))
                        yesno.Yes();
                }
                return false;
            }

            if (Pending != null && CurrentStage == Stage.AwaitMenu && AddonUp("ContextIconMenu", out var menuAddon))
            {
                Pending.NoteDialog(now);
                return HandleHandInMenu(menuAddon, now);
            }

            if (AddonUp("Request", out var requestAddon))
            {
                // 不是我們這一輪叫出來的「任務需求」視窗一律不碰。
                if (Pending == null)
                    return StepExpired("不是交換開的任務需求視窗");
                StepStart = 0;
                Pending.NoteDialog(now);
                return HandleRequest(requestAddon, now);
            }
            RequestReadySince = 0;

            if (GenericHelpers.TryGetAddonMaster<ShopExchangeItemDialog>("ShopExchangeItemDialog", out var dialog) && dialog.IsAddonReady)
            {
                StepStart = 0;
                Pending?.NoteDialog(now);
                if (EzThrottler.Throttle("ICE: voucher dialog", 500))
                {
                    if (Pending != null)
                    {
                        if (!SawDialog)
                            IceLogging.Info($"「交換」對話框出現（送出 {Pending.Amount} 張）。", Handle);
                        SawDialog = true;
                        if (AddonPressGuard.TryBeginPress("票據交換：數量框交換", "ShopExchangeItemDialog", dialog, $"Exchange|{Pending.Amount}"))
                        {
                            dialog.Exchange();
                            CurrentStage = Stage.AwaitRequest;
                            RequestIsOurs = true;
                        }
                    }
                    else if (AddonPressGuard.TryBeginPress("票據交換：取消不是我們開的數量框", "ShopExchangeItemDialog", dialog, "Cancel"))
                    {
                        dialog.Cancel();
                    }
                }
                return false;
            }

            if (!GenericHelpers.TryGetAddonMaster<ShopExchangeItem>("ShopExchangeItem", out var shop) || !shop.IsAddonReady)
            {
                ShopReadySince = 0;
                return StepExpired("等待票據交換視窗");
            }
            StepStart = 0;

            if (Pending != null)
                return false;

            if (ShopReadySince == 0)
                ShopReadySince = now;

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

            if (VoucherExchangeRules.ExchangeAmount(vouchers) == 0)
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

            var amount = VoucherExchangeRules.ExchangeAmountFromStacks(quantities);
            if (amount == 0)
            {
                GiveUp($"票據 {vouchers} 張但沒有任何一疊 ≥ {VoucherExchangeRules.VouchersPerCertificate}", "Could not merge the voucher stacks".Loc());
                return true;
            }
            if (ForceOne)
                amount = 1;

            var rows = shop.Rows;
            var check = VoucherExchangeRules.CheckCertificateRow(rows, CertificateItemId, VoucherItemId, shop.TotalItems, shop.CostAt, out var rowIndex);
            if (check != VoucherRowCheck.Ok)
            {
                GiveUp($"證書那一列檢查不過（{check}）；{DescribeShop(shop)}", "Could not confirm which shop entry it is".Loc());
                return true;
            }

            if (now - ShopReadySince < ShopSettleMs)
                return false;

            // 對話還在畫面上時不送：送了也可能被吃掉；等它收掉，太久就收手。
            if (GenericHelpers.TryGetAddonMaster<Talk>("Talk", out var talk) && talk.IsAddonReady)
            {
                if (TalkBlockSince == 0)
                    TalkBlockSince = now;
                if (now - TalkBlockSince >= StepLimitMs)
                {
                    GiveUp($"商店開著但 NPC 對話 {StepLimitMs / 1000} 秒都沒收掉；{DescribeShop(shop)}", "The voucher exchange window did not open".Loc());
                    return true;
                }
                return false;
            }
            TalkBlockSince = 0;

            var row = rows[rowIndex];
            if (EzThrottler.Throttle("ICE: voucher select", 1000)
                && AddonPressGuard.TryBeginPress("票據交換：選購證書", "ShopExchangeItem", shop, $"Select|{CertificateItemId}|{amount}|{row.AbsoluteIndex}", AddonPressGuard.RoutineRePressEscapeFrames))
            {
                IceLogging.Info($"送出交換：證書 × {amount}，送出 (0, {row.AbsoluteIndex}, {amount})（票據 {vouchers}、證書 {certificates}；票據各疊 {DescribeStacks()}；商店已開 {now - ShopReadySince} ms）。", Handle);
                shop.Select(row.AbsoluteIndex, amount);
                Pending = new PurchaseWatch(CertificateItemId, amount, VoucherExchangeRules.VouchersPerCertificate, certificates, vouchers, now, false);
                CurrentStage = Stage.AwaitDialog;
                SawDialog = false;
            }
            return false;
        }

        /// <summary>「任務需求」視窗：交給鈕可按就交；否則叫出選單（同一扇最多叫 3 次）。</summary>
        private static unsafe bool? HandleRequest(AtkUnitBase* addon, long now)
        {
            if (RequestReadySince == 0)
                RequestReadySince = now;
            if (now - RequestReadySince < RequestSettleMs)
                return false;

            // 🔴 TextAdvance 沒在暫停中就不碰：它也會自動填與交這扇窗，同幀搶按會崩。等到逾時收手。
            if (TextAdvancedManager.MayActOnRequest())
            {
                if (EzThrottler.Throttle("ICE: voucher request yield", 5000))
                    IceLogging.Info("「任務需求」視窗開著，但 TextAdvance 沒有暫停（ICE 不在它的暫停清單裡），先不動手。", Handle);
                return false;
            }

            var request = new Request(addon);
            if (request.IsHandOverEnabled)
            {
                if (CurrentStage != Stage.AwaitResult && EzThrottler.Throttle("ICE: voucher handover", 500)
                    && AddonPressGuard.TryBeginPress("票據交換：交給", "Request", (nint)addon, "HandOver"))
                {
                    IceLogging.Info($"交出票據（換 {Pending?.Amount} 張證書）；票據各疊 {DescribeStacks()}。", Handle);
                    request.HandOver();
                    CurrentStage = Stage.AwaitResult;
                }
                return false;
            }

            var menuShown = GenericHelpers.TryGetAddonByName<AtkUnitBase>("ContextIconMenu", out var m) && m != null && m->IsVisible;
            var wantMenu = CurrentStage == Stage.AwaitRequest
                           || (CurrentStage is Stage.AwaitMenu or Stage.AwaitHandOver && !menuShown && now - MenuSentAt >= MenuRetryMs);
            if (!wantMenu)
                return false;

            if (MenuOpenSends >= MaxMenuOpenSends)
            {
                GiveUp($"「任務需求」視窗叫了 {MaxMenuOpenSends} 次選單，交給鈕都沒有亮；{DescribeRound()}", "Could not hand over the vouchers".Loc());
                return true;
            }
            if (EzThrottler.Throttle("ICE: voucher request fill", 500)
                && AddonPressGuard.TryBeginPress("票據交換：叫出交出選單", "Request", (nint)addon, $"Fill|{MenuOpenSends}"))
            {
                // 形狀同 TextAdvance 自動填：(2, 格, 0, 0)，第 0 格＝票據。
                ECommons.Automation.Callback.Fire(addon, false, 2, 0, 0, 0);
                MenuOpenSends++;
                MenuSentAt = now;
                CurrentStage = Stage.AwaitMenu;
            }
            return false;
        }

        /// <summary>選一疊數量 ≥ 100×張數 的票據；選單項目對不上任何一疊就不選、收手。</summary>
        private static unsafe bool? HandleHandInMenu(AtkUnitBase* addon, long now)
        {
            if (TextAdvancedManager.MayActOnRequest())
                return false;

            var menu = new HandInMenu(addon);
            var entries = menu.Entries;
            var need = (Pending?.Amount ?? 0) * VoucherExchangeRules.VouchersPerCertificate;
            var stacks = VoucherStacks().Select(s => ((int)s.Container, (int)s.Slot, s.Quantity)).ToList();
            var pick = VoucherExchangeRules.PickHandInEntry(entries.Select(e => e.Packed).ToList(), stacks, need);
            if (pick < 0)
            {
                var listed = string.Join("、", entries.Select(e =>
                {
                    var (c, s) = VoucherExchangeRules.DecodeHandInEntry(e.Packed);
                    return $"{c}#{s}";
                }));
                GiveUp($"選單 {entries.Count} 項（{listed}）裡沒有一疊 ≥ {need} 張的票據；{DescribeRound()}", "No voucher stack large enough to hand over".Loc());
                return true;
            }

            if (EzThrottler.Throttle("ICE: voucher pick stack", 500)
                && AddonPressGuard.TryBeginPress("票據交換：選一疊票據", "ContextIconMenu", (nint)addon, $"Pick|{pick}"))
            {
                var (c, s) = VoucherExchangeRules.DecodeHandInEntry(entries[pick].Packed);
                IceLogging.Info($"交出選單 {entries.Count} 項，選第 {pick} 項（背包 {c} 第 {s} 格；需要 {need} 張）。", Handle);
                menu.Select(pick, entries[pick].Icon, entries[pick].Packed);
                CurrentStage = Stage.AwaitHandOver;
                MenuSentAt = now;
            }
            return false;
        }

        private static string DescribeRound()
            => GenericHelpers.TryGetAddonMaster<ShopExchangeItem>("ShopExchangeItem", out var shop) && shop.IsAddonReady
                ? DescribeShop(shop)
                : "票據交換視窗已關";

        private static string DescribeShop(ShopExchangeItem shop)
        {
            var rows = shop.Rows;
            var cert = rows.FindIndex(r => r.ItemId == CertificateItemId);
            var rowInfo = cert < 0
                ? "證書不在本分頁"
                : $"證書列持有 {shop.HeldAt(cert)?.ToString() ?? "?"}、[1186+i]={shop.RowUnk1186At(cert)?.ToString() ?? "?"}、"
                  + $"遊戲算的票據持有 {(rows[cert].IndexReadable ? shop.CostHeldAt((int)rows[cert].AbsoluteIndex * 3)?.ToString() : null) ?? "?"}";
            return $"整家道具數 {shop.TotalItems}、本分頁 {shop.NumEntries} 列、AtkValue 總數 {shop.AtkValueCount}、各列（道具@整家序號）：" +
                   string.Join(" ", rows.Select(r => $"{r.ItemId}@{(r.IndexReadable ? r.AbsoluteIndex.ToString() : "?")}")) +
                   $"、{rowInfo}、序號 0 的所需道具 {shop.CostAt(0)?.ItemId}×{shop.CostAt(0)?.Amount}";
        }

        private static unsafe bool? CloseShop()
        {
            // 收手時「任務需求」還開著（我們叫出來的）：按取消把放進去的票據退回背包，再關商店。
            if (RequestIsOurs && AddonUp("Request", out var requestAddon) && !TextAdvancedManager.MayActOnRequest())
            {
                if (EzThrottler.Throttle("ICE: voucher request cancel", 1000)
                    && AddonPressGuard.TryBeginPress("票據交換：取消任務需求", "Request", (nint)requestAddon, "Cancel"))
                    new Request(requestAddon).Cancel();
                return false;
            }
            if (GenericHelpers.TryGetAddonMaster<ShopExchangeItemDialog>("ShopExchangeItemDialog", out var dialog) && dialog.IsAddonReady)
            {
                if (EzThrottler.Throttle("ICE: voucher dialog cancel", 1000)
                    && AddonPressGuard.TryBeginPress("票據交換：收尾取消數量框", "ShopExchangeItemDialog", dialog, "Cancel"))
                    dialog.Cancel();
                return false;
            }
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
