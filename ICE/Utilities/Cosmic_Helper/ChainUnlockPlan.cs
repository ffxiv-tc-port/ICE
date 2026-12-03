using System;
using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 限定任務模式：勾了連續任務的後段時，把沒勾的前段補進候選，並分出「開放時間取決於一般任務鏈首」的候選。
/// </summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 契約：後段要前段做完才會上任務板，前段沒做＝後段永遠不出現；所以「想做後段」就一定要做它前面整條鏈。
/// 已在候選裡的任務相對順序不變；補進來的前段由近到遠插在第一個需要它的後段後面：
/// 任務板上同時有同一條鏈的好幾段時，先接走得最遠的那段（前面的已經做過了）。
/// </remarks>
internal static class ChainUnlockPlan
{
    private const int MaxDepth = 32;

    /// <param name="FollowUp">候選裡的後段。</param>
    /// <param name="Added">為它補進來（原本不在候選裡）的前段，鏈首在前。</param>
    internal readonly record struct Unlock(uint FollowUp, List<uint> Added);

    /// <param name="Blocker">這個模式接不了的前段（別的區域、ICE 跑不動、手動模式、建設階段未到…）。</param>
    internal readonly record struct Block(uint FollowUp, uint Blocker);

    internal readonly record struct Result(List<uint> Order, List<Unlock> Unlocks, List<Block> Blocks);

    /// <param name="previousOf">直接前段；0＝沒有。</param>
    /// <param name="wanted">後段還要做（只刷未金星時＝還沒金星）；false 的不補前段。</param>
    /// <param name="usable">不在候選裡的前段能不能由這個模式去接。整條鏈只要有一個不行，就不補、記成 <see cref="Block"/>。</param>
    internal static Result Expand(IReadOnlyList<uint> candidates, Func<uint, uint> previousOf, Func<uint, bool> wanted, Func<uint, bool> usable)
    {
        var inPool = new HashSet<uint>(candidates);
        var emitted = new HashSet<uint>();
        var order = new List<uint>(candidates.Count);
        var unlocks = new List<Unlock>();
        var blocks = new List<Block>();

        foreach (var c in candidates)
        {
            if (!emitted.Add(c))
                continue;
            order.Add(c);
            if (wanted(c))
            {
                var missing = new List<uint>();
                uint blocker = 0;
                foreach (var a in Ancestors(c, previousOf))
                {
                    if (inPool.Contains(a))
                        continue;
                    if (!usable(a))
                    {
                        blocker = a;
                        break;
                    }
                    missing.Insert(0, a);
                }

                if (blocker != 0)
                    blocks.Add(new(c, blocker));
                else if (missing.Count > 0)
                {
                    unlocks.Add(new(c, missing));
                    for (var i = missing.Count - 1; i >= 0; i--)
                    {
                        if (emitted.Add(missing[i]))
                            order.Add(missing[i]);
                    }
                }
            }
        }

        return new(order, unlocks, blocks);
    }

    /// <summary>往前整條鏈（不含自己），由近到遠；有環或超過深度上限就停。</summary>
    internal static List<uint> Ancestors(uint id, Func<uint, uint> previousOf)
    {
        var result = new List<uint>();
        var seen = new HashSet<uint> { id };
        var cur = id;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var p = previousOf(cur);
            if (p == 0 || !seen.Add(p))
                break;
            result.Add(p);
            cur = p;
        }
        return result;
    }

    /// <summary>
    /// 後段的開放時間取決於一般任務鏈首（沿前段往前，沒碰到時段／天氣條件就走到一般任務的鏈首）：
    /// 一般任務何時出現在一般分頁預測不了，這種候選不拿來排等待。自己就是鏈首時回 false。
    /// </summary>
    internal static bool GatedByBasicHead(uint id, Func<uint, uint> previousOf, Func<uint, bool> hasOpeningCondition, Func<uint, bool> isBasic)
    {
        var cur = id;
        var seen = new HashSet<uint> { id };
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            if (hasOpeningCondition(cur))
                return false;
            var p = previousOf(cur);
            if (p == 0)
                return cur != id && isBasic(cur);
            if (!seen.Add(p))
                return false;
            cur = p;
        }
        return false;
    }
}
