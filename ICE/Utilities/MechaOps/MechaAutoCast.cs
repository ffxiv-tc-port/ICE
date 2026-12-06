using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約（紅線例外：只限協助員、只打不會跟其他玩家搶的目標）：
//  - 只自動按協助員的宇宙工具（法恩娜兩招；渴望灣兩招為試行）：本檔不移動、不轉向、不繳交、不報名、不碰駕駛員；
//    「自動移動」開著時移動與繳交由 MechaMoveController 做，它只能擋施放、不能多放。
//  - 每場手動開始；總開關預設關；載入、進區、登入都不會自己開始（Running 不持久化）。
//  - SchedulerMain.DisablePlugin 照 StopReasons.StopsMechaChain 停（ICE.Disable／TCToolbox 急停一定停）；決策在 MechaAutoDecision（純函式）。
//  - 不跨幀保存原生指標：ObjectTable 每輪抄成純值；ActionManager 每次現取。

/// <summary>協助員自動施放的執行期狀態機。只在 Framework 執行緒呼叫。</summary>
internal static unsafe class MechaAutoCast
{
    private const string Prefix = "[MechaAuto]";

    private const long TickIntervalMs = 100;

    /// <summary>追蹤已驗證個人目標的半徑；比自我檢查的 60 公尺寬，才分得出「走出範圍」與「消失」。</summary>
    private const float TrackRadius = 70f;
    private const float TrackCoverage = 66f;
    private const float InstanceMatchTolerance = 0.5f;
    private const long AutoAttributionMs = 1500;
    private const long AfterCastQuietMs = 3500;

    /// <summary>水平平均速度超過這個值（m/s）算移動中；取樣跨度至少 SpeedWindowMs，樣本最多留 SpeedMaxAgeMs。</summary>
    private const float MovingSpeed = 1.5f;
    private const long SpeedWindowMs = 500;
    private const long SpeedMaxAgeMs = 1500;

    public static bool Running { get; private set; }

    /// <summary>執行中這一輪略過的原因；<see cref="MechaAutoReason.None"/>＝上一輪有放或還沒判過。</summary>
    public static MechaAutoReason LastReason { get; private set; }

    /// <summary>上一次停止的原因（顯示用文字）；空字串＝這次載入後還沒停過。</summary>
    public static string LastStopText { get; private set; } = "";

    public static int CastCount => casts;

    /// <summary>這一場（上一次按開始以來）自我檢查有沒有觸發；整串用它判「要整串停」。</summary>
    public static bool SelfCheckTriggered => selfCheckTriggered;
    public static int PredictedHits => predictedHits;
    public static int Gained => gained;
    public static int EmptyCasts => emptyCasts;

    private static uint armedEvRow;
    private static uint armedAction;

    /// <summary>這一場是試行場次（渴望灣）：開始時聊天欄提示一次，停下時的聊天欄提示註明試行。</summary>
    public static bool TrialSession { get; private set; }
    private static long lastTick;
    private static int casts, predictedHits, gained, emptyCasts, rejected, manualCasts;
    private static bool selfCheckTriggered;
    private static readonly Dictionary<MechaAutoReason, int> skipEpisodes = [];

    private static int lastPers = -1;
    private static uint lastEvFlags;
    private static bool evFlagsSeen;
    private static long lastTransitionTick;
    private static long lastOwnCastTick;
    private static uint lastOwnCastAction;
    private static long lastAutoIssueTick;
    private static readonly Dictionary<uint, float> lastRecast = [];

    private readonly record struct PosSample(long Tick, float X, float Z);
    private static readonly List<PosSample> posSamples = [];

    /// <summary>打中後要 2～5.5 秒才消失：期間不算個人目標，免得冷卻一好就原地空放（只自動施放與自動移動都適用）。</summary>
    private static readonly MechaHitTracker hits = new();
    private static bool manualCastPending;
    private static float lastSpeed = float.NaN;

    private readonly record struct PendingVerify(long Tick, uint ActionId, int Predicted, int PersBefore, int GainedAtCast, string Face);
    private static readonly List<PendingVerify> pendingVerify = [];

    private readonly record struct InstanceKey(ulong ObjectId, uint DataId, int Qx, int Qz);
    private sealed class Instance
    {
        public Vector3 Pos;
        public float LastDistance;
    }
    private readonly record struct PendingVanish(long Tick, uint DataId, float LastDistance, long OwnCastTick, uint OwnCastAction, long TransitionTick);
    private static readonly Dictionary<InstanceKey, Instance> instances = [];
    private static readonly List<PendingVanish> pendingVanish = [];

    // ────────────────────────────────────────────────────────────────────
    //  開始／停止
    // ────────────────────────────────────────────────────────────────────

    /// <summary>現在能不能按「開始」。<paramref name="why"/> 是給 UI 的短句（已在地化）。</summary>
    public static bool CanStart(out string why)
    {
        if (!C.MechaHelperAutoCast)
        {
            why = "Turned off in settings".Loc();
            return false;
        }
        if (SchedulerMain.State != IceState.Idle)
        {
            why = "Stop ICE's own automation first".Loc();
            return false;
        }
        if (!PlayerHelper.IsInCosmicZone() || !Player.Available
            || MechaOpsMonitor.Role != MechaRole.GroundSupport
            || MechaOpsMonitor.GetParticipation(out _) != MechaParticipation.Participating
            || MechaOpsMonitor.EventDetail is not { DataRowId: > 0 })
        {
            why = "Only as ground support during a mecha event".Loc();
            return false;
        }
        if (SupportedActionOnHotbar() == 0)
        {
            why = "This event's ground support skill is not supported".Loc();
            return false;
        }
        why = "";
        return true;
    }

    /// <summary>使用者按「開始」。條件不成立就什麼都不做（按鈕本來就是停用的）。</summary>
    public static void Start()
    {
        if (Running || !CanStart(out _))
            return;

        var d = MechaOpsMonitor.EventDetail!;
        armedEvRow = d.DataRowId;
        armedAction = SupportedActionOnHotbar();
        ResetSession();
        lastPers = d.PersonalProgress;
        SeedOwnCastFromRecast(Environment.TickCount64);
        Running = true;
        TrialSession = MechaAutoDecision.IsTrialAxis(MechaObjectNames.PersonalAxisIds(armedEvRow));

        var (narrow, wide) = ShapesFor(armedAction);
        IceLogging.Info(
            $"開始：evRow={armedEvRow}；技能={armedAction}；試行={(TrialSession ? "是" : "否")}"
            + $"；已驗證 DataId=[{string.Join(",", MechaAutoDecision.VerifiedPersonalIds.Order())}]"
            + $"；試行 DataId=[{string.Join(",", MechaAutoDecision.TrialPersonalIds.Order())}]"
            + $"；物件列軸=[{string.Join(",", MechaObjectNames.PersonalAxisIds(armedEvRow).Order())}]"
            + $"；窄形狀={ShapeText(narrow)}；寬形狀={ShapeText(wide)}；pers={d.PersonalProgress}/{d.PersonalProgressMax}"
            + $"；移動中門檻={MovingMinTargets()}（水平速度 >{MovingSpeed:F1} m/s 算移動）"
            + $"；待消失逾時={MechaHitTracker.TimeoutMs(armedAction)} ms",
            Prefix);
        if (TrialSession)
            Svc.Chat.Print("[I.C.E.] " + "Ground support auto-cast: this event is supported as a trial (not verified by recordings yet). If one of your targets nearby vanishes without your cast, it stops by itself.".Loc());
        MechaMoveController.Begin(narrow, d.PersonalProgress, d.PersonalProgressMax, Environment.TickCount64);
    }

    /// <summary>整串（MechaJoinChain）用的開始入口：條件與使用者按開始完全相同；回 false 時 <paramref name="why"/> 是原因。</summary>
    public static bool StartForChain(out string why)
    {
        if (Running)
        {
            why = "";
            return true;
        }
        if (!CanStart(out why))
            return false;
        Start();
        return Running;
    }

    /// <summary>
    /// 停止並印總結。<paramref name="chat"/>＝在聊天欄說一次（自動停止用；使用者自己按停止不用）。
    /// 沒在執行時什麼都不做，所以每條停止路徑都可以無條件呼叫。
    /// </summary>
    public static void Stop(string reasonText, bool chat = false)
    {
        MechaMoveController.Stop(reasonText, casts, gained, lastPers);
        if (!Running)
            return;

        Running = false;
        LastStopText = reasonText;
        LastReason = MechaAutoReason.None;

        IceLogging.Info(
            $"停止：原因={reasonText}；evRow={armedEvRow}；技能={armedAction}；施放={casts}（手動另計 {manualCasts}）"
            + $"；預測命中={predictedHits}；實得={gained}；{Secs(MechaAutoDecision.VerifyDelayFor(armedAction))} 秒內沒加分的施放={emptyCasts}；施放被拒={rejected}"
            + $"；略過={(skipEpisodes.Count == 0 ? "-" : string.Join(",", skipEpisodes.Select(kv => $"{kv.Key}:{kv.Value}")))}"
            + $"；自我檢查={(selfCheckTriggered ? "觸發" : "未觸發")}"
            + $"；逾時重算={hits.Recounts} 次；試行={(TrialSession ? "是" : "否")}",
            Prefix);
        IceLogging.Info(
            $"消失延遲：evRow={armedEvRow}；技能={armedAction}；逾時={MechaHitTracker.TimeoutMs(armedAction)} ms"
            + $"；逾時前消失 {MechaHitTracker.Describe(hits.Latencies)}；逾時後才消失 {MechaHitTracker.Describe(hits.LateLatencies)}"
            + $"；自我檢查視窗={MechaAutoDecision.OwnCastWindowFor(armedAction)} ms",
            Prefix);

        if (chat && TrialSession)
            Svc.Chat.Print("[I.C.E.] " + "Ground support auto-cast (trial) stopped - back to casting by hand: ??".Loc(reasonText));
        else if (chat)
            Svc.Chat.Print("[I.C.E.] " + "Ground support auto-cast stopped: ??".Loc(reasonText));

        pendingVerify.Clear();
        pendingVanish.Clear();
        instances.Clear();
        posSamples.Clear();
    }

    private static void ResetSession()
    {
        casts = predictedHits = gained = emptyCasts = rejected = manualCasts = 0;
        selfCheckTriggered = false;
        skipEpisodes.Clear();
        LastReason = MechaAutoReason.None;
        lastLoggedReason = null;
        lastTick = 0;
        evFlagsSeen = false;
        lastTransitionTick = 0;
        lastOwnCastTick = 0;
        lastOwnCastAction = 0;
        lastAutoIssueTick = 0;
        lastRecast.Clear();
        posSamples.Clear();
        lastSpeed = float.NaN;
        pendingVerify.Clear();
        pendingVanish.Clear();
        instances.Clear();
        hits.Clear();
        manualCastPending = false;
    }

    /// <summary>
    /// 按開始前幾秒自己手動放過的那一發也算「自己施放」：否則它打掉的目標會在開始後被自我檢查誤判。
    /// 冷卻還在轉＝上一發在 (總長－剩餘) 秒前。
    /// </summary>
    private static void SeedOwnCastFromRecast(long now)
    {
        foreach (var c in MechaOpsMonitor.ActiveCandidates)
        {
            if (!MechaAutoDecision.IsSupportedAction(c.ActionId))
                continue;
            lastRecast[c.ActionId] = c.RecastRemaining;
            if (c.RecastTotal > 0f && c.RecastRemaining > 0f)
                NoteOwnCast(now - (long)((c.RecastTotal - c.RecastRemaining) * 1000f), c.ActionId);
        }
    }

    /// <summary>角色不可用（登出、讀取中）時由 ICE.Tick 呼叫。</summary>
    /// <remarks>角色不可用時每幀呼叫：沒在跑（含移動沒武裝）就不組原因文字。</remarks>
    public static void OnPlayerUnavailable()
    {
        if (!Running && !MechaMoveController.SessionArmed)
            return;
        Stop(ReasonText(MechaAutoReason.PlayerUnavailable), chat: true);
    }

    // ────────────────────────────────────────────────────────────────────
    //  每幀
    // ────────────────────────────────────────────────────────────────────

    /// <summary>掛在 ICE.Tick，排在 MechaOpsMonitor 與錄製之後。沒在執行時第一行就回去。</summary>
    public static void Tick()
    {
        if (!Running)
            return;

        var now = Environment.TickCount64;
        if (now - lastTick < TickIntervalMs)
            return;
        lastTick = now;

        try
        {
            TickInner(now);
        }
        catch (Exception ex)
        {
            IceLogging.Error($"自動施放這一輪失敗，已停止（ICE 其他功能不受影響）：{ex}", Prefix);
            Stop("Game function unavailable".Loc(), chat: true);
        }
    }

    private static void TickInner(long now)
    {
        if (SchedulerMain.State != IceState.Idle)
        {
            Stop("ICE automation started".Loc(), chat: true);
            return;
        }

        var d = MechaOpsMonitor.EventDetail;
        TrackTransitions(d, now);
        TrackOwnCasts(now);

        var input = BuildInput(d, now);

        // 自我檢查在決策之前：可疑消失一旦成立，這一輪就不再施放。
        TrackInstances(input, now);
        if (EvaluateVanishes(now))
            return;

        VerifyCasts(now);

        var result = MechaAutoDecision.Decide(input);
        if (MechaAutoDecision.NeedsActionStatus(result, input))
        {
            var am = ActionManager.Instance();
            input = Copy(input, am->GetActionStatus(ActionType.Action, input.ActionId), input.HitPending);
            result = MechaAutoDecision.Decide(input);
        }

        switch (result.Verdict)
        {
            case MechaAutoVerdict.Stop:
                Stop(ReasonText(result.Reason), chat: result.Reason != MechaAutoReason.MasterOff);
                return;
            case MechaAutoVerdict.Skip:
                NoteSkip(result, input, now);
                break;
            case MechaAutoVerdict.Cast:
                if (MechaMoveController.AllowCast(result.NarrowPersonal))
                    Cast(result, input, now);
                else
                    NoteSkip(result with { Verdict = MechaAutoVerdict.Skip, Reason = MechaAutoReason.MoveHolding }, input, now);
                break;
        }

        MechaMoveController.Tick(input, d, lastOwnCastTick, lastSpeed, now);
    }

    private static MechaAutoInput BuildInput(MechaEventDetail? d, long now)
    {
        var action = SupportedActionOnHotbar();
        var (narrow, wide) = ShapesFor(action);
        var self = Player.Object;
        var moving = UpdateMotion(self?.Position, now);
        var objects = SnapshotObjects(self?.Position ?? Vector3.Zero, self?.GameObjectId ?? 0UL);
        var axis = MechaObjectNames.PersonalAxisIds(d?.DataRowId ?? 0);
        var recounted = hits.Update(objects, axis, now);
        if (recounted > 0)
            IceLogging.Info($"已打中待消失的目標逾時仍在，重新算回 {recounted} 個（可能沒打中）", Prefix);

        var input = new MechaAutoInput
        {
            MasterEnabled = C.MechaHelperAutoCast,
            ArmedEvRow = armedEvRow,
            InCosmicZone = PlayerHelper.IsInCosmicZone(),
            PlayerAvailable = Player.Available && self != null,
            Role = MechaOpsMonitor.Role,
            Participation = MechaOpsMonitor.GetParticipation(out _),
            HasEventDetail = d != null,
            EvRow = d?.DataRowId ?? 0,
            PersonalProgress = d?.PersonalProgress ?? -1,
            PersonalProgressMax = d?.PersonalProgressMax ?? -1,
            BusyCondition = BusyCondition(),
            IsCasting = Player.IsCasting,
            ActionId = action,
            Origin = self?.Position ?? Vector3.Zero,
            Rotation = self?.Rotation ?? 0f,
            PlayerMoving = moving,
            MovingMinTargets = MovingMinTargets(),
            Narrow = narrow,
            Wide = wide,
            Objects = objects,
            AxisPersonalIds = axis,
            HitPending = hits.Pending.ToArray(),
        };
        if (!manualCastPending)
            return input;

        manualCastPending = false;
        var marked = hits.NoteCast(input, now);
        if (marked > 0)
            IceLogging.Info($"手動施放：窄形狀內 {marked} 個記成已打中待消失", Prefix);
        return Copy(input, input.ActionStatus, hits.Pending.ToArray());
    }

    private static MechaAutoInput Copy(MechaAutoInput i, uint status, IReadOnlyList<MechaHitPending> pending) => new()
    {
        MasterEnabled = i.MasterEnabled,
        ArmedEvRow = i.ArmedEvRow,
        InCosmicZone = i.InCosmicZone,
        PlayerAvailable = i.PlayerAvailable,
        Role = i.Role,
        Participation = i.Participation,
        HasEventDetail = i.HasEventDetail,
        EvRow = i.EvRow,
        PersonalProgress = i.PersonalProgress,
        PersonalProgressMax = i.PersonalProgressMax,
        BusyCondition = i.BusyCondition,
        IsCasting = i.IsCasting,
        ActionId = i.ActionId,
        ActionStatus = status,
        Origin = i.Origin,
        Rotation = i.Rotation,
        PlayerMoving = i.PlayerMoving,
        MovingMinTargets = i.MovingMinTargets,
        Narrow = i.Narrow,
        Wide = i.Wide,
        Objects = i.Objects,
        AxisPersonalIds = i.AxisPersonalIds,
        HitPending = pending,
    };

    private static int MovingMinTargets()
        => Math.Clamp(C.MechaHelperMovingMinTargets, MechaAutoDecision.MinMovingMinTargets, MechaAutoDecision.MaxMovingMinTargets);

    /// <summary>
    /// 記下這一輪的水平位置（只存數值），回傳是否在移動：最近一筆跨度 ≥ SpeedWindowMs 的樣本到現在的平均水平速度。
    /// 取不到位置或樣本還不夠＝判不出來，當移動（只會少放）。放完定身期間速度自然是 0。
    /// </summary>
    private static bool UpdateMotion(Vector3? pos, long now)
    {
        posSamples.RemoveAll(s => now - s.Tick > SpeedMaxAgeMs);
        if (pos is not { } p)
        {
            posSamples.Clear();
            lastSpeed = float.NaN;
            return true;
        }
        posSamples.Add(new PosSample(now, p.X, p.Z));

        lastSpeed = float.NaN;
        for (var k = posSamples.Count - 1; k >= 0; k--)
        {
            var s = posSamples[k];
            var dt = now - s.Tick;
            if (dt < SpeedWindowMs)
                continue;
            var dx = p.X - s.X;
            var dz = p.Z - s.Z;
            lastSpeed = MathF.Sqrt(dx * dx + dz * dz) * 1000f / dt;
            break;
        }
        return float.IsNaN(lastSpeed) || lastSpeed > MovingSpeed;
    }

    private static string SpeedText() => float.IsNaN(lastSpeed) ? "?" : lastSpeed.ToString("F1");

    /// <summary>附近物件抄成純值。只有這幾種可能是技能目標，其餘（玩家、坐騎等）標成可略過。</summary>
    private static List<MechaAutoObject> SnapshotObjects(Vector3 origin, ulong selfId)
    {
        var list = new List<MechaAutoObject>();
        var rSq = TrackRadius * TrackRadius;
        foreach (var obj in Svc.Objects)
        {
            if (obj == null || obj.GameObjectId == selfId)
                continue;
            var pos = obj.Position;
            var dx = pos.X - origin.X;
            var dz = pos.Z - origin.Z;
            if (dx * dx + dz * dz > rSq)
                continue;

            var kind = obj.ObjectKind;
            var ignorable = kind is not (ObjectKind.BattleNpc or ObjectKind.EventObj or ObjectKind.CardStand or ObjectKind.Treasure);
            list.Add(new MechaAutoObject(obj.BaseId, kind == ObjectKind.CardStand, obj.EntityId, pos, obj.HitboxRadius, ignorable));
        }
        return list;
    }

    /// <summary>擋住施放的遊戲狀態（讀取、過場、施放中）；<c>null</c>＝沒有。</summary>
    private static string? BusyCondition()
    {
        foreach (var flag in BusyFlags)
        {
            if (Svc.Condition[flag])
                return flag.ToString();
        }
        return null;
    }

    private static readonly ConditionFlag[] BusyFlags =
    [
        ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.Occupied,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.Casting,
    ];

    private static uint SupportedActionOnHotbar()
    {
        foreach (var c in MechaOpsMonitor.ActiveCandidates)
        {
            if (MechaAutoDecision.IsSupportedAction(c.ActionId))
                return c.ActionId;
        }
        return 0;
    }

    private static (MechaAutoShape Narrow, MechaAutoShape Wide) ShapesFor(uint actionId)
    {
        C.MechaShapeOverrides.TryGetValue(actionId, out var ov);
        var narrow = MechaAutoDecision.NarrowShapeFor(actionId, ov?.Primary, ov?.AngleDeg, ov?.HalfWidth) ?? default;
        var wide = MechaAutoDecision.WideShapeFor(actionId, ov?.Primary, ov?.AngleDeg, ov?.HalfWidth) ?? default;
        return (narrow, wide);
    }

    // ────────────────────────────────────────────────────────────────────
    //  施放與診斷
    // ────────────────────────────────────────────────────────────────────

    private static void Cast(MechaAutoResult r, MechaAutoInput i, long now)
    {
        var am = ActionManager.Instance();
        if (MechaAutoDecision.DeferForAnimationLock(r.ActionId, am->AnimationLock))
            return;
        if (!am->UseAction(ActionType.Action, r.ActionId))
        {
            rejected++;
            IceLogging.Info(
                $"施放被拒：技能 {r.ActionId} UseAction 回 false（施放前狀態碼 {i.ActionStatus}；動畫鎖 {am->AnimationLock:F2} 秒"
                + $"；距上次自己施放 {(lastOwnCastTick == 0 ? "-" : (now - lastOwnCastTick) + " ms")}）",
                Prefix);
            return;
        }

        casts++;
        predictedHits += r.NarrowPersonal;
        NoteOwnCast(now, r.ActionId);
        lastAutoIssueTick = now;
        MechaEventRecorder.NoteAutoCast(r.ActionId);
        var marked = hits.NoteCast(i, now);
        var face = MechaMoveController.FaceModeForCast;
        MechaMoveController.NoteCast(now);
        pendingVerify.Add(new PendingVerify(now, r.ActionId, r.NarrowPersonal, i.PersonalProgress, gained, face));
        LastReason = MechaAutoReason.None;
        lastLoggedReason = null;

        IceLogging.Info(
            $"施放 {r.ActionId}：窄形狀內個人目標 {r.NarrowPersonal}；寬形狀內非個人目標 {r.WideBlockers}"
            + $"；施放前 pers={i.PersonalProgress}/{i.PersonalProgressMax}；水平速度 {SpeedText()} m/s（{(i.PlayerMoving ? "移動中" : "站著")}）；第 {casts} 次"
            + $"；待消失 {marked} 個"
            + (face.Length > 0 ? $"；轉向={face}" : ""),
            Prefix);
    }

    private static MechaAutoReason? lastLoggedReason;

    private static void NoteSkip(MechaAutoResult r, MechaAutoInput i, long now)
    {
        LastReason = r.Reason;
        // 自動移動接手時這幾種每幾百毫秒就換一次；走到哪、為什麼由 [MechaMove] 記。
        if (MechaMoveController.Active && r.Reason is MechaAutoReason.NoTarget or MechaAutoReason.MovingFewTargets
                or MechaAutoReason.MoveHolding or MechaAutoReason.ActionNotReady)
            return;
        if (lastLoggedReason == r.Reason)
            return;
        lastLoggedReason = r.Reason;

        // 自己剛放完的冷卻是預期中的，不印也不計次（否則每發施放都多一行）。
        if (r.Reason == MechaAutoReason.ActionNotReady && now - lastAutoIssueTick < AfterCastQuietMs)
            return;
        skipEpisodes[r.Reason] = skipEpisodes.GetValueOrDefault(r.Reason) + 1;

        var detail = r.Reason switch
        {
            MechaAutoReason.Busy => $"（{i.BusyCondition}）",
            MechaAutoReason.BlockerInRange => $"（{r.WideBlockers} 個，第一個 DataId {r.FirstBlockerDataId}；窄形狀內個人目標 {r.NarrowPersonal}）",
            MechaAutoReason.OnlyUnverifiedTarget => $"（{r.NarrowUnverified} 個）",
            MechaAutoReason.NoTarget when r.PendingHits > 0 => $"（另有 {r.PendingHits} 個已打中待消失）",
            MechaAutoReason.PersonalProgressFull or MechaAutoReason.PersonalProgressUnknown
                => $"（pers={i.PersonalProgress}/{i.PersonalProgressMax}）",
            MechaAutoReason.ActionNotReady => $"（狀態碼 {i.ActionStatus}）",
            MechaAutoReason.MovingFewTargets
                => $"（移動中，水平速度 {SpeedText()} m/s；窄形狀內個人目標 {r.NarrowPersonal}，門檻 {i.MovingMinTargets}）",
            _ => "",
        };
        IceLogging.Info($"略過原因改變：{r.Reason}{detail}", Prefix);
    }

    /// <summary>每發施放等過該技能的消失延遲後印一次實增（同時段的下一發也算進去，所以只是近似）。</summary>
    private static void VerifyCasts(long now)
    {
        for (var k = pendingVerify.Count - 1; k >= 0; k--)
        {
            var v = pendingVerify[k];
            var delay = MechaAutoDecision.VerifyDelayFor(v.ActionId);
            if (now - v.Tick < delay)
                continue;
            pendingVerify.RemoveAt(k);
            var delta = gained - v.GainedAtCast;
            if (delta == 0)
                emptyCasts++;
            IceLogging.Info(
                $"施放 {v.ActionId} 後 {Secs(delay)} 秒：pers 實增 {delta}（預測 {v.Predicted}，施放前 pers={v.PersBefore}；這段時間內的下一發也會算進來）"
                + (v.Face.Length > 0 ? $"；轉向={v.Face}" : ""),
                Prefix);
        }
    }

    // ────────────────────────────────────────────────────────────────────
    //  自我檢查與事件轉換
    // ────────────────────────────────────────────────────────────────────

    /// <summary>繳交（個人進度下降）、事件旗標變化、進度滿或接近結束時刻都記成「事件轉換」。</summary>
    private static void TrackTransitions(MechaEventDetail? d, long now)
    {
        if (d == null)
        {
            lastTransitionTick = now;
            return;
        }

        if (lastPers >= 0 && d.PersonalProgress < lastPers)
            lastTransitionTick = now;
        else if (lastPers >= 0 && d.PersonalProgress > lastPers)
            gained += d.PersonalProgress - lastPers;
        lastPers = d.PersonalProgress;

        var flags = (uint)d.Flags;
        if (evFlagsSeen && flags != lastEvFlags)
            lastTransitionTick = now;
        lastEvFlags = flags;
        evFlagsSeen = true;

        var srv = d.ServerTimeNow;
        if ((d.ProgressMax > 0 && d.Progress >= d.ProgressMax)
            || (srv > 0 && d.EventEnd > 0 && srv >= d.EventEnd - 5))
            lastTransitionTick = now;
    }

    /// <summary>冷卻跳起來＝這一招剛被用掉（手動或自動都算「自己施放」）。</summary>
    private static void TrackOwnCasts(long now)
    {
        foreach (var c in MechaOpsMonitor.ActiveCandidates)
        {
            if (!MechaAutoDecision.IsSupportedAction(c.ActionId))
                continue;
            var had = lastRecast.TryGetValue(c.ActionId, out var prev);
            lastRecast[c.ActionId] = c.RecastRemaining;
            if (!had || c.RecastTotal <= 0f || c.RecastRemaining <= prev + 0.5f)
                continue;
            NoteOwnCast(now, c.ActionId);
            if (now - lastAutoIssueTick > AutoAttributionMs)
            {
                manualCasts++;
                manualCastPending = true;
            }
        }
    }

    private static void TrackInstances(MechaAutoInput i, long now)
    {
        var current = new Dictionary<InstanceKey, MechaAutoObject>();
        foreach (var o in i.Objects)
        {
            if (!MechaAutoDecision.IsVerifiedPersonal(o, i.AxisPersonalIds))
                continue;
            current[new InstanceKey(0, o.DataId, Q(o.Position.X), Q(o.Position.Z))] = o;
        }

        List<InstanceKey>? gone = null;
        foreach (var (key, inst) in instances)
        {
            if (current.ContainsKey(key) || current.Values.Any(o => o.DataId == key.DataId && Flat(o.Position, inst.Pos) <= InstanceMatchTolerance))
                continue;
            (gone ??= []).Add(key);
        }

        if (gone != null)
        {
            foreach (var key in gone)
            {
                var inst = instances[key];
                instances.Remove(key);
                if (Flat(i.Origin, inst.Pos) > TrackCoverage)
                    continue;   // 走出追蹤範圍，不算消失
                pendingVanish.Add(new PendingVanish(now, key.DataId, inst.LastDistance, lastOwnCastTick, lastOwnCastAction, lastTransitionTick));
            }
        }

        foreach (var (key, o) in current)
        {
            if (!instances.TryGetValue(key, out var inst))
                instances[key] = inst = new Instance();
            inst.Pos = o.Position;
            inst.LastDistance = Flat(i.Origin, o.Position);
        }

        static int Q(float v) => (int)MathF.Round(v * 10f);
    }

    /// <summary>回 true＝自我檢查觸發並已停止。</summary>
    private static bool EvaluateVanishes(long now)
    {
        for (var k = pendingVanish.Count - 1; k >= 0; k--)
        {
            var v = pendingVanish[k];
            var transition = v.TransitionTick != 0 && v.TransitionTick >= v.Tick - MechaAutoDecision.TransitionLeadMs
                ? v.TransitionTick
                : lastTransitionTick;
            var verdict = MechaAutoDecision.ClassifyVanish(v.Tick, v.LastDistance, v.OwnCastTick, v.OwnCastAction, transition, now);
            if (verdict == MechaVanishVerdict.Pending)
                continue;
            pendingVanish.RemoveAt(k);
            if (verdict != MechaVanishVerdict.Suspicious)
                continue;

            selfCheckTriggered = true;
            IceLogging.Info(
                $"自我檢查觸發{(TrialSession ? "（試行場次）" : "")}：個人目標 {v.DataId} 在 {v.LastDistance:F1} 公尺處消失，前 {Secs(MechaAutoDecision.OwnCastWindowFor(v.OwnCastAction))} 秒內沒有自己施放、"
                + $"前後也沒有事件轉換（距上次自己施放 {(v.OwnCastTick == 0 ? "-" : (v.Tick - v.OwnCastTick) + " ms")}）",
                Prefix);
            Stop("One of your targets nearby vanished without your cast".Loc(), chat: true);
            return true;
        }
        return false;
    }

    /// <summary>自己施放（自動、手動或開始前的那一發）；時刻只往後推。</summary>
    private static void NoteOwnCast(long tick, uint actionId)
    {
        if (tick < lastOwnCastTick)
            return;
        lastOwnCastTick = tick;
        lastOwnCastAction = actionId;
    }

    private static string Secs(long ms) => (ms / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    private static float Flat(Vector3 a, Vector3 b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static string ShapeText(MechaAutoShape s)
        => s.IsCone ? $"扇形 {s.Radius:F1}m/{s.FullAngleDeg:F0}°+{s.Margin:F0}"
            : s.IsRect ? $"矩形 長 {s.Radius:F1}m×半寬 {s.HalfWidth:F1}m+{s.Margin:F0}"
            : $"圓 {s.Radius:F1}m+{s.Margin:F0}";

    /// <summary>原因的短句（已在地化），UI 與聊天欄共用。</summary>
    public static string ReasonText(MechaAutoReason r) => r switch
    {
        MechaAutoReason.ParticipationUnknown => "Event status unknown".Loc(),
        MechaAutoReason.Busy => "Game busy".Loc(),
        MechaAutoReason.Casting => "Casting".Loc(),
        MechaAutoReason.PersonalProgressUnknown => "Personal count unknown".Loc(),
        MechaAutoReason.PersonalProgressFull => "Full - hand in at the field probe".Loc(),
        MechaAutoReason.NoTarget => "No target of yours in range".Loc(),
        MechaAutoReason.OnlyUnverifiedTarget => "Unverified personal target (not auto-cast)".Loc(),
        MechaAutoReason.BlockerInRange => "Non-personal target in range - holding".Loc(),
        MechaAutoReason.ActionNotReady => "Skill not ready".Loc(),
        MechaAutoReason.MovingFewTargets => "Moving - waiting for more targets".Loc(),
        MechaAutoReason.MoveHolding => "Auto-move: casts only once at a stand".Loc(),
        MechaAutoReason.MasterOff => "Turned off in settings".Loc(),
        MechaAutoReason.LeftZone => "Left the zone".Loc(),
        MechaAutoReason.PlayerUnavailable => "Logged out or loading".Loc(),
        MechaAutoReason.NotGroundSupport => "No longer ground support".Loc(),
        MechaAutoReason.EventEnded => "Event ended".Loc(),
        MechaAutoReason.EventRowChanged => "Event changed".Loc(),
        MechaAutoReason.NoSupportedAction => "Skill left the hotbar".Loc(),
        _ => "",
    };
}
