using System;
using System.Collections.Generic;
using System.Linq;

namespace ICE.Utilities;

/// <summary>點數購物清單「點欄位標題排序」的純計算（不碰遊戲與 Dalamud；離線探針直接編譯本檔）。</summary>
public static class ShoppingSortMath
{
    /// <summary>依 <paramref name="key"/> 重排一份清單，回新清單（不改原清單）。</summary>
    /// <remarks>
    /// 契約：key 為 null（沒市價、不在商店等）的一律排最後、不論方向，彼此保持原相對順序；
    /// 同值保持原相對順序（穩定）；長度不變、重複 ID 原樣保留。
    /// </remarks>
    public static List<uint> SortByKey(IReadOnlyList<uint> order, Func<uint, IComparable?> key, bool descending)
    {
        var keyed = order.Select((id, index) => (Id: id, Index: index, Key: key(id))).ToList();
        var known = keyed.Where(x => x.Key != null).ToList();
        known.Sort((a, b) =>
        {
            var c = a.Key!.CompareTo(b.Key);
            if (descending) c = -c;
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });
        return known.Concat(keyed.Where(x => x.Key == null)).Select(x => x.Id).ToList();
    }
}
