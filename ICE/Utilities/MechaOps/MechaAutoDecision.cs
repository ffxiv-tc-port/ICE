using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約：純函式，不碰 Svc、設定、遊戲結構與 Dalamud 型別；離線探針反射呼叫這些方法回放錄製，改這裡要一起改探針。
//  - 「個人目標」要兩軸都同意：資料表物件列軸（AxisPersonalIds）＋已驗證清單，再加執行期
//    CardStand 與 EntityId＝0xE0000000。只過物件列軸的不打，也算避讓對象。
//  - 協助員一場只有一個技能、只對一種目標有效 ⇒ 只看 DataId 在物件列軸的物件，其餘一律不看。
//  - 不變式：放＝窄形狀內有已驗證個人目標且寬形狀內同類型未驗證為 0；物件列軸空＝永遠不放。
//    移動門檻只會把「放」改成「不放」，永遠不會讓原本不放的變成放。
//  - 刻意不用 MechaObjectiveTracker.OwnerOf：evRow 6 的身份分流永遠走後備，判不出歸屬。
//  - 已打中待消失（HitPending）的目標不算個人目標數：打中後要 2～5.5 秒才消失，冷卻 3 秒就好會原地空放。
//    只會讓「放」變「不放」；逾時還在由 MechaHitTracker 重新算回。

/// <summary>決策結果的大類。</summary>
internal enum MechaAutoVerdict
{
    Skip = 0,
    Cast = 1,
    Stop = 2,
}

/// <summary>放或不放的原因。0＝沒有原因（只有 Cast 用）；Stop 類的值都 ≥ 100。</summary>
internal enum MechaAutoReason
{
    None = 0,

    ParticipationUnknown = 1,
    Busy = 2,
    Casting = 3,
    PersonalProgressUnknown = 4,
    PersonalProgressFull = 5,
    NoTarget = 6,
    OnlyUnverifiedTarget = 7,
    BlockerInRange = 8,
    ActionNotReady = 9,
    MovingFewTargets = 10,

    /// <summary>自動移動接手中、還沒到站停妥或站位內目標不到門檻（決策本身判「放」，由 MechaMoveController 擋下）。</summary>
    MoveHolding = 11,

    MasterOff = 100,
    LeftZone = 101,
    PlayerUnavailable = 102,
    NotGroundSupport = 103,
    EventEnded = 104,
    EventRowChanged = 105,
    NoSupportedAction = 106,
}

/// <summary>
/// 一個附近物件的純值快照。<paramref name="Ignorable"/>＝這種物件不可能是技能目標
/// （玩家、坐騎、寵物等），判定時整個略過；其餘也只有 DataId 在物件列軸的才參與判定。
/// </summary>
internal readonly record struct MechaAutoObject(
    uint DataId,
    bool IsCardStand,
    uint EntityId,
    Vector3 Position,
    float Hitbox,
    bool Ignorable);

/// <summary>
/// 判定用形狀。<paramref name="IsCone"/> 為 false 時是以自己為圓心的圓；
/// <paramref name="Margin"/> 只有避讓判定用（目標圓再外擴的公尺數）。
/// </summary>
internal readonly record struct MechaAutoShape(bool IsCone, float Radius, float FullAngleDeg, float Margin);

/// <summary>一輪決策的全部輸入。全部是純值；未設定的欄位維持預設＝最保守的一邊。</summary>
internal sealed class MechaAutoInput
{
    public bool MasterEnabled { get; init; }
    public uint ArmedEvRow { get; init; }
    public bool InCosmicZone { get; init; }
    public bool PlayerAvailable { get; init; }
    public MechaRole Role { get; init; }
    public MechaParticipation Participation { get; init; }
    public bool HasEventDetail { get; init; }
    public uint EvRow { get; init; }
    public int PersonalProgress { get; init; } = -1;
    public int PersonalProgressMax { get; init; } = -1;

    /// <summary>擋住施放的遊戲狀態名稱；<c>null</c>＝沒有。</summary>
    public string? BusyCondition { get; init; }
    public bool IsCasting { get; init; }

    /// <summary>熱鍵列上這場可自動施放的技能；0＝沒有。</summary>
    public uint ActionId { get; init; }

    /// <summary><c>GetActionStatus</c> 的結果；<c>uint.MaxValue</c>＝還沒問（決策只在其餘條件全過後才需要它）。</summary>
    public uint ActionStatus { get; init; } = uint.MaxValue;

    public Vector3 Origin { get; init; }
    public float Rotation { get; init; }
    public MechaAutoShape Narrow { get; init; }
    public MechaAutoShape Wide { get; init; }
    public IReadOnlyList<MechaAutoObject> Objects { get; init; } = [];
    public IReadOnlySet<uint> AxisPersonalIds { get; init; } = new HashSet<uint>();

    /// <summary>玩家正在移動；判不出來也當移動（只會少放）。</summary>
    public bool PlayerMoving { get; init; } = true;

    /// <summary>移動中窄形狀內至少要有幾個已驗證個人目標才放；≤1＝移動中也照樣 1 個就放。</summary>
    public int MovingMinTargets { get; init; } = MechaAutoDecision.DefaultMovingMinTargets;

    /// <summary>自己施放打中、還沒消失的目標（純值快照）；這些不算進個人目標數。</summary>
    public IReadOnlyList<MechaHitPending> HitPending { get; init; } = [];
}

/// <summary>
/// 一個「已打中、待消失」的已驗證個人目標。個人目標的 EntityId 一律是 0xE0000000、生成點同一場不重複使用，
/// 所以身分鍵＝DataId＋位置（容差 <see cref="MechaHitTracker.MatchTolerance"/>）。
/// </summary>
internal readonly record struct MechaHitPending(uint DataId, Vector3 Position, long CastTick, long ExpireTick);

/// <summary>一輪決策的結果與它的依據（診斷要印的數字都在這裡）。</summary>
internal sealed record MechaAutoResult(
    MechaAutoVerdict Verdict,
    MechaAutoReason Reason,
    uint ActionId,
    int NarrowPersonal,
    int NarrowUnverified,
    int WideBlockers,
    uint FirstBlockerDataId,
    int PendingHits = 0);

/// <summary>自我檢查對一筆「已驗證個人目標消失」的判讀。</summary>
internal enum MechaVanishVerdict
{
    Pending = 0,
    Explained = 1,
    Suspicious = 2,
    OutOfScope = 3,
}

internal static class MechaAutoDecision
{
    /// <summary>錄製驗證過「不會被別人打掉」的協助員個人目標（法恩娜兩場）。</summary>
    public static readonly IReadOnlySet<uint> VerifiedPersonalIds = new HashSet<uint> { 2014941, 2014943 };

    /// <summary>執行期的「沒有伺服器實體」值；個人目標一律是它。</summary>
    public const uint InvalidEntityId = 0xE0000000;

    public const uint CosmicDrillActionId = MechaActionShapes.CosmicDrill73ActionId;
    public const uint CosmicSuctionActionId = MechaActionShapes.CosmicSuctionActionId;

    /// <summary>自動施放只做這兩招（7.3 法恩娜兩場的協助員技能）；7.2 兩場刻意不做（沒有錄製可驗證）。</summary>
    public static bool IsSupportedAction(uint actionId)
        => actionId is CosmicDrillActionId or CosmicSuctionActionId;

    /// <summary>表上射程（Action.EffectRange）與「目標當點」時的扇形全角。避讓判定以它為底。</summary>
    private const float DrillTableRange = 4f;
    private const float SuctionTableRange = 8f;
    private const float SuctionPointAngleDeg = 90f;

    /// <summary>放完會定身約 2.0～2.6 秒 ⇒ 移動中只為 1 個目標停下不划算。設定的預設與範圍。</summary>
    public const int DefaultMovingMinTargets = 2;
    public const int MinMovingMinTargets = 1;
    public const int MaxMovingMinTargets = 3;

    /// <summary>避讓判定在目標 hitbox 之外再加的餘裕（公尺）。</summary>
    public const float WideMargin = 1f;

    /// <summary>
    /// 命中判定用的窄形狀：使用者覆蓋與內建校準值取小（目標中心在形狀內、距離加目標 hitbox）。
    /// 不支援的技能回 <c>null</c>。
    /// </summary>
    public static MechaAutoShape? NarrowShapeFor(uint actionId, float? overridePrimary, float? overrideAngleDeg)
    {
        switch (actionId)
        {
            case CosmicDrillActionId:
                return new MechaAutoShape(false, Min(MechaActionShapes.CosmicDrill73CalibratedRadius, overridePrimary), 0f, 0f);
            case CosmicSuctionActionId:
                return new MechaAutoShape(true,
                    Min(MechaActionShapes.CosmicSuctionCalibratedRadius, overridePrimary),
                    Min(MechaActionShapes.CosmicSuctionConeAngleDeg, overrideAngleDeg), 0f);
            default:
                return null;
        }

        static float Min(float builtIn, float? ov) => ov is { } v && v > 0f ? MathF.Min(builtIn, v) : builtIn;
    }

    /// <summary>避讓判定用的寬形狀：表上射程與使用者覆蓋取大，再加 <see cref="WideMargin"/>。</summary>
    public static MechaAutoShape? WideShapeFor(uint actionId, float? overridePrimary, float? overrideAngleDeg)
    {
        switch (actionId)
        {
            case CosmicDrillActionId:
                return new MechaAutoShape(false, Max(DrillTableRange, overridePrimary), 0f, WideMargin);
            case CosmicSuctionActionId:
                return new MechaAutoShape(true, Max(SuctionTableRange, overridePrimary),
                    Max(SuctionPointAngleDeg, overrideAngleDeg), WideMargin);
            default:
                return null;
        }

        static float Max(float table, float? ov) => ov is { } v ? MathF.Max(table, v) : table;
    }

    /// <summary>兩軸＋執行期特徵都同意才算「已驗證個人目標」。</summary>
    public static bool IsVerifiedPersonal(in MechaAutoObject o, IReadOnlySet<uint> axisPersonalIds)
        => VerifiedPersonalIds.Contains(o.DataId)
        && axisPersonalIds.Contains(o.DataId)
        && o.IsCardStand
        && o.EntityId == InvalidEntityId;

    public static MechaAutoResult Decide(MechaAutoInput i)
    {
        // ---- 停止條件（任何一條成立就整個停，要使用者再按一次開始）----
        if (!i.MasterEnabled)
            return Stop(MechaAutoReason.MasterOff);
        if (!i.InCosmicZone)
            return Stop(MechaAutoReason.LeftZone);
        if (!i.PlayerAvailable)
            return Stop(MechaAutoReason.PlayerUnavailable);
        if (i.Role != MechaRole.GroundSupport)
            return Stop(MechaAutoReason.NotGroundSupport);
        if (i.Participation == MechaParticipation.NotParticipating || !i.HasEventDetail)
            return Stop(MechaAutoReason.EventEnded);
        if (i.EvRow == 0 || i.EvRow != i.ArmedEvRow)
            return Stop(MechaAutoReason.EventRowChanged);
        if (!IsSupportedAction(i.ActionId))
            return Stop(MechaAutoReason.NoSupportedAction);

        // ---- 略過條件（這一輪不放，下一輪再看）----
        if (i.Participation != MechaParticipation.Participating)
            return Skip(MechaAutoReason.ParticipationUnknown, i.ActionId);
        if (i.BusyCondition != null)
            return Skip(MechaAutoReason.Busy, i.ActionId);
        if (i.IsCasting)
            return Skip(MechaAutoReason.Casting, i.ActionId);
        if (i.PersonalProgressMax <= 0 || i.PersonalProgress < 0)
            return Skip(MechaAutoReason.PersonalProgressUnknown, i.ActionId);
        if (i.PersonalProgress >= i.PersonalProgressMax)
            return Skip(MechaAutoReason.PersonalProgressFull, i.ActionId);

        int personal = 0, unverified = 0, blockers = 0, pendingHits = 0;
        uint firstBlocker = 0;
        foreach (var o in i.Objects)
        {
            if (o.Ignorable || !i.AxisPersonalIds.Contains(o.DataId))
                continue;

            if (IsVerifiedPersonal(o, i.AxisPersonalIds))
            {
                if (NarrowHit(i.Narrow, i.Origin, i.Rotation, o.Position, o.Hitbox))
                {
                    if (IsHitPending(o, i.HitPending))
                        pendingHits++;
                    else
                        personal++;
                }
                continue;
            }

            if (NarrowHit(i.Narrow, i.Origin, i.Rotation, o.Position, o.Hitbox))
                unverified++;

            if (WideTouch(i.Wide, i.Origin, i.Rotation, o.Position, o.Hitbox))
            {
                if (blockers == 0)
                    firstBlocker = o.DataId;
                blockers++;
            }
        }

        MechaAutoResult Counted(MechaAutoVerdict v, MechaAutoReason r)
            => new(v, r, i.ActionId, personal, unverified, blockers, firstBlocker, pendingHits);

        if (personal == 0)
            return Counted(MechaAutoVerdict.Skip, unverified > 0 ? MechaAutoReason.OnlyUnverifiedTarget : MechaAutoReason.NoTarget);
        if (blockers > 0)
            return Counted(MechaAutoVerdict.Skip, MechaAutoReason.BlockerInRange);
        // 排在阻擋之後：有阻擋時記的一律是 BlockerInRange（避讓才是要追的原因）；
        // 排在技能狀態之前：移動中目標不夠時不必去問遊戲技能狀態。
        if (i.PlayerMoving && personal < i.MovingMinTargets)
            return Counted(MechaAutoVerdict.Skip, MechaAutoReason.MovingFewTargets);
        if (i.ActionStatus != 0)
            return Counted(MechaAutoVerdict.Skip, MechaAutoReason.ActionNotReady);

        return Counted(MechaAutoVerdict.Cast, MechaAutoReason.None);
    }

    /// <summary>這個物件是不是已打中待消失（同 DataId、位置在容差內）。</summary>
    public static bool IsHitPending(in MechaAutoObject o, IReadOnlyList<MechaHitPending> pending)
    {
        foreach (var p in pending)
        {
            if (MechaHitTracker.SameTarget(p, o))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 決策在「其餘條件全過、只差技能可用狀態」時回 <see cref="MechaAutoReason.ActionNotReady"/>，
    /// 而且 <see cref="MechaAutoInput.ActionStatus"/> 還沒問過。呼叫端據此才去問遊戲，避免每輪都呼叫。
    /// </summary>
    public static bool NeedsActionStatus(MechaAutoResult r, MechaAutoInput i)
        => r.Reason == MechaAutoReason.ActionNotReady && i.ActionStatus == uint.MaxValue;

    /// <summary>目標中心在窄形狀內（距離加目標 hitbox；扇形只看中心的角度）。</summary>
    public static bool NarrowHit(MechaAutoShape s, Vector3 origin, float rotation, Vector3 pos, float hitbox)
    {
        var v = new Vector2(pos.X - origin.X, pos.Z - origin.Z);
        var h = MathF.Max(0f, hitbox);
        var lenSq = v.LengthSquared();
        if (lenSq > Sq(s.Radius + h))
            return false;
        if (!s.IsCone)
            return true;
        if (lenSq < 1e-6f)
            return true;

        var dir = new Vector2(MathF.Sin(rotation), MathF.Cos(rotation));
        var cos = Vector2.Dot(v, dir) / MathF.Sqrt(lenSq);
        return cos >= MathF.Cos(s.FullAngleDeg * 0.5f * MathF.PI / 180f) - 1e-6f;
    }

    /// <summary>目標圓（hitbox＋餘裕）與寬形狀有交集。</summary>
    public static bool WideTouch(MechaAutoShape s, Vector3 origin, float rotation, Vector3 pos, float hitbox)
    {
        var p = new Vector2(pos.X - origin.X, pos.Z - origin.Z);
        var r = MathF.Max(0f, hitbox) + MathF.Max(0f, s.Margin);
        var lenSq = p.LengthSquared();
        if (lenSq > Sq(s.Radius + r))
            return false;
        if (!s.IsCone || lenSq <= r * r)
            return true;

        var half = s.FullAngleDeg * 0.5f * MathF.PI / 180f;
        if (half >= MathF.PI)
            return true;
        var dir = new Vector2(MathF.Sin(rotation), MathF.Cos(rotation));
        if (Vector2.Dot(p, dir) / MathF.Sqrt(lenSq) >= MathF.Cos(half))
            return true;

        var (sin, cosH) = (MathF.Sin(half), MathF.Cos(half));
        var edgeA = new Vector2(dir.X * cosH - dir.Y * sin, dir.X * sin + dir.Y * cosH) * s.Radius;
        var edgeB = new Vector2(dir.X * cosH + dir.Y * sin, -dir.X * sin + dir.Y * cosH) * s.Radius;
        return SegDistSq(p, edgeA) <= r * r || SegDistSq(p, edgeB) <= r * r;
    }

    /// <summary>自我檢查只看離自己這麼近的消失（協助員目標約 80 公尺外會被剔除）。</summary>
    public const float SelfCheckRadius = 60f;

    /// <summary>消失前這段時間內自己施放過（含手動）＝可能是自己打的。</summary>
    public const long OwnCastWindowMs = 6000;

    /// <summary>消失後等這麼久再下結論：事件結束與繳交的訊號最多晚約 2 秒才到。</summary>
    public const long VanishGraceMs = 4000;

    /// <summary>繳交（個人進度下降）在消失前這麼久之內也算解釋得通。</summary>
    public const long TransitionLeadMs = 3000;

    /// <summary>
    /// 一筆已驗證個人目標的消失是否可疑。可疑＝60 公尺內、前 6 秒沒有自己施放、
    /// 消失前後沒有事件轉換（結束、旗標變化、繳交）。時刻都是同一個單調時鐘的毫秒；0＝從沒發生。
    /// </summary>
    public static MechaVanishVerdict ClassifyVanish(
        long vanishTick,
        float lastDistance,
        long lastOwnCastTick,
        long lastTransitionTick,
        long nowTick)
    {
        if (lastDistance > SelfCheckRadius)
            return MechaVanishVerdict.OutOfScope;
        if (lastOwnCastTick != 0 && lastOwnCastTick <= vanishTick && vanishTick - lastOwnCastTick <= OwnCastWindowMs)
            return MechaVanishVerdict.Explained;
        if (lastTransitionTick != 0
            && lastTransitionTick >= vanishTick - TransitionLeadMs
            && lastTransitionTick <= vanishTick + VanishGraceMs)
            return MechaVanishVerdict.Explained;
        if (nowTick - vanishTick < VanishGraceMs)
            return MechaVanishVerdict.Pending;
        return MechaVanishVerdict.Suspicious;
    }

    private static MechaAutoResult Stop(MechaAutoReason r) => new(MechaAutoVerdict.Stop, r, 0, 0, 0, 0, 0);

    private static MechaAutoResult Skip(MechaAutoReason r, uint actionId) => new(MechaAutoVerdict.Skip, r, actionId, 0, 0, 0, 0);

    private static float Sq(float v) => v * v;

    private static float SegDistSq(Vector2 p, Vector2 b)
    {
        var lenSq = b.LengthSquared();
        if (lenSq <= 1e-6f)
            return p.LengthSquared();
        var t = Math.Clamp(Vector2.Dot(p, b) / lenSq, 0f, 1f);
        return Vector2.DistanceSquared(p, b * t);
    }
}

/// <summary>
/// 「已打中、待消失」清單（純邏輯，只在框架執行緒用）。施放那一刻把窄形狀內的已驗證個人目標記進來；
/// 之後每輪：消失的移除、逾時還在的移除並計一次重算（可能沒打中，重新算回個人目標）。
/// 逾時＝研究量到的消失延遲上緣加約 1 秒：44925 3.5～5.5 秒→6.5 秒、44926 1.75～4.0 秒→5 秒。
/// </summary>
internal sealed class MechaHitTracker
{
    public const float MatchTolerance = 0.5f;
    public const long DrillTimeoutMs = 6500;
    public const long SuctionTimeoutMs = 5000;

    private readonly List<MechaHitPending> pending = [];

    public IReadOnlyList<MechaHitPending> Pending => pending;

    /// <summary>這一場逾時重算的總個數。</summary>
    public int Recounts { get; private set; }

    public static long TimeoutMs(uint actionId) => actionId switch
    {
        MechaAutoDecision.CosmicDrillActionId => DrillTimeoutMs,
        MechaAutoDecision.CosmicSuctionActionId => SuctionTimeoutMs,
        _ => 0,
    };

    public void Clear()
    {
        pending.Clear();
        Recounts = 0;
    }

    /// <summary>施放送出那一刻（以 <paramref name="i"/> 的位置、面向、技能為準）：窄形狀內的已驗證個人目標記成待消失。回傳記了幾個。</summary>
    public int NoteCast(MechaAutoInput i, long now)
    {
        var timeout = TimeoutMs(i.ActionId);
        if (timeout <= 0)
            return 0;
        var n = 0;
        foreach (var o in i.Objects)
        {
            if (o.Ignorable || !MechaAutoDecision.IsVerifiedPersonal(o, i.AxisPersonalIds)
                || !MechaAutoDecision.NarrowHit(i.Narrow, i.Origin, i.Rotation, o.Position, o.Hitbox))
                continue;
            Remove(o);
            pending.Add(new MechaHitPending(o.DataId, o.Position, now, now + timeout));
            n++;
        }
        return n;
    }

    /// <summary>每輪更新：消失的移除；逾時還在的移除並回傳個數（＝這輪重新算回幾個）。</summary>
    public int Update(IReadOnlyList<MechaAutoObject> objects, IReadOnlySet<uint> axisPersonalIds, long now)
    {
        var recounted = 0;
        for (var k = pending.Count - 1; k >= 0; k--)
        {
            var p = pending[k];
            var present = false;
            foreach (var o in objects)
            {
                if (o.DataId == p.DataId && MechaAutoDecision.IsVerifiedPersonal(o, axisPersonalIds)
                    && SameTarget(p, o))
                {
                    present = true;
                    break;
                }
            }
            if (present && now < p.ExpireTick)
                continue;
            pending.RemoveAt(k);
            if (present)
                recounted++;
        }
        Recounts += recounted;
        return recounted;
    }

    /// <summary>同 DataId、水平距離在 <see cref="MatchTolerance"/> 內＝同一個目標。</summary>
    public static bool SameTarget(in MechaHitPending p, in MechaAutoObject o)
    {
        if (p.DataId != o.DataId)
            return false;
        var dx = p.Position.X - o.Position.X;
        var dz = p.Position.Z - o.Position.Z;
        return dx * dx + dz * dz <= MatchTolerance * MatchTolerance;
    }

    private void Remove(in MechaAutoObject o)
    {
        for (var k = pending.Count - 1; k >= 0; k--)
        {
            if (SameTarget(pending[k], o))
                pending.RemoveAt(k);
        }
    }
}
