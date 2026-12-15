using ICE.IPC;
using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約：協助員自動移動的狀態機，純邏輯（不碰 Svc、遊戲結構、IPC）；離線探針反射驅動。
//  - 每一輪吃一份 MechaMoveObs（純值），吐一個指令；真正送移動、停移動、印聊天欄的是 MechaMoveController。
//  - 判不出來一律往「不動、不放」倒：導航狀態問不到、速度不明、標記讀不到都不送移動；施放只在到站停妥時放行。
//  - 只會擋施放、不會製造施放：AllowCast 為 true 也還要 MechaAutoDecision 判「放」。
//  - 退回（Fallback）後本場不再移動，施放回到原本的自動施放規則。
//  - 遊戲轉向（Face 指令）只在 FaceAvailable 時規劃；連續 2 次呼叫後 300 ms 面向沒動＝本場改走路帶出（FaceBroken）。
//  - 巡邏只在開始時最近的 2～3 區；站位也只看這幾區裡的目標；換區要目的地看得到 ≥ 門檻個目標，沒有就原地等。
//  - 換區差距 D>0 時另有一條（或的關係）：別區 ≥ 目前區 + D 就換，目前區還有目標也會換；走進目的地前站位只看那一區，
//    抵達後 LeadHoldMs 內優先那一區、不再依差距換區。D=0 時行為與沒有這條完全相同。
//  - 順路繳交只在出發往「不是目前站著那一區」的巡邏區時判（GoZone）；失敗不退回，照原計畫去那一區、
//    那個探測器 DetourSkipMs 內不再順路交。繞路上限 0 時行為與沒有這條完全相同。

internal enum MechaMovePhase
{
    Off = 0,
    Plan = 1,
    Travel = 2,
    AtStand = 3,
    Rooted = 4,
    Deliver = 5,
    Yield = 6,
    Fallback = 7,
    Align = 8,
}

internal enum MechaMoveFallback
{
    None = 0,
    NavUnavailable = 1,
    TakenOver = 2,
    Stuck = 3,
    DeliverFailed = 4,
    NoMarkers = 5,
}

/// <summary>順路繳交為什麼放棄；<see cref="None"/>＝沒有。</summary>
internal enum MechaDetourFail
{
    None = 0,
    NoHandIn = 1,
    Timeout = 2,
    Route = 3,
}

internal enum MechaMoveCmdKind
{
    None = 0,
    Stop = 1,
    PathTo = 2,
    WalkTo = 3,
    Fallback = 4,
    Face = 5,
}

/// <summary>
/// 移動指令。WalkTo 帶 <paramref name="HasVia"/> 時先直走到 <paramref name="Via"/> 再直走到 <paramref name="Dest"/>（最後一段決定面向）；
/// Face＝請遊戲把角色轉向 <paramref name="Dest"/> 這個位置。
/// </summary>
internal readonly record struct MechaMoveCommand(MechaMoveCmdKind Kind, Vector3 Dest, float Range, bool HasVia = false, Vector3 Via = default)
{
    public static readonly MechaMoveCommand Nothing = new(MechaMoveCmdKind.None, default, 0f);
    public static readonly MechaMoveCommand StopOwn = new(MechaMoveCmdKind.Stop, default, 0f);
}

/// <summary>一輪的全部輸入。全部是純值；未設定的欄位維持預設＝最保守的一邊。</summary>
internal sealed class MechaMoveObs
{
    public long Now { get; init; }
    public Vector3 Position { get; init; }
    public float Rotation { get; init; }

    /// <summary>讀取、過場、對話、詠唱中。</summary>
    public bool Busy { get; init; } = true;
    public bool Mounted { get; init; }

    /// <summary>這一輪讀到使用者按著移動鍵／搖桿／滑鼠左右鍵（含放開後的短暫記憶）。</summary>
    public bool ManualInput { get; init; }

    /// <summary>水平速度（m/s）；NaN＝不知道。</summary>
    public float Speed { get; init; } = float.NaN;

    /// <summary>上一次自己施放（自動或手動）的時刻；0＝沒有。</summary>
    public long LastOwnCastTick { get; init; }

    public int Pers { get; init; } = -1;
    public int PersMax { get; init; } = -1;

    /// <summary>事件進度比例；NaN＝不知道。只印進 log，不影響任何決策。</summary>
    public float Progress { get; init; } = float.NaN;

    /// <summary>技能冷卻剩餘（秒）；NaN＝不知道。</summary>
    public float CooldownRemaining { get; init; } = float.NaN;

    public MechaAutoShape Shape { get; init; }
    public IReadOnlyList<MechaMoveTarget> Targets { get; init; } = [];
    public IReadOnlyList<MechaMoveZone> Zones { get; init; } = [];
    public IReadOnlyList<Vector3> Probes { get; init; } = [];
    public int MinTargets { get; init; } = MechaAutoDecision.DefaultMovingMinTargets;

    /// <summary>巡邏集合的區域數（開始時離自己最近的幾個）。</summary>
    public int PatrolZones { get; init; } = MechaMovePlanner.DefaultPatrolZones;

    /// <summary>換區門檻設定；≤0＝跟 <see cref="MinTargets"/> 相同。</summary>
    public int ZoneMinTargets { get; init; } = MechaMovePlanner.DefaultZoneTargets;

    /// <summary>換區差距：別區看得到的目標 ≥ 目前區 + 這個數就換過去；≤0＝關。</summary>
    public int ZoneLead { get; init; } = MechaMovePlanner.DefaultZoneLead;

    /// <summary>換區途中順路繳交的繞路上限（公尺）；≤0＝關。</summary>
    public int DetourMeters { get; init; } = MechaMovePlanner.DefaultDetourMeters;

    /// <summary>順路繳交的最低 pers（以 20 為基準）。</summary>
    public int DetourMinPers { get; init; } = MechaMovePlanner.DetourMinPers;
    public MechaNavState Nav { get; init; }

    /// <summary>這一輪遊戲轉向的前置檢查全部成立（設定開著、函式解得到、遊戲設定本來就是開）。</summary>
    public bool FaceAvailable { get; init; }
}

internal sealed class MechaMoveMachine(Action<string> log)
{
    public const long RootMs = 2600;
    public const long ResumeQuietMs = 1500;
    public const float ManualSpeed = 1.5f;
    public const float StillSpeed = 1.0f;
    public const long ManualSpeedConfirmMs = 500;

    /// <summary>自己的路線停下後這麼久內的速度還是慣性，不算使用者在動。</summary>
    public const long OwnMotionSettleMs = 800;

    public const float DeliverReach = 3f;
    public const float DeliverPathRange = 2f;
    public const long DeliverWaitMs = 3000;

    public const float ApproachRange = 0.3f;
    public const float ApproachReach = 1.0f;
    public const float StandRange = 0.5f;
    public const float StandReach = 1.0f;
    public const float ZoneRange = 2f;
    public const float ZoneReach = 4f;

    public const long SendGraceMs = 300;
    public const long ComputeTimeoutMs = 8000;
    public const long StallMs = 3000;
    public const float StallProgress = 0.5f;
    public const int StuckLimit = 3;
    public const long NavGraceMs = 3000;
    public const long TakeoverConfirmMs = 300;
    public const long MarkersGraceMs = 5000;
    public const long ReplanMs = 500;
    public const long StandSlackMs = 1500;

    /// <summary>到站沒放之後，這麼久內不再選離那個站位這麼近的站位（免得原地來回）。</summary>
    public const long AvoidStandMs = 8000;
    public const float AvoidStandRadius = 1.5f;

    /// <summary>遊戲轉向：面向差這麼小算對齊，對齊後再等這麼久才放（讓伺服器收到新面向）。</summary>
    public const float AlignToleranceDeg = 3f;
    public const long AlignSettleMs = 150;

    /// <summary>呼叫後這麼久面向變化不到 <see cref="AlignMovedDeg"/>＝函式無效，本場改走路帶出。</summary>
    public const long AlignNoMoveMs = 300;
    public const float AlignMovedDeg = 1f;

    /// <summary>有在轉但這麼久還沒對齊：這個站位改走路帶出（不算函式無效）。</summary>
    public const long AlignTimeoutMs = 1500;
    public const float FacePointDistance = 10f;

    /// <summary>連續這麼多次「呼叫後面向沒動」才判本場遊戲轉向無效（單次可能是伺服器延遲）。</summary>
    public const int FaceNoMoveLimit = 2;

    /// <summary>巡邏集合的區域中心和這一輪讀到的區域中心差這麼多以內算同一區。</summary>
    public const float PatrolMatchTolerance = 1f;

    /// <summary>順路繳交從出發起這麼久還沒交到就放棄；失敗過的探測器這麼久內不再順路交。</summary>
    public const long DetourTimeoutMs = 15_000;
    public const long DetourSkipMs = 60_000;

    private enum GoalKind { None, Stand, Zone }

    public MechaMovePhase Phase { get; private set; }
    public MechaMoveFallback FallbackReason { get; private set; }

    /// <summary>行進中的目標是區域（巡區域）而不是站位。</summary>
    public bool PatrollingZone => goal == GoalKind.Zone;

    public int Deliveries { get; private set; }
    public int Delivered { get; private set; }
    public int Yields { get; private set; }
    public int Fallbacks { get; private set; }
    public int StuckTotal { get; private set; }
    public int Arrivals { get; private set; }
    public float WalkMeters { get; private set; }
    public int CurrentThreshold { get; private set; } = 1;

    /// <summary>從一個巡邏區走去另一個巡邏區的次數（開場第一趟、繳交後回來不算）。</summary>
    public int ZoneSwitches { get; private set; }

    /// <summary>其中由換區差距觸發的次數。</summary>
    public int LeadSwitches { get; private set; }

    /// <summary>換區途中順路繳交成功的次數與個數（也算進 Deliveries／Delivered）、放棄的次數。</summary>
    public int DetourDeliveries { get; private set; }
    public int DetourDelivered { get; private set; }
    public int DetourFailures { get; private set; }

    /// <summary>正在順路繳交（Deliver 階段裡的那一種）。</summary>
    public bool Detouring => detourActive && Phase == MechaMovePhase.Deliver;

    /// <summary>遊戲轉向這一場判定無效（呼叫後面向沒動），之後一律走路帶出。</summary>
    public bool FaceBroken { get; private set; }
    public int Aligns { get; private set; }

    /// <summary>最近一次到站停妥時面向怎麼來的（log 與 5 秒驗證對照用）；空字串＝還沒到站過。</summary>
    public string LastFaceMode { get; private set; } = "";

    private GoalKind goal;
    private bool standFace;
    private long alignStartAt;
    private long alignedAt;
    private float alignRotStart;
    private float alignDiffStart;
    private string? alignRejected;
    private MechaMoveStand stand;

    /// <summary>選這個站位時的門檻：門檻之後回升（剛找到合格站位）也照這個放，免得一到站就放棄。</summary>
    private int standK = 1;
    private int zoneIndex = -1;
    private int leg;
    private Vector3 legTarget;
    private float legStraightSec;
    private long legStartAt;
    private long lastSendAt;
    private float bestLegDist;
    private long stallAt;
    private long lastPlanAt;
    private long lastSwitchAt;
    private long lastGoodAt;
    private long atStandAt;
    private long rootedAt;
    private int stuck;

    private long navBadSince;
    private long takeoverSince;
    private long noMarkersSince;
    private long lastOwnMotionAt;
    private long movingSince;
    private long quietSince;
    private long yieldStartAt;

    private int deliverPersBefore;
    private long deliverStartAt;
    private long deliverArrivedAt;

    private Vector3 avoidStand;
    private long avoidUntil;
    private long[] zoneVisited = [];
    private Vector3? lastPos;

    private readonly List<Vector3> patrol = [];
    private int[] patrolIdx = [];
    private bool waitLogged;
    private int faceNoMove;

    /// <summary>差距換區的目的地（patrol 清單的位置，不是區域索引）；-1＝沒有。</summary>
    private int leadSlot = -1;
    private long leadAt;

    /// <summary>抵達差距目的地（或放棄前往）的時刻；0＝還沒有，不擋差距換區。</summary>
    private long leadArrivedAt;

    private bool detourActive;
    private Vector3 detourProbe;
    private Vector3 detourDest;
    private float detourMeters;
    private MechaDetourFail detourNotice;
    private readonly List<(Vector3 Probe, long Until)> detourSkips = [];

    public void Begin(long now)
    {
        Phase = MechaMovePhase.Plan;
        FallbackReason = MechaMoveFallback.None;
        Deliveries = Delivered = Yields = Fallbacks = StuckTotal = Arrivals = 0;
        WalkMeters = 0f;
        goal = GoalKind.None;
        zoneIndex = -1;
        stuck = 0;
        navBadSince = takeoverSince = noMarkersSince = movingSince = quietSince = 0;
        lastOwnMotionAt = now;
        lastGoodAt = now;
        lastPlanAt = lastSwitchAt = avoidUntil = 0;
        zoneVisited = [];
        lastPos = null;
        patrol.Clear();
        patrolIdx = [];
        ZoneSwitches = LeadSwitches = 0;
        DetourDeliveries = DetourDelivered = DetourFailures = 0;
        detourActive = false;
        detourNotice = MechaDetourFail.None;
        detourSkips.Clear();
        leadSlot = -1;
        leadAt = leadArrivedAt = 0;
        waitLogged = false;
        faceNoMove = 0;
        FaceBroken = false;
        Aligns = 0;
        LastFaceMode = "";
        standFace = false;
        alignRejected = null;
    }

    public void End() => Phase = MechaMovePhase.Off;

    /// <summary>上一次順路繳交放棄的原因（取了就清掉）；Controller 據此在聊天欄提示。</summary>
    public MechaDetourFail TakeDetourNotice()
    {
        var n = detourNotice;
        detourNotice = MechaDetourFail.None;
        return n;
    }

    /// <summary>Controller 執行 Face 指令時前置檢查沒過（沒有呼叫遊戲函式）：這個站位改走路帶出。</summary>
    public void NoteFaceRejected(string why)
    {
        if (Phase == MechaMovePhase.Align)
            alignRejected = why;
    }

    /// <summary>移動模式下的施放閘門：只在到站停妥、窄形狀內 ≥ 目前門檻時放行。關閉或退回後不擋。</summary>
    public bool AllowCast(int narrowPersonal)
        => Phase switch
        {
            MechaMovePhase.Off or MechaMovePhase.Fallback => true,
            MechaMovePhase.AtStand => narrowPersonal >= standK,
            _ => false,
        };

    /// <summary>MechaAutoCast 真的送出施放之後呼叫。</summary>
    public void NoteCast(long now)
    {
        if (Phase == MechaMovePhase.AtStand)
        {
            Phase = MechaMovePhase.Rooted;
            rootedAt = now;
        }
    }

    /// <summary>送移動的結果（Controller 執行 PathTo／WalkTo 之後回報）。</summary>
    public MechaMoveCommand NoteSendResult(bool ok, string error, long now)
    {
        if (ok || Phase is MechaMovePhase.Off or MechaMovePhase.Fallback)
            return MechaMoveCommand.Nothing;
        return Failure($"送出移動失敗：{error}", now);
    }

    public MechaMoveCommand Step(MechaMoveObs o)
    {
        if (Phase is MechaMovePhase.Off or MechaMovePhase.Fallback)
            return MechaMoveCommand.Nothing;

        var now = o.Now;
        var ownActive = o.Nav.Ok && (o.Nav.OwnedRunning || o.Nav.OwnedComputing);
        TrackWalk(o, ownActive);
        if (ownActive)
            lastOwnMotionAt = now;

        // ---- 導航可用性 ----
        if (!o.Nav.Ok || !o.Nav.Ready)
        {
            navBadSince = navBadSince == 0 ? now : navBadSince;
            if (now - navBadSince >= NavGraceMs)
                return EnterFallback(MechaMoveFallback.NavUnavailable,
                    o.Nav.Ok ? "導航網格沒好" : $"問不到 vnavmesh（{o.Nav.Error}）");
            return MechaMoveCommand.Nothing;
        }
        navBadSince = 0;

        if ((o.Nav.AnyRunning && !o.Nav.OwnedRunning) || (o.Nav.AnyComputing && !o.Nav.OwnedComputing))
        {
            takeoverSince = takeoverSince == 0 ? now : takeoverSince;
            if (now - takeoverSince >= TakeoverConfirmMs)
                return EnterFallback(MechaMoveFallback.TakenOver,
                    o.Nav.AnyRunning && !o.Nav.OwnedRunning ? "vnavmesh 正在走別人送的路線" : "vnavmesh 正在替別人算路");
            return MechaMoveCommand.Nothing;
        }
        takeoverSince = 0;

        if (o.Zones.Count == 0 || o.Probes.Count == 0)
        {
            noMarkersSince = noMarkersSince == 0 ? now : noMarkersSince;
            if (now - noMarkersSince >= MarkersGraceMs)
                return EnterFallback(MechaMoveFallback.NoMarkers, $"區域 {o.Zones.Count} 個、探測器 {o.Probes.Count} 個");
            return ownActive ? MechaMoveCommand.StopOwn : MechaMoveCommand.Nothing;
        }
        noMarkersSince = 0;
        TrackZones(o);
        UpdatePatrol(o);

        // ---- 讓位 ----
        var cause = ManualCause(o, ownActive);
        if (Phase != MechaMovePhase.Yield && cause != null)
        {
            log($"讓位開始：原因={cause}；讓位前狀態={Phase}；pers={o.Pers}/{o.PersMax}");
            Phase = MechaMovePhase.Yield;
            Yields++;
            yieldStartAt = now;
            quietSince = 0;
            ClearGoal();
            leadSlot = -1;
            detourActive = false;
            return ownActive ? MechaMoveCommand.StopOwn : MechaMoveCommand.Nothing;
        }
        if (Phase == MechaMovePhase.Yield)
        {
            if (cause != null || !(o.Speed < StillSpeed))
            {
                quietSince = 0;
                return ownActive ? MechaMoveCommand.StopOwn : MechaMoveCommand.Nothing;
            }
            quietSince = quietSince == 0 ? now : quietSince;
            if (now - quietSince < ResumeQuietMs)
                return MechaMoveCommand.Nothing;
            log($"接續：讓位 {(now - yieldStartAt) / 1000f:F1} 秒；停手 {ResumeQuietMs / 1000f:F1} 秒，從目前位置重新規劃");
            Phase = MechaMovePhase.Plan;
            lastPlanAt = 0;
            ReselectAfterYield(o);
        }

        // ---- 定身（自動或手動施放後）----
        if (o.LastOwnCastTick != 0 && now - o.LastOwnCastTick < RootMs)
        {
            if (Phase is MechaMovePhase.AtStand or MechaMovePhase.Align)
            {
                Phase = MechaMovePhase.Rooted;
                rootedAt = o.LastOwnCastTick;
            }
            return MechaMoveCommand.Nothing;
        }
        if (Phase == MechaMovePhase.Rooted)
        {
            if (now - rootedAt < RootMs)
                return MechaMoveCommand.Nothing;
            Phase = MechaMovePhase.Plan;
            ClearGoal();
            lastPlanAt = 0;
        }

        // ---- 繳交 ----
        var probe = MechaMovePlanner.NearestProbe(o.Position, o.Probes, out var probeDist);
        if (Phase == MechaMovePhase.Deliver)
            return StepDeliver(o, probe, probeDist, ownActive);
        var why = MechaMovePlanner.ShouldDeliver(o.Pers, o.PersMax, probeDist);
        if (why != MechaDeliverWhy.None && probe >= 0)
            return BeginDeliver(o, o.Probes[probe], probeDist, why, ownActive);

        return StepHunt(o, ownActive);
    }

    // ────────────────────────────────────────────────────────────────────
    //  巡區域／站位
    // ────────────────────────────────────────────────────────────────────

    private MechaMoveCommand StepHunt(MechaMoveObs o, bool ownActive)
    {
        var now = o.Now;
        var targets = MechaMovePlanner.InPatrolZones(o.Targets, o.Zones, patrolIdx);
        UpdateLead(o, targets);
        CurrentThreshold = MechaMovePlanner.Threshold(o.MinTargets, now - lastGoodAt);
        var cd = float.IsFinite(o.CooldownRemaining) ? MathF.Max(0f, o.CooldownRemaining) : 0f;

        switch (Phase)
        {
            case MechaMovePhase.Align:
                return StepAlign(o);

            case MechaMovePhase.AtStand:
            {
                var stillThere = MechaMovePlanner.HitCount(MechaMovePlanner.PlanningShape(o.Shape), stand.Position, stand.Heading, targets);
                if (stillThere >= standK && now - atStandAt < (long)(cd * 1000f) + StandSlackMs)
                    return MechaMoveCommand.Nothing;
                var facing = MechaMovePlanner.HitCount(o.Shape, o.Position, o.Rotation, targets);
                log($"到站沒放，重新規劃：計畫面向內剩 {stillThere} 個、實際面向內 {facing} 個（門檻 {standK}）；等了 {now - atStandAt} ms");
                avoidStand = stand.Position;
                avoidUntil = now + AvoidStandMs;
                Phase = MechaMovePhase.Plan;
                ClearGoal();
                lastPlanAt = 0;
                return PlanNow(o, targets, cd);
            }

            case MechaMovePhase.Travel:
            {
                if (StepLeg(o, ownActive) is { } legCmd)
                    return legCmd;
                if (Phase != MechaMovePhase.Travel)
                    return Phase == MechaMovePhase.Plan ? PlanNow(o, targets, cd) : MechaMoveCommand.Nothing;
                if (now - lastPlanAt < ReplanMs)
                    return MechaMoveCommand.Nothing;
                lastPlanAt = now;

                var best = Pick(o, targets, cd);
                var current = 0f;
                if (goal == GoalKind.Stand)
                {
                    var hits = MechaMovePlanner.HitCount(MechaMovePlanner.PlanningShape(o.Shape), stand.Position, stand.Heading, targets);
                    if (hits >= standK)
                        current = MechaMovePlanner.Score(hits, MechaMovePlanner.Flat(o.Position, stand.Position) / MechaMovePlanner.WalkSpeed, cd);
                }
                if (best is { } b && MechaMovePlanner.ShouldSwitch(current, b.Score, now - lastSwitchAt))
                {
                    lastGoodAt = now;
                    return SetStand(o, b, current > 0f ? "換更好的站位" : (goal == GoalKind.Zone ? "巡區域途中找到" : "原站位已不合格"));
                }
                if (goal == GoalKind.Stand && current <= 0f)
                {
                    Phase = MechaMovePhase.Plan;
                    ClearGoal();
                    return PlanNow(o, targets, cd);
                }
                return MechaMoveCommand.Nothing;
            }

            default:
                if (now - lastPlanAt < ReplanMs)
                    return MechaMoveCommand.Nothing;
                return PlanNow(o, targets, cd);
        }
    }

    private MechaMoveCommand PlanNow(MechaMoveObs o, IReadOnlyList<MechaMoveTarget> targets, float cd)
    {
        var now = o.Now;
        lastPlanAt = now;
        var lead = Math.Max(0, o.ZoneLead);
        if (MechaMovePlanner.LeadSwitchAllowed(lead, LeadFocusing, leadArrivedAt == 0 ? long.MaxValue : now - leadArrivedAt))
        {
            var from = MechaMovePlanner.CurrentPatrolZone(o.Position, o.Zones, patrolIdx);
            var dest = MechaMovePlanner.ChooseLeadZone(o.Position, o.Zones, patrolIdx, targets, from, lead);
            if (dest >= 0)
                return LeadSwitch(o, targets, from, dest, lead);
        }

        var best = Pick(o, targets, cd);
        if (best is { } b)
        {
            lastGoodAt = now;
            return SetStand(o, b, "規劃");
        }
        if (LeadFocusing)
        {
            waitLogged = false;
            goal = GoalKind.Zone;
            zoneIndex = patrolIdx[leadSlot];
            var fz = o.Zones[zoneIndex];
            log($"計畫：巡區域 #{zoneIndex}（前往差距換區的目的地，那區暫時沒有合格站位）；距離 {MechaMovePlanner.Flat(o.Position, fz.Center):F1}m；"
                + $"那區看得到 {MechaMovePlanner.ZoneTargetCount(fz, targets)} 個；站位門檻 {CurrentThreshold}；pers={o.Pers}/{o.PersMax}；進度={ProgressText(o.Progress)}");
            return GoZone(o, zoneIndex);
        }

        var k = MechaMovePlanner.ZoneThreshold(o.ZoneMinTargets, o.MinTargets);
        var zone = MechaMovePlanner.ChoosePatrolZone(o.Position, o.Zones, patrolIdx, targets, k);
        var here = ZoneHere(o);
        string why;
        if (zone >= 0)
        {
            why = here >= 0 ? "換區（門檻）" : "回巡邏區";
            if (here >= 0)
                ZoneSwitches++;
        }
        else
        {
            // 巡邏區都不到門檻：留在目前（或最近）的巡邏區，離圓心太遠才走回圓心。
            zone = here >= 0 ? here : NearestPatrolZone(o.Position, o.Zones);
            if (zone < 0 || MechaMovePlanner.Flat(o.Position, o.Zones[zone].Center) <= o.Zones[zone].Radius * MechaMovePlanner.ZoneHereFraction)
            {
                Phase = MechaMovePhase.Plan;
                if (!waitLogged)
                {
                    waitLogged = true;
                    log($"等：巡邏區都不到換區門檻 {k}{(lead > 0 ? $"、也沒有一區比目前區多 {lead} 個以上" : "")}（各區看得到的目標 {PatrolCounts(o, targets)}）；站位門檻 {CurrentThreshold}；pers={o.Pers}/{o.PersMax}；進度={ProgressText(o.Progress)}");
                }
                return MechaMoveCommand.Nothing;
            }
            why = here >= 0 ? "回區域中心等" : "先到最近的巡邏區等";
        }
        waitLogged = false;
        goal = GoalKind.Zone;
        zoneIndex = zone;
        var z = o.Zones[zone];
        log($"計畫：巡區域 #{zone}（{why}；半徑 {z.Radius:F0}m）；距離 {MechaMovePlanner.Flat(o.Position, z.Center):F1}m；"
            + $"那區看得到 {MechaMovePlanner.ZoneTargetCount(z, targets)} 個（換區門檻 {k}）；站位門檻 {CurrentThreshold}；"
            + $"可見目標 {targets.Count}；pers={o.Pers}/{o.PersMax}；進度={ProgressText(o.Progress)}");
        return GoZone(o, zone);
    }

    // ────────────────────────────────────────────────────────────────────
    //  換區差距（D>0 才會有 leadSlot）
    // ────────────────────────────────────────────────────────────────────

    /// <summary>已決定差距換區、還沒走進目的地區。</summary>
    private bool LeadFocusing => leadSlot >= 0 && leadArrivedAt < leadAt;

    private MechaMoveCommand LeadSwitch(MechaMoveObs o, IReadOnlyList<MechaMoveTarget> targets, int from, int dest, int lead)
    {
        var now = o.Now;
        var z = o.Zones[dest];
        ZoneSwitches++;
        LeadSwitches++;
        leadSlot = Array.IndexOf(patrolIdx, dest);
        leadAt = now;
        waitLogged = false;
        goal = GoalKind.Zone;
        zoneIndex = dest;
        log($"換區（差距）：#{dest} 有 {MechaMovePlanner.ZoneTargetCount(z, targets)} 個、目前 #{from} 有 {MechaMovePlanner.ZoneTargetCount(o.Zones[from], targets)} 個（差距門檻 {lead}）；"
            + $"距離 {MechaMovePlanner.Flat(o.Position, z.Center):F1}m；走進那區前站位只看那一區；pers={o.Pers}/{o.PersMax}；進度={ProgressText(o.Progress)}");
        return GoZone(o, dest);
    }

    /// <summary>走進差距目的地區（或前往逾時）就開始計抵達後的保持期；保持期過了清掉。</summary>
    private void UpdateLead(MechaMoveObs o, IReadOnlyList<MechaMoveTarget> targets)
    {
        if (leadSlot < 0)
            return;
        var now = o.Now;
        if (!LeadFocusing)
        {
            if (now - leadArrivedAt >= MechaMovePlanner.LeadHoldMs)
                leadSlot = -1;
            return;
        }
        var i = patrolIdx[leadSlot];
        var z = o.Zones[i];
        if (MechaMovePlanner.Flat(o.Position, z.Center) <= z.Radius)
        {
            leadArrivedAt = now;
            log($"換區抵達：#{i}；用時 {now - leadAt} ms；那區看得到 {MechaMovePlanner.ZoneTargetCount(z, targets)} 個；"
                + $"{MechaMovePlanner.LeadHoldMs / 1000} 秒內優先打這一區、不再依差距換區");
        }
        else if (now - leadAt >= MechaMovePlanner.LeadFocusMaxMs)
        {
            leadArrivedAt = now;
            leadSlot = -1;
            log($"換區（差距）：{MechaMovePlanner.LeadFocusMaxMs / 1000} 秒還沒走進 #{i}（離圓心 {MechaMovePlanner.Flat(o.Position, z.Center):F0}m），改回看全部巡邏區");
        }
    }

    /// <summary>站位：差距目的地區優先（走進去之前只看那一區）；沒有差距換區時就是 <see cref="Best"/>。</summary>
    private MechaMoveStand? Pick(MechaMoveObs o, IReadOnlyList<MechaMoveTarget> targets, float cd)
    {
        if (leadSlot < 0)
            return Best(o, targets, cd);
        var only = Best(o, MechaMovePlanner.InZone(targets, o.Zones[patrolIdx[leadSlot]]), cd);
        return only is not null || LeadFocusing ? only : Best(o, targets, cd);
    }

    // ────────────────────────────────────────────────────────────────────
    //  巡邏集合（開始時最近的幾區，同一場固定；讓位後停手位置離別區更近才重選）
    // ────────────────────────────────────────────────────────────────────

    private void UpdatePatrol(MechaMoveObs o)
    {
        if (patrol.Count > 0)
        {
            var idx = new int[patrol.Count];
            var ok = true;
            for (var p = 0; p < patrol.Count && ok; p++)
            {
                idx[p] = -1;
                for (var i = 0; i < o.Zones.Count; i++)
                {
                    if (MechaMovePlanner.Flat(o.Zones[i].Center, patrol[p]) <= PatrolMatchTolerance)
                    {
                        idx[p] = i;
                        break;
                    }
                }
                ok = idx[p] >= 0;
            }
            if (ok)
            {
                patrolIdx = idx;
                return;
            }
            log("巡邏集合：有一區從地圖標記消失，以目前位置重選");
        }
        PickPatrol(o, patrol.Count == 0 ? "開始" : "標記變動");
    }

    private void PickPatrol(MechaMoveObs o, string why)
    {
        var n = Math.Clamp(o.PatrolZones, MechaMovePlanner.MinPatrolZones, MechaMovePlanner.MaxPatrolZones);
        patrolIdx = MechaMovePlanner.NearestZones(o.Position, o.Zones, n);
        leadSlot = -1;
        patrol.Clear();
        foreach (var i in patrolIdx)
            patrol.Add(o.Zones[i].Center);
        log($"巡邏集合（{why}）：{string.Join("、", patrolIdx.Select(i => $"#{i} {MechaMovePlanner.Flat(o.Position, o.Zones[i].Center):F0}m"))}"
            + $"（全部 {o.Zones.Count} 區，取最近 {n} 區）");
    }

    private void ReselectAfterYield(MechaMoveObs o)
    {
        if (patrolIdx.Length == 0 || o.Zones.Count <= patrolIdx.Length)
            return;
        var inSet = float.PositiveInfinity;
        var other = float.PositiveInfinity;
        for (var i = 0; i < o.Zones.Count; i++)
        {
            var d = MechaMovePlanner.Flat(o.Position, o.Zones[i].Center);
            if (Array.IndexOf(patrolIdx, i) >= 0)
                inSet = MathF.Min(inSet, d);
            else
                other = MathF.Min(other, d);
        }
        if (other < inSet)
            PickPatrol(o, $"讓位後停手處離集合外的區域較近（{other:F0}m < {inSet:F0}m）");
    }

    /// <summary>自己站在哪個巡邏區的圈內（最近的那個）；不在任何一個回 -1。</summary>
    private int ZoneHere(MechaMoveObs o)
    {
        var best = -1;
        var bestD = float.PositiveInfinity;
        foreach (var i in patrolIdx)
        {
            var d = MechaMovePlanner.Flat(o.Position, o.Zones[i].Center);
            if (d <= o.Zones[i].Radius && d < bestD)
                (best, bestD) = (i, d);
        }
        return best;
    }

    private int NearestPatrolZone(Vector3 pos, IReadOnlyList<MechaMoveZone> zones)
    {
        var best = -1;
        var bestD = float.PositiveInfinity;
        foreach (var i in patrolIdx)
        {
            var d = MechaMovePlanner.Flat(pos, zones[i].Center);
            if (d < bestD)
                (best, bestD) = (i, d);
        }
        return best;
    }

    private string PatrolCounts(MechaMoveObs o, IReadOnlyList<MechaMoveTarget> targets)
        => string.Join("、", patrolIdx.Select(i => $"#{i}:{MechaMovePlanner.ZoneTargetCount(o.Zones[i], targets)}"));

    /// <summary>遊戲轉向可用時扇形面向可任意（BestStandAnyHeading）；否則面向只能朝錨點（走路帶出）。</summary>
    private MechaMoveStand? Best(MechaMoveObs o, IReadOnlyList<MechaMoveTarget> targets, float cd)
        => o.FaceAvailable && !FaceBroken
            ? MechaMovePlanner.BestStandAnyHeading(o.Shape, o.Position, targets, CurrentThreshold, cd,
                avoidStand, o.Now < avoidUntil ? AvoidStandRadius : 0f)
            : MechaMovePlanner.BestStand(o.Shape, o.Position, targets, CurrentThreshold, cd,
                avoidStand, o.Now < avoidUntil ? AvoidStandRadius : 0f);

    private MechaMoveCommand SetStand(MechaMoveObs o, MechaMoveStand b, string why)
    {
        goal = GoalKind.Stand;
        stand = b;
        standK = CurrentThreshold;
        lastSwitchAt = o.Now;
        log($"計畫（{why}）：站位；距離 {MechaMovePlanner.Flat(o.Position, b.Position):F1}m；預期命中 {b.Hits}；門檻 {CurrentThreshold}；"
            + $"分數 {b.Score:F2}；pers={o.Pers}/{o.PersMax}；進度={ProgressText(o.Progress)}");

        var facing = MechaMovePlanner.NeedsFacing(o.Shape);
        standFace = facing && o.FaceAvailable && !FaceBroken;
        if (!facing || standFace)
        {
            leg = 1;
            return Send(o, MechaMoveCmdKind.PathTo, b.Position, StandRange, true);
        }
        var approach = MechaMovePlanner.ApproachPoint(b.Position, b.Heading);
        if (MechaMovePlanner.Flat(o.Position, approach) <= ApproachReach)
            return FinalWalk(o, true);
        leg = 0;
        return Send(o, MechaMoveCmdKind.PathTo, approach, ApproachRange, true);
    }

    /// <summary>扇形站位的最後一段：離起步點還有一點距離就先直走回起步點，最後一段一定是「起步點→站位」的方向。</summary>
    private MechaMoveCommand FinalWalk(MechaMoveObs o, bool newTrip)
    {
        leg = 1;
        standFace = false;
        var approach = MechaMovePlanner.ApproachPoint(stand.Position, stand.Heading);
        Vector3? via = MechaMovePlanner.Flat(o.Position, approach) > ApproachRange ? approach : null;
        return Send(o, MechaMoveCmdKind.WalkTo, stand.Position, 0f, newTrip, via);
    }

    /// <param name="newTrip">新的一趟（不是扇形站位的最後一小段）：重設到站用時的起點。</param>
    private MechaMoveCommand Send(MechaMoveObs o, MechaMoveCmdKind kind, Vector3 dest, float range, bool newTrip, Vector3? via = null)
    {
        var now = o.Now;
        if (Phase != MechaMovePhase.Deliver)
            Phase = MechaMovePhase.Travel;
        if (newTrip)
        {
            legStartAt = now;
            legStraightSec = MechaMovePlanner.Flat(o.Position, goal == GoalKind.Stand ? stand.Position : dest) / MechaMovePlanner.WalkSpeed;
        }
        legTarget = dest;
        lastSendAt = now;
        bestLegDist = MechaMovePlanner.Flat(o.Position, dest);
        stallAt = now;
        lastOwnMotionAt = now;
        return new MechaMoveCommand(kind, dest, range, via.HasValue, via ?? default);
    }

    /// <summary>行進中的一段：到了、沒進展、算路逾時。回 null＝照走。</summary>
    private MechaMoveCommand? StepLeg(MechaMoveObs o, bool ownActive)
    {
        var now = o.Now;
        var d = MechaMovePlanner.Flat(o.Position, legTarget);
        if (ownActive)
        {
            if (!o.Nav.OwnedRunning && now - lastSendAt > ComputeTimeoutMs)
                return Failure($"算路超過 {ComputeTimeoutMs / 1000} 秒", now);
            if (d < bestLegDist - StallProgress)
            {
                bestLegDist = d;
                stallAt = now;
            }
            else if (o.Nav.OwnedRunning && now - stallAt > StallMs)
            {
                return Failure($"{StallMs / 1000} 秒沒有進展（離點 {d:F1}m）", now);
            }
            return null;
        }
        if (now - lastSendAt < SendGraceMs)
            return null;

        if (goal == GoalKind.Zone)
        {
            if (d > ZoneReach)
                return Failure($"路線結束但離區域中心還有 {d:F1}m", now);
            if (zoneIndex >= 0 && zoneIndex < zoneVisited.Length)
                zoneVisited[zoneIndex] = now;
            stuck = 0;
            Phase = MechaMovePhase.Plan;
            ClearGoal();
            lastPlanAt = 0;
            return null;
        }

        if (goal == GoalKind.Stand && leg == 0)
        {
            if (d > ApproachReach)
                return Failure($"路線結束但離起步點還有 {d:F1}m", now);
            return FinalWalk(o, false);
        }

        if (goal == GoalKind.Stand)
        {
            if (d > StandReach)
                return Failure($"路線結束但離站位還有 {d:F1}m", now);
            stuck = 0;
            Arrivals++;
            Phase = MechaMovePhase.AtStand;
            atStandAt = now;
            var used = now - legStartAt;
            var ratio = legStraightSec > 0.05f ? used / 1000f / legStraightSec : float.NaN;
            log($"到站：用時 {used} ms；對直線估計比值 {(float.IsFinite(ratio) ? ratio.ToString("F2") : "-")}；"
                + $"面向差 {(MechaMovePlanner.NeedsFacing(o.Shape) ? MechaMovePlanner.HeadingDiffDeg(o.Rotation, stand.Heading).ToString("F0") + "°" : "-（圓形）")}；"
                + $"離站位 {d:F2}m；實際面向內 {MechaMovePlanner.HitCount(o.Shape, o.Position, o.Rotation, o.Targets)} 個；"
                + $"轉向={(!MechaMovePlanner.NeedsFacing(o.Shape) ? "不必（圓形）" : standFace ? "接著用遊戲函式" : "走路帶出")}");
            if (!MechaMovePlanner.NeedsFacing(o.Shape))
            {
                LastFaceMode = "圓形不必轉";
                return null;
            }
            if (standFace)
                return BeginAlign(o);
            LastFaceMode = "走路帶出";
            return null;
        }

        Phase = MechaMovePhase.Plan;
        return null;
    }

    // ────────────────────────────────────────────────────────────────────
    //  遊戲轉向（只在 FaceAvailable 時規劃；任何不成立都改走路帶出）
    // ────────────────────────────────────────────────────────────────────

    /// <summary>扇形站位到站後：已經對齊就不呼叫；否則送 Face，等對齊再進 AtStand。</summary>
    private MechaMoveCommand BeginAlign(MechaMoveObs o)
    {
        var diff = MechaMovePlanner.HeadingDiffDeg(o.Rotation, stand.Heading);
        if (diff <= AlignToleranceDeg)
        {
            LastFaceMode = "不必轉";
            log($"轉向：方式=不必轉；面向差 {diff:F1}°");
            return MechaMoveCommand.Nothing;
        }
        if (!o.FaceAvailable)
        {
            log($"轉向：方式=走路（遊戲轉向此刻不可用），這個站位改走路帶出；面向差 {diff:F0}°");
            return FinalWalk(o, false);
        }
        Phase = MechaMovePhase.Align;
        Aligns++;
        alignStartAt = o.Now;
        alignedAt = 0;
        alignRotStart = o.Rotation;
        alignDiffStart = diff;
        alignRejected = null;
        return new MechaMoveCommand(MechaMoveCmdKind.Face, MechaMovePlanner.FacePoint(o.Position, stand.Heading, FacePointDistance), 0f);
    }

    private MechaMoveCommand StepAlign(MechaMoveObs o)
    {
        var now = o.Now;
        var diff = MechaMovePlanner.HeadingDiffDeg(o.Rotation, stand.Heading);
        if (alignRejected is { } why)
        {
            alignRejected = null;
            log($"轉向：方式=走路（遊戲函式沒呼叫：{why}），這個站位改走路帶出；面向差 {diff:F0}°");
            return FinalWalk(o, false);
        }
        if (diff <= AlignToleranceDeg)
        {
            alignedAt = alignedAt == 0 ? now : alignedAt;
            if (now - alignedAt < AlignSettleMs)
                return MechaMoveCommand.Nothing;
            log($"轉向：方式=遊戲函式；面向差 {alignDiffStart:F0}°→{diff:F1}°；{alignedAt - alignStartAt} ms 對齊，再等 {now - alignedAt} ms 才放");
            faceNoMove = 0;
            Phase = MechaMovePhase.AtStand;
            atStandAt = now;
            LastFaceMode = "遊戲函式";
            return MechaMoveCommand.Nothing;
        }
        alignedAt = 0;
        var waited = now - alignStartAt;
        if (waited >= AlignNoMoveMs && MechaMovePlanner.HeadingDiffDeg(o.Rotation, alignRotStart) < AlignMovedDeg)
        {
            faceNoMove++;
            FaceBroken = faceNoMove >= FaceNoMoveLimit;
            log($"轉向：方式=遊戲函式無效（連續第 {faceNoMove} 次；呼叫後 {waited} ms 面向沒動，面向差 {diff:F0}°），"
                + (FaceBroken ? "本場改走路帶出" : $"這個站位走路帶出（連續 {FaceNoMoveLimit} 次才整場改走路）"));
            return FinalWalk(o, false);
        }
        if (waited >= AlignTimeoutMs)
        {
            faceNoMove = 0;
            log($"轉向：方式=遊戲函式；{waited} ms 仍差 {diff:F0}°（起始 {alignDiffStart:F0}°），這個站位改走路帶出");
            return FinalWalk(o, false);
        }
        return MechaMoveCommand.Nothing;
    }

    // ────────────────────────────────────────────────────────────────────
    //  往巡邏區出發（換區途中順路繳交）
    // ────────────────────────────────────────────────────────────────────

    /// <summary>出發往巡邏區 <paramref name="zone"/>（goal／zoneIndex 已設好）；不是目前站著那一區、路上有探測器就先順路交。</summary>
    private MechaMoveCommand GoZone(MechaMoveObs o, int zone)
    {
        var dest = o.Zones[zone].Center;
        if (zone != ZoneHere(o))
        {
            detourSkips.RemoveAll(s => o.Now >= s.Until);
            var skipped = detourSkips.Select(s => s.Probe).ToList();
            var p = MechaMovePlanner.DetourProbe(o.Position, dest, o.Probes, o.Pers, o.PersMax, o.DetourMeters, o.DetourMinPers, skipped, out var extra);
            if (p >= 0)
                return BeginDetour(o, o.Probes[p], dest, extra);
        }
        return Send(o, MechaMoveCmdKind.PathTo, dest, ZoneRange, true);
    }

    private MechaMoveCommand BeginDetour(MechaMoveObs o, Vector3 probe, Vector3 dest, float extra)
    {
        Phase = MechaMovePhase.Deliver;
        detourActive = true;
        detourProbe = probe;
        detourDest = dest;
        detourMeters = extra;
        deliverPersBefore = o.Pers;
        deliverStartAt = o.Now;
        deliverArrivedAt = 0;
        var dist = MechaMovePlanner.Flat(o.Position, probe);
        log($"順路繳交開始：目的地 #{zoneIndex}（{MechaMovePlanner.Flat(o.Position, dest):F1}m）；探測器 {dist:F1}m；繞路 {extra:F1}m（上限 {o.DetourMeters}m）；"
            + $"pers={o.Pers}/{o.PersMax}；進度={ProgressText(o.Progress)}");
        if (dist <= DeliverPathRange)
        {
            deliverArrivedAt = o.Now;
            return MechaMoveCommand.StopOwn;
        }
        return Send(o, MechaMoveCmdKind.PathTo, probe, DeliverPathRange, true);
    }

    private MechaMoveCommand StepDetour(MechaMoveObs o, bool ownActive)
    {
        var now = o.Now;
        var dist = MechaMovePlanner.Flat(o.Position, detourProbe);
        if (o.Pers >= 0 && o.Pers < deliverPersBefore)
        {
            Deliveries++;
            Delivered += deliverPersBefore - o.Pers;
            DetourDeliveries++;
            DetourDelivered += deliverPersBefore - o.Pers;
            stuck = 0;
            log($"順路繳交結束：pers {deliverPersBefore}→{o.Pers}；繞路 {detourMeters:F1}m；離探測器 {dist:F1}m；用時 {now - deliverStartAt} ms；接著前往目的地");
            return ResumeZone(o);
        }
        if (now - deliverStartAt >= DetourTimeoutMs)
            return DetourGiveUp(o, MechaDetourFail.Timeout, $"{DetourTimeoutMs / 1000} 秒還沒交到（離探測器 {dist:F1}m）");
        if (!o.Probes.Any(p => MechaMovePlanner.Flat(p, detourProbe) <= MechaMovePlanner.DetourSkipRadius))
            return DetourGiveUp(o, MechaDetourFail.Route, "探測器標記消失");

        if (dist <= DeliverReach)
        {
            deliverArrivedAt = deliverArrivedAt == 0 ? now : deliverArrivedAt;
            if (now - deliverArrivedAt >= DeliverWaitMs)
                return DetourGiveUp(o, MechaDetourFail.NoHandIn, $"離探測器 {dist:F1}m 等了 {DeliverWaitMs / 1000} 秒 pers 仍是 {o.Pers}");
            return MechaMoveCommand.Nothing;
        }
        deliverArrivedAt = 0;

        if (ownActive)
        {
            if (!o.Nav.OwnedRunning && now - lastSendAt > ComputeTimeoutMs)
                return DetourGiveUp(o, MechaDetourFail.Route, $"算路超過 {ComputeTimeoutMs / 1000} 秒");
            if (dist < bestLegDist - StallProgress)
            {
                bestLegDist = dist;
                stallAt = now;
            }
            else if (o.Nav.OwnedRunning && now - stallAt > StallMs)
            {
                return DetourGiveUp(o, MechaDetourFail.Route, $"{StallMs / 1000} 秒沒有進展（離探測器 {dist:F1}m）");
            }
            return MechaMoveCommand.Nothing;
        }
        if (now - lastSendAt >= SendGraceMs)
            return DetourGiveUp(o, MechaDetourFail.Route, $"路線結束但離探測器還有 {dist:F1}m");
        return MechaMoveCommand.Nothing;
    }

    /// <summary>順路繳交放棄：不退回、不算卡住，照原計畫去目的地；這個探測器 <see cref="DetourSkipMs"/> 內不再順路交。</summary>
    private MechaMoveCommand DetourGiveUp(MechaMoveObs o, MechaDetourFail why, string detail)
    {
        DetourFailures++;
        detourNotice = why;
        detourSkips.Add((detourProbe, o.Now + DetourSkipMs));
        log($"順路繳交放棄：原因={why}（{detail}）；用時 {o.Now - deliverStartAt} ms；改用=照原計畫前往目的地；這個探測器 {DetourSkipMs / 1000} 秒內不再順路交");
        return ResumeZone(o);
    }

    /// <summary>回到出發時的巡邏區目的地；那一區已不在標記裡就重新規劃。</summary>
    private MechaMoveCommand ResumeZone(MechaMoveObs o)
    {
        detourActive = false;
        Phase = MechaMovePhase.Plan;
        lastPlanAt = 0;
        var zone = -1;
        for (var i = 0; i < o.Zones.Count && zone < 0; i++)
        {
            if (MechaMovePlanner.Flat(o.Zones[i].Center, detourDest) <= PatrolMatchTolerance)
                zone = i;
        }
        if (zone < 0)
        {
            ClearGoal();
            return MechaMoveCommand.StopOwn;
        }
        goal = GoalKind.Zone;
        zoneIndex = zone;
        return Send(o, MechaMoveCmdKind.PathTo, o.Zones[zone].Center, ZoneRange, true);
    }

    // ────────────────────────────────────────────────────────────────────
    //  繳交
    // ────────────────────────────────────────────────────────────────────

    private MechaMoveCommand BeginDeliver(MechaMoveObs o, Vector3 probe, float dist, MechaDeliverWhy why, bool ownActive)
    {
        Phase = MechaMovePhase.Deliver;
        ClearGoal();
        leadSlot = -1;
        detourActive = false;
        deliverPersBefore = o.Pers;
        deliverStartAt = o.Now;
        deliverArrivedAt = 0;
        log($"繳交開始：觸發={why}；pers={o.Pers}/{o.PersMax}；離探測器 {dist:F1}m；進度={ProgressText(o.Progress)}");
        if (dist <= DeliverReach)
        {
            deliverArrivedAt = o.Now;
            return ownActive ? MechaMoveCommand.StopOwn : MechaMoveCommand.Nothing;
        }
        return Send(o, MechaMoveCmdKind.PathTo, probe, DeliverPathRange, true);
    }

    private MechaMoveCommand StepDeliver(MechaMoveObs o, int probe, float dist, bool ownActive)
    {
        if (detourActive)
            return StepDetour(o, ownActive);
        var now = o.Now;
        if (o.Pers >= 0 && o.Pers < deliverPersBefore)
        {
            Deliveries++;
            Delivered += deliverPersBefore - o.Pers;
            stuck = 0;
            log($"繳交：pers {deliverPersBefore}→{o.Pers}；離探測器 {dist:F1}m；用時 {now - deliverStartAt} ms");
            Phase = MechaMovePhase.Plan;
            lastPlanAt = 0;
            return ownActive ? MechaMoveCommand.StopOwn : MechaMoveCommand.Nothing;
        }

        if (dist <= DeliverReach)
        {
            deliverArrivedAt = deliverArrivedAt == 0 ? now : deliverArrivedAt;
            if (now - deliverArrivedAt >= DeliverWaitMs)
                return EnterFallback(MechaMoveFallback.DeliverFailed,
                    $"離探測器 {dist:F1}m 等了 {DeliverWaitMs / 1000} 秒 pers 仍是 {o.Pers}");
            return MechaMoveCommand.Nothing;
        }
        deliverArrivedAt = 0;

        if (probe >= 0 && MechaMovePlanner.Flat(legTarget, o.Probes[probe]) > 1f)
            return Send(o, MechaMoveCmdKind.PathTo, o.Probes[probe], DeliverPathRange, true);
        if (!ownActive && now - lastSendAt >= SendGraceMs)
            return Failure($"路線結束但離探測器還有 {dist:F1}m", now);
        return StepLeg(o, ownActive) ?? MechaMoveCommand.Nothing;
    }

    // ────────────────────────────────────────────────────────────────────
    //  讓位、卡住、退回
    // ────────────────────────────────────────────────────────────────────

    private string? ManualCause(MechaMoveObs o, bool ownActive)
    {
        if (o.Busy)
            return "遊戲忙碌（讀取、過場、對話或詠唱）";
        if (o.Mounted)
            return "騎乘中";
        if (o.ManualInput)
            return "移動鍵／搖桿／滑鼠左右鍵";
        if (o.Nav.Yielding && o.Nav.OwnedRunning)
            return "vnavmesh 偵測到手動移動";

        var now = o.Now;
        var rooted = o.LastOwnCastTick != 0 && now - o.LastOwnCastTick < RootMs;
        if (ownActive || rooted || now - lastOwnMotionAt < OwnMotionSettleMs || !(o.Speed > ManualSpeed))
        {
            movingSince = 0;
            return null;
        }
        movingSince = movingSince == 0 ? now : movingSince;
        return now - movingSince >= ManualSpeedConfirmMs ? $"角色自己在移動（{o.Speed:F1} m/s）" : null;
    }

    private MechaMoveCommand Failure(string why, long now)
    {
        stuck++;
        StuckTotal++;
        detourActive = false;
        log($"卡住（連續第 {stuck} 次）：{why}");
        if (stuck >= StuckLimit)
            return EnterFallback(MechaMoveFallback.Stuck, $"連續 {stuck} 次導航失敗或卡住");
        Phase = MechaMovePhase.Plan;
        ClearGoal();
        lastPlanAt = now;
        return MechaMoveCommand.StopOwn;
    }

    private MechaMoveCommand EnterFallback(MechaMoveFallback kind, string detail)
    {
        Phase = MechaMovePhase.Fallback;
        FallbackReason = kind;
        Fallbacks++;
        ClearGoal();
        log($"退回：主路徑=自動移動；改用=只自動施放；原因={kind}（{detail}）");
        return new MechaMoveCommand(MechaMoveCmdKind.Fallback, default, 0f);
    }

    private void ClearGoal()
    {
        goal = GoalKind.None;
        zoneIndex = -1;
        leg = 0;
    }

    private void TrackZones(MechaMoveObs o)
    {
        if (zoneVisited.Length != o.Zones.Count)
            zoneVisited = new long[o.Zones.Count];
        for (var i = 0; i < o.Zones.Count; i++)
        {
            if (MechaMovePlanner.Flat(o.Position, o.Zones[i].Center) <= o.Zones[i].Radius)
                zoneVisited[i] = o.Now;
        }
    }

    private void TrackWalk(MechaMoveObs o, bool ownActive)
    {
        if (lastPos is { } p && ownActive)
        {
            var d = MechaMovePlanner.Flat(p, o.Position);
            if (d < 20f)
                WalkMeters += d;
        }
        lastPos = o.Position;
    }

    private static string ProgressText(float p) => float.IsFinite(p) ? $"{p * 100f:F0}%" : "?";
}
