using System;
using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 「優先挑法恩娜探索計畫票據最多的任務」：只在已經可接的候選之間重排。
/// </summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 契約：傳進來的候選必須都是任務板上現在列出的（連續任務的後段要前段做完才會上任務板，不在板上＝還沒開放）。
/// 排序鍵＝(層級 升冪, 票據 降冪, 原順序)：票據一樣時完全維持既有規則排好的順序。
/// </remarks>
internal static class VoucherPriority
{
    /// <summary>法恩娜探索計畫票據；47343 是用 100 張票據換的「證書」，不是這個。</summary>
    internal const uint PhaennaVoucherItemId = 47594;

    /// <summary>任務報酬道具是票據時回數量，其餘回 0。</summary>
    internal static uint Vouchers(uint rewardItemId, uint rewardItemAmount)
        => rewardItemId == PhaennaVoucherItemId ? rewardItemAmount : 0;

    /// <param name="items">已照既有規則排好的候選。</param>
    /// <param name="tier">比票據更優先的層級（小＝先），給「降級」用：多次沒金星、金星率不足的不會被票據拉回前面。null＝全部同層。</param>
    internal static List<T> Order<T>(IReadOnlyList<T> items, Func<T, uint> vouchers, Func<T, int>? tier = null)
    {
        var n = items.Count;
        var keys = new (int Tier, uint Vouchers, int Index)[n];
        for (var i = 0; i < n; i++)
            keys[i] = (tier?.Invoke(items[i]) ?? 0, vouchers(items[i]), i);

        // Array.Sort 不穩定：原位置當最後一鍵。
        Array.Sort(keys, static (a, b) =>
        {
            var c = a.Tier.CompareTo(b.Tier);
            if (c == 0) c = b.Vouchers.CompareTo(a.Vouchers);
            if (c == 0) c = a.Index.CompareTo(b.Index);
            return c;
        });

        var result = new List<T>(n);
        foreach (var k in keys)
            result.Add(items[k.Index]);
        return result;
    }

    /// <summary>照 <paramref name="ordered"/> 的順序留下任務板上有的（重複的只留第一個）。</summary>
    internal static List<uint> OnBoard(IEnumerable<uint> ordered, IReadOnlySet<uint> board)
    {
        var seen = new HashSet<uint>();
        var result = new List<uint>();
        foreach (var id in ordered)
        {
            if (board.Contains(id) && seen.Add(id))
                result.Add(id);
        }
        return result;
    }

    /// <summary>給票據的任務這一輪為什麼不在候選裡（候選裡一個給票據的都沒有時，說明給使用者看）。</summary>
    internal enum Absence : byte { InPool, StageLocked, Unchecked, Golded, Other }

    /// <param name="stageLocked">建設階段推論還沒到、而且任務板上沒列出。</param>
    /// <param name="golded">只在 <paramref name="onlyUngolded"/> 時才算原因；沒勾選的優先算成沒勾選。</param>
    internal static Absence Classify(bool inPool, bool stageLocked, bool isChecked, bool golded, bool onlyUngolded)
        => inPool ? Absence.InPool
         : stageLocked ? Absence.StageLocked
         : !isChecked ? Absence.Unchecked
         : onlyUngolded && golded ? Absence.Golded
         : Absence.Other;

    /// <summary>票據優先讓挑到的第一個變了（原本挑 <paramref name="before"/>，現在挑 <paramref name="after"/>）。</summary>
    internal static bool ChangedPick(uint before, uint after, Func<uint, uint> vouchers)
        => before != 0 && after != 0 && before != after && vouchers(after) > vouchers(before);
}
