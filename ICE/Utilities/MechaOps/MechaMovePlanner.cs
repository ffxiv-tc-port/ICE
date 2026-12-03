using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約：純函式，不碰 Svc、設定、遊戲結構與 Dalamud 型別；離線探針反射呼叫回放錄製，改這裡要一起改探針。
//  - 輸入只有數值快照：目標只收「已驗證個人目標」（呼叫端先用 MechaAutoDecision.IsVerifiedPersonal 篩）。
//  - 命中判定一律走 MechaAutoDecision.NarrowHit（與實際施放同一把尺）。
//  - 面向只靠走路帶出：扇形站位的面向＝從站位往錨點目標的方向，最後 1.2 公尺直走進站位。

/// <summary>一個已驗證個人目標的純值快照。</summary>
internal readonly record struct MechaMoveTarget(Vector3 Position, float Hitbox);

/// <summary>地圖上的生成區域圈（MARK type 3）。</summary>
internal readonly record struct MechaMoveZone(Vector3 Center, float Radius);

/// <summary>規劃出的站位：站在 <paramref name="Position"/>、面向 <paramref name="Heading"/> 時窄形狀內有 <paramref name="Hits"/> 個。</summary>
internal readonly record struct MechaMoveStand(Vector3 Position, float Heading, int Hits, float Score, float TravelSec);

/// <summary>為什麼要去繳交；<see cref="None"/>＝不必。</summary>
internal enum MechaDeliverWhy
{
    None = 0,
    Full = 1,
    OnTheWay = 2,
    FinalPhase = 3,
    LastCall = 4,
}

internal static class MechaMovePlanner
{
    /// <summary>規劃用的有效步行速度（m/s；實測移動中中位約 7，扣掉繞路）。</summary>
    public const float WalkSpeed = 6f;

    /// <summary>放完定身的保守值（秒；實測 2.0～2.6）。</summary>
    public const float RootSec = 2.6f;

    /// <summary>扇形站位要多走最後一小段帶出面向的時間（秒）。</summary>
    public const float WalkInSec = 0.25f;

    /// <summary>扇形站位：先走到站位正後方這麼遠，再直走進站位。</summary>
    public const float ApproachBack = 1.2f;

    /// <summary>只拿離自己這麼近的目標當錨點。</summary>
    public const float Horizon = 40f;

    public const int ConeDirections = 16;
    private static readonly float[] ConeOffsets = [1.5f, 4.0f, 6.5f];
    private static readonly float[] CircleOffsets = [1.5f, 3.0f];
    private const int CircleDirections = 8;

    /// <summary>
    /// 規劃時把形狀縮這麼多：到站容許誤差（vnavmesh 停在站位 0.3～0.5m 內）與走路帶出的面向誤差，
    /// 不縮的話計畫貼著形狀邊緣的目標，到站後實際算不到、一直「到站沒放」。
    /// </summary>
    public const float PlanRadiusMargin = 0.6f;
    public const float PlanAngleMarginDeg = 8f;

    /// <summary>換站位要比現行好這麼多倍，而且距上次換至少這麼久。</summary>
    public const float SwitchGain = 1.3f;
    public const long SwitchMinIntervalMs = 1000;

    /// <summary>這麼久沒找到合格站位，門檻降到 1。</summary>
    public const long LowerThresholdAfterMs = 12_000;

    public const float FinalProgress = 0.85f;
    public const float LastCallProgress = 0.90f;

    /// <summary>進度 ≥85% 後只在離探測器這麼近的目標裡找。</summary>
    public const float FinalProbeRadius = 25f;

    public const int FullPers = 17;
    public const int OnTheWayPers = 8;
    public const float OnTheWayProbeDistance = 15f;
    public const int FinalPers = 3;

    /// <summary>已經在區域圓心這個比例的半徑內，巡區域時就不再選它。</summary>
    public const float ZoneHereFraction = 0.6f;

    public static float Flat(Vector3 a, Vector3 b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>從 <paramref name="from"/> 看 <paramref name="to"/> 的面向（與 Rotation 同一套：sin→X、cos→Z）。</summary>
    public static float HeadingTo(Vector3 from, Vector3 to) => MathF.Atan2(to.X - from.X, to.Z - from.Z);

    /// <summary>兩個面向的差（度，0～180）。</summary>
    public static float HeadingDiffDeg(float a, float b)
    {
        var d = MathF.Abs(a - b) % (2f * MathF.PI);
        if (d > MathF.PI)
            d = 2f * MathF.PI - d;
        return d * 180f / MathF.PI;
    }

    /// <summary>站在 <paramref name="origin"/>、面向 <paramref name="heading"/> 時窄形狀內的目標數。</summary>
    public static int HitCount(MechaAutoShape shape, Vector3 origin, float heading, IReadOnlyList<MechaMoveTarget> targets)
    {
        var n = 0;
        foreach (var t in targets)
        {
            var reach = shape.Radius + MathF.Max(0f, t.Hitbox);
            var dx = t.Position.X - origin.X;
            var dz = t.Position.Z - origin.Z;
            if (dx * dx + dz * dz > reach * reach)
                continue;
            if (MechaAutoDecision.NarrowHit(shape, origin, heading, t.Position, t.Hitbox))
                n++;
        }
        return n;
    }

    /// <summary>規劃用的形狀：半徑與扇形角各縮一點（見 <see cref="PlanRadiusMargin"/>）。</summary>
    public static MechaAutoShape PlanningShape(MechaAutoShape shape)
        => shape with
        {
            Radius = MathF.Max(0.5f, shape.Radius - PlanRadiusMargin),
            FullAngleDeg = shape.IsCone ? MathF.Max(10f, shape.FullAngleDeg - PlanAngleMarginDeg) : shape.FullAngleDeg,
        };

    /// <summary>每秒預期命中：目標數 ÷（定身＋max(走路時間, 冷卻剩餘)）。</summary>
    public static float Score(int hits, float travelSec, float cooldownSec)
    {
        if (hits <= 0)
            return 0f;
        var cd = float.IsFinite(cooldownSec) ? MathF.Max(0f, cooldownSec) : 0f;
        return hits / (RootSec + MathF.Max(MathF.Max(0f, travelSec), cd));
    }

    /// <summary>
    /// 窄形狀內至少幾個才算合格站位：<paramref name="minTargets"/>；進度 ≥85% 或已經
    /// <see cref="LowerThresholdAfterMs"/> 沒找到合格站位時降到 1。
    /// </summary>
    public static int Threshold(int minTargets, float progress, long msSinceGood)
    {
        var k = Math.Max(1, minTargets);
        if (progress >= FinalProgress || msSinceGood >= LowerThresholdAfterMs)
            return 1;
        return k;
    }

    /// <summary>最近的探測器索引與水平距離；沒有探測器回 -1、距離 +∞。</summary>
    public static int NearestProbe(Vector3 player, IReadOnlyList<Vector3> probes, out float distance)
    {
        var best = -1;
        distance = float.PositiveInfinity;
        for (var i = 0; i < probes.Count; i++)
        {
            var d = Flat(player, probes[i]);
            if (d < distance)
            {
                distance = d;
                best = i;
            }
        }
        return best;
    }

    /// <summary>進度 ≥85% 後只留離最近探測器 25 公尺內的目標；進度不明照原樣。</summary>
    public static IReadOnlyList<MechaMoveTarget> FinalFilter(IReadOnlyList<MechaMoveTarget> targets, IReadOnlyList<Vector3> probes, float progress)
    {
        if (!(progress >= FinalProgress) || probes.Count == 0)
            return targets;
        var kept = new List<MechaMoveTarget>(targets.Count);
        foreach (var t in targets)
        {
            NearestProbe(t.Position, probes, out var d);
            if (d <= FinalProbeRadius)
                kept.Add(t);
        }
        return kept;
    }

    /// <summary>
    /// 繳交觸發：pers ≥17（或滿）；pers ≥8 且探測器 ≤15m；進度 ≥85% 時 pers ≥3；進度 ≥90% 時 pers &gt;0。
    /// pers 或探測器不明＝不觸發。
    /// </summary>
    public static MechaDeliverWhy ShouldDeliver(int pers, int persMax, float probeDistance, float progress)
    {
        if (pers <= 0 || !float.IsFinite(probeDistance))
            return MechaDeliverWhy.None;
        if (pers >= FullPers || (persMax > 0 && pers >= persMax))
            return MechaDeliverWhy.Full;
        if (pers >= OnTheWayPers && probeDistance <= OnTheWayProbeDistance)
            return MechaDeliverWhy.OnTheWay;
        if (progress >= LastCallProgress)
            return MechaDeliverWhy.LastCall;
        if (progress >= FinalProgress && pers >= FinalPers)
            return MechaDeliverWhy.FinalPhase;
        return MechaDeliverWhy.None;
    }

    /// <summary>
    /// 合格站位裡分數最高的一個（規劃形狀內 ≥ <paramref name="minHits"/>）；沒有回 null。
    /// 扇形：每個錨點往 16 個方向各退 1.5／4.0／6.5m，面向錨點；圓形：錨點本身與 8 個方向 1.5／3.0m。
    /// <paramref name="avoidRadius"/> &gt; 0 時，離 <paramref name="avoid"/> 這麼近的站位不選（剛在那裡到站沒放）。
    /// </summary>
    public static MechaMoveStand? BestStand(
        MechaAutoShape shape, Vector3 player, IReadOnlyList<MechaMoveTarget> targets, int minHits, float cooldownSec,
        Vector3 avoid, float avoidRadius)
    {
        MechaMoveStand? best = null;
        var plan = PlanningShape(shape);
        var horizonSq = Horizon * Horizon;
        var need = Math.Max(1, minHits);
        foreach (var anchor in targets)
        {
            var ax = anchor.Position.X - player.X;
            var az = anchor.Position.Z - player.Z;
            if (ax * ax + az * az > horizonSq)
                continue;

            if (shape.IsCone)
            {
                for (var i = 0; i < ConeDirections; i++)
                {
                    var h = i * 2f * MathF.PI / ConeDirections;
                    var (s, c) = (MathF.Sin(h), MathF.Cos(h));
                    foreach (var d in ConeOffsets)
                    {
                        var stand = new Vector3(anchor.Position.X - s * d, anchor.Position.Y, anchor.Position.Z - c * d);
                        Consider(stand, h, WalkInSec);
                    }
                }
            }
            else
            {
                Consider(anchor.Position, 0f, 0f);
                for (var i = 0; i < CircleDirections; i++)
                {
                    var h = i * 2f * MathF.PI / CircleDirections;
                    var (s, c) = (MathF.Sin(h), MathF.Cos(h));
                    foreach (var d in CircleOffsets)
                        Consider(new Vector3(anchor.Position.X + s * d, anchor.Position.Y, anchor.Position.Z + c * d), 0f, 0f);
                }
            }
        }
        return best;

        void Consider(Vector3 stand, float heading, float extraSec)
        {
            if (avoidRadius > 0f && Flat(stand, avoid) <= avoidRadius)
                return;
            var hits = HitCount(plan, stand, heading, targets);
            if (hits < need)
                return;
            var travel = Flat(player, stand) / WalkSpeed + extraSec;
            var score = Score(hits, travel, cooldownSec);
            if (best is not { } b || score > b.Score)
                best = new MechaMoveStand(stand, heading, hits, score, travel);
        }
    }

    /// <summary>扇形站位的起步點：站位正後方 <see cref="ApproachBack"/> 公尺。</summary>
    public static Vector3 ApproachPoint(Vector3 stand, float heading)
        => new(stand.X - MathF.Sin(heading) * ApproachBack, stand.Y, stand.Z - MathF.Cos(heading) * ApproachBack);

    /// <summary>
    /// 巡區域要去哪一塊：最久沒去（<paramref name="lastVisitedMs"/>，0＝從沒去過）優先、同樣久的取最近；
    /// 已經站在圓心 <see cref="ZoneHereFraction"/> 半徑內的不選。沒有可選回 -1。
    /// </summary>
    public static int ChooseZone(Vector3 player, IReadOnlyList<MechaMoveZone> zones, IReadOnlyList<long> lastVisitedMs)
    {
        var best = -1;
        long bestVisited = 0;
        var bestDist = 0f;
        for (var i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            var d = Flat(player, z.Center);
            if (d <= z.Radius * ZoneHereFraction)
                continue;
            var visited = i < lastVisitedMs.Count ? lastVisitedMs[i] : 0;
            if (best < 0 || visited < bestVisited || (visited == bestVisited && d < bestDist))
            {
                best = i;
                bestVisited = visited;
                bestDist = d;
            }
        }
        return best;
    }

    /// <summary>行進中要不要換站位：新的分數至少是現行的 1.3 倍、距上次換至少 1 秒；現行不合格（分數 0）就換。</summary>
    public static bool ShouldSwitch(float currentScore, float newScore, long msSinceSwitch)
    {
        if (!(newScore > 0f))
            return false;
        if (!(currentScore > 0f))
            return true;
        return msSinceSwitch >= SwitchMinIntervalMs && newScore >= currentScore * SwitchGain;
    }
}
