using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Linq;
using Callback = ECommons.Automation.Callback;

namespace ICE.Utilities.AddonMasters;

/// <summary>
/// ⚠️ 這個類別原本在 ECommons 的 <c>UIHelpers/AddonMasterImplementations/ShopExchangeCurrency.cs</c>，
/// 但**上游已經把它整個刪除**（新版只留下 <c>ShopExchangeCurrencyDialog</c>，
/// 那是數量輸入對話框、不是商店視窗本體，兩者是不同的 addon）。
/// 「複製第三方程式碼未來會分岔」的顧慮在這裡不成立 —— 上游已經刪掉它，沒有上游可以分岔。
/// 📌 AtkValue 索引（台服 7.3，離線讀執行檔的 AgentShop 填表函式確認）：
/// [3] 整家商店道具數、[4] 本分頁列數、[84] 持有點數、[85] 貨幣圖示、
/// [454+i] 單價、[1064+i] 道具 ID、[1308+i] 這列的整家商店序號（遊戲自己點這列送的就是它）。
/// </summary>
public unsafe class ShopExchangeCurrency : AddonMasterBase<AtkUnitBase>
{
    public ShopExchangeCurrency(nint addon) : base(addon) { }
    public ShopExchangeCurrency(void* addon) : base(addon) { }

    // 改動前請先用偵錯視窗的「宇宙商店」分頁對照實機。
    private const int IdxTotalItems = 3;
    private const int IdxNumEntries = 4;
    private const int IdxCurrencyAmount = 84;
    private const int IdxCurrencyIcon = 85;
    private const int IdxCostStart = 454;
    private const int IdxItemIdStart = 1064;
    private const int IdxAbsoluteIndexStart = 1308;

    /// <summary>這個 addon 目前實際有幾個 AtkValue。診斷用：寫死的索引有沒有超界一看就知道。</summary>
    public int AtkValueCount => Addon == null ? 0 : Addon->AtkValuesCount;

    /// <summary>有邊界檢查的 AtkValue 讀取。超界／指標為空一律回 false，呼叫端自己決定退化行為。</summary>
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

    public uint CurrencyAmount => TryGetUInt(IdxCurrencyAmount, out var v) ? v : 0;
    public uint NumEntries => TryGetUInt(IdxNumEntries, out var v) ? v : 0;

    /// <summary>整家商店（所有分頁合計）的道具數；讀不到回 0（＝任何序號都不放行）。</summary>
    public uint TotalItems => TryGetUInt(IdxTotalItems, out var v) ? v : 0;

    public uint CurrencyId
    {
        get
        {
            if (!TryGetUInt(IdxCurrencyIcon, out var iconId) || iconId == 0)
                return 0;
            // 註：這裡是依 Icon 欄位（非主鍵）過濾，線性掃描是必要的，不能換成 GetRow。
            var row = Svc.Data.GetExcelSheet<Item>().Where(x => x.Icon == iconId).FirstOrDefault().RowId;
            return row != 0 ? row : 0;
        }
    }

    public class ShopItemInfo(ShopExchangeCurrency master, int row)
    {
        public uint ItemId;
        public uint CostAmount;

        /// <summary>這列在整家商店的序號（AtkValues[1308+i]）；<see cref="IndexReadable"/> 為 false 時不可送。</summary>
        public uint AbsoluteIndex;
        public bool IndexReadable;

        /// <summary>這列在目前分頁裡的位置（只給診斷用，不能拿來送 callback）。</summary>
        public int Row => row;

        /// <summary>照遊戲自己點這一列的方式送出選購。序號讀不到就不送、回 false。</summary>
        public bool Select(int amount = 1)
        {
            if (!IndexReadable || amount <= 0)
                return false;
            Callback.Fire(master.Base, true, 0, (int)AbsoluteIndex, amount);
            return true;
        }
    }

    /// <summary>切到兌換視窗的某個分頁（武器 0、防具 1、飾品 2、其他 3）。</summary>
    /// <remarks>遊戲端只看第 4 個值（寫進目前分頁），前兩個值照遊戲自己的形狀填。</remarks>
    public void SelectTab(int tab) => Callback.Fire(Base, true, 4, -1, 1, tab);

    /// <summary>
    /// This exist as it is because "ShopExchangeCurrency" covers...  alot of different shop types that exist. <br></br>
    /// This just covers the basic "Item -> Gil/Currency Exchange", since ones where you need to exchange items are coded differently
    /// </summary>
    public ShopItemInfo[] BasicShopItems
    {
        get
        {
            var ret = new List<ShopItemInfo>();
            var count = NumEntries;
            for (int i = 0; i < count; i++)
            {
                // 讀不到（＝索引已經超出這個 addon 的 AtkValue 數量）就停手，不要繼續往外讀。
                if (!TryGetUInt(IdxItemIdStart + i, out var itemId))
                    break;

                if (itemId == 0)
                    continue;

                if (!TryGetUInt(IdxCostStart + i, out var costAmount))
                    break;

                var readable = TryGetUInt(IdxAbsoluteIndexStart + i, out var absoluteIndex);
                ret.Add(new ShopItemInfo(this, i)
                {
                    ItemId = itemId,
                    CostAmount = costAmount,
                    AbsoluteIndex = absoluteIndex,
                    IndexReadable = readable,
                });
            }
            return [.. ret];
        }
    }

    /// <summary>給 <see cref="CosmoShopRules.CheckRow"/> 用的純資料版。</summary>
    public static List<ShopRow> ToRows(ShopItemInfo[] items)
    {
        var rows = new List<ShopRow>(items.Length);
        foreach (var x in items)
            rows.Add(new ShopRow(x.ItemId, x.CostAmount, x.AbsoluteIndex, x.IndexReadable));
        return rows;
    }

    public override string AddonDescription { get; } = "Item Exchange Window";
}
