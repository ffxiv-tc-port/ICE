using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約：純函式，不碰 Svc、設定、遊戲結構與 Dalamud 型別；離線探針反射呼叫回放錄製，改這裡要一起改探針。
//  - 輸入只有數值快照：目標只收「已驗證個人目標」（呼叫端先用 MechaAutoDecision.IsVerifiedPersonal 篩）。
//  - 命中判定一律走 MechaAutoDecision.NarrowHit（與實際施放同一把尺）。
//  - 扇形與矩形站位的面向＝從站位往錨點目標的方向；遊戲轉向可用時直接到站再轉，否則最後 1.2 公尺直走進站位帶出面向。
//  - 繳交門檻以 20 個為基準按個人上限等比換算（上限 20 時是 17；順路繳交的最低 pers 是 5）。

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

    /// <summary>矩形站位離錨點的距離＝規劃形狀長度的這幾個比例（錨點在矩形正前方）。</summary>
    private static readonly float[] RectOffsetFractions = [0.3f, 0.6f, 0.9f];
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

    public const int FullPers = 17;

    /// <summary>上面門檻的基準個人上限（法恩娜實機是 20）。</summary>
    public const int PersBasis = 20;

    /// <summary>以 <see cref="PersBasis"/> 為基準的門檻換算到這一場的個人上限（無條件進位、至少 1）；上限不明照原值。</summary>
    public static int ScaledPers(int basisValue, int persMax)
        => persMax <= 0 ? basisValue : Math.Max(1, (basisValue * persMax + PersBasis - 1) / PersBasis);

    /// <summary>這個形狀放之前要不要面向目標（扇形與矩形要、自身圓不必）。</summary>
    public static bool NeedsFacing(MechaAutoShape shape) => shape.IsCone || shape.IsRect;

    /// <summary>目標中心離自己多遠以內才可能在形狀內（給預先過濾用；矩形要算到角落）。</summary>
    public static float Reach(MechaAutoShape shape, float hitbox)
    {
        var len = shape.Radius + MathF.Max(0f, hitbox);
        return shape.IsRect ? MathF.Sqrt(len * len + shape.HalfWidth * shape.HalfWidth) : len;
    }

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
            var reach = Reach(shape, t.Hitbox);
            var dx = t.Position.X - origin.X;
            var dz = t.Position.Z - origin.Z;
            if (dx * dx + dz * dz > reach * reach)
                continue;
            if (MechaAutoDecision.NarrowHit(shape, origin, heading, t.Position, t.Hitbox))
                n++;
        }
        return n;
    }

    /// <summary>規劃用的形狀：半徑（矩形長度與半寬）與扇形角各縮一點（見 <see cref="PlanRadiusMargin"/>）。</summary>
    public static MechaAutoShape PlanningShape(MechaAutoShape shape)
        => shape with
        {
            Radius = MathF.Max(0.5f, shape.Radius - PlanRadiusMargin),
            FullAngleDeg = shape.IsCone ? MathF.Max(10f, shape.FullAngleDeg - PlanAngleMarginDeg) : shape.FullAngleDeg,
            HalfWidth = shape.IsRect ? MathF.Max(0.3f, shape.HalfWidth - PlanRadiusMargin) : shape.HalfWidth,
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
    /// 窄形狀內至少幾個才算合格站位：<paramref name="minTargets"/>；已經
    /// <see cref="LowerThresholdAfterMs"/> 沒找到合格站位時降到 1。事件進度不影響門檻（打到事件結束）。
    /// </summary>
    public static int Threshold(int minTargets, long msSinceGood)
    {
        var k = Math.Max(1, minTargets);
        if (msSinceGood >= LowerThresholdAfterMs)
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

    /// <summary>
    /// 只在快滿時繳交（pers ≥17，上限 20 時、其他等比換算；或滿），pers 或探測器不明＝不觸發；不依進度提早交：繳交只加個人貢獻、不推進度。
    /// 換區途中順路交是另一條（<see cref="DetourProbe"/>），只在出發往別的巡邏區時判。
    /// </summary>
    public static MechaDeliverWhy ShouldDeliver(int pers, int persMax, float probeDistance)
    {
        if (pers <= 0 || !float.IsFinite(probeDistance))
            return MechaDeliverWhy.None;
        if (pers >= ScaledPers(FullPers, persMax) || (persMax > 0 && pers >= persMax))
            return MechaDeliverWhy.Full;
        return MechaDeliverWhy.None;
    }

    /// <summary>換區途中順路繳交的繞路上限（公尺）設定範圍；0＝關。</summary>
    public const int MinDetourMeters = 0;
    public const int MaxDetourMeters = 30;
    public const int DefaultDetourMeters = 15;

    /// <summary>順路繳交至少要帶這麼多（以 <see cref="PersBasis"/> 為基準等比換算）。</summary>
    public const int DetourMinPers = 5;

    /// <summary>離這幾個位置這麼近的探測器不選（剛順路交失敗過的）。</summary>
    public const float DetourSkipRadius = 1f;

    /// <summary>從 <paramref name="from"/> 經 <paramref name="probe"/> 到 <paramref name="dest"/> 比直接去多走的公尺數（水平直線）。</summary>
    public static float Detour(Vector3 from, Vector3 probe, Vector3 dest)
        => MathF.Max(0f, Flat(from, probe) + Flat(probe, dest) - Flat(from, dest));

    /// <summary>
    /// 往別的巡邏區出發時要不要順路繳交：回繞路最少、而且 ≤ <paramref name="maxDetour"/> 公尺的探測器索引，沒有回 -1。
    /// <paramref name="maxDetour"/> ≤0（關）、pers 不明或少於 <paramref name="minPersBasis"/>（等比換算）、
    /// 離 <paramref name="skipped"/> 任一點 <see cref="DetourSkipRadius"/> 內的探測器都不選。
    /// </summary>
    public static int DetourProbe(Vector3 from, Vector3 dest, IReadOnlyList<Vector3> probes, int pers, int persMax,
        int maxDetour, int minPersBasis, IReadOnlyList<Vector3> skipped, out float detour)
    {
        detour = float.PositiveInfinity;
        if (maxDetour <= 0 || pers <= 0 || pers < ScaledPers(Math.Max(1, minPersBasis), persMax))
            return -1;
        var best = -1;
        for (var i = 0; i < probes.Count; i++)
        {
            var skip = false;
            foreach (var s in skipped)
                skip |= Flat(s, probes[i]) <= DetourSkipRadius;
            if (skip)
                continue;
            var d = Detour(from, probes[i], dest);
            if (d <= maxDetour && d < detour)
                (best, detour) = (i, d);
        }
        return best;
    }

    /// <summary>
    /// 合格站位裡分數最高的一個（規劃形狀內 ≥ <paramref name="minHits"/>）；沒有回 null。
    /// 扇形：每個錨點往 16 個方向各退 1.5／4.0／6.5m，面向錨點；圓形：錨點本身與 8 個方向 1.5／3.0m。
    /// <paramref name="avoidRadius"/> &gt; 0 時，離 <paramref name="avoid"/> 這麼近的站位不選（剛在那裡到站沒放）。
    /// </summary>
    public static MechaMoveStand? BestStand(
        MechaAutoShape shape, Vector3 player, IReadOnlyList<MechaMoveTarget> targets, int minHits, float cooldownSec,
        Vector3 avoid, float avoidRadius)
        => BestStandCore(shape, player, targets, minHits, cooldownSec, avoid, avoidRadius, false);

    /// <summary>
    /// 同 <see cref="BestStand"/>，但扇形與矩形站位的面向不限「朝錨點」：遊戲轉向可用時面向可以任意，
    /// 每個站位另試「朝形狀內每個目標」與「該目標貼左右邊」三種面向，取命中最多的（同數保留朝錨點）。
    /// </summary>
    public static MechaMoveStand? BestStandAnyHeading(
        MechaAutoShape shape, Vector3 player, IReadOnlyList<MechaMoveTarget> targets, int minHits, float cooldownSec,
        Vector3 avoid, float avoidRadius)
        => BestStandCore(shape, player, targets, minHits, cooldownSec, avoid, avoidRadius, NeedsFacing(shape));

    private static MechaMoveStand? BestStandCore(
        MechaAutoShape shape, Vector3 player, IReadOnlyList<MechaMoveTarget> targets, int minHits, float cooldownSec,
        Vector3 avoid, float avoidRadius, bool anyHeading)
    {
        MechaMoveStand? best = null;
        var near = anyHeading ? new List<MechaMoveTarget>() : null;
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
            else if (shape.IsRect)
            {
                for (var i = 0; i < ConeDirections; i++)
                {
                    var h = i * 2f * MathF.PI / ConeDirections;
                    var (s, c) = (MathF.Sin(h), MathF.Cos(h));
                    foreach (var f in RectOffsetFractions)
                    {
                        var d = plan.Radius * f;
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
            if (near != null)
                (heading, hits) = FreeHeading(plan, stand, heading, hits, targets, near);
            if (hits < need)
                return;
            var travel = Flat(player, stand) / WalkSpeed + extraSec;
            var score = Score(hits, travel, cooldownSec);
            if (best is not { } b || score > b.Score)
                best = new MechaMoveStand(stand, heading, hits, score, travel);
        }
    }

    /// <summary>站在 <paramref name="stand"/> 時命中最多的面向；起點是 (<paramref name="heading"/>, <paramref name="hits"/>)，只有嚴格更多才換。</summary>
    private static (float Heading, int Hits) FreeHeading(
        MechaAutoShape plan, Vector3 stand, float heading, int hits, IReadOnlyList<MechaMoveTarget> targets, List<MechaMoveTarget> near)
    {
        near.Clear();
        foreach (var t in targets)
        {
            var reach = Reach(plan, t.Hitbox);
            var dx = t.Position.X - stand.X;
            var dz = t.Position.Z - stand.Z;
            if (dx * dx + dz * dz <= reach * reach)
                near.Add(t);
        }
        if (near.Count <= hits)
            return (heading, hits);
        var half = plan.FullAngleDeg * MathF.PI / 360f;
        foreach (var t in near)
        {
            var b = HeadingTo(stand, t.Position);
            if (plan.IsRect)
            {
                // 矩形：讓這個目標貼左右邊的面向＝偏 asin(半寬/距離)。
                var dist = Flat(stand, t.Position);
                half = dist > 1e-3f ? MathF.Asin(Math.Clamp((plan.HalfWidth - 0.05f) / dist, 0f, 1f)) : 0f;
            }
            for (var k = 0; k < 3; k++)
            {
                var h = k == 0 ? b : k == 1 ? b - half + 0.01f : b + half - 0.01f;
                var n = HitCount(plan, stand, h, near);
                if (n > hits)
                    (heading, hits) = (h, n);
            }
        }
        return (heading, hits);
    }

    /// <summary>
    /// 遊戲轉向能不能用；回空字串＝能，否則是原因。<paramref name="autoFaceValue"/> 是遊戲設定
    /// 「發動技能時轉身面向目標」的值，null＝讀不到。只有值剛好是 1 才算能用（不替使用者切換）。
    /// </summary>
    public static string FaceGate(bool settingOn, bool faceFnResolved, bool configFnResolved, bool frameworkPresent, uint? autoFaceValue)
    {
        if (!settingOn)
            return "ICE 設定「轉向用遊戲的自動面向」關閉";
        if (!faceFnResolved)
            return "找不到遊戲函式 AutoFaceTargetPosition";
        if (!configFnResolved)
            return "找不到遊戲函式 ConfigBase.GetConfigOption";
        if (!frameworkPresent)
            return "Framework 為 null";
        if (autoFaceValue is not { } v)
            return "讀不到遊戲設定「發動技能時轉身面向目標」";
        if (v != 1)
            return $"遊戲設定「發動技能時轉身面向目標」關著（值 {v}）";
        return "";
    }

    /// <summary>呼叫當下的額外條件：框架執行緒、不在放完定身期（面向鎖住）。回空字串＝可以呼叫。</summary>
    public static string FaceCallGate(bool onFrameworkThread, long lastOwnCastTick, long now, long rootMs)
    {
        if (!onFrameworkThread)
            return "不在框架執行緒";
        if (lastOwnCastTick != 0 && now - lastOwnCastTick < rootMs)
            return "放完定身中（面向鎖住）";
        return "";
    }

    /// <summary>從 <paramref name="from"/> 往 <paramref name="heading"/> 方向 <paramref name="distance"/> 公尺的點（給遊戲轉向函式的目標位置）。</summary>
    public static Vector3 FacePoint(Vector3 from, float heading, float distance)
        => new(from.X + MathF.Sin(heading) * distance, from.Y, from.Z + MathF.Cos(heading) * distance);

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

    /// <summary>巡邏集合（最近幾個區域）的設定範圍與預設。</summary>
    public const int MinPatrolZones = 2;
    public const int MaxPatrolZones = 3;
    public const int DefaultPatrolZones = 3;

    /// <summary>換區門檻的設定範圍；0＝跟「移動中至少幾個目標」相同。</summary>
    public const int MinZoneTargets = 0;
    public const int MaxZoneTargets = 6;
    public const int DefaultZoneTargets = 4;

    /// <summary>數區域內目標時圓外再放寬的公尺數（目標中心可能貼圈邊）。</summary>
    public const float ZoneCountMargin = 2f;

    /// <summary>離 <paramref name="player"/> 最近的 <paramref name="n"/> 個區域索引（由近到遠）。</summary>
    public static int[] NearestZones(Vector3 player, IReadOnlyList<MechaMoveZone> zones, int n)
    {
        var idx = new int[zones.Count];
        for (var i = 0; i < idx.Length; i++)
            idx[i] = i;
        Array.Sort(idx, (a, b) => Flat(player, zones[a].Center).CompareTo(Flat(player, zones[b].Center)));
        return idx.Length <= n ? idx : idx[..Math.Max(0, n)];
    }

    /// <summary>區域圈（加 <see cref="ZoneCountMargin"/>）內的目標數；只數看得見的，看不見＝不知道＝不算。</summary>
    public static int ZoneTargetCount(MechaMoveZone zone, IReadOnlyList<MechaMoveTarget> targets)
    {
        var n = 0;
        var r = zone.Radius + ZoneCountMargin;
        foreach (var t in targets)
        {
            if (Flat(zone.Center, t.Position) <= r)
                n++;
        }
        return n;
    }

    /// <summary>換區門檻：設定 ≤0＝移動中門檻。</summary>
    public static int ZoneThreshold(int setting, int minTargets)
        => Math.Max(1, setting > 0 ? setting : minTargets);

    /// <summary>
    /// 巡邏集合裡要去哪一區：目標數 ≥ <paramref name="k"/> 的區域裡取最多的（同數取近），
    /// 已經站在圓心 <see cref="ZoneHereFraction"/> 半徑內的不選。沒有達標的回 -1＝留在原地等。
    /// </summary>
    public static int ChoosePatrolZone(Vector3 player, IReadOnlyList<MechaMoveZone> zones, IReadOnlyList<int> patrol,
        IReadOnlyList<MechaMoveTarget> targets, int k)
    {
        var best = -1;
        var bestCount = 0;
        var bestDist = 0f;
        foreach (var i in patrol)
        {
            if (i < 0 || i >= zones.Count)
                continue;
            var z = zones[i];
            var d = Flat(player, z.Center);
            if (d <= z.Radius * ZoneHereFraction)
                continue;
            var n = ZoneTargetCount(z, targets);
            if (n < Math.Max(1, k))
                continue;
            if (best < 0 || n > bestCount || (n == bestCount && d < bestDist))
            {
                best = i;
                bestCount = n;
                bestDist = d;
            }
        }
        return best;
    }

    /// <summary>換區差距的設定範圍；0＝關（只用換區門檻）。預設 4 由錄製回放選出（理由在 commit body）。</summary>
    public const int MinZoneLead = 0;
    public const int MaxZoneLead = 6;
    public const int DefaultZoneLead = 4;

    /// <summary>差距換區後，抵達目的地區這麼久內不再依差距換區（防來回跳）。</summary>
    public const long LeadHoldMs = 10_000;

    /// <summary>差距換區後這麼久還沒走進目的地區，就不再只打那一區。</summary>
    public const long LeadFocusMaxMs = 30_000;

    /// <summary>「目前區」：站在圈內的巡邏區（多個取圓心最近）；不在任何一區取最近的巡邏區；集合空回 -1。</summary>
    public static int CurrentPatrolZone(Vector3 player, IReadOnlyList<MechaMoveZone> zones, IReadOnlyList<int> patrol)
    {
        int inside = -1, nearest = -1;
        float insideD = float.PositiveInfinity, nearestD = float.PositiveInfinity;
        foreach (var i in patrol)
        {
            if (i < 0 || i >= zones.Count)
                continue;
            var d = Flat(player, zones[i].Center);
            if (d <= zones[i].Radius && d < insideD)
                (inside, insideD) = (i, d);
            if (d < nearestD)
                (nearest, nearestD) = (i, d);
        }
        return inside >= 0 ? inside : nearest;
    }

    /// <summary>差距換區這一刻能不能判：設定開著、沒有正在前往差距目的地、抵達後已過 <see cref="LeadHoldMs"/>。</summary>
    public static bool LeadSwitchAllowed(int lead, bool focusing, long msSinceLeadArrival)
        => lead > 0 && !focusing && msSinceLeadArrival >= LeadHoldMs;

    /// <summary>
    /// 差距換區：巡邏集合裡目前區 <paramref name="here"/> 以外、目標數 ≥ 目前區 + <paramref name="lead"/> 的區域取最多的（同數取近）；
    /// 站在圓心 <see cref="ZoneHereFraction"/> 半徑內的不選。<paramref name="lead"/> ≤0 或 <paramref name="here"/> 無效回 -1。
    /// </summary>
    public static int ChooseLeadZone(Vector3 player, IReadOnlyList<MechaMoveZone> zones, IReadOnlyList<int> patrol,
        IReadOnlyList<MechaMoveTarget> targets, int here, int lead)
    {
        if (lead <= 0 || here < 0 || here >= zones.Count)
            return -1;
        var need = ZoneTargetCount(zones[here], targets) + lead;
        var best = -1;
        var bestCount = 0;
        var bestDist = 0f;
        foreach (var i in patrol)
        {
            if (i < 0 || i >= zones.Count || i == here)
                continue;
            var z = zones[i];
            var d = Flat(player, z.Center);
            if (d <= z.Radius * ZoneHereFraction)
                continue;
            var n = ZoneTargetCount(z, targets);
            if (n < need)
                continue;
            if (best < 0 || n > bestCount || (n == bestCount && d < bestDist))
                (best, bestCount, bestDist) = (i, n, d);
        }
        return best;
    }

    /// <summary>只留落在區域 <paramref name="zone"/> 圈（加邊距）內的目標。</summary>
    public static IReadOnlyList<MechaMoveTarget> InZone(IReadOnlyList<MechaMoveTarget> targets, MechaMoveZone zone)
    {
        var kept = new List<MechaMoveTarget>(targets.Count);
        var r = zone.Radius + ZoneCountMargin;
        foreach (var t in targets)
        {
            if (Flat(zone.Center, t.Position) <= r)
                kept.Add(t);
        }
        return kept;
    }

    /// <summary>只留落在巡邏集合任一區域圈（加邊距）內的目標。</summary>
    public static IReadOnlyList<MechaMoveTarget> InPatrolZones(IReadOnlyList<MechaMoveTarget> targets,
        IReadOnlyList<MechaMoveZone> zones, IReadOnlyList<int> patrol)
    {
        var kept = new List<MechaMoveTarget>(targets.Count);
        foreach (var t in targets)
        {
            foreach (var i in patrol)
            {
                if (i >= 0 && i < zones.Count && Flat(zones[i].Center, t.Position) <= zones[i].Radius + ZoneCountMargin)
                {
                    kept.Add(t);
                    break;
                }
            }
        }
        return kept;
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
