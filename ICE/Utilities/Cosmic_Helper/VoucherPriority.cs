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

    /// <param name="Average">排序用的值：整串平均（單一任務＝自己的張數）。</param>
    /// <param name="Sum">算進平均的各段票據加總。</param>
    /// <param name="Segments">算進平均的段數（含自己）。</param>
    internal readonly record struct ChainValue(double Average, uint Sum, int Segments);

    /// <summary>
    /// 連續任務的票據值＝從這一段到鏈尾、目前接得到的各段票據加總 ÷ 段數（使用者：「挑連續任務時 加總平均」）。
    /// 往後走到第一個接不到的（建設階段還沒到）就停：再後面的要先過它，現在算進去只會高估。
    /// </summary>
    /// <param name="nextOf">直接後段；0＝鏈尾。</param>
    /// <param name="reachable">後段目前接不接得到；自己一律算。</param>
    internal static ChainValue ChainAverage(uint missionId, Func<uint, uint> vouchers, Func<uint, uint> nextOf, Func<uint, bool> reachable)
    {
        var sum = vouchers(missionId);
        var count = 1;
        var seen = new HashSet<uint> { missionId };
        var cur = missionId;
        for (var depth = 0; depth < 32; depth++)
        {
            var next = nextOf(cur);
            if (next == 0 || !seen.Add(next) || !reachable(next))
                break;
            sum += vouchers(next);
            count++;
            cur = next;
        }
        return new((double)sum / count, sum, count);
    }

    /// <param name="items">已照既有規則排好的候選。</param>
    /// <param name="tier">比票據更優先的層級（小＝先），給「降級」用：多次沒金星、金星率不足的不會被票據拉回前面。null＝全部同層。</param>
    internal static List<T> Order<T>(IReadOnlyList<T> items, Func<T, double> vouchers, Func<T, int>? tier = null)
    {
        var n = items.Count;
        var keys = new (int Tier, double Vouchers, int Index)[n];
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

    /// <param name="JobUsable">目前職業做得了，或有可直接換過去的套裝。</param>
    /// <param name="SameJob">不用換職業。</param>
    /// <param name="JobRank">要換的職業在職業優先度裡的位置；目前職業給 0。</param>
    /// <param name="Demoted">本場連續沒金星而降級（排在票據之前判，免得一直重挑做不好的）。</param>
    /// <param name="Skipped">手動模式、ICE 跑不動、被遊戲拒絕暫停中：一律不接。</param>
    /// <param name="ExpectedSec">每次成功交件的預估秒數（含放棄耗時；沒紀錄用時限估）；0＝不知道，不拿來比。</param>
    /// <param name="EstimatedSec"><paramref name="ExpectedSec"/> 是沒有交件紀錄、用任務時限估的。</param>
    internal readonly record struct FillRow(uint Id, double Vouchers, bool JobUsable, bool SameJob, int JobRank, bool Demoted, int BoardOrder,
                                            bool Skipped = false, double ExpectedSec = 0, bool EstimatedSec = false);

    /// <summary>可以當補位候選：給票據、職業做得了、沒被跳過。</summary>
    internal static bool FillEligible(FillRow r) => r.Vouchers > 0 && r.JobUsable && !r.Skipped;

    /// <summary>有交件紀錄算出來的耗時（取整秒後仍是正數）；用時限估的、不知道的都不算。</summary>
    internal static bool KnownTime(FillRow r) => !r.EstimatedSec && Math.Round(r.ExpectedSec) > 0;

    /// <summary>每分鐘票據＝票據 ÷ 取整秒的預估耗時 × 60；耗時取整後不是正數回 0。</summary>
    internal static double PerMinute(FillRow r)
    {
        var sec = Math.Round(r.ExpectedSec);
        return sec > 0 ? r.Vouchers * 60 / sec : 0;
    }

    /// <summary>限定任務模式這一輪的結局（沒接到勾選任務之後）。</summary>
    internal enum RoundOutcome { Picked, Wait, Retry, Unpredictable, CriticalOnly, UnlockOnly, NothingChecked, AllLocked }

    /// <summary>
    /// 要不要直接票據補位：接到勾選任務、預測得到開放（交給空檔填補在時限內挑）、剛開放等任務板刷新，都不補；
    /// 其餘（預測不到、只剩緊急／前段、勾選的全金星或都沒開放）才補。
    /// </summary>
    internal static bool FillNow(RoundOutcome outcome, bool voucherPriority, bool fillOn)
        => voucherPriority && fillOn && outcome is RoundOutcome.Unpredictable or RoundOutcome.CriticalOnly or RoundOutcome.UnlockOnly
                                                   or RoundOutcome.NothingChecked or RoundOutcome.AllLocked;

    internal static FillRow? ChooseFill(IEnumerable<FillRow> rows) => ChooseFill(rows, out _);

    /// <summary>
    /// 限定任務模式的票據補位：任務板上給票據、職業做得了的挑第一個；沒有＝null。不看勾選與金星（勾選的都沒得做時才用）。
    /// 候選全都有耗時紀錄（<see cref="KnownTime"/>）＝<paramref name="byRate"/>：照 (沒降級, 每分鐘票據多, 票據多, 預估耗時短,
    /// 不用換職業, 職業優先度, 任務板順序)；有任一個沒紀錄＝整輪退回 (沒降級, 票據多, 預估耗時短（取整秒；兩邊都知道才比）, …)。
    /// </summary>
    /// <remarks>整輪二選一而不是逐對判斷：混著比不可遞移，挑到誰會跟輸入順序有關。</remarks>
    internal static FillRow? ChooseFill(IEnumerable<FillRow> rows, out bool byRate)
    {
        var eligible = new List<FillRow>();
        foreach (var r in rows)
        {
            if (FillEligible(r))
                eligible.Add(r);
        }
        byRate = eligible.Count > 0;
        foreach (var r in eligible)
        {
            if (!KnownTime(r))
                byRate = false;
        }

        FillRow? best = null;
        foreach (var r in eligible)
        {
            if (best is not { } b || FillBefore(r, b, byRate))
                best = r;
        }
        return best;
    }

    private static bool FillBefore(FillRow a, FillRow b, bool byRate)
    {
        if (a.Demoted != b.Demoted) return !a.Demoted;
        if (byRate)
        {
            var ra = PerMinute(a);
            var rb = PerMinute(b);
            if (ra != rb) return ra > rb;
        }
        if (a.Vouchers != b.Vouchers) return a.Vouchers > b.Vouchers;
        if (a.ExpectedSec > 0 && b.ExpectedSec > 0)
        {
            var sa = Math.Round(a.ExpectedSec);
            var sb = Math.Round(b.ExpectedSec);
            if (sa != sb) return sa < sb;
        }
        if (a.SameJob != b.SameJob) return a.SameJob;
        if (a.JobRank != b.JobRank) return a.JobRank < b.JobRank;
        return a.BoardOrder < b.BoardOrder;
    }

    /// <summary>票據優先讓挑到的第一個變了（原本挑 <paramref name="before"/>，現在挑 <paramref name="after"/>）。</summary>
    internal static bool ChangedPick(uint before, uint after, Func<uint, double> vouchers)
        => before != 0 && after != 0 && before != after && vouchers(after) > vouchers(before);
}
