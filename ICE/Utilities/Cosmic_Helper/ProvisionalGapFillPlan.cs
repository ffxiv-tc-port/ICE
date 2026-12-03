using System;
using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 限定任務模式等下一個開放的空檔：決定要不要先接一個任務填空、接哪一個。
/// 先挑任務板上其他的限定／緊急任務（<see cref="ChooseSpecial"/>），都不行才挑勾選的一般任務（<see cref="ChooseOnBoard"/>／<see cref="ChooseJob"/>）。
/// </summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 金星優先：開放時間或耗時有任何不確定就不接；只看接之前的估計，接了就做完，不為趕時段中途放棄。
/// 可用時間＝離開放的秒數 − 安全餘裕 − 固定成本 −（之後要先騎到釣點）−（要換職業）；任務的預估（含前往）要 ≤ 可用時間才接。
/// 預估＝交件紀錄夠就取統計最長；不夠就用任務時限（時限到任務就結束，是做完的上界）；兩者都沒有＝不接。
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

    /// <summary>填空做完後要先騎到下一個任務的釣點／採集點（實機單程中位約 66 秒，跨地圖更長）。</summary>
    internal const double PrepositionTravelSeconds = 150;

    /// <summary>填空做完後要先回基地（宇宙返回：讀條、冷卻與傳送，<c>DutyReturnCaster</c> 的放棄上限）。</summary>
    internal const double ReturnToBaseSeconds = 30;

    /// <summary>空檔之後先就位要預留的秒數；不就位＝0。</summary>
    internal static double PrepositionSeconds(ProvisionalWindowPlan.PrepositionKind kind) => kind switch
    {
        ProvisionalWindowPlan.PrepositionKind.Fish or ProvisionalWindowPlan.PrepositionKind.Gather => PrepositionTravelSeconds,
        ProvisionalWindowPlan.PrepositionKind.Craft => ReturnToBaseSeconds,
        _ => 0,
    };

    internal const int MinMarginSeconds = 30;
    internal const int MaxMarginSeconds = 600;

    /// <param name="RecentTimes">交件耗時（秒），舊到新。</param>
    /// <param name="ExtraSeconds">接任務之前統計沒算到的時間（前往任務地點、等 GP）。</param>
    /// <param name="TimeLimitSeconds">任務時限；0＝沒有時限（統計不足就不接）。</param>
    internal readonly record struct Candidate(uint MissionId, uint JobId, IReadOnlyList<double> RecentTimes, double ExtraSeconds,
                                              uint TimeLimitSeconds = 0);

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

    /// <summary>任務本身的耗時預估（不含 <see cref="Candidate.ExtraSeconds"/>）：統計優先，不足用時限；都沒有＝null。</summary>
    internal static double? Estimate(Candidate c, out bool fromLimit)
    {
        fromLimit = false;
        if (EstimateSeconds(c.RecentTimes) is { } stats)
            return stats;
        if (c.TimeLimitSeconds == 0)
            return null;
        fromLimit = true;
        return c.TimeLimitSeconds;
    }

    internal static double? Estimate(Candidate c) => Estimate(c, out _);

    /// <summary>天氣候選的截止＝預報開始 − 這麼多秒（本機時鐘與伺服器的差、任務板刷新的時間差）。</summary>
    internal const double WeatherForecastSlackSeconds = 60;

    /// <summary>這次等待能不能拿來填空；能＝null。</summary>
    /// <param name="useWeatherForecast">false＝只接受全部候選都由艾奧傑亞時間決定開放的等待（有天氣限定就不填空）。</param>
    /// <param name="weatherOverride">目前天氣被緊急警報蓋過的說明；非 null 時天氣候選照舊擋（警報一結束排定的天氣就回來，任務可能比預報早出現）。</param>
    /// <remarks>預報算不出來的天氣候選不會走到這裡：<see cref="ProvisionalWindowPlan.Plan"/> 已把整個決策判成定期重查。</remarks>
    internal static string? GapBlocker(ProvisionalWindowPlan.Decision decision, bool useWeatherForecast = false, string? weatherOverride = null)
    {
        if (decision.Kind != ProvisionalWindowPlan.DecisionKind.Wait || decision.Next is not { } next)
            return "沒有預測到開放時間";
        if (next.JustOpened)
            return "剛開放";
        foreach (var o in decision.Openings)
        {
            if (o.Kind == ProvisionalWindowPlan.OpeningKind.Time)
                continue;
            if (!useWeatherForecast)
                return $"候選裡有天氣限定的 [{o.CandidateId}]，天氣預報不拿來當截止時間";
            if (weatherOverride != null)
                return $"候選裡有天氣限定的 [{o.CandidateId}]，但{weatherOverride}，預報的開始時間不可靠";
        }
        return null;
    }

    /// <param name="SecondsUntil">離截止的秒數（已扣天氣預報寬限，不小於 0）。</param>
    /// <param name="Source">決定截止的那個開放。</param>
    /// <param name="WeatherCount">候選裡用天氣預報估開放的個數。</param>
    internal readonly record struct Deadline(double SecondsUntil, ProvisionalWindowPlan.Opening Source, int WeatherCount);

    /// <summary>填空的截止＝所有候選最早的開放；天氣候選用預報開始時間再扣 <see cref="WeatherForecastSlackSeconds"/>。</summary>
    /// <remarks>呼叫前 <see cref="GapBlocker"/> 要已經放行（決策是 Wait、有 Next）。</remarks>
    internal static Deadline GapDeadline(ProvisionalWindowPlan.Decision decision)
    {
        static double Cut(ProvisionalWindowPlan.Opening o)
            => o.Kind == ProvisionalWindowPlan.OpeningKind.Weather ? o.SecondsUntil - WeatherForecastSlackSeconds : o.SecondsUntil;

        var best = decision.Next!.Value;
        var bestCut = Cut(best);
        var weather = 0;
        foreach (var o in decision.Openings)
        {
            if (o.Kind == ProvisionalWindowPlan.OpeningKind.Weather)
                weather++;
            var c = Cut(o);
            if (c < bestCut)
                (best, bestCut) = (o, c);
        }
        return new(Math.Max(0, bestCut), best, weather);
    }

    /// <param name="prepositionSeconds">空檔之後先就位的時間（<see cref="PrepositionSeconds"/>）。</param>
    internal static double Budget(double secondsUntilOpening, int marginSeconds, double prepositionSeconds, bool switchJob)
        => secondsUntilOpening - ClampMargin(marginSeconds) - OverheadSeconds
           - Math.Max(0, prepositionSeconds) - (switchJob ? JobSwitchSeconds : 0);

    /// <summary>任務板上目前職業的候選（呼叫端已照偏好排序）：挑第一個來得及做完的。</summary>
    internal static Pick ChooseOnBoard(IReadOnlyList<Candidate> offered, double secondsUntilOpening, int marginSeconds, double prepositionSeconds)
    {
        var budget = Budget(secondsUntilOpening, marginSeconds, prepositionSeconds, switchJob: false);
        if (offered.Count == 0)
            return new(0, 0, budget, "任務板上沒有目前職業可接的勾選一般任務");

        var withStats = 0;
        var shortest = double.MaxValue;
        foreach (var c in offered)
        {
            if (Estimate(c) is not { } est)
                continue;
            withStats++;
            var need = est + Math.Max(0, c.ExtraSeconds);
            if (need <= budget)
                return new(c.MissionId, need, budget, null);
            shortest = Math.Min(shortest, need);
        }

        if (withStats == 0)
            return new(0, 0, budget, $"任務板上 {offered.Count} 個可接的勾選一般任務都沒有足夠的耗時統計（至少 {MinSamples} 次交件）也沒有任務時限");
        return new(0, shortest, budget, $"時間不夠：最短的預估 {shortest:F0} 秒，可用 {Math.Max(0, budget):F0} 秒");
    }

    /// <summary>照職業優先序挑第一個「有勾選任務來得及做完（含換職業）」的其他職業；只看單一職業的任務。</summary>
    internal static (uint JobId, Pick Pick) ChooseJob(IReadOnlyList<uint> jobPrio, uint currentJob, IReadOnlySet<uint> tried,
                                                    IReadOnlyList<Candidate> enabled, double secondsUntilOpening, int marginSeconds,
                                                    double prepositionSeconds)
    {
        var budget = Budget(secondsUntilOpening, marginSeconds, prepositionSeconds, switchJob: true);
        foreach (var job in jobPrio)
        {
            if (job == currentJob || tried.Contains(job))
                continue;
            foreach (var c in enabled)
            {
                if (c.JobId != job || Estimate(c) is not { } est)
                    continue;
                var need = est + Math.Max(0, c.ExtraSeconds);
                if (need <= budget)
                    return (job, new(c.MissionId, need, budget, null));
            }
        }
        return (0, new(0, 0, budget, "其他職業也沒有來得及做完（含換職業）且有耗時預估的勾選一般任務"));
    }

    /// <summary>任務板上其他的限定／緊急任務（不含正在等的那些）。</summary>
    /// <param name="Timing">預估用；<see cref="Candidate.JobId"/>＝要用哪個職業做。</param>
    /// <param name="TypeRank">類型在「任務優先度」裡的位置（小＝先）。</param>
    /// <param name="Golded">已金星；讀不到金星狀態時呼叫端一律給 false（＝只照類型排）。</param>
    /// <param name="SwitchJob">目前職業做不了，要換到 <see cref="Candidate.JobId"/>。</param>
    /// <param name="JobRank">要換的職業在職業優先度裡的位置；目前職業給 0。</param>
    /// <param name="BoardOrder">任務板上的順序（同級時照它）。</param>
    /// <param name="Vouchers">法恩娜探索計畫票據數（多的先，排在所有其他鍵之前）；票據優先關著時呼叫端一律給 0。</param>
    internal readonly record struct SpecialCandidate(Candidate Timing, int TypeRank, bool Golded, bool SwitchJob, int JobRank, int BoardOrder,
                                                     double Vouchers = 0);

    /// <param name="Chosen">挑到的；沒挑到＝null，原因在 <paramref name="Skip"/>。</param>
    /// <param name="FromLimit">預估用的是任務時限（統計不足）。</param>
    /// <param name="AllGolded">候選全都金星（＝照類型順序挑）。</param>
    internal readonly record struct SpecialPick(SpecialCandidate? Chosen, double NeedSeconds, double BudgetSeconds, bool FromLimit, bool AllGolded, string? Skip);

    /// <summary>挑選順序：票據多的先 → 沒金星的先 → 類型順序 → 不必換職業的先 → 職業優先度 → 任務板順序。</summary>
    internal static List<SpecialCandidate> OrderSpecial(IEnumerable<SpecialCandidate> pool)
    {
        var list = new List<SpecialCandidate>(pool);
        // List.Sort 不穩定：最後一鍵用任務板順序（各列唯一）當決勝。
        list.Sort((a, b) =>
        {
            var c = b.Vouchers.CompareTo(a.Vouchers);
            if (c == 0) c = a.Golded.CompareTo(b.Golded);
            if (c == 0) c = a.TypeRank.CompareTo(b.TypeRank);
            if (c == 0) c = a.SwitchJob.CompareTo(b.SwitchJob);
            if (c == 0) c = a.JobRank.CompareTo(b.JobRank);
            if (c == 0) c = a.BoardOrder.CompareTo(b.BoardOrder);
            return c;
        });
        return list;
    }

    /// <summary>照 <see cref="OrderSpecial"/> 的順序挑第一個來得及做完的；要換職業的多扣換職業時間，<paramref name="allowSwitch"/>＝false 時不考慮。</summary>
    internal static SpecialPick ChooseSpecial(IReadOnlyList<SpecialCandidate> pool, double secondsUntilOpening, int marginSeconds,
                                              double prepositionSeconds, bool allowSwitch)
    {
        var budget = Budget(secondsUntilOpening, marginSeconds, prepositionSeconds, switchJob: false);
        if (pool.Count == 0)
            return new(null, 0, budget, false, false, "任務板上沒有其他可接的限定／緊急任務");
        var allGolded = true;
        foreach (var c in pool)
            allGolded &= c.Golded;

        int noEstimate = 0, needSwitch = 0;
        var shortest = double.MaxValue;
        foreach (var c in OrderSpecial(pool))
        {
            if (c.SwitchJob && !allowSwitch)
            {
                needSwitch++;
                continue;
            }
            if (Estimate(c.Timing, out var fromLimit) is not { } est)
            {
                noEstimate++;
                continue;
            }
            var b = c.SwitchJob ? Budget(secondsUntilOpening, marginSeconds, prepositionSeconds, switchJob: true) : budget;
            var need = est + Math.Max(0, c.Timing.ExtraSeconds);
            if (need <= b)
                return new(c, need, b, fromLimit, allGolded, null);
            shortest = Math.Min(shortest, need);
        }

        var parts = new List<string>();
        if (shortest < double.MaxValue)
            parts.Add($"時間不夠：最短的預估 {shortest:F0} 秒，可用 {Math.Max(0, budget):F0} 秒");
        if (noEstimate > 0)
            parts.Add($"{noEstimate} 個沒有耗時統計也沒有任務時限");
        if (needSwitch > 0)
            parts.Add($"{needSwitch} 個要換職業但這個空檔已經換過");
        return new(null, shortest < double.MaxValue ? shortest : 0, budget, false, allGolded,
                   $"任務板上其他 {pool.Count} 個限定／緊急任務都不行（{string.Join("；", parts)}）");
    }

    // 舊呼叫形式（只有釣魚就位）：true＝騎到釣點 PrepositionTravelSeconds。
    internal static double Budget(double secondsUntilOpening, int marginSeconds, bool prepositionAfter, bool switchJob)
        => Budget(secondsUntilOpening, marginSeconds, prepositionAfter ? PrepositionTravelSeconds : 0, switchJob);

    internal static Pick ChooseOnBoard(IReadOnlyList<Candidate> offered, double secondsUntilOpening, int marginSeconds, bool prepositionAfter)
        => ChooseOnBoard(offered, secondsUntilOpening, marginSeconds, prepositionAfter ? PrepositionTravelSeconds : 0);

    internal static (uint JobId, Pick Pick) ChooseJob(IReadOnlyList<uint> jobPrio, uint currentJob, IReadOnlySet<uint> tried,
                                                    IReadOnlyList<Candidate> enabled, double secondsUntilOpening, int marginSeconds, bool prepositionAfter)
        => ChooseJob(jobPrio, currentJob, tried, enabled, secondsUntilOpening, marginSeconds, prepositionAfter ? PrepositionTravelSeconds : 0);

    internal static SpecialPick ChooseSpecial(IReadOnlyList<SpecialCandidate> pool, double secondsUntilOpening, int marginSeconds,
                                              bool prepositionAfter, bool allowSwitch)
        => ChooseSpecial(pool, secondsUntilOpening, marginSeconds, prepositionAfter ? PrepositionTravelSeconds : 0, allowSwitch);
}
