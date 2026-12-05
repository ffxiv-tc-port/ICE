using Dalamud.Memory;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ICE.IPC;
using ICE.Utilities.AddonMasters;
using ICE.Config;
using ICE.Utilities.Cosmic_Helper;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    internal static class Task_BuyCosmoItems
    {
        private const string Handle = "[Task: Buy Cosmo Items]";

        public static void Enqueue()
        {
            ResetStepWait();
            ResetVisitState();
            // 先問一次市價：走到 NPC 的這段時間 TCToolbox 就能在背景查完。
            if (C.CosmoShoppingSortByMarket)
            {
                TCToolboxMarketIPC.Request(C.CosmoShoppingOrder);
                if (!TCToolboxMarketIPC.Available)
                    TCToolboxMarketIPC.NotifyFallbackOnce("Credit shopping order".Loc(), "your manual list order".Loc());
            }
            P.TaskManager.Enqueue(PathToCreditVendor, "Pathing to the credit vendor");

            // 兩家商店（NPC 選單第 1、2 項）各自要開一次；清單裡沒有該家要買的就不開。
            // 商店資料讀不到（0 家）時照舊只開一次、由選單比對挑。
            var shops = PlannedShops();
            if (shops.Count == 0)
                shops.Add(0);
            foreach (var shopId in shops)
            {
                P.TaskManager.EnqueueMulti
                    (
                        new(() => BeginVisit(shopId), "Deciding whether this shop still has something to buy"),
                        new(TalkToCreditNPC, "Talking to the credit NPC to start the buying process"),
                        new(SelectShop, "Selecting the shop entry we want to go to"),
                        new(BuyItems, "Buying items from the vendor", Utils.TaskConfig),
                        new(CloseShop, "Closing the shop menu")
                    );
            }
        }

        #region 逛哪幾家

        // 這一趟目前要逛的商店（SpecialShop 列號；0＝不指定，照選單比對挑）與「這家已經沒東西要買、整段跳過」。
        private static uint VisitShopId;
        private static bool VisitSkipped;

        /// <summary>依採購順序列出這一趟要逛的商店（第一次出現的順序）。</summary>
        private static List<uint> PlannedShops()
        {
            var shops = new List<uint>();
            PlayerHelper.GetItemCount(Shop_Cosmocredits.CosmocreditItemId, out var credits);
            foreach (var itemId in EffectiveShoppingOrder(out _))
            {
                if (!Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var info) || info.ShopId == 0)
                    continue;
                if (!shops.Contains(info.ShopId) && WantsItem(itemId, credits))
                    shops.Add(info.ShopId);
            }
            return shops;
        }

        /// <summary>這件道具這一趟還要不要買（任一種數量規則成立、買得起、沒被放棄）。</summary>
        private static bool WantsItem(uint itemId, int credits)
        {
            if (!C.CosmoShopping.TryGetValue(itemId, out var item))
                return false;
            if (ShouldSkipItem(itemId, item, log: false) || AbandonedThisRun.Contains(itemId))
                return false;
            if (!Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var info) || info.Cost == 0 || credits < info.Cost)
                return false;
            if (item.BuyAmount > 0 || item.KeepBuying)
                return true;
            PlayerHelper.GetItemCount(itemId, out var have);
            return item.KeepAmount - have > 0;
        }

        private static bool? BeginVisit(uint shopId)
        {
            VisitShopId = shopId;
            ResetPurchaseState();
            ResetStepWait();

            VisitSkipped = false;
            if (shopId == 0)
                return true;

            PlayerHelper.GetItemCount(Shop_Cosmocredits.CosmocreditItemId, out var credits);
            VisitSkipped = !EffectiveShoppingOrder(out _).Any(id =>
                Shop_Cosmocredits.CosmocreditShop.TryGetValue(id, out var info) && info.ShopId == shopId && WantsItem(id, credits));
            var name = Shop_Cosmocredits.ShopNameById.TryGetValue(shopId, out var n) ? n : shopId.ToString();
            IceLogging.Info(VisitSkipped
                ? $"商店「{name}」({shopId}) 這一趟已經沒有要買（且買得起）的道具，不開。"
                : $"接下來逛商店「{name}」({shopId})。", Handle);
            return true;
        }

        /// <summary>從兌換視窗列出的道具判斷目前開的是哪一家、哪個分頁（看不出來回 0）。</summary>
        private static (uint ShopId, byte Category) DetectOpenShop(ShopExchangeCurrency.ShopItemInfo[] items)
        {
            foreach (var x in items)
            {
                if (Shop_Cosmocredits.CosmocreditShop.TryGetValue(x.ItemId, out var info) && info.ShopId != 0)
                    return (info.ShopId, info.Category);
            }
            return (0, 0);
        }

        #endregion

        #region 手動觸發一輪

        /// <summary>現在不能手動買一輪的原因（已在地化）；可以就回 null。不看 <c>BuyItems</c> 與信用點門檻。</summary>
        internal static string? ManualRunBlockedReason()
        {
            if (ManualRun.CommonBlockedReason() is { } common)
                return common;
            if (!CanPurchaseAnyItem(ignoreAbandoned: true))
                return "Nothing on the list needs buying or is affordable with your current credits.".Loc();
            return null;
        }

        /// <summary>走既有的購物流程買一輪，跑完排程仍是 Idle（不啟動任務自動化）。</summary>
        /// <remarks>中途的中止出口都是 <see cref="SchedulerMain.AbortToStateCheck"/>：Idle 時只清佇列、不會把整套排程叫起來。</remarks>
        internal static void EnqueueManualRun()
        {
            if (ManualRunBlockedReason() is { } reason)
            {
                IceLogging.Info($"手動購物沒有開始：{reason}", Handle);
                return;
            }

            // 使用者親手再試一輪＝之前放棄的道具也再給一次機會。
            ResetRunState();
            ManualRun.Start("立刻依清單買一輪（不需打開點數購物、不看信用點門檻）", Enqueue);
        }

        #endregion

        #region 卡住偵測

        // 🔴 TalkToCreditNPC／SelectShop 用 NeoTaskManager 的預設設定排進去（TimeLimitMS=30000、AbortOnTimeout=true）：
        //    卡住 30 秒後整條佇列被 Abort() 清掉（連 Task_HubActivities 結尾的收尾一起），State 還停在 HubReturn
        //    ⇒ SchedulerMain.Tick 又排一次 ⇒ 無聲無限迴圈。這一組計時器在預設逾時之前先留下一行 Information
        //    （當下到底哪些視窗開著），然後走既有的 AbortToStateCheck 出口。
        private const long StepWaitLimitMs = 20000;
        private static long StepWaitStart;

        private static void ResetStepWait() => StepWaitStart = 0;

        /// <summary>回 true 代表這一步等太久了（訊息已經記進 log），呼叫端應該收手。</summary>
        private static bool StepWaitExpired(string what)
        {
            if (StepWaitStart == 0)
            {
                StepWaitStart = Environment.TickCount64;
                return false;
            }

            if (Environment.TickCount64 - StepWaitStart < StepWaitLimitMs)
                return false;

            IceLogging.Info(
                $"{what} 等了 {StepWaitLimitMs / 1000} 秒仍然沒有進展，中止這次購物並回到狀態判斷。" +
                $"目前開著的相關視窗：{DescribeOpenAddons()}",
                Handle);
            ResetStepWait();
            return true;
        }

        // 卡住時要回報的視窗清單。名字寫在這裡而不是散在各處，是為了讓那一行 log 自己就足夠定位問題。
        private static readonly string[] WatchedAddons =
        [
            "SelectIconString", "SelectString", "Talk", "SelectYesno",
            "ShopExchangeCurrency", "ShopExchangeCurrencyDialog",
            "Shop", "InclusionShop", "ShopExchangeItem", "ShopExchangeItemDialog",
            "Request", "ContextIconMenu",
        ];

        internal static unsafe string DescribeOpenAddons()
        {
            var open = new List<string>();
            foreach (var name in WatchedAddons)
            {
                if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var addon) || addon == null)
                    continue;
                open.Add(GenericHelpers.IsAddonReady(addon) ? name : $"{name}(未就緒)");
            }
            return open.Count == 0 ? "（沒有任何相關視窗）" : string.Join(", ", open);
        }

        #endregion

        #region 已學會的道具

        // 這一趟採購裡被放棄的道具。沒有這個集合的話，被「已經學會」確認框擋下來之後，
        // 下一輪 TryPurchaseItem 會再挑同一件 → 再送出 → 再被擋，變成無聲的無限迴圈
        // （BuyItems 是用 Utils.TaskConfig 排的：30 分鐘、逾時不中止）。
        private static readonly HashSet<uint> DeclinedThisVisit = [];

        // 這一趟已經記過 log 的確認框文字，避免同一段字每 500ms 洗一次。
        private static readonly HashSet<string> ReportedPrompts = [];

        // 連續按了幾次「否」都關不掉確認框。用來把「按鈕點不動」換成看得見的訊息。
        private static int DeclineAttempts;

        private static void ResetVisitState()
        {
            DeclinedThisVisit.Clear();
            ReportedPrompts.Clear();
            DeclineAttempts = 0;
            AbandonedTabs.Clear();
            SingleOnly.Clear();
            ResetPurchaseState();
        }

        /// <summary>ICE 開始執行（<see cref="SchedulerMain.EnablePlugin"/>）或手動買一輪時清掉「這次啟動已放棄的道具」。</summary>
        internal static void ResetRunState() => AbandonedThisRun.Clear();

        /// <summary>
        /// 遊戲自己的「你已經學會這個了」確認框，拿來當比對基準的 Addon 列。
        /// </summary>
        /// <remarks>
        /// ⚠️ 這一族的鄰居（2436／11502／11503「無法穿戴」、11510「漁師等級不足」）
        /// 開頭同樣是「確定要購買／交換嗎？」，所以比對必須用**整列**文字，
        /// 只比第一句會把它們一起擋掉。
        /// </remarks>
        private static readonly uint[] AlreadyLearnedAddonRows = [4937, 11501, 11506];

        private static string[] AlreadyLearnedMarkersCache;

        /// <summary>
        /// 比對基準：整列 Addon 文字去掉所有空白之後的樣子。
        /// </summary>
        /// <remarks>
        /// ⚠️ 為什麼要去掉空白：這些 Addon 列中間有換行，而執行期讀到的確認框文字裡那個換行
        /// 到底是 <c>\r</c>、<c>\n</c>、還是被 <c>GetText()</c> 當成非文字 payload 整個丟掉，
        /// **離線證明不了**。兩邊都去掉空白之後三種情況都對得上。
        /// </remarks>
        private static string[] AlreadyLearnedMarkers
        {
            get
            {
                if (AlreadyLearnedMarkersCache != null)
                    return AlreadyLearnedMarkersCache;

                var markers = new List<string>();
                var sheet = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
                if (sheet != null)
                {
                    foreach (var rowId in AlreadyLearnedAddonRows)
                    {
                        // 🔴 GetRow 查無此列會擲 ArgumentOutOfRangeException。
                        if (!sheet.TryGetRow(rowId, out var row))
                            continue;

                        var text = StripWhitespace(row.Text.GetText());

                        // 太短的字串拿去做「包含」比對必然誤判（例如整列只剩「確定要購買嗎？」）。
                        // 寧可少一筆基準，也不要多擋掉正常的購買確認。
                        if (text.Length < 12)
                            continue;

                        markers.Add(text);
                    }
                }

                AlreadyLearnedMarkersCache = [.. markers];

                IceLogging.Info(
                    AlreadyLearnedMarkersCache.Length == 0
                        ? $"遊戲資料裡讀不到可用的「已經學會」提示文字（Addon {string.Join("／", AlreadyLearnedAddonRows)}），「尊重遊戲的『已經學會』提示」這個選項不會有任何作用。"
                        : $"「已經學會」確認框的比對基準共 {AlreadyLearnedMarkersCache.Length} 筆：{string.Join(" / ", AlreadyLearnedMarkersCache)}",
                    Handle);

                return AlreadyLearnedMarkersCache;
            }
        }

        /// <summary>設定畫面用：這台客戶端的遊戲資料到底有沒有可以比對的提示文字。</summary>
        public static bool AlreadyLearnedPromptDetectable => AlreadyLearnedMarkers.Length > 0;

        private static string StripWhitespace(string s)
        {
            if (string.IsNullOrEmpty(s))
                return string.Empty;

            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                // char.IsWhiteSpace 一併涵蓋全形空白（U+3000）與不斷行空白（U+00A0），
                // ECommons 的 Cleanup() 只處理半形四種。
                if (char.IsWhiteSpace(c))
                    continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 安全地讀 SelectYesno 的提示文字。
        /// </summary>
        /// <remarks>
        /// 🔴 ECommons 的 <c>SelectYesno.Text</c> 是 <c>ReadSeString(&amp;Addon-&gt;PromptText-&gt;NodeText)</c>，
        /// <c>PromptText</c> 為 null 時會從 null 加偏移再去讀 —— 那是 AVE，<c>try/catch</c> 攔不到。
        /// 這條路徑每 500ms 會走一次，所以自己補判空。
        /// </remarks>
        private static unsafe string SafePromptText(SelectYesno master)
        {
            var addon = master.Addon;
            if (addon == null)
                return string.Empty;

            var prompt = addon->PromptText;
            if (prompt == null)
                return string.Empty;

            return GenericHelpers.ReadSeString(&prompt->NodeText).GetText();
        }

        private static bool IsAlreadyLearnedPrompt(SelectYesno master, out string promptText)
        {
            promptText = SafePromptText(master);

            var markers = AlreadyLearnedMarkers;
            if (markers.Length == 0 || string.IsNullOrWhiteSpace(promptText))
                return false;

            var normalized = StripWhitespace(promptText);
            foreach (var marker in markers)
            {
                if (normalized.Contains(marker, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 這一趟採購要不要跳過這件道具。
        /// </summary>
        /// <remarks>
        /// 🔴 只有**確定**已學會才跳過。問不到答案（<c>Unknown</c>）一律當作沒學會 ——
        /// 這裡誤判的代價是「該買的沒買」，而且完全靜默。
        /// </remarks>
        private static bool ShouldSkipItem(uint itemId, CosmoShoppingList item, bool log)
        {
            // ⚠️ 這裡刻意再看一次 C.HeedAlreadyLearnedPrompt，而不是只看集合裡有沒有：
            //    DeclinedThisVisit 只在 Enqueue() 清空，而 Enqueue() 又要先過
            //    CanPurchaseAnyItem() —— 兩邊都擋住的話，使用者把開關關掉之後
            //    這件道具會永遠解不開（要重載外掛才會恢復），而且完全沒有提示。
            if (C.HeedAlreadyLearnedPrompt && DeclinedThisVisit.Contains(itemId))
                return true;

            if (!item.SkipIfUnlocked)
                return false;

            if (PlayerHelper.GetItemUnlockState(itemId) != PlayerHelper.ItemUnlockState.Unlocked)
                return false;

            if (log && EzThrottler.Throttle($"ICE: cosmo shop already unlocked {itemId}", 60000))
                IceLogging.Info($"道具 {itemId} 的內容已經學會了，依這一項的「已學會就不買」設定跳過。", Handle);

            return true;
        }

        #endregion

        internal static bool? PathToCreditVendor()
        {
            if (!NpcData.TryGetHereOrLog(NpcData.NpcType.Credit, out var npcEntry))
            {
                SchedulerMain.AbortToStateCheck();
                return true;
            }

            return NpcApproach.Step(npcEntry, requireNavmeshInstalled: true);
        }

        private static bool? TalkToCreditNPC()
        {
            if (VisitSkipped)
                return true;

            // 台服的兌換 NPC 會直接開 ShopExchangeCurrency（上游這一步只認 SelectIconString，在台服永遠回不了 true）。
            if (GenericHelpers.TryGetAddonMaster<ShopExchangeCurrency>("ShopExchangeCurrency", out var directShop) && directShop.IsAddonReady)
            {
                // 開著的是別家（例：使用者先手動開了另一家）：關掉重開，不在別家裡找這家的東西。
                var (openShop, _) = DetectOpenShop(directShop.BasicShopItems);
                if (VisitShopId != 0 && openShop != 0 && openShop != VisitShopId)
                {
                    if (EzThrottler.Throttle("ICE: close other credit shop", 1000))
                    {
                        IceLogging.Info($"兌換視窗開著的是商店 {openShop}，這一步要的是 {VisitShopId}，先關掉再重開。", Handle);
                        GenericHandlers.FireCallback("ShopExchangeCurrency", true, -1);
                    }
                    if (StepWaitExpired("關掉別家兌換視窗"))
                    {
                        SchedulerMain.AbortToStateCheck();
                        return true;
                    }
                    return false;
                }

                if (EzThrottler.Throttle("ICE: credit shop opened directly", 10000))
                    IceLogging.Info("兌換視窗已經開著，略過選單步驟。", Handle);
                ResetStepWait();
                return true;
            }

            if (GenericHelpers.TryGetAddonMaster<SelectIconString>("SelectIconString", out var iconString) && iconString.IsAddonReady)
            {
                IceLogging.Info("Icon string is visible! Time to shop");
                ResetStepWait();
                return true;
            }

            // NPC 先跳一段對話的情況。Task_RelicTurnin.TalkToResearchWay 是同一套處理；
            // 沒有這一段的話，只要對話框擋著就等於永遠卡住。
            if (GenericHelpers.TryGetAddonMaster<Talk>("Talk", out var talk) && talk.IsAddonReady)
            {
                // Talk 類（按一次翻一頁、窗不會因為被按而消失）：守衛逃生口 15 幀，走到是常態、寫 Debug。
                if (EzThrottler.Throttle("Clicking the credit npc talk dialog", 100)
                    && AddonPressGuard.TryBeginPress("兌換 NPC 對話：翻頁", "Talk", talk, "Click", AddonPressGuard.RoutineRePressEscapeFrames))
                    talk.Click();
                return false;
            }

            if (!NpcData.TryGetHereOrLog(NpcData.NpcType.Credit, out var npcEntry))
            {
                SchedulerMain.AbortToStateCheck();
                return true;
            }

            if (!Utils.TryGetNpcObject(npcEntry, out var researchNpc) || researchNpc == null)
            {
                if (EzThrottler.Throttle("ICE: credit npc object missing", 5000))
                {
                    IceLogging.Warning(
                        $"找不到兌換 NPC（設定的 DataId：{string.Join(", ", npcEntry.AlternateNpcIds.Prepend(npcEntry.NpcId))}），" +
                        $"設定座標 {npcEntry.NpcLocation}。",
                        Handle);
                }
            }
            else if (EzThrottler.Throttle("Interacting with researchingway"))
            {
                Utils.TargetgameObject(researchNpc);
                Utils.InteractWithObject(researchNpc);
            }

            if (StepWaitExpired("與兌換 NPC 互動"))
            {
                SchedulerMain.AbortToStateCheck();
                return true;
            }

            return false;
        }

        private static bool? SelectShop()
        {
            if (VisitSkipped)
                return true;

            // 兌換視窗已經開著就直接往下走（無論是選單選出來的，還是 NPC 直接開的）。
            if (GenericHelpers.TryGetAddonMaster<ShopExchangeCurrency>("ShopExchangeCurrency", out var shopExchange) && shopExchange.IsAddonReady)
            {
                ResetStepWait();
                return true;
            }

            if (GenericHelpers.TryGetAddonMaster<SelectIconString>("SelectIconString", out var iconString) && iconString.IsAddonReady)
            {
                if (EzThrottler.Throttle("Selecting Materia Selection"))
                {
                    var entries = iconString.Entries;
                    if (entries.Length == 0)
                    {
                        if (EzThrottler.Throttle("ICE: credit shop menu empty", 5000))
                            IceLogging.Info("NPC 的商店選單目前沒有任何項目。", Handle);
                    }
                    else
                    {
                        var texts = new string[entries.Length];
                        for (int i = 0; i < entries.Length; i++)
                            texts[i] = SafeEntryText(iconString, i);

                        if (texts.Any(t => AddonPressGuard.IsTextCorrupt("SelectIconString", t)))
                        {
                            // 選單文字讀到 U+FFFD ＝ 視窗記憶體正在變動（多半是關閉中），這一幀不碰。
                        }
                        else
                        {
                            var index = VisitShopId != 0 && Shop_Cosmocredits.ShopNameById.TryGetValue(VisitShopId, out var visitName)
                                ? CosmoShopRules.PickMenuEntry(texts, visitName, Shop_Cosmocredits.CosmocreditShopNames)
                                : -1;
                            if (index < 0)
                                index = PickCosmoShopEntry(texts);
                            // 選單一選即關：守衛擋下時這一幀不選，下一輪節流再來（與原本節流擋下同一條路徑）。
                            if (AddonPressGuard.TryBeginPress("宇宙商店：選擇商店選單", "SelectIconString", iconString, AddonPressGuard.BuildPressKey(true, index)))
                            {
                                IceLogging.Info(
                                    $"商店選單共 {entries.Length} 項（{string.Join(" / ", texts)}），選第 {index} 項「{texts[index]}」。",
                                    Handle);
                                entries[index].Select();
                            }
                        }
                    }
                }
            }

            if (StepWaitExpired("等待兌換視窗開啟"))
            {
                SchedulerMain.AbortToStateCheck();
                return true;
            }

            return false;
        }

        /// <summary>
        /// 在 NPC 的商店選單裡挑出「用宇宙點數付款」的那一項。
        /// </summary>
        /// <remarks>
        /// 🔴 上游寫死 <c>Entries[1]</c>（第二項）。台服兌換 NPC 的第二個 SpecialShop（1770977）
        /// 是空白佔位列，挑到它等於開一個空商店。改成用遊戲資料裡的商店名稱比對；
        /// 對不到才退回上游行為，而且先做邊界檢查（只有一項時挑 <c>Entries[1]</c> 會直接擲例外）。
        /// </remarks>
        private static int PickCosmoShopEntry(string[] entryTexts)
        {
            var names = Shop_Cosmocredits.CosmocreditShopNames;
            if (names.Count > 0)
            {
                // 先找完全相等，再找「選項文字包含店名」。
                // 不比「店名包含選項文字」：短選項（例如只寫「交易」）會被任何較長的店名吃掉。
                // 保留「包含店名」：對不到會退回第二項（台服是空白商店），而選項是否帶店名以外的字離線證不了。
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i < entryTexts.Length; i++)
                    {
                        var text = entryTexts[i];
                        if (string.IsNullOrWhiteSpace(text))
                            continue;

                        foreach (var name in names)
                        {
                            if (string.IsNullOrWhiteSpace(name))
                                continue;
                            if (pass == 0 ? text == name : text.Contains(name))
                                return i;
                        }
                    }
                }
            }

            // 對不到名稱：維持上游的「第二項」，但不越界。
            return entryTexts.Length > 1 ? 1 : 0;
        }

        /// <summary>
        /// 讀選單項目的文字。ECommons 的 <c>Entry.Text</c> 直接對 <c>EntryNames[Index]</c> 解參考、
        /// 不判空，而這裡會把**每一項**都讀一遍（上游只讀被選中的那一項），所以自己補上判空。
        /// 空指標解參考是 AVE，<c>try/catch</c> 攔不到。
        /// </summary>
        internal static unsafe string SafeEntryText(SelectIconString master, int index)
        {
            var addon = master.Addon;
            if (addon == null)
                return string.Empty;

            var popup = &addon->PopupMenu.PopupMenu;
            if (popup->EntryNames == null)
                return string.Empty;
            if (index < 0 || index >= popup->EntryCount)
                return string.Empty;

            var ptr = popup->EntryNames[index].Value;
            if (ptr == null)
                return string.Empty;

            return MemoryHelper.ReadSeStringNullTerminated((nint)ptr).GetText();
        }

        private static bool? CloseShop()
        {
            if (VisitSkipped)
                return true;

            if (GenericHelpers.TryGetAddonMaster<ShopExchangeCurrency>("ShopExchangeCurrency", out var shopExchange) && shopExchange.IsAddonReady)
            {
                if (EzThrottler.Throttle("Close Shop"))
                    GenericHandlers.FireCallback("ShopExchangeCurrency", true, -1);
                return false;
            }
            else
                return true;
        }

        /// <summary>這一輪實際照什麼順序買：市價排序開著且 TCToolbox 連得上就依每點信用點的市價，否則照手動順序。</summary>
        /// <remarks>只重排順序，不改 <c>C.CosmoShoppingOrder</c>；沒市價的道具留在手動排的原位。</remarks>
        internal static IReadOnlyList<uint> EffectiveShoppingOrder(out bool byMarket)
        {
            byMarket = false;
            if (!C.CosmoShoppingSortByMarket)
                return C.CosmoShoppingOrder;

            TCToolboxMarketIPC.Request(C.CosmoShoppingOrder);
            if (!TCToolboxMarketIPC.Available)
                return C.CosmoShoppingOrder;

            byMarket = true;
            return MarketValueMath.RankShopping(C.CosmoShoppingOrder, ValuePerCredit);
        }

        /// <summary>每 1 點信用點換到的淨市價；沒市價或不在商店裡回 null。</summary>
        internal static double? ValuePerCredit(uint itemId) =>
            Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var shop)
                ? MarketValueMath.ValuePerCredit(TCToolboxMarketIPC.Quote(itemId), shop.ReceiveCount, shop.Cost, TCToolboxMarketIPC.CurrentSaleWindow)
                : null;

        /// <summary>有價格但在設定天數內沒成交，所以排序時當成沒市價（留在手動原位）。</summary>
        internal static bool NoRecentSale(uint itemId) =>
            MarketValueMath.NoRecentSale(TCToolboxMarketIPC.Quote(itemId), false, TCToolboxMarketIPC.CurrentSaleWindow);

        #region 送出選購、確認結果、放棄

        // 沒反應而放棄的道具保留到 ResetRunState（否則每個任務後都回基地重試同一件）；
        // 切過去沒反應的分頁（shopId<<8|分類）、帶數量沒反應後改一次 1 個的道具只算這一趟（Enqueue 清空）。
        private static readonly HashSet<uint> AbandonedThisRun = [];
        private static readonly HashSet<uint> AbandonedTabs = [];
        private static readonly HashSet<uint> SingleOnly = [];

        // 目前送出、還沒看到結果的那一次選購；與等待中的切分頁。
        private static PurchaseWatch? Pending;
        private static byte TabWanted;
        private static uint TabShop;
        private static long TabSentAt;

        /// <summary>切分頁之後等多久還沒換過去就算沒反應。</summary>
        private const long TabSwitchTimeoutMs = 2500;

        private static void ResetPurchaseState()
        {
            Pending = null;
            TabWanted = 0;
            TabShop = 0;
            TabSentAt = 0;
        }

        private static string ItemName(uint itemId)
            => Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var info) && !string.IsNullOrEmpty(info.Name) ? info.Name : itemId.ToString();

        /// <summary>這一輪放棄這件：記一行 Information、聊天欄提示一次（同一件這一趟只提示一次）。</summary>
        private static void Abandon(uint itemId, string why, string diag)
        {
            if (!AbandonedThisRun.Add(itemId))
                return;
            IceLogging.Info($"放棄購買道具 {itemId}（{ItemName(itemId)}）這一輪：{why}。{diag}；目前開著的相關視窗：{DescribeOpenAddons()}", Handle);
            Svc.Chat.Print("[ICE] Credit shopping: skipped ?? this round (??).".Loc(ItemName(itemId), why));
        }

        private static string DescribeRows(ShopExchangeCurrency shopExchange, ShopExchangeCurrency.ShopItemInfo[] items)
            => $"整家道具數 {shopExchange.TotalItems}、本分頁 {shopExchange.NumEntries} 列、AtkValue 總數 {shopExchange.AtkValueCount}、" +
               $"各列（道具@整家序號/單價）：{string.Join(" ", items.Select(x => $"{x.ItemId}@{(x.IndexReadable ? x.AbsoluteIndex.ToString() : "?")}/{x.CostAmount}"))}";

        private static bool? BuyItems()
        {
            if (VisitSkipped)
                return true;

            var now = Environment.TickCount64;

            if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var YesNo) && YesNo.IsAddonReady)
            {
                ResetStepWait();
                Pending?.NoteDialog(now);

                // 🔴 守衛順序：IsHeld → 讀文字 → MayPress → 按。同一扇確認框按過（確定或拒買）而且還沒觀察到它
                //    收掉的那幾幀，連文字都不讀、也不消耗節流；被擋＝跳過整個區塊 → 落到方法尾的 return false。
                if (!YesnoPressGuard.IsHeld(YesNo) && EzThrottler.Throttle("Buy Item", 500))
                {
                    // 🔴 上游對**任何** SelectYesno 一律按下確定，所以遊戲的「你已經學會這個了」
                    //    提示完全擋不住重複購買。開了設定才走這一段；預設關＝行為與上游相同。
                    if (C.HeedAlreadyLearnedPrompt)
                    {
                        var learned = IsAlreadyLearnedPrompt(YesNo, out var promptText);

                        // 讀到 U+FFFD ＝ 視窗記憶體正在變動（多半是關閉中），這一幀不碰。
                        if (AddonPressGuard.IsTextCorrupt("SelectYesno", promptText))
                            return false;

                        // 這個選項唯一會失效的方式就是「台服實際跳出來的字跟 Addon 表對不上」，離線證明不了。
                        if (!learned && !string.IsNullOrWhiteSpace(promptText) && ReportedPrompts.Add(promptText))
                            IceLogging.Info($"購物確認框（不符合「已經學會」的比對基準，照常按下確定）：「{promptText}」", Handle);

                        if (learned)
                        {
                            var declined = Pending?.ItemId ?? 0;
                            if (declined != 0)
                                DeclinedThisVisit.Add(declined);

                            DeclineAttempts++;
                            if (DeclineAttempts == 1)
                                IceLogging.Info($"遊戲提示已經學會過這件道具（「{promptText}」），放棄購買道具 {declined}，這一趟採購不再挑它。", Handle);

                            // 「否」按鈕點不動時這裡會每 500ms 重來一次；BuyItems 逾時不中止，沒有上限就是無聲迴圈。
                            if (DeclineAttempts > 20)
                            {
                                IceLogging.Info($"連續 {DeclineAttempts} 次都關不掉「已經學會」的確認框，中止這次購物並回到狀態判斷。", Handle);
                                SchedulerMain.AbortToStateCheck();
                                return true;
                            }

                            // 🔴 守衛放在最後（有副作用）：把「拒買」這一次按壓記下來。
                            if (YesnoPressGuard.MayPress("宇宙商店：拒買已學會的道具", YesNo))
                            {
                                YesNo.No();
                                Pending = null;
                            }
                            return false;
                        }
                    }

                    var action = CosmoShopRules.ShopYesno(Pending != null, C.UnexpectedYesno);
                    if (action != ShopYesnoAction.Confirm)
                    {
                        var foreignText = SafePromptText(YesNo);
                        if (AddonPressGuard.IsTextCorrupt("SelectYesno", foreignText))
                            return false;
                        if (ReportedPrompts.Add("foreign|" + foreignText))
                            IceLogging.Info($"確認框出現但這一趟沒有送出中的購物，不是購物開的："
                                            + $"{(action == ShopYesnoAction.Decline ? "按取消" : "照「只記錄」設定仍按確定")}。文字：「{foreignText}」", Handle);
                        if (action == ShopYesnoAction.Decline)
                        {
                            if (YesnoPressGuard.MayPress("宇宙商店：取消不是購物開的確認框", YesNo))
                                YesNo.No();
                            return false;
                        }
                    }

                    if (YesnoPressGuard.MayPress("宇宙商店：購買確認", YesNo))
                    {
                        DeclineAttempts = 0;
                        YesNo.Yes();
                    }
                }
                return false;
            }

            if (GenericHelpers.TryGetAddonMaster<ShopExchangeCurrencyDialog>("ShopExchangeCurrencyDialog", out var dialog) && dialog.IsAddonReady)
            {
                ResetStepWait();
                Pending?.NoteDialog(now);
                // 數量框是我們這一次選購開的才按「交換」；不是的話按「取消」，不替別人買。
                if (EzThrottler.Throttle("ICE: cosmo shop quantity dialog", 500))
                {
                    if (Pending != null)
                    {
                        if (AddonPressGuard.TryBeginPress("宇宙商店：數量框交換", "ShopExchangeCurrencyDialog", dialog, $"Exchange|{Pending.ItemId}|{Pending.Amount}"))
                        {
                            IceLogging.Info($"數量框出現，按「交換」：道具 {Pending.ItemId} × {Pending.Amount}。", Handle);
                            dialog.Exchange();
                        }
                    }
                    else if (AddonPressGuard.TryBeginPress("宇宙商店：取消不是我們開的數量框", "ShopExchangeCurrencyDialog", dialog, "Cancel"))
                    {
                        IceLogging.Info("數量框出現但這一趟沒有送出中的選購，按「取消」。", Handle);
                        dialog.Cancel();
                    }
                }
                return false;
            }

            if (!GenericHelpers.TryGetAddonMaster<ShopExchangeCurrency>("ShopExchangeCurrency", out var shopExchange) || !shopExchange.IsAddonReady)
            {
                if (StepWaitExpired("等待兌換視窗"))
                {
                    SchedulerMain.AbortToStateCheck();
                    return true;
                }
                return false;
            }

            ResetStepWait();
            var currencyAmount = shopExchange.CurrencyAmount;
            var items = shopExchange.BasicShopItems;

            if (Pending != null)
            {
                CheckPending(shopExchange, items, now);
                return false;
            }

            var (openShop, openCategory) = DetectOpenShop(items);
            if (openShop == 0)
                openShop = VisitShopId;

            if (TabSentAt != 0)
            {
                if (openCategory == TabWanted)
                {
                    TabSentAt = 0;
                }
                else if (now - TabSentAt >= TabSwitchTimeoutMs)
                {
                    AbandonedTabs.Add(TabKey(TabShop, TabWanted));
                    IceLogging.Info($"切到分頁（分類 {TabWanted}）{TabSwitchTimeoutMs / 1000.0:0.#} 秒後畫面仍是分類 {openCategory}，這一輪跳過該分頁的道具。{DescribeRows(shopExchange, items)}", Handle);
                    Svc.Chat.Print("[ICE] Credit shopping: could not switch to the ?? tab, skipping its items this round.".Loc(CategoryName(TabWanted)));
                    TabSentAt = 0;
                }
                else
                {
                    return false;
                }
            }

            ReportShopContents(shopExchange, currencyAmount, openShop, openCategory);

            var order = EffectiveShoppingOrder(out _);
            if (TryPurchaseItem(shopExchange, items, order, currencyAmount, openShop, openCategory, now, true,
                    (item, itemId) => item.BuyAmount))
                return false;

            if (TryPurchaseItem(shopExchange, items, order, currencyAmount, openShop, openCategory, now, false,
                    (item, itemId) =>
                    {
                        PlayerHelper.GetItemCount(itemId, out int currentCount);
                        return Math.Max(0, item.KeepAmount - currentCount);
                    }))
                return false;

            if (TryPurchaseItem(shopExchange, items, order, currencyAmount, openShop, openCategory, now, false,
                    (item, itemId) => item.KeepBuying ? int.MaxValue : 0))
                return false;

            if (EzThrottler.Throttle("ICE: cosmo shopping list done", 10000))
                IceLogging.Info($"這家（{openShop}）沒有還需要買（且買得起）的項目，關閉兌換視窗。", Handle);

            return true;
        }

        private static uint TabKey(uint shopId, byte category) => (shopId << 8) | category;

        internal static string CategoryName(byte category) => category switch
        {
            1 => "Weapons".Loc(),
            2 => "Armor".Loc(),
            3 => "Accessories".Loc(),
            4 => "Other".Loc(),
            _ => "?",
        };

        /// <summary>送出的選購有沒有結果：買到就扣「指定買」、沒反應就改一次 1 個或放棄。</summary>
        private static void CheckPending(ShopExchangeCurrency shopExchange, ShopExchangeCurrency.ShopItemInfo[] items, long now)
        {
            var pending = Pending!;
            PlayerHelper.GetItemCount(pending.ItemId, out var have);
            PlayerHelper.GetItemCount(Shop_Cosmocredits.CosmocreditItemId, out var credits);

            switch (pending.Evaluate(now, have, credits, dialogOpen: false, out var gained))
            {
                case PurchaseWatchResult.Bought:
                    IceLogging.Info($"買到道具 {pending.ItemId}（{ItemName(pending.ItemId)}）× {gained}（送出 {pending.Amount}；持有 {pending.CountBefore}→{have}、點數 {pending.CreditsBefore}→{credits}）。", Handle);
                    if (pending.FromBuyAmount && C.CosmoShopping.TryGetValue(pending.ItemId, out var config))
                    {
                        config.BuyAmount = Math.Max(0, config.BuyAmount - gained);
                        C.SaveUrgent();
                    }
                    Pending = null;
                    break;

                case PurchaseWatchResult.NoReaction:
                    var diag = $"送出 (0, {(items.FirstOrDefault(x => x.ItemId == pending.ItemId)?.AbsoluteIndex.ToString() ?? "?")}, {pending.Amount}) 後持有 {pending.CountBefore}→{have}、點數 {pending.CreditsBefore}→{credits}；{DescribeRows(shopExchange, items)}";
                    Pending = null;
                    if (pending.Amount > 1 && SingleOnly.Add(pending.ItemId))
                    {
                        IceLogging.Info($"道具 {pending.ItemId} 一次買 {pending.Amount} 個沒有反應，改成一次買 1 個再試。{diag}", Handle);
                        break;
                    }
                    Abandon(pending.ItemId, "No response from the shop after ?? seconds".Loc(PurchaseWatch.QuietTimeoutMs / 1000), diag);
                    break;
            }
        }

        /// <summary>
        /// 依照傳進來的「這一輪要買幾個」規則掃一遍採購清單，找到就送出購買（或先切分頁）。
        /// </summary>
        /// <returns>
        /// <c>true</c>＝<b>這一輪找到了該買的東西（已送出、已切分頁或節流中），呼叫端不要再試下一種策略</b>；<br/>
        /// <c>false</c>＝這種策略在這家商店找不到任何該買、買得起的東西。
        /// </returns>
        private static bool TryPurchaseItem(
            ShopExchangeCurrency shopExchange,
            ShopExchangeCurrency.ShopItemInfo[] items,
            IReadOnlyList<uint> order,
            uint currencyAmount,
            uint openShop,
            byte openCategory,
            long now,
            bool fromBuyAmount,
            Func<CosmoShoppingList, uint, int> getTargetAmount)
        {
            foreach (var itemId in order)
            {
                if (!C.CosmoShopping.TryGetValue(itemId, out var item))
                    continue;

                if (AbandonedThisRun.Contains(itemId) || ShouldSkipItem(itemId, item, log: true))
                    continue;

                int targetAmount = getTargetAmount(item, itemId);
                if (targetAmount <= 0)
                    continue;

                if (!Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var info) || info.Cost == 0)
                    continue;

                // 別家的東西留給那一家的逛店步驟。
                if (openShop != 0 && info.ShopId != 0 && info.ShopId != openShop)
                    continue;

                if (AbandonedTabs.Contains(TabKey(openShop, info.Category)))
                    continue;

                int maxAffordable = (int)(currencyAmount / info.Cost);
                if (maxAffordable <= 0)
                    continue;

                if (!items.Any(x => x.ItemId == itemId))
                {
                    // 不在目前分頁：切到它的分頁；已經在那個分頁卻沒列出來就放棄。
                    var tab = CosmoShopRules.TabForCategory(info.Category);
                    if (tab < 0 || info.Category == openCategory)
                    {
                        Abandon(itemId, "Not listed in the shop window".Loc(), $"分類 {info.Category}、畫面分類 {openCategory}；{DescribeRows(shopExchange, items)}");
                        continue;
                    }

                    if (EzThrottler.Throttle("ICE: cosmo shop switch tab", 1000)
                        && AddonPressGuard.TryBeginPress("宇宙商店：切分頁", "ShopExchangeCurrency", shopExchange, $"Tab|{tab}", AddonPressGuard.RoutineRePressEscapeFrames))
                    {
                        IceLogging.Info($"道具 {itemId} 在分類 {info.Category} 的分頁，畫面是分類 {openCategory}，切到第 {tab} 個分頁。", Handle);
                        shopExchange.SelectTab(tab);
                        TabWanted = info.Category;
                        TabShop = openShop;
                        TabSentAt = now;
                    }
                    return true;
                }

                var check = CosmoShopRules.CheckRow(ShopExchangeCurrency.ToRows(items), itemId, info.Cost, shopExchange.TotalItems, out var rowIndex);
                if (check != ShopRowCheck.Ok)
                {
                    // 序號對不上就不送：送錯序號＝買到別件或被伺服器拒絕。
                    Abandon(itemId, "Could not confirm which shop entry it is".Loc(), $"檢查結果 {check}；{DescribeRows(shopExchange, items)}");
                    continue;
                }

                var entry = items[rowIndex];
                int buyAmount = CosmoShopRules.PurchaseAmount(targetAmount, maxAffordable, info.StackSize, info.IsUnique, SingleOnly.Contains(itemId));
                if (buyAmount <= 0)
                    continue;

                // 兌換視窗按後不關，屬多次互動窗：逃生口 15 幀。守衛或節流擋下時照舊 return true（這一輪還有東西要買）。
                if (EzThrottler.Throttle("Selecting Item to Buy")
                    && AddonPressGuard.TryBeginPress("宇宙商店：選購道具", "ShopExchangeCurrency", shopExchange, $"Select|{itemId}|{buyAmount}|{entry.AbsoluteIndex}", AddonPressGuard.RoutineRePressEscapeFrames))
                {
                    PlayerHelper.GetItemCount(itemId, out var have);
                    PlayerHelper.GetItemCount(Shop_Cosmocredits.CosmocreditItemId, out var credits);
                    IceLogging.Info(
                        $"向商店送出購買：道具 {itemId}（{ItemName(itemId)}）× {buyAmount}，送出 (0, {entry.AbsoluteIndex}, {buyAmount})" +
                        $"（分頁第 {entry.Row} 列、單價 {entry.CostAmount}、持有 {have}、點數 {credits}）。", Handle);
                    if (entry.Select(buyAmount))
                        Pending = new PurchaseWatch(itemId, buyAmount, info.Cost, have, credits, now, fromBuyAmount);
                }

                // ⚠️ 這個 return true 在節流的 if 外面是**刻意的**：節流擋下時回 false 會被誤判成「沒東西要買了」而提早關窗。
                return true;
            }
            return false;
        }

        #endregion

        /// <summary>
        /// 兌換視窗打開之後把「外掛實際看到什麼」記一行。
        /// </summary>
        /// <remarks>
        /// 沒有它的話「沒有購物」與「商店讀成空的」在 log 上完全分不出來。
        /// </remarks>
        private static void ReportShopContents(ShopExchangeCurrency shopExchange, uint currencyAmount, uint openShop, byte openCategory)
        {
            if (!EzThrottler.Throttle("ICE: cosmo shop contents", 10000))
                return;

            var items = shopExchange.BasicShopItems;
            var wanted = new List<string>();
            var order = EffectiveShoppingOrder(out var byMarket);
            foreach (var itemId in order)
            {
                if (!C.CosmoShopping.TryGetValue(itemId, out var setting))
                    continue;
                PlayerHelper.GetItemCount(itemId, out var have);
                var inShop = items.Any(x => x.ItemId == itemId);

                // 學會狀態一律報出來（不管有沒有開逐項開關）：樂譜這類道具學會之後就從背包消失，
                // 只看「持有 0／保留 5」完全看不出「它其實已經學會了、再買也只是拿去賣」。
                var unlock = PlayerHelper.GetItemUnlockState(itemId) switch
                {
                    PlayerHelper.ItemUnlockState.Unlocked => "/已學會",
                    PlayerHelper.ItemUnlockState.Unknown => "/學會狀態不明",
                    _ => "",
                };

                var perCredit = !byMarket ? ""
                    : ValuePerCredit(itemId) is { } vpc ? $"/每點 {vpc:0.##} Gil"
                    : NoRecentSale(itemId) ? $"/{C.MarketRecentSaleDays} 天內沒成交（留手動原位）"
                    : "";
                wanted.Add($"{itemId}{(inShop ? "" : "(畫面沒有)")}{perCredit}[持有 {have}/保留 {setting.KeepAmount}/指定買 {setting.BuyAmount}{(setting.KeepBuying ? "/一直買" : "")}{(setting.SkipIfUnlocked ? "/學會就不買" : "")}{unlock}{(DeclinedThisVisit.Contains(itemId) || AbandonedThisRun.Contains(itemId) ? "/已放棄" : "")}]");
            }

            IceLogging.Info(
                $"兌換視窗：商店 {openShop}、分類 {openCategory}、持有點數 {currencyAmount}、{DescribeRows(shopExchange, items)}。" +
                $"採購清單（{(byMarket ? "依市價排序" : "手動順序")}）：{(wanted.Count == 0 ? "（空）" : string.Join("；", wanted))}",
                Handle);
        }

        /// <param name="ignoreAbandoned">手動買一輪用：這次啟動已放棄的道具也算（手動那一輪會清掉放棄名單）。</param>
        public static bool CanPurchaseAnyItem(bool ignoreAbandoned = false)
        {
            // Get current currency amount (you'll need to determine how to get this without the shop window)

            PlayerHelper.GetItemCount(Shop_Cosmocredits.CosmocreditItemId, out var currencyAmount);

            // Try BuyAmount first
            if (CanPurchaseItem(currencyAmount, ignoreAbandoned,
                (item, itemId) => item.BuyAmount))
                return true;

            // Then try KeepAmount (accounting for what player already has)
            if (CanPurchaseItem(currencyAmount, ignoreAbandoned,
                (item, itemId) =>
                {
                    PlayerHelper.GetItemCount(itemId, out int currentCount);
                    return Math.Max(0, item.KeepAmount - currentCount);
                }))
                return true;

            // Finally try KeepBuying (buy max affordable)
            if (CanPurchaseItem(currencyAmount, ignoreAbandoned,
                (item, itemId) => item.KeepBuying ? int.MaxValue : 0))
                return true;

            // Nothing can be purchased
            return false;
        }

        private static bool CanPurchaseItem(int currencyAmount, bool ignoreAbandoned, Func<CosmoShoppingList, uint, int> getTargetAmount)
        {
            foreach (var itemId in C.CosmoShoppingOrder)
            {
                if (!C.CosmoShopping.TryGetValue(itemId, out var item))
                    continue;

                // ⚠️ 這裡不記 log：CanPurchaseAnyItem 也被採購設定分頁在繪製路徑上每幀呼叫。
                if (ShouldSkipItem(itemId, item, log: false) || (!ignoreAbandoned && AbandonedThisRun.Contains(itemId)))
                    continue;

                int targetAmount = getTargetAmount(item, itemId);
                if (targetAmount <= 0)
                    continue;

                // Check if item exists in the cosmocredit shop dictionary
                if (!Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var shopItem))
                    continue;

                if (shopItem.Cost == 0)
                    continue;

                int maxAffordable = (int)(currencyAmount / shopItem.Cost);
                if (maxAffordable <= 0)
                    continue;

                // We can afford to buy at least one of this item
                return true;
            }
            return false;
        }

        /// <summary><see cref="CanPurchaseAnyItem"/> 為 false 時給 log 的分類計數（只讀，不影響判斷）。</summary>
        /// <remarks>「要買」的判準與 <see cref="CanPurchaseAnyItem"/> 的三種策略相同：指定買量、補到保留量、一直買。</remarks>
        internal static string DescribeNothingToBuy(int currencyAmount)
        {
            int listed = 0, skipped = 0, satisfied = 0, notInShop = 0, unaffordable = 0, abandoned = 0;
            uint cheapest = uint.MaxValue;
            foreach (var itemId in C.CosmoShoppingOrder)
            {
                if (!C.CosmoShopping.TryGetValue(itemId, out var item))
                    continue;
                listed++;
                if (ShouldSkipItem(itemId, item, log: false))
                {
                    skipped++;
                    continue;
                }
                if (AbandonedThisRun.Contains(itemId))
                {
                    abandoned++;
                    continue;
                }

                PlayerHelper.GetItemCount(itemId, out int have);
                if (item.BuyAmount <= 0 && item.KeepAmount - have <= 0 && !item.KeepBuying)
                {
                    satisfied++;
                    continue;
                }

                if (!Shop_Cosmocredits.CosmocreditShop.TryGetValue(itemId, out var shop) || shop.Cost == 0)
                {
                    notInShop++;
                    continue;
                }

                if (currencyAmount < shop.Cost)
                {
                    unaffordable++;
                    cheapest = Math.Min(cheapest, shop.Cost);
                }
            }

            return $"清單 {listed} 件：已達保留量 {satisfied}、已學會跳過 {skipped}、這次啟動買不到而放棄 {abandoned}、商店沒有 {notInShop}、點數不夠 {unaffordable}"
                   + (unaffordable > 0 ? $"（最便宜的要 {cheapest}）" : "");
        }
    }
}
