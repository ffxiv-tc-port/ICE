using ICE.Utilities;
using static ICE.Utilities.VoucherExchangeRules;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

// 一次換幾張：min(9, 票據 ÷ 100)。
Check(ExchangeAmount(0) == 0 && ExchangeAmount(99) == 0, "under 100 -> 0");
Check(ExchangeAmount(100) == 1 && ExchangeAmount(199) == 1, "100..199 -> 1");
Check(ExchangeAmount(934) == 9 && ExchangeAmount(2500) == 9, "capped at 9");
Check(ExchangeAmount(-5) == 0, "negative -> 0");

// 自動觸發：開關＋門檻（門檻低於 100 當 100）。
Check(!ShouldExchange(false, 5000, 900), "off -> never");
Check(!ShouldExchange(true, 899, 900) && ShouldExchange(true, 900, 900), "threshold");
Check(!ShouldExchange(true, 50, 0) && ShouldExchange(true, 100, 0), "threshold floor 100");

// 合併：只動不滿的疊。
Check(PlanMerge(new[] { 999, 201, 99 }) == (2, 1), "smallest into largest non-full");
Check(PlanMerge(new[] { 999, 999, 150 }) is null, "one non-full stack -> nothing");
Check(PlanMerge(new[] { 500 }) is null && PlanMerge(Array.Empty<int>()) is null, "single / none");
Check(PlanMerge(new[] { 300, 300 }) == (1, 0), "tie: first is target");

// 模擬合併到收斂：總數不變、最後最多一疊不滿、步數有上限。
foreach (var start in new[] { new[] { 34, 999, 500, 700, 12 }, new[] { 998, 998, 998 }, new[] { 1, 1, 1, 1, 1, 1 } })
{
    var q = start.ToList();
    var total = q.Sum();
    var steps = 0;
    while (PlanMerge(q) is { } p && steps < 50)
    {
        var moved = Math.Min(q[p.Src], VoucherStackMax - q[p.Dst]);
        Check(StacksChanged(q, q.Select((x, i) => i == p.Src ? x - moved : i == p.Dst ? x + moved : x).ToList()), "every planned move changes stacks");
        q[p.Dst] += moved;
        q[p.Src] -= moved;
        steps++;
    }
    Check(steps < 50 && q.Sum() == total && q.Count(x => x > 0 && x < VoucherStackMax) <= 1, $"merge converges for {string.Join(",", start)}");
}
Check(!StacksChanged(new[] { 999, 200 }, new[] { 200, 999 }), "same composition is no change");
Check(StacksChanged(new[] { 999, 200 }, new[] { 999, 100, 100 }), "split is a change");
Check(!StacksChanged(new[] { 999, 0 }, new[] { 999 }), "empty slots ignored");

// 證書那一列：所需道具以「整家序號×3」索引。
var costs = new Dictionary<int, (uint, uint)> { [0] = (47343, 60), [3] = (47594, 100) };
(uint, uint)? CostAt(int k) => costs.TryGetValue(k, out var c) ? c : null;
var rows = new List<ShopRow> { new(47336, 0, 0, true), new(47343, 0, 1, true) };
Check(CheckCertificateRow(rows, 47343, 47594, 2, CostAt, out var r) == VoucherRowCheck.Ok && r == 1, "certificate row ok");
Check(CheckCertificateRow(rows, 47343, 47594, 1, CostAt, out _) == VoucherRowCheck.IndexOutOfRange, "index >= total");
Check(CheckCertificateRow(new List<ShopRow> { new(47336, 0, 0, true) }, 47343, 47594, 2, CostAt, out _) == VoucherRowCheck.NotListed, "not listed");
Check(CheckCertificateRow(new List<ShopRow> { new(47343, 0, 1, false) }, 47343, 47594, 2, CostAt, out _) == VoucherRowCheck.IndexUnreadable, "unreadable");
Check(CheckCertificateRow(new List<ShopRow> { new(47343, 0, 0, true) }, 47343, 47594, 2, CostAt, out _) == VoucherRowCheck.CostUnverified, "index points at the skateboard -> refuse");
Check(CheckCertificateRow(rows, 47343, 47594, 2, _ => null, out _) == VoucherRowCheck.CostUnverified, "cost unreadable -> refuse");

// 負對照：只剩證書一列（篩選後）時列位置 0 ≠ 整家序號 1；拿列位置去查所需道具會對到滑板（60 張證書）。
var filtered = new List<ShopRow> { new(47343, 0, 1, true) };
Check(CheckCertificateRow(filtered, 47343, 47594, 2, CostAt, out var fr) == VoucherRowCheck.Ok && fr == 0, "filtered list still ok via shop-wide index");
Check(CostAt(fr * 3) is { } wrong && wrong.Item1 == 47343, "negative control: row-position lookup hits the skateboard cost");

// 送出後判斷沿用 PurchaseWatch：證書增加或票據減少＝換到。
var w = new PurchaseWatch(47343, 9, 100, countBefore: 37, creditsBefore: 934, sentAt: 0, fromBuyAmount: false);
Check(w.Evaluate(500, 46, 34, false, out var g) == PurchaseWatchResult.Bought && g == 9, "exchanged 9");
Check(w.Evaluate(500, 37, 34, false, out var g2) == PurchaseWatchResult.Bought && g2 == 9, "vouchers dropped first");
Check(w.Evaluate(3000, 37, 934, false, out _) == PurchaseWatchResult.NoReaction, "no reaction");

Console.WriteLine($"VOUCHER_PROBE pass={checks} fail=0");
