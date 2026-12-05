using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using Callback = ECommons.Automation.Callback;

namespace ICE.Utilities.AddonMasters;

/// <summary>「以物易物」兌換視窗（用道具換道具的 SpecialShop，例：探索計畫票據換證書）。</summary>
/// <remarks>
/// 📌 AtkValue 索引（台服 7.3，離線讀執行檔 AgentShop 填表函式：與 ShopExchangeCurrency 同一支、商店類型 3 多填所需道具）：
/// [3] 整家商店道具數、[4] 本分頁列數、[1064+i] 道具 ID、[1308+i] 這列的整家商店序號、[698+i] 這列道具的持有數、
/// 所需道具以「整家序號×3＋第幾種」索引：[3139+k] 道具 ID、[2773+k] 數量、[2590+k] 持有數（遊戲算的全背包總數）。
/// 讀取一律有邊界檢查；讀不到就回 null／false，由呼叫端放棄。
/// </remarks>
public unsafe class ShopExchangeItem : AddonMasterBase<AtkUnitBase>
{
    public ShopExchangeItem(nint addon) : base(addon) { }
    public ShopExchangeItem(void* addon) : base(addon) { }

    private const int IdxTotalItems = 3;
    private const int IdxNumEntries = 4;
    private const int IdxHeldStart = 698;
    private const int IdxRowUnk1186Start = 1186;
    private const int IdxItemIdStart = 1064;
    private const int IdxAbsoluteIndexStart = 1308;
    private const int IdxCostHeldStart = 2590;
    private const int IdxCostAmountStart = 2773;
    private const int IdxCostItemStart = 3139;

    public int AtkValueCount => Addon == null ? 0 : Addon->AtkValuesCount;

    private bool TryGetUInt(int index, out uint value)
    {
        value = 0;
        if (Addon == null || Addon->AtkValues == null)
            return false;
        if (index < 0 || index >= Addon->AtkValuesCount)
            return false;
        value = Addon->AtkValues[index].UInt;
        return true;
    }

    public uint TotalItems => TryGetUInt(IdxTotalItems, out var v) ? v : 0;
    public uint NumEntries => TryGetUInt(IdxNumEntries, out var v) ? v : 0;

    /// <summary>本分頁各列（道具 ID、整家序號）；單價欄不適用，填 0。</summary>
    public List<ShopRow> Rows
    {
        get
        {
            var rows = new List<ShopRow>();
            var count = NumEntries;
            for (var i = 0; i < count; i++)
            {
                if (!TryGetUInt(IdxItemIdStart + i, out var itemId))
                    break;
                var readable = TryGetUInt(IdxAbsoluteIndexStart + i, out var abs);
                rows.Add(new ShopRow(itemId, 0, abs, readable));
            }
            return rows;
        }
    }

    /// <summary>第 k 個所需道具（k＝整家序號×3＋第幾種）；讀不到回 null。</summary>
    public (uint ItemId, uint Amount)? CostAt(int k)
        => TryGetUInt(IdxCostItemStart + k, out var item) && TryGetUInt(IdxCostAmountStart + k, out var amount) ? (item, amount) : null;

    /// <summary>診斷用：本分頁第 i 列道具的持有數；讀不到回 null。</summary>
    public uint? HeldAt(int row) => TryGetUInt(IdxHeldStart + row, out var v) ? v : null;

    /// <summary>診斷用：第 k 個所需道具遊戲算出的持有數；讀不到回 null。</summary>
    public uint? CostHeldAt(int k) => TryGetUInt(IdxCostHeldStart + k, out var v) ? v : null;

    /// <summary>診斷用：本分頁第 i 列的 [1186+i]（語意未確認，原樣印出）；讀不到回 null。</summary>
    public uint? RowUnk1186At(int row) => TryGetUInt(IdxRowUnk1186Start + row, out var v) ? v : null;

    /// <summary>照遊戲自己點這一列的方式送出（整家序號、數量）；遊戲收到後開「交換」對話框。</summary>
    public void Select(uint absoluteIndex, int amount) => Callback.Fire(Base, true, 0, (int)absoluteIndex, amount);

    public override string AddonDescription { get; } = "Item Exchange Window (items for items)";
}
