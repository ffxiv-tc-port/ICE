using ECommons.DalamudServices;
using ICE.Utilities.Cosmic_Helper;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ICE.Utilities;

/// <summary>
/// 宇宙點數商店的商品清單。
/// 執行期從遊戲的 SpecialShop 表讀取，判準是「這筆交易的付款道具是宇宙點數」。
/// 這樣任何客戶端（台服／國際服／日後開新商品）都會自動正確，不需要再手動維護清單。
/// </summary>
public class Shop_Cosmocredits
{
    /// <summary>
    /// 宇宙點數（Cosmocredits）的貨幣道具 ID。
    /// 整份清單只寫死這一個常數，其餘全部由遊戲資料決定。
    /// </summary>
    public const uint CosmocreditItemId = 45690;

    private static Dictionary<uint, ItemInfo>? cachedShop;
    private static HashSet<string>? cachedShopNames;

    /// <summary>目前客戶端實際販售的宇宙點數商品（首次存取時建立，之後快取）。</summary>
    public static Dictionary<uint, ItemInfo> CosmocreditShop => cachedShop ??= BuildFromGameData();

    /// <summary>
    /// 「用宇宙點數付款」的 SpecialShop 的名稱集合。
    /// </summary>
    /// <remarks>
    /// 用途是 <c>Task_BuyCosmoItems.SelectShop</c> 要在 NPC 的商店選單裡挑對的那一項。
    /// 兌換 NPC 掛兩個 SpecialShop（台服 7.3）：<c>1770945</c>「宇宙信用點數交易」（防具／其他分頁）、
    /// <c>1770977</c>「宇宙信用點數交易（素材・魔晶石・消耗品）」；兩家開的是同一個兌換視窗。
    /// </remarks>
    public static HashSet<string> CosmocreditShopNames
    {
        get
        {
            if (cachedShop == null)
                cachedShop = BuildFromGameData();
            return cachedShopNames ?? [];
        }
    }

    /// <summary>SpecialShop 列號 → 商店名（NPC 選單上的字）。</summary>
    public static IReadOnlyDictionary<uint, string> ShopNameById
    {
        get
        {
            if (cachedShop == null)
                cachedShop = BuildFromGameData();
            return cachedShopNameById ?? new Dictionary<uint, string>();
        }
    }

    private static Dictionary<uint, string>? cachedShopNameById;

    /// <summary>Excel 表在執行期不會變，這個只留給需要重建時用。</summary>
    public static void Invalidate()
    {
        cachedShop = null;
        cachedShopNames = null;
        cachedShopNameById = null;
    }

    private static Dictionary<uint, ItemInfo> BuildFromGameData()
    {
        var result = new Dictionary<uint, ItemInfo>();
        var names = new HashSet<string>();
        var nameById = new Dictionary<uint, string>();
        cachedShopNames = names;
        cachedShopNameById = nameById;

        var sheet = Svc.Data?.GetExcelSheet<SpecialShop>();
        if (sheet == null)
        {
            IceLogging.Error("讀不到 SpecialShop 表，宇宙點數商店清單會是空的", "[Shop]");
            return result;
        }

        foreach (var shop in sheet)
        {
            foreach (var entry in shop.Item)
            {
                // 這一筆是不是用宇宙點數付款？順便取得單價。
                uint cost = 0;
                foreach (var c in entry.ItemCosts)
                {
                    if (c.ItemCost.RowId != CosmocreditItemId)
                        continue;
                    cost = c.CurrencyCost;
                    break;
                }

                if (cost == 0)
                    continue;

                var shopName = shop.Name.ExtractText();
                if (!string.IsNullOrWhiteSpace(shopName))
                {
                    names.Add(shopName);
                    nameById[shop.RowId] = shopName;
                }

                for (var r = 0; r < entry.ReceiveItems.Count; r++)
                {
                    var receive = entry.ReceiveItems[r];
                    var itemRef = receive.Item;
                    if (itemRef.RowId == 0)
                        continue;

                    // 名稱走 Lumina（台服自帶繁中）。取不到就留空，UI 端本來就會自己再查一次。
                    var item = itemRef.ValueNullable;
                    var name = item?.Name.ExtractText() ?? string.Empty;
                    result[itemRef.RowId] = new ItemInfo
                    {
                        Name = name,
                        Cost = cost,
                        ReceiveCount = receive.ReceiveCount,
                        ShopId = shop.RowId,
                        Category = r < entry.Category.Count ? (byte)entry.Category[r].RowId : (byte)0,
                        StackSize = item?.StackSize ?? 1,
                        IsUnique = item?.IsUnique ?? true,
                    };
                }
            }
        }

        IceLogging.Info($"宇宙點數商店：從遊戲資料讀到 {result.Count} 件商品，" +
                        $"商店名稱 {names.Count} 筆：{string.Join(" / ", names)}", "[Shop]");
        return result;
    }

    public class ItemInfo
    {
        public string Name { get; set; } = string.Empty;
        public uint Cost { get; set; }

        /// <summary>一次交換拿到幾個（算每點信用點的市價用）。</summary>
        public uint ReceiveCount { get; set; } = 1;

        /// <summary>賣這件的 SpecialShop 列號（決定開 NPC 選單的哪一項）。</summary>
        public uint ShopId { get; set; }

        /// <summary>SpecialShopItemCategory：1 武器、2 防具、3 飾品、4 其他（＝兌換視窗的分頁）。</summary>
        public byte Category { get; set; }

        public uint StackSize { get; set; } = 1;
        public bool IsUnique { get; set; }
    }
}
