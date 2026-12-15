using System.Collections.Generic;
using System.IO;

namespace ICE.Utilities.GatheringHelper;

/// <summary>
/// 高產II／豐收II 的加成（+1／+2／+3）：獲得力對「道具採集等級的基準獲得力」的比例。
/// 公式與基準表 <c>Resources/IlvConvertTable.csv</c> 照抄 GatherBuddyReborn 的 <c>CalculateBountifulBonus</c>／同名 CSV。
/// </summary>
/// <remarks>
/// 不依賴遊戲（離線探針直接連結這個檔）。表上沒有的等級或讀不到的數值一律回 <see cref="Unknown"/>，
/// 不像 GBR 退回 +1——呼叫端遇到「不知道」要維持原本的技能順序。
/// </remarks>
internal static class BountifulBonusTable
{
    internal const int Unknown = 0;

    /// <summary>索引＝GatheringItemLevelConvertTable 列號（不是畫面上的等級），值＝基準獲得力；表裡沒有的列是 0。</summary>
    internal static int[] Parse(TextReader reader)
    {
        var list = new List<int>(1000);
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(',');
            if (parts.Length < 2 || !int.TryParse(parts[0], out var level) || !int.TryParse(parts[1], out var baseGathering) || level < 0)
                continue;
            while (list.Count <= level)
                list.Add(0);
            list[level] = baseGathering;
        }
        return list.ToArray();
    }

    internal static int BaseGathering(int[] table, uint level) => level < table.Length ? table[level] : 0;

    /// <summary>整數運算與 GBR 相同（<c>base * 11 / 10</c> 先乘後除、無條件捨去）。</summary>
    internal static int Bonus(int gathering, int baseGathering)
    {
        if (gathering <= 0 || baseGathering <= 0)
            return Unknown;
        if (gathering >= baseGathering * 11 / 10)
            return 3;
        if (gathering >= baseGathering * 9 / 10)
            return 2;
        return 1;
    }
}
