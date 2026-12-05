using System;
using System.Collections.Generic;

namespace ICE.Utilities;

/// <summary>一件道具的市價（從 TCToolbox 查價 IPC 抄下來的子集）。價格 null＝不知道或沒有。</summary>
public readonly record struct MarketQuote(
    int State,
    double? MinListingNq,
    double? AverageSaleNq,
    double? MinListingHq,
    double? AverageSaleHq,
    long UploadedAtUnixMs,
    long LastSaleAtUnixMs);

/// <summary>轉盤單一格的估值從哪來。</summary>
public enum SlotValueSource
{
    /// <summary>沒有市價也沒有手動權重：算 0（與手動模式「未登記＝0」相同）。</summary>
    None,
    Market,
    Manual,
}

/// <param name="NoRecentSale">有價格但最近一筆成交超出 <see cref="SaleWindow"/>，所以沒算市價。</param>
public readonly record struct SlotValue(double Value, SlotValueSource Source, bool PricePending, bool NoRecentSale = false);

/// <summary>「市價要 <paramref name="MaxDays"/> 天內有成交才算」；<paramref name="MaxDays"/> ≤0＝不限制。</summary>
/// <param name="NowUnixMs">呼叫端傳入的現在時刻（離線探針用固定值）。</param>
public readonly record struct SaleWindow(int MaxDays, long NowUnixMs)
{
    public static SaleWindow Unlimited => new(0, 0);
}

/// <param name="ExpectedValue">每轉一次的期望 Gil（各格機率相等的假設下＝各格估值平均）。</param>
public readonly record struct WheelScore(double ExpectedValue, int Slots, int MarketSlots, int ManualSlots, int PendingSlots);

/// <summary>
/// 轉盤與點數購物「依市價排」的純計算（不碰遊戲與 Dalamud；離線探針直接編譯本檔）。
/// </summary>
/// <remarks>
/// 契約：市價缺（不能交易、沒資料、還在查、TCToolbox 不在、<see cref="SaleWindow"/> 內沒成交）的道具一律退回使用者的手動值，不當成 0 丟掉。
/// 🔴 轉盤、購物、設定頁、log 都要走同一個 <see cref="SaleWindow"/>，否則畫面與實際行為不一致。
/// </remarks>
public static class MarketValueMath
{
    /// <summary>與 TCToolbox <c>MarketPriceState</c> 同值。</summary>
    public const int StatePending = 0;
    public const int StateOk = 1;
    public const int StateNoData = 2;
    public const int StateFailed = 3;
    public const int StateNotMarketable = 4;
    public const int StateUnavailable = 5;

    /// <summary>市場稅取上限 5%：估出來的淨價偏保守。</summary>
    public const double TaxRate = 0.05;

    /// <summary>扣稅淨單價：成交均價與最低掛單都有取低者（賣得掉的價），只有一個用那個；高品質沒行情時退回普通品。</summary>
    /// <remarks><paramref name="window"/> 內沒成交回 null（＝沒市價）；要看被擋掉的價格傳 <see cref="SaleWindow.Unlimited"/>。</remarks>
    public static double? NetUnitPrice(MarketQuote? quote, bool hq, SaleWindow window)
    {
        if (quote is not { State: StateOk } q || !HasRecentSale(q, window)) return null;
        return PriceIgnoringSales(q, hq);
    }

    /// <summary>有價格、只因 <paramref name="window"/> 內沒成交才不算市價。</summary>
    public static bool NoRecentSale(MarketQuote? quote, bool hq, SaleWindow window) =>
        quote is { State: StateOk } q && PriceIgnoringSales(q, hq) != null && !HasRecentSale(q, window);

    /// <remarks>成交時間是整件道具的（TCToolbox 取普通品與高品質較新的那筆），不分品質判。</remarks>
    public static bool HasRecentSale(MarketQuote quote, SaleWindow window)
    {
        if (window.MaxDays <= 0) return true;
        if (quote.LastSaleAtUnixMs <= 0) return false;
        return window.NowUnixMs - quote.LastSaleAtUnixMs <= window.MaxDays * 86_400_000L;
    }

    private static double? PriceIgnoringSales(MarketQuote q, bool hq)
    {
        var unit = hq ? Lower(q.AverageSaleHq, q.MinListingHq) : null;
        unit ??= Lower(q.AverageSaleNq, q.MinListingNq);
        return unit * (1 - TaxRate);
    }

    private static double? Lower(double? a, double? b)
    {
        double? x = a is > 0 ? a : null;
        double? y = b is > 0 ? b : null;
        if (x == null) return y;
        if (y == null) return x;
        return Math.Min(x.Value, y.Value);
    }

    /// <param name="hq">轉盤給的是高品質（呼叫端用遊戲的 ID 規則去旗標，這裡不猜）。</param>
    /// <param name="manualWeight">使用者手動權重；null＝沒登記。</param>
    /// <param name="gilPerWeight">手動權重 1 點折合多少 Gil（只用在沒市價的格子）。</param>
    public static SlotValue ValueSlot(bool hq, uint amount, MarketQuote? quote, int? manualWeight, double gilPerWeight, SaleWindow window)
    {
        if (NetUnitPrice(quote, hq, window) is { } unit)
            return new SlotValue(unit * Math.Max(1u, amount), SlotValueSource.Market, false);

        var pending = quote is { State: StatePending };
        var noRecentSale = NoRecentSale(quote, hq, window);
        if (manualWeight is { } w)
            return new SlotValue(w * Math.Max(0, gilPerWeight), SlotValueSource.Manual, pending, noRecentSale);

        return new SlotValue(0, SlotValueSource.None, pending, noRecentSale);
    }

    /// <summary>一個轉盤每轉一次的期望 Gil。空轉盤回 0 格。</summary>
    /// <remarks>假設每格機率相等：遊戲沒有公開權重，轉盤視窗的資料也讀不到各格機率。</remarks>
    public static WheelScore ScoreWheel(IReadOnlyList<(uint BaseItemId, bool Hq, uint Amount)> items,
                                        Func<uint, MarketQuote?> quoteByBaseId,
                                        Func<uint, int?> manualWeightByBaseId,
                                        double gilPerWeight,
                                        SaleWindow window)
    {
        if (items.Count == 0) return new WheelScore(0, 0, 0, 0, 0);

        double total = 0;
        int market = 0, manual = 0, pending = 0;
        foreach (var (baseId, hq, amount) in items)
        {
            var v = ValueSlot(hq, amount, quoteByBaseId(baseId), manualWeightByBaseId(baseId), gilPerWeight, window);
            total += v.Value;
            if (v.Source == SlotValueSource.Market) market++;
            else if (v.Source == SlotValueSource.Manual) manual++;
            if (v.PricePending) pending++;
        }

        return new WheelScore(total / items.Count, items.Count, market, manual, pending);
    }

    /// <summary>每 1 點信用點換到的淨市價；沒市價或成本不明回 null。</summary>
    public static double? ValuePerCredit(MarketQuote? quote, uint receiveCount, uint cost, SaleWindow window)
    {
        if (cost == 0) return null;
        return NetUnitPrice(quote, false, window) * Math.Max(1u, receiveCount) / cost;
    }

    /// <summary>
    /// 點數購物的實際順序：有市價的道具依「每點信用點換到的市價」由高到低，填進它們原本佔的位置；
    /// 沒市價的道具留在使用者排的原位，不移動、不丟掉。
    /// </summary>
    /// <remarks>同值維持原本的相對順序（穩定排序）。重複的 ID 原樣保留。</remarks>
    public static List<uint> RankShopping(IReadOnlyList<uint> manualOrder, Func<uint, double?> valuePerCredit)
    {
        var result = new List<uint>(manualOrder);
        var slots = new List<int>();
        var priced = new List<(uint Id, double Value, int Index)>();
        for (var i = 0; i < manualOrder.Count; i++)
        {
            if (valuePerCredit(manualOrder[i]) is not { } v || !double.IsFinite(v)) continue;
            slots.Add(i);
            priced.Add((manualOrder[i], v, i));
        }

        priced.Sort((a, b) =>
        {
            var c = b.Value.CompareTo(a.Value);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });

        for (var k = 0; k < slots.Count; k++)
            result[slots[k]] = priced[k].Id;
        return result;
    }

    /// <summary>「多久以前」換成（數量, 單位）：單位 0＝分、1＝小時、2＝天；<paramref name="atUnixMs"/> ≤0 回 null。</summary>
    public static (long Amount, int Unit)? Age(long atUnixMs, long nowUnixMs)
    {
        if (atUnixMs <= 0) return null;
        var minutes = Math.Max(0, (nowUnixMs - atUnixMs) / 60_000);
        if (minutes < 60) return (minutes, 0);
        if (minutes < 48 * 60) return (minutes / 60, 1);
        return (minutes / 1440, 2);
    }
}
