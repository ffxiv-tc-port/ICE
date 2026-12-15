using ICE.Enums;
using ICE.Utilities;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

// 實機情境：第一家「防具」分頁 9 列，宇宙艦長帽在分頁第 4 列；整家序號取自 AtkValues[1308+i]（值為示意，關鍵是≠分頁位置）。
var armor = new List<ShopRow>
{
    new(47929, 8400, 6, true), new(47930, 4800, 7, true), new(47931, 7200, 8, true), new(47932, 4800, 9, true),
    new(47279, 4800, 15, true), new(47280, 8400, 16, true), new(47281, 4800, 17, true), new(47282, 7200, 18, true), new(47283, 4800, 19, true),
};
Check(CosmoShopRules.CheckRow(armor, 47279, 4800, 25, out var row) == ShopRowCheck.Ok && row == 4, "hat: row 4 found");
Check(armor[row].AbsoluteIndex == 15, "hat: index sent is the shop-wide one, not the tab position");
Check(CosmoShopRules.CheckRow(armor, 46156, 6000, 25, out _) == ShopRowCheck.NotListed, "roll not on armor tab");
Check(CosmoShopRules.CheckRow(armor, 47279, 4800, 15, out _) == ShopRowCheck.IndexOutOfRange, "index must be < shop total");
Check(CosmoShopRules.CheckRow(armor, 47279, 4800, 0, out _) == ShopRowCheck.IndexOutOfRange, "total unreadable (0) blocks everything");
Check(CosmoShopRules.CheckRow(armor, 47279, 6000, 25, out _) == ShopRowCheck.CostMismatch, "cost mismatch = layout drift");
var unreadable = new List<ShopRow>(armor) { [4] = new(47279, 4800, 0, false) };
Check(CosmoShopRules.CheckRow(unreadable, 47279, 4800, 25, out _) == ShopRowCheck.IndexUnreadable, "unreadable index blocks");
var dup = new List<ShopRow>(armor) { [0] = new(47929, 8400, 15, true) };
Check(CosmoShopRules.CheckRow(dup, 47279, 4800, 25, out _) == ShopRowCheck.IndexDuplicated, "duplicate index blocks");
Check(CosmoShopRules.CheckRow(armor, 47279, 0, 25, out _) == ShopRowCheck.Ok, "unknown expected cost does not block");

// 數量：裝備（堆疊 1）帶 3 會被伺服器拒絕 → 一律 1；可疊的照需要量、上限 99。
Check(CosmoShopRules.PurchaseAmount(3, 5, 1, false, false) == 1, "stack 1 -> 1");
Check(CosmoShopRules.PurchaseAmount(3, 5, 999, true, false) == 1, "unique -> 1");
Check(CosmoShopRules.PurchaseAmount(50, 57, 999, false, false) == 50, "materia keep 50");
Check(CosmoShopRules.PurchaseAmount(50, 7, 999, false, false) == 7, "capped by credits");
Check(CosmoShopRules.PurchaseAmount(int.MaxValue, 5000, 999, false, false) == 99, "keep buying capped 99");
Check(CosmoShopRules.PurchaseAmount(int.MaxValue, 5000, 20, false, false) == 20, "capped by stack size");
Check(CosmoShopRules.PurchaseAmount(50, 57, 999, false, true) == 1, "single-only after no reaction");
Check(CosmoShopRules.PurchaseAmount(0, 57, 999, false, false) == 0, "nothing wanted");
Check(CosmoShopRules.PurchaseAmount(3, 0, 999, false, false) == 0, "cannot afford");

// 分頁：防具＝第 1 個、其他＝第 3 個（武器 0、防具 1、飾品 2、其他 3）。
Check(CosmoShopRules.TabForCategory(2) == 1 && CosmoShopRules.TabForCategory(4) == 3 && CosmoShopRules.TabForCategory(1) == 0, "tabs");
Check(CosmoShopRules.TabForCategory(0) == -1 && CosmoShopRules.TabForCategory(5) == -1, "unknown category");

// NPC 選單（實機文字）：短店名是長店名的前綴，必須挑對。
var names = new[] { "宇宙信用點數交易", "宇宙信用點數交易（素材・魔晶石・消耗品）" };
var menu = new[] { "宇宙信用點數交易", "宇宙信用點數交易（素材・魔晶石・消耗品）", "探索計畫票據", "取消" };
Check(CosmoShopRules.PickMenuEntry(menu, names[0], names) == 0, "menu: first shop");
Check(CosmoShopRules.PickMenuEntry(menu, names[1], names) == 1, "menu: second shop");
var decorated = new[] { "★宇宙信用點數交易（素材・魔晶石・消耗品）", "★宇宙信用點數交易", "取消" };
Check(CosmoShopRules.PickMenuEntry(decorated, names[0], names) == 1, "menu contains-pass: short name must skip the long entry");
Check(CosmoShopRules.PickMenuEntry(decorated, names[1], names) == 0, "menu contains-pass: long name");
Check(CosmoShopRules.PickMenuEntry(new[] { "探索計畫票據", "取消" }, names[0], names) == -1, "menu: missing");

// 送出後的結果判斷。
var w = new PurchaseWatch(47279, 1, 4800, countBefore: 0, creditsBefore: 25822, sentAt: 1000, fromBuyAmount: false);
Check(w.Evaluate(1500, 0, 25822, false, out _) == PurchaseWatchResult.Waiting, "waiting");
Check(w.Evaluate(3999, 0, 25822, false, out _) == PurchaseWatchResult.Waiting, "still waiting before 3s");
Check(w.Evaluate(4000, 0, 25822, false, out _) == PurchaseWatchResult.NoReaction, "no reaction at 3s (the live bug: 10 resends, nothing changed)");
Check(w.Evaluate(2000, 1, 21022, false, out var g1) == PurchaseWatchResult.Bought && g1 == 1, "bought by count");
Check(w.Evaluate(2000, 0, 21022, false, out var g2) == PurchaseWatchResult.Bought && g2 == 1, "bought by credits when count lags");
var m = new PurchaseWatch(41764, 50, 450, 0, 25822, 1000, true);
Check(m.Evaluate(2000, 0, 25822 - 50 * 450, false, out var g3) == PurchaseWatchResult.Bought && g3 == 50, "credits delta / unit cost");
var d = new PurchaseWatch(47279, 1, 4800, 0, 25822, 1000, false);
d.NoteDialog(3500);
Check(d.Evaluate(5000, 0, 25822, true, out _) == PurchaseWatchResult.Waiting, "dialog open keeps waiting");
Check(d.Evaluate(8400, 0, 25822, false, out _) == PurchaseWatchResult.NoReaction, "3s after the dialog went away");
Check(d.Evaluate(21000, 0, 25822, true, out _) == PurchaseWatchResult.NoReaction, "hard cap even with a dialog open");

// 負對照：改前的做法（送分頁位置、帶原本數量、沒有放棄）用同一組案例必須失敗。
int OldIndex(List<ShopRow> rows, uint itemId) => rows.FindIndex(r => r.ItemId == itemId);
int OldAmount(int target, int affordable) => Math.Min(Math.Min(target, affordable), 99);
var oldFails = 0;
if (OldIndex(armor, 47279) != (int)armor[4].AbsoluteIndex) oldFails++;
if (OldAmount(3, 5) != 1) oldFails++;
Check(oldFails == 2, "negative control: old index and old amount both differ from the fixed behaviour");

// 等結果時跳出確認框：有送出中的購物才照常按「是」（台服正常購買沒有確認框，警告框在送出之後才跳）；
// 沒有送出中的購物＝別人的框（組隊邀請、傳送邀請……），照「未預期的確認框」設定，預設取消。
Check(CosmoShopRules.ShopYesno(true, UnexpectedYesnoAction.Decline) == ShopYesnoAction.Confirm, "pending purchase -> confirm");
Check(CosmoShopRules.ShopYesno(false, UnexpectedYesnoAction.Decline) == ShopYesnoAction.Decline, "no pending, default -> decline");
Check(CosmoShopRules.ShopYesno(false, UnexpectedYesnoAction.LogOnly) == ShopYesnoAction.ConfirmAndLog, "no pending, log only -> confirm and log");
Check(CosmoShopRules.ShopYesno(false, UnexpectedYesnoAction.AlwaysConfirm) == ShopYesnoAction.Confirm, "no pending, always confirm -> unchanged");
Check(CosmoShopRules.ShopYesno(false, (UnexpectedYesnoAction)7) == ShopYesnoAction.Decline, "unknown setting value -> decline");

Console.WriteLine($"COSMOSHOP_PROBE pass={checks} fail=0");
