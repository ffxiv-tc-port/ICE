using ICE.Enums;
using System;
using System.Collections.Generic;

namespace ICE.Utilities;

/// <summary>兌換視窗（ShopExchangeCurrency）一列：道具、單價、遊戲自己點這列時送出的「整家商店序號」。</summary>
public readonly record struct ShopRow(uint ItemId, uint Cost, uint AbsoluteIndex, bool IndexReadable);

public enum ShopRowCheck
{
    Ok,
    NotListed,
    IndexUnreadable,
    IndexOutOfRange,
    IndexDuplicated,
    CostMismatch,
}

public enum ShopYesnoAction
{
    Confirm,
    ConfirmAndLog,
    Decline,
}

public enum PurchaseWatchResult
{
    Waiting,
    Bought,
    NoReaction,
}

/// <summary>點數購物的純判斷（不碰遊戲與 Dalamud；離線探針直接編譯本檔）。</summary>
/// <remarks>
/// 本檔契約：選購 callback 是 <c>(0, 整家商店序號, 數量)</c>；序號只能取自同一列的 AtkValues[1308+i]
/// （遊戲 agent 填表時與道具 ID、單價同列寫入），分頁內的位置 i 不是序號。
/// </remarks>
public static class CosmoShopRules
{
    /// <summary>這件道具能不能照遊戲自己的點法送出；不行就回原因（呼叫端不送）。</summary>
    /// <param name="totalItems">整家商店的道具數（AtkValues[3]）；序號必須小於它。</param>
    public static ShopRowCheck CheckRow(IReadOnlyList<ShopRow> rows, uint itemId, uint expectedCost, uint totalItems, out int rowIndex)
    {
        rowIndex = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].ItemId == itemId)
            {
                rowIndex = i;
                break;
            }
        }

        if (rowIndex < 0)
            return ShopRowCheck.NotListed;

        var row = rows[rowIndex];
        if (!row.IndexReadable)
            return ShopRowCheck.IndexUnreadable;
        if (row.AbsoluteIndex >= totalItems)
            return ShopRowCheck.IndexOutOfRange;

        for (var i = 0; i < rows.Count; i++)
        {
            if (i != rowIndex && rows[i].IndexReadable && rows[i].AbsoluteIndex == row.AbsoluteIndex)
                return ShopRowCheck.IndexDuplicated;
        }

        // 單價對不上遊戲資料＝這一格讀到的不是我們以為的欄位（版面位移），整列都不可信。
        if (expectedCost != 0 && row.Cost != expectedCost)
            return ShopRowCheck.CostMismatch;

        return ShopRowCheck.Ok;
    }

    /// <summary>這一次送幾個。不可疊或獨特的道具一律 1（帶數量會被伺服器拒絕）；可疊的最多 99。</summary>
    public static int PurchaseAmount(int target, int affordable, uint stackSize, bool isUnique, bool singleOnly)
    {
        if (target <= 0 || affordable <= 0)
            return 0;
        if (singleOnly || isUnique || stackSize <= 1)
            return 1;
        return (int)Math.Min(Math.Min((long)target, affordable), Math.Min(99L, stackSize));
    }

    /// <summary>
    /// 點數購物等結果時跳出確認框：這次有送出購物（<paramref name="purchasePending"/>）才照常按「是」；
    /// 沒有送出中的購物＝不是購物開的，照「未預期的確認框」設定處理（預設取消）。
    /// </summary>
    public static ShopYesnoAction ShopYesno(bool purchasePending, UnexpectedYesnoAction unexpected)
    {
        if (purchasePending)
            return ShopYesnoAction.Confirm;
        return unexpected switch
        {
            UnexpectedYesnoAction.AlwaysConfirm => ShopYesnoAction.Confirm,
            UnexpectedYesnoAction.LogOnly => ShopYesnoAction.ConfirmAndLog,
            _ => ShopYesnoAction.Decline,
        };
    }

    /// <summary>SpecialShop 分類 → 兌換視窗分頁（武器 0、防具 1、飾品 2、其他 3）；其他值回 -1。</summary>
    public static int TabForCategory(byte category) => category is >= 1 and <= 4 ? category - 1 : -1;

    /// <summary>在 NPC 選單裡挑「名字就是這家商店」的那一項；沒有就回 -1。</summary>
    /// <remarks>先比完全相等；再比「包含店名、但不包含任何更長的別家店名」（短店名是長店名的前綴）。</remarks>
    public static int PickMenuEntry(IReadOnlyList<string> entries, string target, IEnumerable<string> allNames)
    {
        if (string.IsNullOrWhiteSpace(target))
            return -1;

        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] == target)
                return i;
        }

        var longer = new List<string>();
        foreach (var n in allNames)
        {
            if (!string.IsNullOrWhiteSpace(n) && n.Length > target.Length && n.Contains(target, StringComparison.Ordinal))
                longer.Add(n);
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var text = entries[i];
            if (string.IsNullOrEmpty(text) || !text.Contains(target, StringComparison.Ordinal))
                continue;
            if (longer.Exists(l => text.Contains(l, StringComparison.Ordinal)))
                continue;
            return i;
        }

        return -1;
    }
}

/// <summary>送出一次選購之後，看「持有數／點數有沒有變」判斷買到了沒有、還是遊戲沒反應。</summary>
public sealed class PurchaseWatch
{
    /// <summary>沒有任何確認窗開著時，送出後等多久沒變化就算沒反應。</summary>
    public const long QuietTimeoutMs = 3000;

    /// <summary>確認窗一直開著也不能無限等。</summary>
    public const long HardTimeoutMs = 20000;

    public uint ItemId { get; }
    public int Amount { get; }
    public uint UnitCost { get; }
    public int CountBefore { get; }
    public int CreditsBefore { get; }
    public long SentAt { get; }
    public bool FromBuyAmount { get; }

    private long lastDialogSeen;

    public PurchaseWatch(uint itemId, int amount, uint unitCost, int countBefore, int creditsBefore, long sentAt, bool fromBuyAmount)
    {
        ItemId = itemId;
        Amount = amount;
        UnitCost = unitCost;
        CountBefore = countBefore;
        CreditsBefore = creditsBefore;
        SentAt = sentAt;
        lastDialogSeen = sentAt;
        FromBuyAmount = fromBuyAmount;
    }

    /// <summary>確認窗／數量框開著：從這一刻重新起算「沒反應」。</summary>
    public void NoteDialog(long now) => lastDialogSeen = now;

    /// <param name="gained">買到幾個：持有數增加量；持有數沒動但點數少了就用點數差換算。</param>
    public PurchaseWatchResult Evaluate(long now, int countNow, int creditsNow, bool dialogOpen, out int gained)
    {
        gained = 0;
        if (countNow > CountBefore)
        {
            gained = countNow - CountBefore;
            return PurchaseWatchResult.Bought;
        }

        if (creditsNow < CreditsBefore)
        {
            gained = UnitCost == 0 ? Amount : Math.Max(1, (CreditsBefore - creditsNow) / (int)UnitCost);
            return PurchaseWatchResult.Bought;
        }

        if (dialogOpen)
            lastDialogSeen = now;

        if (now - SentAt >= HardTimeoutMs)
            return PurchaseWatchResult.NoReaction;
        if (!dialogOpen && now - lastDialogSeen >= QuietTimeoutMs)
            return PurchaseWatchResult.NoReaction;
        return PurchaseWatchResult.Waiting;
    }
}
