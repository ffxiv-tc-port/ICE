using System;
using System.Collections.Generic;
using ICE.Enums;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 「任務優先度」的任務類型順序（<c>MissionPrio</c>）：補齊、標準模式的分頁走訪順序、任務屬於哪一類。
/// </summary>
/// <remarks>
/// 本檔刻意只引用 <c>ICE.Enums</c>：離線探針直接連結這個檔編譯。
/// 契約：設定裡缺的類型一律補回；緊急任務缺＝補在最前面（舊設定沒有它，維持原本寫死的「緊急最先」），其他缺的照預設順序補在後面。
/// </remarks>
internal static class MissionTypeOrder
{
    internal static readonly ProvisionalTypes[] Default =
    [
        ProvisionalTypes.Critical,
        ProvisionalTypes.ProvisionalWeather,
        ProvisionalTypes.ProvisionalSequential,
        ProvisionalTypes.ProvisionalTimed,
    ];

    /// <param name="changed">回傳的順序和設定的不一樣（有補、有去重或有丟掉不認得的值）。</param>
    internal static List<ProvisionalTypes> Normalize(IReadOnlyList<ProvisionalTypes>? configured, out bool changed)
    {
        var result = new List<ProvisionalTypes>(Default.Length);
        if (configured != null)
        {
            foreach (var t in configured)
            {
                if (Array.IndexOf(Default, t) >= 0 && !result.Contains(t))
                    result.Add(t);
            }
        }
        if (!result.Contains(ProvisionalTypes.Critical))
            result.Insert(0, ProvisionalTypes.Critical);
        foreach (var t in Default)
        {
            if (!result.Contains(t))
                result.Add(t);
        }

        changed = configured == null || configured.Count != result.Count;
        for (var i = 0; !changed && i < result.Count; i++)
            changed = configured![i] != result[i];
        return result;
    }

    /// <summary>任務的類型；一般任務＝null。判定先後與建池（緊急→連續→時間→天氣）一致。</summary>
    internal static ProvisionalTypes? TypeOf(MissionAttributes attributes)
    {
        if (attributes.HasFlag(MissionAttributes.Critical))
            return ProvisionalTypes.Critical;
        if (attributes.HasFlag(MissionAttributes.ProvisionalSequential))
            return ProvisionalTypes.ProvisionalSequential;
        if (attributes.HasFlag(MissionAttributes.ProvisionalTimed))
            return ProvisionalTypes.ProvisionalTimed;
        if (attributes.HasFlag(MissionAttributes.ProvisionalWeather))
            return ProvisionalTypes.ProvisionalWeather;
        return null;
    }

    /// <summary>在順序裡的位置；不在裡面＝排在最後。</summary>
    internal static int Rank(IReadOnlyList<ProvisionalTypes> order, ProvisionalTypes type)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == type)
                return i;
        }
        return order.Count;
    }

    /// <param name="Critical">true＝開緊急分頁；false＝開限定分頁、只挑 <paramref name="Types"/>（照順序）。</param>
    internal readonly record struct TabVisit(bool Critical, IReadOnlyList<ProvisionalTypes> Types);

    /// <summary>標準模式要開的分頁順序：相鄰的限定類型併成同一次限定分頁；緊急在最前面時＝原本的「緊急→限定」。</summary>
    internal static List<TabVisit> TabVisits(IReadOnlyList<ProvisionalTypes> order)
    {
        var visits = new List<TabVisit>();
        List<ProvisionalTypes>? group = null;
        foreach (var t in order)
        {
            if (t == ProvisionalTypes.Critical)
            {
                if (group != null)
                    visits.Add(new(false, group));
                group = null;
                visits.Add(new(true, [ProvisionalTypes.Critical]));
                continue;
            }
            group ??= [];
            group.Add(t);
        }
        if (group != null)
            visits.Add(new(false, group));
        return visits;
    }

    /// <summary>只能整頁比先後的模式（宇宙工具經驗）：緊急排在每一種限定類型前面才先開緊急分頁。</summary>
    internal static bool CriticalBeforeProvisional(IReadOnlyList<ProvisionalTypes> order)
    {
        var critical = Rank(order, ProvisionalTypes.Critical);
        foreach (var t in order)
        {
            if (t != ProvisionalTypes.Critical && Rank(order, t) < critical)
                return false;
        }
        return true;
    }
}
