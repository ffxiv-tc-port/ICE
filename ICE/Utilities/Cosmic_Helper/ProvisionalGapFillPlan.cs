using System;
using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 限定任務模式等下一個開放的空檔：決定要不要先接一個勾選的一般任務填空、接哪一個。
/// </summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 金星優先：開放時間或耗時有任何不確定就不接；只看接之前的估計，接了就做完，不為趕時段中途放棄。
/// 可用時間＝離開放的秒數 − 安全餘裕 − 固定成本 −（之後要先騎到釣點）−（要換職業）；任務的預估（含前往）要 ≤ 可用時間才接。
/// </remarks>
internal static class ProvisionalGapFillPlan
{
    /// <summary>交件紀錄少於這麼多筆＝統計不足，不接。</summary>
    internal const int MinSamples = 3;

    /// <summary>只看最近這麼多筆交件，取其中最長的（保守）。</summary>
    internal const int RecentSamples = 10;

    /// <summary>耗時統計從接到任務才開始算；打開任務板、接任務、交件後回到找任務這些不在裡面。</summary>
    internal const double OverheadSeconds = 30;

    /// <summary>採集／釣魚任務接之前要先前往任務地點，統計不含這段。</summary>
    internal const double MoveToMissionSeconds = 150;

    /// <summary>換職業（含關掉任務板再開）。</summary>
    internal const double JobSwitchSeconds = 15;

    /// <summary>填空做完後要先騎到下一個任務的釣點（實機單程中位約 66 秒，跨地圖更長）。</summary>
    internal const double PrepositionTravelSeconds = 150;

    internal const int MinMarginSeconds = 30;
    internal const int MaxMarginSeconds = 600;

    /// <param name="RecentTimes">交件耗時（秒），舊到新。</param>
    /// <param name="ExtraSeconds">接任務之前統計沒算到的時間（前往任務地點、等 GP）。</param>
    internal readonly record struct Candidate(uint MissionId, uint JobId, IReadOnlyList<double> RecentTimes, double ExtraSeconds);

    /// <param name="MissionId">0＝不接，原因在 <paramref name="Skip"/>。</param>
    /// <param name="NeedSeconds">預估（統計最長＋接之前的時間）。</param>
    /// <param name="BudgetSeconds">可用時間（已扣安全餘裕與各項固定成本）。</param>
    internal readonly record struct Pick(uint MissionId, double NeedSeconds, double BudgetSeconds, string? Skip);

    internal static int ClampMargin(int seconds) => Math.Clamp(seconds, MinMarginSeconds, MaxMarginSeconds);

    /// <summary>最近 <see cref="RecentSamples"/> 筆裡最長的；有效筆數不足 <see cref="MinSamples"/>＝null。</summary>
    internal static double? EstimateSeconds(IReadOnlyList<double>? times)
    {
        if (times == null)
            return null;
        var used = 0;
        var longest = 0.0;
        for (var i = times.Count - 1; i >= 0 && used < RecentSamples; i--)
        {
            var t = times[i];
            if (double.IsNaN(t) || double.IsInfinity(t) || t <= 0)
                continue;
            used++;
            longest = Math.Max(longest, t);
        }
        return used >= MinSamples ? longest : null;
    }

    /// <summary>這次等待能不能拿來填空；能＝null。只接受全部候選都由艾奧傑亞時間決定開放的等待。</summary>
    internal static string? GapBlocker(ProvisionalWindowPlan.Decision decision)
    {
        if (decision.Kind != ProvisionalWindowPlan.DecisionKind.Wait || decision.Next is not { } next)
            return "沒有預測到開放時間";
        if (next.JustOpened)
            return "剛開放";
        foreach (var o in decision.Openings)
        {
            if (o.Kind != ProvisionalWindowPlan.OpeningKind.Time)
                return $"候選裡有天氣限定的 [{o.CandidateId}]，天氣預報不拿來當截止時間";
        }
        return null;
    }

    internal static double Budget(double secondsUntilOpening, int marginSeconds, bool prepositionAfter, bool switchJob)
        => secondsUntilOpening - ClampMargin(marginSeconds) - OverheadSeconds
           - (prepositionAfter ? PrepositionTravelSeconds : 0) - (switchJob ? JobSwitchSeconds : 0);

    /// <summary>任務板上目前職業的候選（呼叫端已照偏好排序）：挑第一個來得及做完的。</summary>
    internal static Pick ChooseOnBoard(IReadOnlyList<Candidate> offered, double secondsUntilOpening, int marginSeconds, bool prepositionAfter)
    {
        var budget = Budget(secondsUntilOpening, marginSeconds, prepositionAfter, switchJob: false);
        if (offered.Count == 0)
            return new(0, 0, budget, "任務板上沒有目前職業可接的勾選一般任務");

        var withStats = 0;
        var shortest = double.MaxValue;
        foreach (var c in offered)
        {
            if (EstimateSeconds(c.RecentTimes) is not { } est)
                continue;
            withStats++;
            var need = est + Math.Max(0, c.ExtraSeconds);
            if (need <= budget)
                return new(c.MissionId, need, budget, null);
            shortest = Math.Min(shortest, need);
        }

        if (withStats == 0)
            return new(0, 0, budget, $"任務板上 {offered.Count} 個可接的勾選一般任務都沒有足夠的耗時統計（至少 {MinSamples} 次交件）");
        return new(0, shortest, budget, $"時間不夠：最短的預估 {shortest:F0} 秒，可用 {Math.Max(0, budget):F0} 秒");
    }

    /// <summary>照職業優先序挑第一個「有勾選任務來得及做完（含換職業）」的其他職業；只看單一職業的任務。</summary>
    internal static (uint JobId, Pick Pick) ChooseJob(IReadOnlyList<uint> jobPrio, uint currentJob, IReadOnlySet<uint> tried,
                                                    IReadOnlyList<Candidate> enabled, double secondsUntilOpening, int marginSeconds,
                                                    bool prepositionAfter)
    {
        var budget = Budget(secondsUntilOpening, marginSeconds, prepositionAfter, switchJob: true);
        foreach (var job in jobPrio)
        {
            if (job == currentJob || tried.Contains(job))
                continue;
            foreach (var c in enabled)
            {
                if (c.JobId != job || EstimateSeconds(c.RecentTimes) is not { } est)
                    continue;
                var need = est + Math.Max(0, c.ExtraSeconds);
                if (need <= budget)
                    return (job, new(c.MissionId, need, budget, null));
            }
        }
        return (0, new(0, 0, budget, "其他職業也沒有來得及做完（含換職業）且有耗時統計的勾選一般任務"));
    }
}
