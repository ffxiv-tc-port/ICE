using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約：純函式，不碰 Svc、設定、遊戲結構與 Dalamud 型別；離線探針反射呼叫這些方法回放錄製，改這裡要一起改探針。
//  - 「個人目標」要兩軸都同意：資料表物件列軸（AxisPersonalIds）＋已驗證或試行清單，再加執行期
//    CardStand 與 EntityId＝0xE0000000。只過物件列軸的不打，也算避讓對象。
//  - 試行清單（渴望灣）沒有錄製驗證：判定規則與已驗證完全相同，差別只在呼叫端的提示與自我檢查的說明。
//  - 協助員一場只有一個技能、只對一種目標有效 ⇒ 只看 DataId 在物件列軸的物件，其餘一律不看。
//  - 不變式：放＝窄形狀內有已驗證個人目標且寬形狀內同類型未驗證為 0；物件列軸空＝永遠不放。
//    移動門檻只會把「放」改成「不放」，永遠不會讓原本不放的變成放。
//  - 刻意不用 MechaObjectiveTracker.OwnerOf：evRow 6 的身份分流永遠走後備，判不出歸屬。
//  - 已打中待消失（HitPending）的目標不算個人目標數：打中後要 2～5.5 秒才消失，冷卻 3 秒就好會原地空放。
//    只會讓「放」變「不放」；逾時還在由 MechaHitTracker 重新算回。
//  - 形狀三種：自身圓、扇形、前方矩形（IsRect；Radius＝長度、HalfWidth＝半寬）。寬形狀一律完整包住窄形狀再加餘裕。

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
/// 判定用形狀。<paramref name="IsCone"/> 為 false 且 <see cref="HalfWidth"/> 為 0 時是以自己為圓心的圓；
/// <see cref="HalfWidth"/> &gt; 0（非扇形）是從自己沿面向延伸的矩形，<paramref name="Radius"/> 是長度。
/// <paramref name="Margin"/> 只有避讓判定用（目標圓再外擴的公尺數）。
/// </summary>
internal readonly record struct MechaAutoShape(bool IsCone, float Radius, float FullAngleDeg, float Margin)
{
    public float HalfWidth { get; init; }

    public bool IsRect => !IsCone && HalfWidth > 0f;
}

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

    /// <summary>
    /// 試行：渴望灣兩場的協助員個人目標（2014721 水晶、2014723 菌床）。物件列特徵與法恩娜兩個相同，但沒有錄製驗證；
    /// 判定照同一套，呼叫端開始時要提示「試行」。
    /// </summary>
    public static readonly IReadOnlySet<uint> TrialPersonalIds = new HashSet<uint> { 2014721, 2014723 };

    /// <summary>這一場的物件列軸含試行目標（而且沒有已驗證目標）＝試行場次。</summary>
    public static bool IsTrialAxis(IReadOnlySet<uint> axisPersonalIds)
        => axisPersonalIds.Overlaps(TrialPersonalIds) && !axisPersonalIds.Overlaps(VerifiedPersonalIds);

    /// <summary>執行期的「沒有伺服器實體」值；個人目標一律是它。</summary>
    public const uint InvalidEntityId = 0xE0000000;

    public const uint CosmicDrillActionId = MechaActionShapes.CosmicDrill73ActionId;
    public const uint CosmicSuctionActionId = MechaActionShapes.CosmicSuctionActionId;

    /// <summary>渴望灣（7.2）兩場的協助員技能：宇宙鑽頭（前方矩形）、宇宙火焰噴射器（扇形）。試行。</summary>
    public const uint RectDrillActionId = MechaActionShapes.CosmicDrillActionId;
    public const uint FlamethrowerActionId = MechaActionShapes.CosmicFlamethrowerActionId;

    /// <summary>自動施放支援的協助員技能：法恩娜兩招（錄製驗證）＋渴望灣兩招（試行）。</summary>
    public static bool IsSupportedAction(uint actionId)
        => actionId is CosmicDrillActionId or CosmicSuctionActionId or RectDrillActionId or FlamethrowerActionId;

    /// <summary>表上射程（Action.EffectRange）與「目標當點」時的扇形全角。避讓判定以它為底。</summary>
    private const float DrillTableRange = 4f;
    private const float SuctionTableRange = 8f;
    private const float SuctionPointAngleDeg = 90f;

    /// <summary>
    /// 42150 表上矩形 7×5（全寬 5）；實機量到打得到約 3.5～4 公尺。窄形狀長度取 4−0.5（判定會再加目標 hitbox），
    /// 半寬沿用表上 2.5（沒有校準值）。寬形狀用表上 7×5：校準只說明「看得到被打掉」，伺服器判定範圍可能到表上那麼大。
    /// </summary>
    private const float RectDrillTableLength = 7f;
    private const float RectDrillTableHalfWidth = 2.5f;
    private const float RectDrillNarrowLength = 3.5f;

    /// <summary>
    /// 42258 表上扇形半徑 7、沒有角度（Omen=0）。窄形狀＝半徑 7−0.5、全角 90°（目測校準）；
    /// 寬形狀全角取繪圖預設 240°：真角度沒有量測，避讓寧寬（只會少放）。
    /// </summary>
    private const float FlamethrowerTableRange = 7f;
    private const float FlamethrowerNarrowRange = 6.5f;
    private const float FlamethrowerNarrowAngleDeg = 90f;
    private const float FlamethrowerWideAngleDeg = 240f;

    /// <summary>放完會定身約 2.0～2.6 秒 ⇒ 移動中只為 1 個目標停下不划算。設定的預設與範圍。</summary>
    public const int DefaultMovingMinTargets = 2;
    public const int MinMovingMinTargets = 1;
    public const int MaxMovingMinTargets = 3;

    /// <summary>避讓判定在目標 hitbox 之外再加的餘裕（公尺）。</summary>
    public const float WideMargin = 1f;

    /// <summary>
    /// 命中判定用的窄形狀：使用者覆蓋與內建校準值取小（目標中心在形狀內、距離加目標 hitbox）。
    /// 不支援的技能回 <c>null</c>。<paramref name="overrideHalfWidth"/> 只有矩形用。
    /// </summary>
    public static MechaAutoShape? NarrowShapeFor(uint actionId, float? overridePrimary, float? overrideAngleDeg, float? overrideHalfWidth = null)
    {
        switch (actionId)
        {
            case CosmicDrillActionId:
                return new MechaAutoShape(false, Min(MechaActionShapes.CosmicDrill73CalibratedRadius, overridePrimary), 0f, 0f);
            case CosmicSuctionActionId:
                return new MechaAutoShape(true,
                    Min(MechaActionShapes.CosmicSuctionCalibratedRadius, overridePrimary),
                    Min(MechaActionShapes.CosmicSuctionConeAngleDeg, overrideAngleDeg), 0f);
            case RectDrillActionId:
                return new MechaAutoShape(false, Min(RectDrillNarrowLength, overridePrimary), 0f, 0f)
                {
                    HalfWidth = Min(RectDrillTableHalfWidth, overrideHalfWidth),
                };
            case FlamethrowerActionId:
                return new MechaAutoShape(true,
                    Min(FlamethrowerNarrowRange, overridePrimary),
                    Min(FlamethrowerNarrowAngleDeg, overrideAngleDeg), 0f);
            default:
                return null;
        }

        static float Min(float builtIn, float? ov) => ov is { } v && v > 0f ? MathF.Min(builtIn, v) : builtIn;
    }

    /// <summary>避讓判定用的寬形狀：表上射程與使用者覆蓋取大，再加 <see cref="WideMargin"/>。</summary>
    public static MechaAutoShape? WideShapeFor(uint actionId, float? overridePrimary, float? overrideAngleDeg, float? overrideHalfWidth = null)
    {
        switch (actionId)
        {
            case CosmicDrillActionId:
                return new MechaAutoShape(false, Max(DrillTableRange, overridePrimary), 0f, WideMargin);
            case CosmicSuctionActionId:
                return new MechaAutoShape(true, Max(SuctionTableRange, overridePrimary),
                    Max(SuctionPointAngleDeg, overrideAngleDeg), WideMargin);
            case RectDrillActionId:
                return new MechaAutoShape(false, Max(RectDrillTableLength, overridePrimary), 0f, WideMargin)
                {
                    HalfWidth = Max(RectDrillTableHalfWidth, overrideHalfWidth),
                };
            case FlamethrowerActionId:
                return new MechaAutoShape(true, Max(FlamethrowerTableRange, overridePrimary),
                    Max(FlamethrowerWideAngleDeg, overrideAngleDeg), WideMargin);
            default:
                return null;
        }

        static float Max(float table, float? ov) => ov is { } v ? MathF.Max(table, v) : table;
    }

    /// <summary>兩軸＋執行期特徵都同意才算「已驗證個人目標」（試行清單同一套條件）。</summary>
    public static bool IsVerifiedPersonal(in MechaAutoObject o, IReadOnlySet<uint> axisPersonalIds)
        => (VerifiedPersonalIds.Contains(o.DataId) || TrialPersonalIds.Contains(o.DataId))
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

    /// <summary>目標中心在窄形狀內（距離加目標 hitbox；扇形只看中心的角度；矩形只在前緣加 hitbox、側邊看中心）。</summary>
    public static bool NarrowHit(MechaAutoShape s, Vector3 origin, float rotation, Vector3 pos, float hitbox)
    {
        var v = new Vector2(pos.X - origin.X, pos.Z - origin.Z);
        var h = MathF.Max(0f, hitbox);
        if (s.IsRect)
        {
            var (fwd, side) = Local(v, rotation);
            return fwd >= -1e-6f && fwd <= s.Radius + h && MathF.Abs(side) <= s.HalfWidth + 1e-6f;
        }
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
        if (s.IsRect)
        {
            var (fwd, side) = Local(p, rotation);
            var dx = MathF.Max(0f, MathF.Max(-fwd, fwd - s.Radius));
            var dy = MathF.Max(0f, MathF.Abs(side) - s.HalfWidth);
            return dx * dx + dy * dy <= r * r;
        }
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

    /// <summary>消失前這段時間內自己施放過（含手動）＝可能是自己打的。各技能的視窗都不短於這個值。</summary>
    public const long OwnCastWindowMs = 6000;

    /// <summary>42150 打中到消失量到 7.0～7.8 秒（其他三招都在 6 秒內）⇒ 取量到上緣加約 1 秒。</summary>
    public const long RectDrillOwnCastWindowMs = 9000;

    /// <summary>自己施放 <paramref name="actionId"/> 之後這麼久內的消失算「可能是自己打的」。</summary>
    public static long OwnCastWindowFor(uint actionId)
        => actionId == RectDrillActionId ? RectDrillOwnCastWindowMs : OwnCastWindowMs;

    /// <summary>「施放後 N 秒」實增診斷的 N：要等過該技能的消失延遲，否則實增被低估。</summary>
    public static long VerifyDelayFor(uint actionId)
        => actionId == RectDrillActionId ? RectDrillOwnCastWindowMs : 5000;

    /// <summary>
    /// 42150 在動畫鎖還沒結束時呼叫 UseAction 會被拒（回 false），鎖一結束就成功；鎖長不固定 ⇒ 讀當下的鎖、不寫死秒數。
    /// 回 true＝這一輪先不呼叫（不算被拒）。其他技能照舊直接呼叫。
    /// </summary>
    public static bool DeferForAnimationLock(uint actionId, float animationLock)
        => actionId == RectDrillActionId && animationLock > 0f;

    /// <summary>消失後等這麼久再下結論：事件結束與繳交的訊號最多晚約 2 秒才到。</summary>
    public const long VanishGraceMs = 4000;

    /// <summary>繳交（個人進度下降）在消失前這麼久之內也算解釋得通。</summary>
    public const long TransitionLeadMs = 3000;

    /// <summary>
    /// 一筆已驗證個人目標的消失是否可疑。可疑＝60 公尺內、上一發自己的施放（技能 <paramref name="lastOwnCastActionId"/>）
    /// 不在 <see cref="OwnCastWindowFor"/> 視窗內、消失前後沒有事件轉換（結束、旗標變化、繳交）。
    /// 時刻都是同一個單調時鐘的毫秒；0＝從沒發生。
    /// </summary>
    public static MechaVanishVerdict ClassifyVanish(
        long vanishTick,
        float lastDistance,
        long lastOwnCastTick,
        uint lastOwnCastActionId,
        long lastTransitionTick,
        long nowTick)
    {
        if (lastDistance > SelfCheckRadius)
            return MechaVanishVerdict.OutOfScope;
        if (lastOwnCastTick != 0 && lastOwnCastTick <= vanishTick
            && vanishTick - lastOwnCastTick <= OwnCastWindowFor(lastOwnCastActionId))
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

    /// <summary>相對位置轉成（沿面向的前後距離, 往右的側向距離）；面向與 Rotation 同一套（sin→X、cos→Z）。</summary>
    private static (float Forward, float Side) Local(Vector2 v, float rotation)
    {
        var (sin, cos) = (MathF.Sin(rotation), MathF.Cos(rotation));
        return (v.X * sin + v.Y * cos, v.X * cos - v.Y * sin);
    }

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
/// 逾時＝量到的消失延遲上緣加約 1 秒：44925 3.5～5.5 秒→6.5 秒、44926 1.75～4.0 秒→5 秒、42150 7.0～7.8 秒→9 秒；
/// 42258 量到 2.1～4.2 秒但沒有逾時重算過（縮短沒有量得到的好處），仍取 8 秒（偏長＝只會少放）。實際消失延遲記在 <see cref="Latencies"/> 供校準。
/// </summary>
internal sealed class MechaHitTracker
{
    public const float MatchTolerance = 0.5f;
    public const long DrillTimeoutMs = 6500;
    public const long SuctionTimeoutMs = 5000;
    public const long RectDrillTimeoutMs = 9000;
    public const long TrialTimeoutMs = 8000;

    /// <summary>逾時重算之後還繼續看這麼久：之後才消失的也記下延遲（標成逾時後），供校準逾時。</summary>
    public const long LateWatchMs = 20_000;

    private readonly List<MechaHitPending> pending = [];
    private readonly List<MechaHitPending> late = [];
    private readonly List<long> latencies = [];
    private readonly List<long> lateLatencies = [];

    public IReadOnlyList<MechaHitPending> Pending => pending;

    /// <summary>這一場逾時重算的總個數。</summary>
    public int Recounts { get; private set; }

    /// <summary>這一場「施放→消失」的延遲（毫秒）：逾時前消失的、逾時後才消失的。</summary>
    public IReadOnlyList<long> Latencies => latencies;
    public IReadOnlyList<long> LateLatencies => lateLatencies;

    public static long TimeoutMs(uint actionId) => actionId switch
    {
        MechaAutoDecision.CosmicDrillActionId => DrillTimeoutMs,
        MechaAutoDecision.CosmicSuctionActionId => SuctionTimeoutMs,
        MechaAutoDecision.RectDrillActionId => RectDrillTimeoutMs,
        MechaAutoDecision.FlamethrowerActionId => TrialTimeoutMs,
        _ => 0,
    };

    public void Clear()
    {
        pending.Clear();
        late.Clear();
        latencies.Clear();
        lateLatencies.Clear();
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
            for (var k = late.Count - 1; k >= 0; k--)
            {
                if (SameTarget(late[k], o))
                    late.RemoveAt(k);
            }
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
            var present = Present(p, objects, axisPersonalIds);
            if (present && now < p.ExpireTick)
                continue;
            pending.RemoveAt(k);
            if (present)
            {
                recounted++;
                late.Add(p);
            }
            else
            {
                latencies.Add(now - p.CastTick);
            }
        }
        for (var k = late.Count - 1; k >= 0; k--)
        {
            var p = late[k];
            if (Present(p, objects, axisPersonalIds))
            {
                if (now - p.CastTick > LateWatchMs)
                    late.RemoveAt(k);
                continue;
            }
            late.RemoveAt(k);
            lateLatencies.Add(now - p.CastTick);
        }
        Recounts += recounted;
        return recounted;
    }

    private static bool Present(in MechaHitPending p, IReadOnlyList<MechaAutoObject> objects, IReadOnlySet<uint> axisPersonalIds)
    {
        foreach (var o in objects)
        {
            if (o.DataId == p.DataId && MechaAutoDecision.IsVerifiedPersonal(o, axisPersonalIds) && SameTarget(p, o))
                return true;
        }
        return false;
    }

    /// <summary>延遲分佈的一行摘要（筆數、最小／中位／90%／最大，與每 0.5 秒一格的直方圖）。</summary>
    public static string Describe(IReadOnlyList<long> ms)
    {
        if (ms.Count == 0)
            return "0 筆";
        var s = ms.Order().ToArray();
        long Q(double q) => s[Math.Clamp((int)Math.Ceiling(q * s.Length) - 1, 0, s.Length - 1)];
        var hist = s.GroupBy(v => v / 500).OrderBy(g => g.Key).Select(g => $"{g.Key * 0.5:F1}～{(g.Key + 1) * 0.5:F1}s:{g.Count()}");
        return $"{s.Length} 筆 最小 {s[0]} / 中位 {Q(0.5)} / 90% {Q(0.9)} / 最大 {s[^1]} ms；{string.Join(" ", hist)}";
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
