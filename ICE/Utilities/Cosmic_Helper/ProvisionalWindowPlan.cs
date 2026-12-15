using System;
using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 限定任務模式找不到可接的任務時：算「下一個勾選任務什麼時候會開放」，決定要等多久再查任務板。
/// </summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 時段＝<c>WKSMissionLotterySpecialCond</c> 的艾奧傑亞小時 [起, 迄)；1 艾奧傑亞小時＝175 現實秒。
/// 連續任務本身沒有時段，開放時間取它整條鏈最前面那個任務的條件；預測不了的一律交給定期重查。
/// </remarks>
internal static class ProvisionalWindowPlan
{
    internal const long EtDaySeconds = 24 * 3600;
    internal const double RealSecondsPerEtSecond = 175.0 / 3600.0;

    /// <summary>開放後這段艾奧傑亞時間內任務板上還沒有＝當作任務板還沒刷新，短暫重查而不是等下一輪。</summary>
    internal const long OpeningGraceEtSeconds = 15 * 60;

    internal const double RetryRealSeconds = 5;

    /// <summary>到點後多等一下再查，任務板刷新可能晚一點。</summary>
    internal const double ArrivalBufferRealSeconds = 3;

    /// <summary>單次等待上限：推論錯了（例如連續任務自己冒出來）最多晚這麼久發現。</summary>
    internal const double MaxWaitRealSeconds = 20 * 60;

    private const int MaxChainDepth = 32;

    /// <param name="StartHour">時間限定的起始艾奧傑亞小時；與 <paramref name="EndHour"/> 同為 0＝沒有時段。</param>
    /// <param name="WeatherId">天氣限定要的 <c>Weather</c> 列號；0＝不限天氣。</param>
    /// <param name="PreviousId">連續任務的前置任務；0＝沒有。</param>
    internal readonly record struct MissionCondition(uint StartHour, uint EndHour, uint WeatherId, uint PreviousId);

    internal enum OpeningKind { Time, Weather }

    /// <param name="CandidateId">勾選的候選任務。</param>
    /// <param name="SourceId">決定開放時間的任務（候選本身，或連續任務鏈最前面那個）。</param>
    /// <param name="SecondsUntil">距離開放的現實秒數；<paramref name="JustOpened"/> 時為 0。</param>
    /// <param name="WindowSeconds">開放之後時段還有多長（現實秒）；0＝不知道（剛開放、或預報看不到天氣什麼時候變）。</param>
    internal readonly record struct Opening(uint CandidateId, uint SourceId, OpeningKind Kind, double SecondsUntil, bool JustOpened,
                                            uint StartHour, uint EndHour, uint WeatherId, double WindowSeconds = 0);

    /// <summary>天氣一期＝8 艾奧傑亞小時；預報看不到下一次變天時當成這麼長。</summary>
    internal const double WeatherPeriodRealSeconds = 8 * 3600 * RealSecondsPerEtSecond;

    internal enum DecisionKind
    {
        /// <summary>有預測不了的候選（或沒有候選、讀不到時間）：照舊定期重查。</summary>
        Periodic,
        /// <summary>有任務剛開放、表上還沒出現：短暫重查。</summary>
        Retry,
        /// <summary>全部預測得到：等到最早的那個開放。</summary>
        Wait,
    }

    /// <param name="WaitSeconds">這次要等的現實秒數（已套上限）。</param>
    /// <param name="Next">最早開放的那個；<see cref="DecisionKind.Periodic"/> 時為 null。</param>
    /// <param name="Unknown">預測不了的候選。</param>
    internal readonly record struct Decision(DecisionKind Kind, double WaitSeconds, Opening? Next, List<Opening> Openings, List<uint> Unknown);

    internal static long Mod(long value, long modulus) => ((value % modulus) + modulus) % modulus;

    /// <summary>候選的開放條件：自己有時段／天氣就用自己的，否則沿連續任務的前置往前找。</summary>
    /// <returns>沒有任何條件、鏈斷掉或成環＝null。</returns>
    internal static (uint SourceId, MissionCondition Condition)? ResolveCondition(uint candidateId, Func<uint, MissionCondition?> lookup)
    {
        var id = candidateId;
        for (var depth = 0; depth < MaxChainDepth; depth++)
        {
            if (lookup(id) is not { } c)
                return null;
            if (c.StartHour != c.EndHour || c.WeatherId != 0)
                return (id, c);
            if (c.PreviousId == 0 || c.PreviousId == id)
                return null;
            id = c.PreviousId;
        }
        return null;
    }

    /// <summary>時間限定任務的下一次開放；起訖不合理回 null。</summary>
    /// <remarks>現在就在時段內但表上沒有（且已過寬限）＝這一輪不會再出現，等下一次的起點。</remarks>
    internal static Opening? ForTimeWindow(uint candidateId, uint sourceId, uint startHour, uint endHour, long etNowSeconds)
    {
        if (startHour == endHour || startHour >= 24 || endHour > 24)
            return null;
        var since = Mod(Mod(etNowSeconds, EtDaySeconds) - startHour * 3600L, EtDaySeconds);
        if (since < OpeningGraceEtSeconds)
            return new(candidateId, sourceId, OpeningKind.Time, 0, true, startHour, endHour, 0);
        var window = Mod((long)endHour - startHour, 24) * 3600 * RealSecondsPerEtSecond;
        return new(candidateId, sourceId, OpeningKind.Time, (EtDaySeconds - since) * RealSecondsPerEtSecond, false, startHour, endHour, 0, window);
    }

    /// <param name="forecast">第 0 筆＝目前天氣（起點 ≤ 0），之後每筆＝天氣改變的時間點，秒數相對於現在。</param>
    /// <returns>預報範圍內等不到這個天氣＝null。</returns>
    internal static Opening? ForWeather(uint candidateId, uint sourceId, uint weatherId, IReadOnlyList<(double SecondsFromNow, uint WeatherId)>? forecast)
    {
        if (weatherId == 0 || forecast == null || forecast.Count == 0)
            return null;
        if (forecast[0].WeatherId == weatherId && -forecast[0].SecondsFromNow < OpeningGraceEtSeconds * RealSecondsPerEtSecond)
            return new(candidateId, sourceId, OpeningKind.Weather, 0, true, 0, 0, weatherId);
        for (var k = 1; k < forecast.Count; k++)
        {
            if (forecast[k].WeatherId == weatherId && forecast[k].SecondsFromNow > 0)
            {
                var window = k + 1 < forecast.Count ? forecast[k + 1].SecondsFromNow - forecast[k].SecondsFromNow : WeatherPeriodRealSeconds;
                return new(candidateId, sourceId, OpeningKind.Weather, forecast[k].SecondsFromNow, false, 0, 0, weatherId, Math.Max(0, window));
            }
        }
        return null;
    }

    /// <param name="etNowSeconds">遊戲的艾奧傑亞時間（秒）；null＝讀不到，時間限定的全算預測不了。</param>
    internal static Decision Plan(IReadOnlyList<uint> candidates, Func<uint, MissionCondition?> lookup, long? etNowSeconds,
                                  IReadOnlyList<(double SecondsFromNow, uint WeatherId)>? forecast)
    {
        var openings = new List<Opening>();
        var unknown = new List<uint>();
        var seen = new HashSet<uint>();
        foreach (var id in candidates)
        {
            if (!seen.Add(id))
                continue;
            Opening? o = null;
            if (ResolveCondition(id, lookup) is { } r)
            {
                var c = r.Condition;
                if (c.WeatherId != 0)
                    o = ForWeather(id, r.SourceId, c.WeatherId, forecast);
                else if (etNowSeconds is { } et)
                    o = ForTimeWindow(id, r.SourceId, c.StartHour, c.EndHour, et);
            }
            if (o is { } ok)
                openings.Add(ok);
            else
                unknown.Add(id);
        }

        if (openings.Count == 0 || unknown.Count > 0)
            return new(DecisionKind.Periodic, RetryRealSeconds, null, openings, unknown);

        var next = openings[0];
        foreach (var o in openings)
        {
            if (o.SecondsUntil < next.SecondsUntil)
                next = o;
        }

        if (next.JustOpened)
            return new(DecisionKind.Retry, RetryRealSeconds, next, openings, unknown);
        return new(DecisionKind.Wait, Math.Min(next.SecondsUntil + ArrivalBufferRealSeconds, MaxWaitRealSeconds), next, openings, unknown);
    }

    /// <summary>同時開放的判定寬度（現實秒）：同一份決策裡同一時段的候選秒數相等，留一點浮點餘裕。</summary>
    internal const double SameOpeningRealSeconds = 1;

    /// <summary>等待中先就位的方式：釣魚到釣點、採集到採集點、製作回基地；None＝不就位。</summary>
    internal enum PrepositionKind { None, Fish, Gather, Craft }

    /// <summary>回基地（宇宙返回）至少要這麼多秒；離開放更近就不回，免得開放時還在傳送。</summary>
    internal const double MinSecondsForReturnToBase = 30;

    /// <summary>
    /// 等待中要先就位的任務：這次等待結束時開放的任務裡，照候選順序（＝開放後 ICE 先接的那個）的第一個。
    /// </summary>
    /// <param name="candidates">勾選的候選，照挑選順序（與開放後在任務板上找的順序相同）。</param>
    /// <param name="kindOf">任務開工前要去哪裡（與實際前往任務地點時的分支判定一致：先判採集、再判釣魚）。</param>
    /// <param name="useWeatherForecast">false＝下一個開放的是天氣限定就不就位。</param>
    /// <param name="weatherOverride">緊急警報蓋過天氣時的說明；非 null 時天氣限定不就位（預報不可靠）。</param>
    /// <returns>(任務, 方式, null)；不就位時 (0, None, 原因)。</returns>
    internal static (uint MissionId, PrepositionKind Kind, string? Skip) PrepositionPlan(Decision decision, IReadOnlyList<uint> candidates,
                                                                                       Func<uint, PrepositionKind> kindOf, bool useWeatherForecast,
                                                                                       string? weatherOverride)
    {
        if (decision.Kind != DecisionKind.Wait || decision.Next is not { } next)
            return (0, PrepositionKind.None, "沒有預測到開放時間");
        if (next.Kind != OpeningKind.Time && !useWeatherForecast)
            return (0, PrepositionKind.None, "下一個開放的是天氣限定（沒開「用天氣預報估開放時間」）");
        if (next.Kind != OpeningKind.Time && weatherOverride != null)
            return (0, PrepositionKind.None, $"下一個開放的是天氣限定，但{weatherOverride}");
        if (decision.WaitSeconds < next.SecondsUntil)
            return (0, PrepositionKind.None, "開放時間超過單次等待上限，下一輪再判斷");

        var opening = new HashSet<uint>();
        foreach (var o in decision.Openings)
        {
            if (o.SecondsUntil <= next.SecondsUntil + SameOpeningRealSeconds)
                opening.Add(o.SourceId);
        }
        uint target = 0;
        foreach (var id in candidates)
        {
            if (opening.Contains(id))
            {
                target = id;
                break;
            }
        }
        if (target == 0)
            return (0, PrepositionKind.None, $"開放的 [{next.SourceId}] 不在勾選的候選裡");

        var kind = kindOf(target);
        if (kind == PrepositionKind.None)
            return (0, PrepositionKind.None, $"[{target}] 開工前不用移動");
        if (kind == PrepositionKind.Craft && next.SecondsUntil < MinSecondsForReturnToBase)
            return (0, PrepositionKind.None, $"[{target}] 是製作任務，但離開放不到 {MinSecondsForReturnToBase:F0} 秒，來不及回基地");
        return (target, kind, null);
    }
}
