using System;
using System.Collections.Generic;

namespace ICE.Utilities;

public enum VoucherRowCheck
{
    Ok,
    NotListed,
    IndexUnreadable,
    IndexOutOfRange,
    CostUnverified,
}

/// <summary>「票據換證書」的純判斷（不碰遊戲與 Dalamud；離線探針直接編譯本檔）。</summary>
/// <remarks>
/// 本檔契約：證書 1 張＝票據 100 張；一次交換最多 9 張（遊戲限制，使用者提供）；票據一疊上限 999。
/// 交換流程：點列 → 「交換」對話框 → 「任務需求」視窗交出一疊票據（該疊要 ≥ 100×張數）→ 交給。
/// 交換前要把票據的分散堆疊合併（使用者提供：不合併就不能繼續換）。
/// </remarks>
public static class VoucherExchangeRules
{
    public const int VouchersPerCertificate = 100;
    public const int MaxPerExchange = 9;
    public const int VoucherStackMax = 999;

    /// <summary>這一次換幾張：min(9, 票據 ÷ 100)。</summary>
    public static int ExchangeAmount(int vouchers)
        => vouchers < VouchersPerCertificate ? 0 : Math.Min(MaxPerExchange, vouchers / VouchersPerCertificate);

    /// <summary>依各疊數量決定這次換幾張：min(9, 總數÷100, 最大一疊÷100)。</summary>
    /// <remarks>交出時是整疊放進「任務需求」視窗，所以一次能換的張數受單一疊限制（使用者實機截圖）。</remarks>
    public static int ExchangeAmountFromStacks(IReadOnlyList<int> quantities)
    {
        var total = 0;
        var largest = 0;
        foreach (var q in quantities)
        {
            if (q <= 0)
                continue;
            total += q;
            largest = Math.Max(largest, q);
        }
        return Math.Min(ExchangeAmount(total), largest / VouchersPerCertificate);
    }

    /// <summary>「任務需求」選單每一項的 (背包種類, 格) 打包值：高 16 位元＝背包種類、低 16 位元＝格。</summary>
    public static (int Container, int Slot) DecodeHandInEntry(uint packed)
        => ((int)(packed >> 16), (int)(packed & 0xFFFF));

    /// <summary>
    /// 選單裡要選哪一項：對得上某疊票據、而且那疊數量 ≥ need；有多項時挑數量最少的（滿疊留給下一輪）。都對不上回 -1。
    /// </summary>
    public static int PickHandInEntry(IReadOnlyList<uint> packedEntries, IReadOnlyList<(int Container, int Slot, int Quantity)> stacks, int need)
    {
        var best = -1;
        var bestQty = int.MaxValue;
        for (var i = 0; i < packedEntries.Count; i++)
        {
            var (container, slot) = DecodeHandInEntry(packedEntries[i]);
            foreach (var s in stacks)
            {
                if (s.Container != container || s.Slot != slot)
                    continue;
                if (s.Quantity >= need && s.Quantity < bestQty)
                {
                    best = i;
                    bestQty = s.Quantity;
                }
                break;
            }
        }
        return best;
    }

    /// <summary>送出後連「交換」對話框都沒出現：數量大於 1 而且還沒退過，就改成 1 再試一次。</summary>
    public static bool ShouldRetryWithOne(int amount, bool sawDialog, bool alreadyRetried)
        => amount > 1 && !sawDialog && !alreadyRetried;

    /// <summary>自動觸發：開關開著、票據到門檻（門檻低於 100 時當 100）。</summary>
    public static bool ShouldExchange(bool enabled, int vouchers, int threshold)
        => enabled && vouchers >= Math.Max(threshold, VouchersPerCertificate);

    /// <summary>排程回基地要不要順便換：同 <see cref="ShouldExchange"/>，但這次啟動已收手過就不再自動換（重新開始 ICE 才再試）。</summary>
    public static bool ShouldRunAuto(bool enabled, int vouchers, int threshold, bool gaveUpThisRun)
        => !gaveUpThisRun && ShouldExchange(enabled, vouchers, threshold);

    /// <summary>下一步把哪一疊併進哪一疊；不滿的少於兩疊就回 null（不用合併）。</summary>
    /// <remarks>目標＝最多的那疊不滿堆，來源＝其餘不滿堆裡最少的：每一步都讓不滿堆數減少或來源見底。</remarks>
    public static (int Src, int Dst)? PlanMerge(IReadOnlyList<int> quantities, int stackMax = VoucherStackMax)
    {
        var dst = -1;
        for (var i = 0; i < quantities.Count; i++)
        {
            var q = quantities[i];
            if (q <= 0 || q >= stackMax)
                continue;
            if (dst < 0 || q > quantities[dst])
                dst = i;
        }
        if (dst < 0)
            return null;

        var src = -1;
        for (var i = 0; i < quantities.Count; i++)
        {
            var q = quantities[i];
            if (i == dst || q <= 0 || q >= stackMax)
                continue;
            if (src < 0 || q <= quantities[src])
                src = i;
        }
        return src < 0 ? null : (src, dst);
    }

    /// <summary>合併送出後堆疊有沒有變（疊數或各疊數量的組成不同就算有）。</summary>
    public static bool StacksChanged(IReadOnlyList<int> before, IReadOnlyList<int> after)
    {
        var a = new List<int>(before);
        var b = new List<int>(after);
        a.RemoveAll(x => x <= 0);
        b.RemoveAll(x => x <= 0);
        if (a.Count != b.Count)
            return true;
        a.Sort();
        b.Sort();
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
                return true;
        }
        return false;
    }

    /// <summary>
    /// 證書那一列能不能送：要有這一列、整家序號讀得到且小於道具數，而且該序號的第一個所需道具＝票據、數量＝100。
    /// </summary>
    /// <param name="costAt">依「序號×3」取所需道具（道具 ID, 數量）；讀不到回 null。</param>
    public static VoucherRowCheck CheckCertificateRow(IReadOnlyList<ShopRow> rows, uint certificateId, uint voucherId, uint totalItems,
        Func<int, (uint ItemId, uint Amount)?> costAt, out int rowIndex)
    {
        rowIndex = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].ItemId == certificateId)
            {
                rowIndex = i;
                break;
            }
        }
        if (rowIndex < 0)
            return VoucherRowCheck.NotListed;

        var row = rows[rowIndex];
        if (!row.IndexReadable)
            return VoucherRowCheck.IndexUnreadable;
        if (row.AbsoluteIndex >= totalItems)
            return VoucherRowCheck.IndexOutOfRange;

        var cost = costAt((int)row.AbsoluteIndex * 3);
        if (cost is not { } c || c.ItemId != voucherId || c.Amount != VouchersPerCertificate)
            return VoucherRowCheck.CostUnverified;

        return VoucherRowCheck.Ok;
    }
}
