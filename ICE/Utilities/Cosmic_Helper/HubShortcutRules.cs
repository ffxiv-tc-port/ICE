using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>換任務時「先用宇宙返回回基地再飛」比直飛快多少的判斷（設定 TravelViaHubWhenFaster）。</summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：單元測試（tests/TravelViaHub）直接連結這個檔編譯。
/// 模型：耗時＝固定開銷＋直線距離／速度；回基地那條多付一次宇宙返回。常數錯了只會選得不理想，不會出錯。
/// </remarks>
internal static class HubShortcutRules
{
    /// <summary>宇宙返回從施放到能再移動的秒數（實測中位數約 5.5）。</summary>
    internal const float ReturnCostSec = 6f;
    /// <summary>每趟與距離無關的開銷（上坐騎、起步、下坐騎）。</summary>
    internal const float FixedOverheadSec = 3.5f;
    /// <summary>直飛預測要超過回基地預測的這個倍數才回基地；模型殘差大，留餘裕避免選錯。</summary>
    internal const float Margin = 1.2f;
    internal const float DefaultSpeed = 16f;
    internal const int SpeedWindow = 10;
    /// <summary>短程的耗時幾乎全是固定開銷，拿來估速度會失真。</summary>
    internal const float MinSampleDistance = 100f;
    // 超出這個範圍的樣本多半是卡住、被打斷或量錯起點，不採用。
    internal const float MinSampleSpeed = 5f;
    internal const float MaxSampleSpeed = 40f;

    internal enum Route { Direct, ViaHub }

    internal enum Skip { None, UnknownZone, Mecha, HeadingToBase, Mounted, Moving, InHub }

    /// <param name="HubLanding">宇宙返回的落點；回基地那一段從這裡起算。</param>
    /// <param name="NotInMecha">確定不在機甲事件中；判斷不出來要給 false。</param>
    internal readonly record struct Inputs(
        Vector3 Player, Vector3 Destination,
        bool HubKnown, Vector3 HubCenter, Vector3 HubLanding, float HubRadius,
        bool NotInMecha, bool HeadingToBase, bool Mounted, bool Moving,
        float Speed);

    /// <summary>沒有登記據點時 <see cref="HubDistance"/>／<see cref="ViaHubSec"/> 是 NaN。</summary>
    internal readonly record struct Decision(
        Route Route, Skip Skip,
        float DirectDistance, float HubDistance,
        float DirectSec, float ViaHubSec, float Speed);

    internal static float PredictDirectSec(float distance, float speed) => FixedOverheadSec + distance / speed;

    internal static float PredictViaHubSec(float hubToDestination, float speed)
        => ReturnCostSec + FixedOverheadSec + hubToDestination / speed;

    /// <summary>直飛預測 &gt; <see cref="Margin"/> × 回基地預測才選回基地；任何跳過條件成立一律直飛。</summary>
    internal static Decision Decide(in Inputs i)
    {
        var v = i.Speed > 0 && float.IsFinite(i.Speed) ? i.Speed : DefaultSpeed;
        var direct = Vector3.Distance(i.Player, i.Destination);
        var directSec = PredictDirectSec(direct, v);
        if (!i.HubKnown)
            return new(Route.Direct, Skip.UnknownZone, direct, float.NaN, directSec, float.NaN, v);

        var hub = Vector3.Distance(i.HubLanding, i.Destination);
        var viaSec = PredictViaHubSec(hub, v);
        var skip = SkipFor(i);
        var route = skip == Skip.None && directSec > Margin * viaSec ? Route.ViaHub : Route.Direct;
        return new(route, skip, direct, hub, directSec, viaSec, v);
    }

    private static Skip SkipFor(in Inputs i)
    {
        if (!i.NotInMecha)
            return Skip.Mecha;
        if (i.HeadingToBase)
            return Skip.HeadingToBase;
        if (i.Mounted)
            return Skip.Mounted;
        if (i.Moving)
            return Skip.Moving;
        // 水平距離，和據點範圍檢查（Task_Repair.HubCheck）同一套判定。
        var dx = i.Player.X - i.HubCenter.X;
        var dz = i.Player.Z - i.HubCenter.Z;
        if (MathF.Sqrt(dx * dx + dz * dz) < i.HubRadius)
            return Skip.InHub;
        return Skip.None;
    }

    /// <summary>一趟「起點→抵達」換算成移動速度（已扣掉固定開銷，和預測公式同一個模型）。</summary>
    internal static bool TryMakeSample(float distance, float seconds, out float speed)
    {
        speed = 0f;
        if (!(distance >= MinSampleDistance) || !(seconds > FixedOverheadSec + 1f))
            return false;
        var s = distance / (seconds - FixedOverheadSec);
        if (s < MinSampleSpeed || s > MaxSampleSpeed)
            return false;
        speed = s;
        return true;
    }

    internal static void PushSample(Queue<float> samples, float speed)
    {
        samples.Enqueue(speed);
        while (samples.Count > SpeedWindow)
            samples.Dequeue();
    }

    /// <summary>最近樣本的中位數；沒有樣本用 <see cref="DefaultSpeed"/>。</summary>
    internal static float CurrentSpeed(IEnumerable<float> samples)
    {
        var sorted = samples.OrderBy(x => x).ToArray();
        if (sorted.Length == 0)
            return DefaultSpeed;
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2f;
    }
}
