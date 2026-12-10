using Dalamud.Game.ClientState.Conditions;
using ECommons.GameHelpers;
using ICE.IPC;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Utilities.MechaOps;

// 本檔契約（紅線例外：協助員整串 報名→傳送→等待→加入→開始，使用者裁決）：
//  - 每次手動開始／停止、設定預設關、Running 不持久化；中選駕駛員就整串停並提示；DisablePlugin 照 StopReasons.StopsMechaChain 停（使用者停止、ICE.Disable 急停、離區、出錯；ICE 自己沒事做不停）。
//  - Talk 只在目標是這個 NPC（或沒有目標）時翻頁、文字等於 TALK_CHOICES2 的選項、文字等於 QUESTION 的確認框「是」；絕不用索引、絕不點 _ToDoList（加入走 MechaJoinPress）。
//  - 對話期間 YesAlready／TextAdvance 被 YesAlreadyManager 暫停；YesAlready 有載入卻鎖不到就不對話。
//  - 不跨幀保存原生指標：NPC 只存 GameObjectId、每次照 id 重找；視窗每次照名字重找。時機判斷在 MechaJoinDecision。

internal enum MechaJoinPhase
{
    Off = 0,
    WaitNext = 1,
    Travel = 2,
    Ready = 3,
    Dialog = 4,
    Teleport = 5,
    AtSite = 6,
    Joined = 7,
    Leaving = 8,
}

/// <summary>機甲行動協助員「自動參加（整串）」的執行期狀態機。只在框架執行緒呼叫。</summary>
internal static class MechaJoinChain
{
    private const string Prefix = "[MechaJoin]";
    private const long TickIntervalMs = 100;
    private const long InteractRetryMs = 8_000;
    private const int MaxInteracts = 3;
    private const long NpcSearchTimeoutMs = 10_000;
    private const long CastStartGraceMs = 15_000;
    private const float NpcNearRange = 8f;
    private const float NpcWalkFromRange = 80f;
    private const float ApproachOffset = 3f;
    private const long LeavingTimeoutMs = 60_000;
    private const long AfterChooseMs = 5_000;
    private const int DialogGraceSec = 15;
    private const long RoleUnknownJoinMs = 10_000;
    private const long ProgressFreshMs = 2_000;

    public static bool Running { get; private set; }
    public static MechaJoinPhase Phase { get; private set; }
    public static string LastStopText { get; private set; } = "";
    public static MechaJoinReason LastSkip { get; private set; }

    /// <summary>目前盯的那一場（開始時刻、事件列）；0＝沒有。</summary>
    public static int TargetStart => target.Start;
    public static uint TargetRow => target.Row;
    public static long ServerNow => serverNow;

    public static int EventsSeen => eventsSeen;
    public static int Joins => joins;

    private readonly record struct Target(int Start, int End, uint Row);
    private static Target target;
    private static long serverNow;
    private static ushort zoneAtStart;
    private static long unavailableSince;
    private static long lastTick;
    private static int eventsSeen, joins;
    private static readonly Dictionary<MechaJoinReason, int> skipCounts = [];
    private static readonly HashSet<long> doneEvents = [];
    private static readonly HashSet<string> spoken = [];

    private static DutyReturnCaster? returner;
    private static long travelStartTick, returnDoneTick, npcSearchSince;
    private static ulong npcId;
    private static int interacts;
    private static long lastInteractTick, choseTick, yesTick;
    private static bool sawWarpClosed, sawBetween, loggedMenu, talkTargetMismatchLogged;
    private static long landedServer;
    private static bool joinNoticeSent, castStartedByChain, castNotified;
    private static long joinedTick, leavingSince, participatingSince;
    private static int pressAttempts;
    private static long lastPressTick;
    private static bool joinableLogged;
    private static MechaPressReason pressFallbackLogged;
    private static uint pressRefusedRow;
    private static bool cond101Logged;
    private static bool teleportedByChain;
    private static DutyReturnCaster? leaveReturner;
    private static MechaReturnReason returnWaitLogged;

    private static int extraThisEvent, extraTotal, extraEvents, extraLanded;
    private static long extraLateSum;
    private static double extraEstLast;
    private static string extraEstDetail = "";
    // 盯上這一場時的製作失敗累計；之後有增加＝「這一輪已有製作失敗」，不再多解、提前量回到固定值。
    private static int failuresAtTarget;
    private static int pauseLeadSec = MechaJoinDecision.PauseLeadSec;
    private static long pauseLeadAt;
    private static int pauseLeadLogged;
    // 已決定多解、下一個任務還沒出現：同一串安全點（交件後→金星檢查後、手動模式空轉）不重複計數。
    private static bool extraAwaitingMission;
    private static MechaJoinReason worthSkipReason = MechaJoinReason.IceNotIdleInTime;
    // 手動模式等多解任務時安全點每幾幀就判一次：照常前往的判斷 10 秒內只印一行，略過一定印。
    private static long progressLoggedTick;

    // ────────────────────────────────────────────────────────────────────
    //  給其他模組讀的旗標
    // ────────────────────────────────────────────────────────────────────

    /// <summary>YesAlready／TextAdvance 要暫停：在 NPC 旁等窗、對話、傳送中。</summary>
    public static bool WantsDialogLock => Running && Phase is MechaJoinPhase.Ready or MechaJoinPhase.Dialog or MechaJoinPhase.Teleport;

    /// <summary>AutoRetainer 要壓住：整串讓 ICE 停著，或傳送窗前 60 秒到事件結束。</summary>
    public static bool HoldAutoRetainer
        => Running && target.Start > 0
           && (MechaJoinDecision.HoldAutoRetainer(serverNow, target.Start, target.End, MechaJoinIcePause.PausedByChain)
               || Phase is MechaJoinPhase.Travel or MechaJoinPhase.Ready or MechaJoinPhase.Dialog or MechaJoinPhase.Teleport
                   or MechaJoinPhase.AtSite or MechaJoinPhase.Joined
               || leaveReturner != null);

    /// <summary>傳送落地前後要事件標記（算落點到標記距離）。</summary>
    public static bool WantsMarkers => Running && Phase is MechaJoinPhase.Teleport or MechaJoinPhase.AtSite;

    // ────────────────────────────────────────────────────────────────────
    //  開始／停止
    // ────────────────────────────────────────────────────────────────────

    public static bool CanStart(out string why)
    {
        var setting = C.MechaHelperAutoJoin;
        var zone = setting && Player.Available && PlayerHelper.IsInCosmicZone();
        var npc = zone && MechaJoinNpc.EnsureLoaded();
        why = MechaJoinDecision.StartBlock(setting, zone, npc, MechaJoinPress.FlagsOffsetVerified) switch
        {
            MechaStartBlock.SettingOff => "Turned off in settings".Loc(),
            MechaStartBlock.NotInZone => "Only in a cosmic exploration zone".Loc(),
            MechaStartBlock.NoNpcData => "Cannot find the mecha ops NPC in the game data".Loc(),
            MechaStartBlock.PilotFlagsUnverified => "Cannot verify the pilot application flags against the game (the game may have been updated), so auto-join stays off".Loc(),
            _ => "",
        };
        return why.Length == 0;
    }

    public static void Start()
    {
        if (Running || !CanStart(out _))
            return;

        Running = true;
        Phase = MechaJoinPhase.WaitNext;
        zoneAtStart = (ushort)Player.Territory;
        target = default;
        eventsSeen = joins = 0;
        extraTotal = extraEvents = extraLanded = 0;
        extraLateSum = 0;
        skipCounts.Clear();
        doneEvents.Clear();
        spoken.Clear();
        LastSkip = MechaJoinReason.None;
        unavailableSince = 0;
        ResetEventState();

        IceLogging.Info(
            $"開始：區域={zoneAtStart}；遲到上限={LateLimit()} 秒；ICE 在跑時={(C.MechaJoinPauseIce ? "做完目前任務就暫停" : "只在閒置時參加")}"
            + $"；打完接回={(C.MechaJoinResumeIce ? "開" : "關")}；打完宇宙返回={(C.MechaJoinReturnToBase ? "開" : "關")}；自動施放總開關={(C.MechaHelperAutoCast ? "開" : "關")}"
            + $"；回據點提前 {MechaJoinDecision.TravelLeadSec} 秒；ICE 暫停提前至少 {MechaJoinDecision.PauseLeadSec} 秒（開多解時依該任務 P90 往前推，上限 {MechaJoinDecision.MaxPauseLeadSec}）"
            + $"；駕駛申請／中選旗標位移={MechaJoinPress.FlagsCheckText}"
            + $"；自動按加入行動={(C.MechaJoinAutoPress ? "開" : "關")}（{(MechaJoinPress.Available ? "可用：" + MechaJoinPress.AddressText : "不可用：" + MechaJoinPress.FailureReason)}）"
            + $"；等待期多解任務={(C.MechaJoinExtraMission ? $"開（容許晚到 {ExtraLate()} 秒）" : "關")}"
            + $"；依事件進度估結束＝線性外推（多解留金牌 {MechaJoinDecision.GoldNeedSec} 秒；出發前估在最快落地 {MechaJoinDecision.SkipTravelSec}＋{MechaJoinDecision.EndMarginSec} 秒內結束就略過）",
            Prefix);
        Chat("Ground support auto-join started. It waits for each mecha event, takes you there and joins; press Stop to end.".Loc());
    }

    /// <summary>停止並清理（暫停旗標、對話鎖、AR 租約、自己的導航、自己開的自動施放）。沒在跑時什麼都不做。</summary>
    public static void Stop(string reasonText, bool chat = false)
    {
        if (!Running)
            return;
        Running = false;
        var phase = Phase;
        Phase = MechaJoinPhase.Off;
        LastStopText = reasonText;

        MechaJoinIcePause.Withdraw("整串停止", forgetPause: true);
        if (castStartedByChain)
            MechaAutoCast.Stop(reasonText, chat: false);
        StopOwnNav("整串停止");
        YesAlreadyManager.Tick();
        TextAdvancedManager.Tick();
        P.AutoRetainer?.Sync(SchedulerMain.State != IceState.Idle);

        IceLogging.Info(
            $"停止：原因={reasonText}；停在 {phase}；看過 {eventsSeen} 場、加入 {joins} 場"
            + $"；略過={(skipCounts.Count == 0 ? "-" : string.Join(",", skipCounts.Select(kv => $"{kv.Key}:{kv.Value}")))}"
            + $"；多解任務 {extraTotal} 個（{extraEvents} 場；其中落地 {extraLanded} 場、平均晚到 {(extraLanded > 0 ? (extraLateSum / (double)extraLanded).ToString("F0") : "-")} 秒）",
            Prefix);
        if (chat)
            Svc.Chat.Print("[I.C.E.] " + "Ground support auto-join stopped: ??".Loc(reasonText));
        ResetEventState();
        target = default;
    }

    /// <summary>角色不可用（讀取中、登出）：傳送造成的短暫讀取不算，超過 30 秒才停。</summary>
    public static void OnPlayerUnavailable()
    {
        if (!Running)
            return;
        var now = Environment.TickCount64;
        if (Phase == MechaJoinPhase.Teleport)
            sawBetween = true;
        if (unavailableSince == 0)
            unavailableSince = now;
        else if (MechaJoinDecision.UnavailableTooLong(now - unavailableSince))
            Stop(ReasonText(MechaJoinReason.PlayerUnavailable), chat: true);
    }

    // ────────────────────────────────────────────────────────────────────
    //  排程安全點用
    // ────────────────────────────────────────────────────────────────────

    /// <summary>ICE 走到安全點時還值不值得停：整串還在、目標還在、離遲到上限還夠走過去。</summary>
    public static bool PauseStillWorthIt(out string why)
    {
        if (!Running || target.Start == 0)
        {
            why = "整串沒在等這一場";
            return false;
        }
        worthSkipReason = MechaJoinReason.IceNotIdleInTime;
        if (!MechaJoinDecision.WorthPausing(serverNow, target.Start, LateLimit()))
        {
            why = $"已經太晚（相對開始 {serverNow - target.Start:+0;-0;0} 秒）";
            return false;
        }
        if (EndsBeforeArrival(Progress(), "安全點", out why))
        {
            worthSkipReason = MechaJoinReason.EndsBeforeArrival;
            return false;
        }
        why = "";
        return true;
    }

    /// <summary>整串已為這一場出發（前往～加入）時 ICE 被啟動：回 true＝呼叫端不要啟動，改由整串打完這場接回。</summary>
    public static bool TryDeferIceStart()
    {
        if (!Running || target.Start == 0 || Phase < MechaJoinPhase.Travel || Phase > MechaJoinPhase.Joined)
            return false;
        var first = !MechaJoinIcePause.StartDeferred;
        MechaJoinIcePause.DeferStart($"階段 {Phase}，evRow {target.Row}，相對開始 {serverNow - target.Start} 秒");
        if (first)
            Chat("This mecha event is already under way; ICE takes over after it ends. To skip this event, press \"Stop Auto-Join\", then start ICE again.".Loc());
        return true;
    }

    public static void NotePauseTooLate(string why)
    {
        if (target.Start == 0)
            return;
        SkipEvent(worthSkipReason, why);
    }

    /// <summary>目前這一場的全場進度與估計結束（相對開始秒，0＝不知道）；讀不到或不是這一場時 P／PMax 為 -1。</summary>
    private static (int P, int PMax, int EstEnd) Progress()
    {
        var d = MechaOpsMonitor.EventDetail;
        if (d == null || d.EventStart != target.Start || d.DataRowId != target.Row
            || Environment.TickCount64 - d.SampledTick > ProgressFreshMs)
            return (-1, -1, 0);
        return (d.Progress, d.ProgressMax, MechaJoinDecision.EstimateEndRel(serverNow, target.Start, target.End, d.Progress, d.ProgressMax));
    }

    private static string ProgressText((int P, int PMax, int EstEnd) p)
    {
        if (p.PMax < 0)
            return "事件進度讀不到";
        var pct = p.PMax > 0 ? $"（{100.0 * p.P / p.PMax:F0}%）" : "";
        var est = p.EstEnd > 0 ? $"估相對開始 {p.EstEnd:+0;-0;0} 秒結束"
            : serverNow - target.Start <= 0 ? "開始前不估" : "估不出結束";
        return $"事件進度 {p.P}/{p.PMax}{pct}，{est}";
    }

    /// <summary>出發前的進度判斷：估計在最快落地前就結束＝回 true（呼叫端略過）。</summary>
    private static bool EndsBeforeArrival((int P, int PMax, int EstEnd) p, string where, out string why)
    {
        var rel = serverNow - target.Start;
        var skip = MechaJoinDecision.EndsBeforeArrival(serverNow, target.Start, p.EstEnd);
        var tick = Environment.TickCount64;
        if (rel > 0 && (skip || tick - progressLoggedTick >= 10_000))
        {
            progressLoggedTick = tick;
            IceLogging.Info(
                $"進度判斷（{where}）：{ProgressText(p)}；相對開始 {rel:+0;-0;0} 秒、最快落地 {rel + MechaJoinDecision.SkipTravelSec:+0;-0;0} 秒"
                + $"；決定={(skip ? "略過（到場前就結束）" : "照常前往")}",
                Prefix);
        }
        why = skip ? $"依事件進度 {(p.PMax > 0 ? 100.0 * p.P / p.PMax : 0):F0}% 估約開始後 {p.EstEnd} 秒結束" : "";
        return skip;
    }

    /// <summary>
    /// 安全點呼叫（<see cref="PauseStillWorthIt"/> 已通過）：回 true＝讓 ICE 再解一個任務、這次不停。
    /// 下一個任務出現前的重複呼叫只重判時間、不重複計數；時間不夠了就收回這一個並停下。
    /// </summary>
    public static bool TryExtraMission(string where)
    {
        if (!Running || target.Start == 0)
            return false;
        var rel = serverNow - target.Start;
        var est = extraAwaitingMission ? extraEstLast : EstimateNextMission(out extraEstDetail);
        var prog = Progress();
        var r = MechaJoinDecision.ApplyCraftFailure(MechaJoinDecision.ApplyEndEstimate(
            MechaJoinDecision.DecideExtraMission(serverNow, target.Start, LateLimit(), C.MechaJoinExtraMission, ExtraLate(), est), prog.EstEnd),
            CraftFailedThisRound());

        if (extraAwaitingMission)
        {
            if (r.Continue)
                return true;
            extraAwaitingMission = false;
            extraThisEvent--;
            extraTotal--;
            if (extraThisEvent == 0)
                extraEvents--;
            IceLogging.Info($"不再多解（下一個任務還沒開始，{ExtraReasonLog(r, est)}）；安全點={where}；相對開始 {rel:+0;-0;0} 秒；{ProgressText(prog)}", Prefix);
            return false;
        }

        if (!r.Continue)
        {
            IceLogging.Info($"不再多解（{ExtraReasonLog(r, est)}）；安全點={where}；相對開始 {rel:+0;-0;0} 秒；本場已多解 {extraThisEvent} 個；{ProgressText(prog)}", Prefix);
            return false;
        }

        if (extraThisEvent == 0)
            extraEvents++;
        extraThisEvent++;
        extraTotal++;
        extraEstLast = est;
        extraAwaitingMission = true;
        IceLogging.Info(
            $"多解一個任務：估 {est:F0} 秒（{extraEstDetail}）、預計落地相對開始 {r.LandRel:+0;-0;0} 秒（容許晚到 {Math.Min(ExtraLate(), LateLimit())} 秒）"
            + $"；本場第 {extraThisEvent} 個；安全點={where}；相對開始 {rel:+0;-0;0} 秒；{ProgressText(prog)}",
            Prefix);
        return true;
    }

    /// <summary>
    /// 下一個任務的估時：該任務（進行中的；沒有就最近交件的那個）最近幾筆的 P90，與全部任務最近幾筆的 p75 取大。
    /// 只取有交件時間的紀錄。
    /// </summary>
    private static double EstimateNextMission(out string detail)
    {
        var recs = new List<(long At, double Sec, uint Id)>();
        foreach (var (id, cfg) in C.MissionConfig)
        {
            if (cfg?.TurninRecords is not { } list)
                continue;
            foreach (var t in list)
                if (t != null && t.At > 0)
                    recs.Add((t.At, t.Time, id));
        }
        recs.Sort((a, b) => a.At.CompareTo(b.At));
        var from = Math.Max(0, recs.Count - MechaJoinDecision.ExtraHistoryCount);
        var any = MechaJoinDecision.EstimateMissionSec(recs.Skip(from).Select(x => x.Sec).ToList());
        var mission = CosmicHelper.CurrentLunarMission != 0 ? CosmicHelper.CurrentLunarMission : recs.Count > 0 ? recs[^1].Id : 0u;
        var same = recs.Where(x => x.Id == mission).Select(x => x.Sec).ToList();
        var p90 = MechaJoinDecision.EstimateMissionP90Sec(same);
        detail = $"任務 {mission} 最近 {Math.Min(same.Count, MechaJoinDecision.ExtraHistoryCount)} 筆 P90 {(p90 > 0 ? p90.ToString("F0") : "-")} 秒、全部任務 p75 {(any > 0 ? any.ToString("F0") : "-")} 秒，取大";
        return MechaJoinDecision.CombineEstimate(p90, any);
    }

    private static bool CraftFailedThisRound() => CraftProgressGuard.SynthesisFailureCount > failuresAtTarget;

    /// <summary>這一場的 ICE 暫停提前量（每 30 秒重算一次；換值時記一行）。</summary>
    private static int CurrentPauseLead(long now)
    {
        if (pauseLeadAt != 0 && now - pauseLeadAt < 30_000)
            return pauseLeadSec;
        pauseLeadAt = now;
        var failed = CraftFailedThisRound();
        var detail = "";
        var est = C.MechaJoinExtraMission && !failed ? EstimateNextMission(out detail) : 0;
        pauseLeadSec = MechaJoinDecision.PauseLeadFor(C.MechaJoinExtraMission, failed, ExtraLate(), LateLimit(), est);
        if (pauseLeadSec != pauseLeadLogged)
        {
            pauseLeadLogged = pauseLeadSec;
            IceLogging.Info(
                $"ICE 暫停提前量＝{pauseLeadSec} 秒（evRow {target.Row}，離開始 {target.Start - serverNow} 秒；"
                + (!C.MechaJoinExtraMission ? "多解沒開，用固定值" : failed ? "這一輪已有製作失敗，用固定值" : est > 0 ? $"估 {est:F0} 秒：{detail}" : "估不出，用固定值")
                + "）", Prefix);
        }
        return pauseLeadSec;
    }

    private static string ExtraReasonLog(MechaExtraResult r, double est) => r.Reason switch
    {
        MechaExtraReason.SettingOff => "設定關",
        MechaExtraReason.NoTime => "伺服器時間取不到",
        MechaExtraReason.NoEstimate => $"有交件時間的任務紀錄不到 {MechaJoinDecision.ExtraMinHistory} 筆，估不出長度",
        MechaExtraReason.WouldBeLate => $"估 {est:F0} 秒、預計落地相對開始 {r.LandRel:+0;-0;0} 秒，超過容許晚到 {Math.Min(ExtraLate(), LateLimit())} 秒",
        MechaExtraReason.PastLateLimit => $"估 {est:F0} 秒，解完離遲到上限 {LateLimit()} 秒不到 {MechaJoinDecision.TravelBudgetSec} 秒",
        MechaExtraReason.EventEndsSoon => $"估 {est:F0} 秒、預計落地相對開始 {r.LandRel:+0;-0;0} 秒，離事件估計結束不到拿金牌要的 {MechaJoinDecision.GoldNeedSec} 秒",
        MechaExtraReason.CraftFailed => $"這一輪已有製作失敗（盯上這一場以來 {CraftProgressGuard.SynthesisFailureCount - failuresAtTarget} 次），任務可能遠超過估時 {est:F0} 秒",
        _ => r.Reason.ToString(),
    };

    /// <summary>因多解任務而沒趕上這一場：聊天欄講一次（每場最多一次，跟著略過或本場結束走）。</summary>
    private static void NoteExtraSkip(string why)
    {
        var text = "Skipped this mecha event because of the extra ICE mission (estimated ?? s): ??.".Loc(extraEstLast.ToString("F0"), why);
        if (SchedulerMain.State != IceState.Idle)
            text += " " + "ICE keeps doing missions.".Loc();
        Chat(text);
    }

    private static bool ExtraCaused(MechaJoinReason r)
        => extraThisEvent > 0 && Phase < MechaJoinPhase.AtSite
           && r is MechaJoinReason.IceNotIdleInTime or MechaJoinReason.TooLate or MechaJoinReason.EventOver or MechaJoinReason.EndsBeforeArrival;

    // ────────────────────────────────────────────────────────────────────
    //  每幀
    // ────────────────────────────────────────────────────────────────────

    public static void Tick()
    {
        if (!Running)
            return;
        unavailableSince = 0;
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
            IceLogging.Error($"整串這一輪失敗，已停止（ICE 其他功能不受影響）：{ex}", Prefix);
            Stop("Game function unavailable".Loc(), chat: true);
        }
    }

    private static void TickInner(long now)
    {
        if (!C.MechaHelperAutoJoin)
        {
            Stop(ReasonText(MechaJoinReason.SettingOff));
            return;
        }
        if (!PlayerHelper.IsInCosmicZone() || Player.Territory != zoneAtStart)
        {
            Stop(ReasonText(MechaJoinReason.LeftZone), chat: true);
            return;
        }
        if (MechaOpsMonitor.EventFlagsValid
            && ((MechaOpsMonitor.EventFlags & WKSEventModuleFlag.PilotApplicationAccepted) != 0 || MechaOpsMonitor.Role == MechaRole.Pilot))
        {
            Stop(ReasonText(MechaJoinReason.PilotSelected), chat: true);
            return;
        }
        if (castStartedByChain && !MechaAutoCast.Running && MechaAutoCast.SelfCheckTriggered)
        {
            Stop(ReasonText(MechaJoinReason.SelfCheck), chat: true);
            return;
        }

        RefreshTarget();
        if (target.Start == 0)
            return;
        if (extraAwaitingMission && CosmicHelper.CurrentLunarMission != 0)
            extraAwaitingMission = false;

        if (SchedulerMain.State != IceState.Idle && Phase >= MechaJoinPhase.Travel && Phase <= MechaJoinPhase.Joined)
        {
            MechaJoinIcePause.Withdraw("ICE 被啟動", forgetPause: true);
            SkipEvent(MechaJoinReason.IceStartedByUser, "");
            return;
        }

        switch (Phase)
        {
            case MechaJoinPhase.WaitNext:
            case MechaJoinPhase.Travel:
            case MechaJoinPhase.Ready:
                TickBeforeTeleport(now);
                break;
            case MechaJoinPhase.Dialog:
                TickDialog(now);
                break;
            case MechaJoinPhase.Teleport:
                TickTeleport(now);
                break;
            case MechaJoinPhase.AtSite:
            case MechaJoinPhase.Joined:
                TickAtSite(now);
                break;
            case MechaJoinPhase.Leaving:
                TickLeaving();
                break;
        }
    }

    /// <summary>挑排程裡最早、還沒結束、還沒處理過的一場；目標換了就重設這一場的狀態。</summary>
    private static void RefreshTarget()
    {
        var schedule = MechaOpsMonitor.Schedule;
        serverNow = schedule.Count > 0 ? schedule[0].ServerTimeNow : 0;

        if (target.Start != 0)
        {
            var entry = schedule.FirstOrDefault(e => e.EventStart == target.Start && e.DataRowId == target.Row);
            var stillScheduled = entry != null;
            var active = entry != null && (entry.Flags & WKSMechaEventFlag.IsEventActive) != 0;
            if (Phase != MechaJoinPhase.Leaving && serverNow > 0
                && MechaJoinDecision.IsEventOver(serverNow, target.Start, target.End, stillScheduled, active))
                OnEventOver();
            return;
        }

        if (serverNow <= 0)
            return;
        MechaScheduleEntry? best = null;
        foreach (var e in schedule)
        {
            var end = e.EventEnd > 0 ? e.EventEnd : e.EventStart + 600;
            if (end <= serverNow || doneEvents.Contains(Key(e.EventStart, e.DataRowId)))
                continue;
            if (best == null || e.EventStart < best.EventStart)
                best = e;
        }
        if (best == null)
            return;

        target = new Target(best.EventStart, best.EventEnd > 0 ? best.EventEnd : best.EventStart + 600, best.DataRowId);
        eventsSeen++;
        ResetEventState();
        Phase = MechaJoinPhase.WaitNext;
        IceLogging.Info(
            $"下一場：evRow={target.Row}（{MechaObjectNames.EventName(target.Row) ?? "?"}）；離開始 {target.Start - serverNow} 秒；離傳送窗約 {target.Start - MechaJoinDecision.TeleportWindowLeadSec - serverNow} 秒",
            Prefix);
    }

    private static void TickBeforeTeleport(long now)
    {
        // 提前量之前沒有任何事要做（中選駕駛員已在 TickInner 判過）；省掉每 100 ms 的物件表掃描與 IPC。
        var lead = CurrentPauseLead(now);
        if (serverNow > 0 && serverNow - target.Start < -lead)
            return;
        var entry = MechaOpsMonitor.Schedule.FirstOrDefault(e => e.EventStart == target.Start && e.DataRowId == target.Row);
        var flags = MechaOpsMonitor.EventFlagsValid ? MechaOpsMonitor.EventFlags : 0;
        var nearNpc = MechaJoinNpc.TryFind(out var foundId, out var npcPos, out var npcDist) && npcDist <= NpcNearRange;
        var input = new MechaJoinInput
        {
            NowServer = serverNow,
            EvStart = target.Start,
            RegistrationEnd = entry?.RegistrationEnd ?? 0,
            TeleportFlag = entry != null && (entry.Flags & WKSMechaEventFlag.GroundSupportTeleportOpen) != 0,
            TeleportStart = entry?.TeleportStart ?? 0,
            LateLimitSec = LateLimit(),
            PauseIceMode = C.MechaJoinPauseIce,
            IceRunning = SchedulerMain.State != IceState.Idle,
            HasMission = CosmicHelper.CurrentLunarMission != 0,
            PausedByChain = MechaJoinIcePause.PausedByChain,
            PilotSubmitted = (flags & WKSEventModuleFlag.PilotApplicationSubmitted) != 0,
            PilotAccepted = (flags & WKSEventModuleFlag.PilotApplicationAccepted) != 0,
            Role = MechaOpsMonitor.Role,
            JobEligible = Player.JobId is >= 8 and <= 18,
            NearNpc = nearNpc && Phase == MechaJoinPhase.Ready,
            AlreadyThere = MechaOpsMonitor.GetParticipation(out _) == MechaParticipation.Participating
                           || MechaJoinProbe.ArrivedEventStart == target.Start,
            OtherPluginBusy = OtherPluginBusy(out _),
            PauseLeadSec = lead,
        };
        var r = MechaJoinDecision.Decide(input);

        switch (r.Step)
        {
            case MechaJoinStep.StopChain:
                Stop(ReasonText(r.Reason), chat: true);
                return;
            case MechaJoinStep.Skip:
                SkipEvent(r.Reason, "");
                return;
            case MechaJoinStep.RequestIcePause:
                MechaJoinIcePause.Request($"evRow {target.Row}，相對開始 {serverNow - target.Start} 秒");
                return;
            case MechaJoinStep.AlreadyThere:
                landedServer = serverNow;
                Phase = MechaJoinPhase.AtSite;
                IceLogging.Info($"已經在現場（相對開始 {serverNow - target.Start} 秒），直接等加入", Prefix);
                return;
            case MechaJoinStep.Wait:
                if (Phase == MechaJoinPhase.Ready && !nearNpc)
                    Phase = MechaJoinPhase.Travel;
                if (Phase == MechaJoinPhase.Travel && r.Reason == MechaJoinReason.None)
                    StepTravel(now, foundId, npcPos, npcDist);
                return;
            case MechaJoinStep.GoToNpc:
                if (travelStartTick == 0)
                {
                    var prog = Progress();
                    if (EndsBeforeArrival(prog, "前往 NPC 前", out var endWhy))
                    {
                        SkipEvent(MechaJoinReason.EndsBeforeArrival, endWhy);
                        return;
                    }
                    travelStartTick = now;
                    IceLogging.Info(
                        $"前往 NPC：相對開始 {serverNow - target.Start} 秒；距離 {(foundId != 0 ? npcDist.ToString("F0") + " m" : "不在附近")}；{ProgressText(prog)}",
                        Prefix);
                }
                Phase = MechaJoinPhase.Travel;
                StepTravel(now, foundId, npcPos, npcDist);
                return;
            case MechaJoinStep.TalkNow:
                if (EndsBeforeArrival(Progress(), "對話前", out var talkWhy))
                {
                    SkipEvent(MechaJoinReason.EndsBeforeArrival, talkWhy);
                    return;
                }
                BeginDialog(now);
                return;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    //  回據點、走到 NPC
    // ────────────────────────────────────────────────────────────────────

    private static void StepTravel(long now, ulong foundId, Vector3 npcPos, float npcDist)
    {
        if (foundId != 0 && npcDist <= NpcWalkFromRange)
        {
            returner = null;
            npcSearchSince = 0;
            if (returnDoneTick == 0)
                returnDoneTick = now;
            var arrived = npcDist <= NpcApproach.ArrivedRange && !(P.Navmesh.Installed && P.Navmesh.IssuedPathfind);
            if (!arrived)
            {
                if (!P.Navmesh.Installed)
                {
                    SkipEvent(MechaJoinReason.NoNavmesh, "");
                    return;
                }
                if (OtherPluginBusy(out _))
                    return;
                arrived = NpcApproach.Step(ApproachInfo(npcPos)) && npcDist <= NpcNearRange;
            }
            if (arrived)
            {
                npcId = foundId;
                Phase = MechaJoinPhase.Ready;
                IceLogging.Info(
                    $"到 NPC 旁：回據點 {(returnDoneTick - travelStartTick) / 1000.0:F1} 秒＋走路 {(now - returnDoneTick) / 1000.0:F1} 秒；相對開始 {serverNow - target.Start} 秒",
                    Prefix);
            }
            return;
        }

        if (Task_Repair.TryGetHubCenter(out var center) && Player.DistanceTo(new Vector2(center.X, center.Z)) < Task_Repair.HubRadius)
        {
            if (npcSearchSince == 0)
                npcSearchSince = now;
            else if (now - npcSearchSince > NpcSearchTimeoutMs)
                SkipEvent(MechaJoinReason.NpcNotFound, "");
            return;
        }

        if (returner == null)
        {
            returner = new DutyReturnCaster();
            returner.Start();
            IceLogging.Info("回據點：用宇宙返回", Prefix);
        }
        switch (returner.Step(out var giveUp))
        {
            case DutyReturnCaster.Outcome.Arrived:
                IceLogging.Info($"回據點完成：{returner.ElapsedSec:F1} 秒、施放 {returner.Casts} 次", Prefix);
                returnDoneTick = now;
                returner = null;
                break;
            case DutyReturnCaster.Outcome.GaveUp:
                returner = null;
                SkipEvent(MechaJoinReason.ReturnFailed, giveUp);
                break;
        }
    }

    /// <summary>NPC 前方 3 公尺（朝自己這側）當走路終點；只在這一幀用。</summary>
    private static NpcData.NPCInfo ApproachInfo(Vector3 npcPos)
    {
        var self = Player.Object?.Position ?? npcPos;
        var dir = new Vector3(self.X - npcPos.X, 0, self.Z - npcPos.Z);
        var len = dir.Length();
        var point = len > 0.1f ? npcPos + dir / len * ApproachOffset : npcPos;
        return new NpcData.NPCInfo
        {
            Name = "機甲行動 NPC",
            NpcLocation = npcPos,
            Corner1 = point,
            Corner2 = point,
            Corner3 = point,
            Corner4 = point,
        };
    }

    // ────────────────────────────────────────────────────────────────────
    //  對話
    // ────────────────────────────────────────────────────────────────────

    private static void BeginDialog(long now)
    {
        if (!DialogLocksHeld(out var lockWhy))
        {
            SkipEvent(MechaJoinReason.LockUnavailable, lockWhy);
            return;
        }
        Phase = MechaJoinPhase.Dialog;
        interacts = 0;
        lastInteractTick = 0;
        choseTick = yesTick = 0;
        sawWarpClosed = false;
        loggedMenu = false;
        IceLogging.Info($"對話開始：相對開始 {serverNow - target.Start} 秒；任務={CosmicHelper.CurrentLunarMission}；{ProgressText(Progress())}", Prefix);
        TickDialog(now);
    }

    private static void TickDialog(long now)
    {
        if (!DialogLocksHeld(out var lockWhy))
        {
            SkipEvent(MechaJoinReason.LockUnavailable, lockWhy);
            return;
        }
        if (serverNow > 0 && serverNow - target.Start > LateLimit() + DialogGraceSec)
        {
            SkipEvent(MechaJoinReason.TooLate, "對話拖太久");
            return;
        }

        if (interacts > 0 && GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var yesno) && yesno.IsAddonReady)
        {
            if (YesnoPressGuard.IsHeld(yesno))
                return;
            var text = yesno.Text;
            if (AddonPressGuard.IsTextCorrupt("SelectYesno", text))
                return;
            if (!MechaJoinDecision.TextEquals(text, MechaJoinNpc.Question))
            {
                IceLogging.Info($"對話：確認框文字不符（{text.Length} 字），不按", Prefix);
                SkipEvent(MechaJoinReason.TextMismatch, "");
                return;
            }
            if (EzThrottler.Throttle("MechaJoin-Yes", 500) && YesnoPressGuard.MayPress("機甲行動傳送：確認前往", yesno))
            {
                yesno.Yes();
                yesTick = now;
                sawBetween = false;
                Phase = MechaJoinPhase.Teleport;
                IceLogging.Info($"對話：確認框相符，按「是」；相對開始 {serverNow - target.Start} 秒；任務={CosmicHelper.CurrentLunarMission}", Prefix);
            }
            return;
        }

        if (interacts > 0 && GenericHelpers.TryGetAddonMaster<SelectString>("SelectString", out var menu) && menu.IsAddonReady)
        {
            if (AddonPressGuard.IsHeld("SelectString", menu))
                return;
            var entries = menu.Entries;
            var texts = entries.Select(e => e.Text).ToList();
            var idx = MechaJoinDecision.FindEntry(texts, MechaJoinNpc.ChoiceHelper);
            if (!loggedMenu)
            {
                loggedMenu = true;
                IceLogging.Info($"對話：選單 {texts.Count} 項，協助員選項在第 {(idx >= 0 ? (idx + 1).ToString() : "?")} 項", Prefix);
            }
            if (idx < 0)
            {
                SkipEvent(MechaJoinReason.TextMismatch, "");
                return;
            }
            if (EzThrottler.Throttle("MechaJoin-Choose", 500)
                && AddonPressGuard.TryBeginPress("機甲行動傳送：選協助員", "SelectString", menu, AddonPressGuard.BuildPressKey(true, idx)))
            {
                entries[idx].Select();
                choseTick = now;
            }
            return;
        }

        if (interacts > 0 && GenericHelpers.TryGetAddonMaster<Talk>("Talk", out var talk) && talk.IsAddonReady)
        {
            if (AddonPressGuard.IsHeld("Talk", talk, "Click"))
                return;
            // 契約「只按這個 NPC 的 Talk」：目標換成別的物件就不翻頁（拖到上限照舊略過本場）。
            // 沒有目標不擋（離線證明不了遊戲在對話中會不會清目標，擋了會讓正常流程卡住），只記一行。
            var targetId = Svc.Targets.Target?.GameObjectId ?? 0;
            if (targetId != npcId && !talkTargetMismatchLogged)
            {
                talkTargetMismatchLogged = true;
                IceLogging.Info($"對話：Talk 視窗開著，目標{(targetId == 0 ? "是空的（照常翻頁）" : "是別的物件（不翻頁）")}", Prefix);
            }
            if (targetId != 0 && targetId != npcId)
                return;
            var cls = MechaJoinNpc.ClassifyTalk(MechaJoinNpc.ReadTalk(talk));
            if (cls == 2 && !sawWarpClosed)
            {
                sawWarpClosed = true;
                IceLogging.Info($"對話：NPC 說窗還沒開（WARP_TALK2）；相對開始 {serverNow - target.Start} 秒", Prefix);
            }
            if (EzThrottler.Throttle("MechaJoin-Talk", 100)
                && AddonPressGuard.TryBeginPress("機甲行動傳送：對話翻頁", "Talk", talk, "Click", AddonPressGuard.RoutineRePressEscapeFrames))
                talk.Click();
            return;
        }

        var inEvent = Svc.Condition[ConditionFlag.OccupiedInQuestEvent] || Svc.Condition[ConditionFlag.OccupiedInEvent];
        if (!inEvent && (sawWarpClosed || (choseTick != 0 && now - choseTick > AfterChooseMs)))
        {
            SkipEvent(MechaJoinReason.WindowNotOpen, sawWarpClosed ? "" : "選完沒有確認框");
            return;
        }
        if (choseTick != 0)
            return;

        if (Player.IsBusy || (lastInteractTick != 0 && now - lastInteractTick < InteractRetryMs))
            return;
        if (interacts >= MaxInteracts)
        {
            SkipEvent(MechaJoinReason.NpcNoResponse, "");
            return;
        }

        var found = MechaJoinNpc.WithObject(npcId, obj =>
        {
            var inRange = MechaJoinNpc.InInteractRange(obj) ?? Player.DistanceTo(obj.Position) <= NpcApproach.ArrivedRange;
            if (!inRange)
            {
                Phase = MechaJoinPhase.Travel;
                return;
            }
            interacts++;
            lastInteractTick = now;
            Utils.TargetgameObject(obj);
            Utils.InteractWithObject(obj);
            IceLogging.Info($"對話：送出互動（第 {interacts} 次），距離 {Player.DistanceTo(obj.Position):F1}", Prefix);
        });
        if (!found)
            Phase = MechaJoinPhase.Travel;
    }

    /// <summary>YesAlready／TextAdvance 有載入時，暫停清單裡一定要有 ICE；沒載入就不需要。</summary>
    private static bool DialogLocksHeld(out string why)
    {
        if (Utils.HasPlugin("YesAlready") && !YesAlreadyManager.IsLockHeld())
        {
            why = "YesAlready";
            return false;
        }
        if (Utils.HasPlugin("TextAdvance") && !TextAdvancedManager.IsLockHeld())
        {
            why = "TextAdvance";
            return false;
        }
        why = "";
        return true;
    }

    // ────────────────────────────────────────────────────────────────────
    //  傳送、到場、加入
    // ────────────────────────────────────────────────────────────────────

    private static void TickTeleport(long now)
    {
        var between = Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];
        if (between)
        {
            if (!sawBetween)
                IceLogging.Info($"傳送：開始讀取（按下後 {now - yesTick} ms）", Prefix);
            sawBetween = true;
            return;
        }
        if (!sawBetween)
        {
            if (MechaJoinDecision.TeleportTimedOut(now - yesTick, sawBetween))
                SkipEvent(MechaJoinReason.TeleportFailed, "");
            return;
        }

        landedServer = serverNow;
        teleportedByChain = true;
        Phase = MechaJoinPhase.AtSite;
        if (extraThisEvent > 0 && serverNow > 0)
        {
            extraLanded++;
            extraLateSum += Math.Max(0, serverNow - target.Start);
        }
        IceLogging.Info(
            $"抵達：相對開始 {serverNow - target.Start} 秒；按下到落地 {(now - yesTick) / 1000.0:F1} 秒"
            + (extraThisEvent > 0 ? $"；本場多解 {extraThisEvent} 個任務" : ""),
            Prefix);
    }

    private static void TickAtSite(long now)
    {
        var participating = MechaOpsMonitor.GetParticipation(out _) == MechaParticipation.Participating;
        var groundSupport = MechaOpsMonitor.Role == MechaRole.GroundSupport;

        if (Phase == MechaJoinPhase.AtSite)
        {
            if (!participating)
                participatingSince = 0;
            else if (participatingSince == 0)
                participatingSince = now;
            // 身分判不出來（技能不在已驗證清單）但已參與一陣子也算加入；駕駛員在 TickInner 已整串停。
            if (participating && (groundSupport || now - participatingSince > RoleUnknownJoinMs))
            {
                Phase = MechaJoinPhase.Joined;
                joinedTick = now;
                joins++;
                var sinceUser = MechaJoinProbe.LastJoinButtonTick == 0 ? -1 : now - MechaJoinProbe.LastJoinButtonTick;
                var sinceAuto = lastPressTick == 0 ? -1 : now - lastPressTick;
                var method = MechaJoinDecision.ClassifyJoin(sinceUser, sinceAuto);
                IceLogging.Info(
                    $"加入：相對開始 {serverNow - target.Start} 秒；落地後 {(landedServer > 0 ? serverNow - landedServer : 0)} 秒"
                    + $"；身分={MechaOpsMonitor.Role}；方式={MethodText(method)}（自動按 {pressAttempts} 次、最近 {MsAgo(sinceAuto)}；"
                    + $"手按加入鈕 {MsAgo(sinceUser)}；任何 _ToDoList 按下 {MsAgo(MechaJoinProbe.LastToDoTick == 0 ? -1 : now - MechaJoinProbe.LastToDoTick)}"
                    + $"；{(joinNoticeSent ? "提示過" : "沒提示")}）",
                    Prefix);
                return;
            }
            var pressOwnsNotice = TickAutoPress(now, participating);
            if (!pressOwnsNotice && !joinNoticeSent && MechaJoinDecision.JoinNoticeDue(serverNow, target.Start, landedServer, participating))
            {
                joinNoticeSent = true;
                IceLogging.Info($"還沒加入：相對開始 {serverNow - target.Start} 秒，提示使用者按「加入行動」", Prefix);
                Chat("Not joined yet - press \"Join\" in the duty list (mission info). ICE keeps waiting.".Loc());
            }
            return;
        }

        if (MechaAutoCast.Running)
        {
            castStartedByChain = true;
            return;
        }
        if (castStartedByChain || castNotified)
            return;

        if (MechaAutoCast.StartForChain(out var why))
        {
            castStartedByChain = true;
            IceLogging.Info("施放開始：交給協助員自動施放（[MechaAuto] 記本場總結）", Prefix);
            return;
        }
        if (C.MechaHelperAutoCast && now - joinedTick < CastStartGraceMs)
            return;

        castNotified = true;
        IceLogging.Info($"自動施放沒有開始：{why}", Prefix);
        if (why == "This event's ground support skill is not supported".Loc())
            Chat("Auto-cast does not support this event - auto-join only took you there.".Loc());
        else
            Chat("Auto-cast did not start (??) - auto-join only took you there.".Loc(why));
    }

    /// <summary>
    /// 到場還沒加入時自動按「加入行動」（經 <see cref="MechaJoinPress"/>，時機在 <see cref="MechaJoinDecision.DecidePress"/>）。
    /// 回傳 true＝自動按還在處理，先不提示使用者手動按。
    /// </summary>
    private static bool TickAutoPress(long now, bool participating)
    {
        var flagsValid = MechaOpsMonitor.EventFlagsValid;
        var flags = flagsValid ? MechaOpsMonitor.EventFlags : 0;
        var joinable = flagsValid && MechaJoinPress.IsJoinable(flags);
        if (joinable && !joinableLogged)
        {
            joinableLogged = true;
            IceLogging.Info($"遊戲開放加入（模組旗標 0x{(uint)flags:X}）：相對開始 {serverNow - target.Start} 秒；落地後 {SinceLanded()} 秒", Prefix);
        }
        if (pressRefusedRow == 0 && lastPressTick != 0 && MechaJoinProbe.LastRefusalRow != 0
            && MechaJoinDecision.RefusalFromOurPress(MechaJoinProbe.LastRefusalTick - lastPressTick))
        {
            pressRefusedRow = MechaJoinProbe.LastRefusalRow;
            IceLogging.Info($"自動加入：按下後 {MechaJoinProbe.LastRefusalTick - lastPressTick} ms 遊戲回拒絕訊息 LogMessage {pressRefusedRow}，本場不再自動按；職業 {Player.JobId}", Prefix);
        }
        var entry = MechaOpsMonitor.Schedule.FirstOrDefault(e => e.EventStart == target.Start && e.DataRowId == target.Row);
        var r = MechaJoinDecision.DecidePress(new MechaPressInput
        {
            Enabled = C.MechaJoinAutoPress,
            Available = MechaJoinPress.Available,
            AtSite = Phase == MechaJoinPhase.AtSite,
            Joined = participating || (flags & WKSEventModuleFlag.IsJoined) != 0,
            Role = MechaOpsMonitor.Role,
            PilotAccepted = (flags & WKSEventModuleFlag.PilotApplicationAccepted) != 0,
            NowServer = serverNow,
            EvStart = target.Start,
            LandedServer = landedServer,
            EventActive = entry != null && (entry.Flags & WKSMechaEventFlag.IsEventActive) != 0,
            Joinable = joinable,
            Busy = PressBusy(),
            Attempts = pressAttempts,
            MsSinceLastAttempt = lastPressTick == 0 ? -1 : now - lastPressTick,
            MsSinceUserPress = MechaJoinProbe.LastJoinButtonTick == 0 ? -1 : now - MechaJoinProbe.LastJoinButtonTick,
            JobEligible = Player.JobId is >= 8 and <= 18,
            RefusedRow = pressRefusedRow,
        });

        switch (r.Step)
        {
            case MechaPressStep.Press:
                pressAttempts++;
                lastPressTick = now;
                var called = MechaJoinPress.TryPress(out var detail);
                IceLogging.Info(
                    $"自動加入：第 {pressAttempts}/{MechaJoinDecision.MaxPressAttempts} 次（方式＝呼叫遊戲的加入函式，等同按任務情報的「加入行動」）"
                    + $"；{(called ? "" : "沒有呼叫：")}{detail}；相對開始 {serverNow - target.Start} 秒；落地後 {SinceLanded()} 秒",
                    Prefix);
                return true;
            case MechaPressStep.Wait:
                return true;
            case MechaPressStep.Fallback:
                if (pressFallbackLogged != r.Reason)
                {
                    pressFallbackLogged = r.Reason;
                    var why = PressReasonText(r.Reason);
                    IceLogging.Info(
                        $"自動加入退回提示：{r.Reason}（{why}）；自動按 {pressAttempts} 次；相對開始 {serverNow - target.Start} 秒"
                        + $"；模組旗標 0x{(uint)flags:X}{(r.Reason == MechaPressReason.Unavailable ? "；" + MechaJoinPress.FailureReason : "")}",
                        Prefix);
                    ChatOnce("press-" + r.Reason, "Auto-join is unavailable - asking you to press \"Join\" yourself: ??".Loc(why));
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>遊戲加入函式會拒絕（並在聊天欄報錯）的狀態，加上讀取中：這時不按。</summary>
    private static bool PressBusy()
    {
        var others = Svc.Condition[ConditionFlag.Crafting]
                     || Svc.Condition[ConditionFlag.OccupiedInQuestEvent] || Svc.Condition[ConditionFlag.OccupiedInEvent]
                     || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];
        var cond101 = Svc.Condition[(ConditionFlag)101];
        // 101（台服 7.30 加入函式自己判的「現在不能執行」）是寫死的索引：只有它亮著擋住時記一次，改版後若每場都這樣就是位移了。
        if (cond101 && !others && !cond101Logged)
        {
            cond101Logged = true;
            IceLogging.Info($"自動加入：只有 Condition 101 亮著，先不按（相對開始 {serverNow - target.Start} 秒）；改版後若每場都卡在這裡，101 的意思可能變了", Prefix);
        }
        return others || cond101;
    }

    private static long SinceLanded() => landedServer > 0 && serverNow > 0 ? serverNow - landedServer : 0;

    private static string MsAgo(long ms) => ms < 0 ? "從未" : $"{ms} ms 前";

    private static string MethodText(MechaJoinMethod m) => m switch
    {
        MechaJoinMethod.Manual => "手動按",
        MechaJoinMethod.AutoPress => "自動按",
        _ => "附近沒有按鍵",
    };

    private static string PressReasonText(MechaPressReason r) => r switch
    {
        MechaPressReason.Unavailable => "The game's join function was not found (the game may have been updated)".Loc(),
        MechaPressReason.NotStarted => "The event has not started".Loc(),
        MechaPressReason.NotJoinable => "The game has not opened joining here yet (you may be outside the event area); it still presses once it opens".Loc(),
        MechaPressReason.Busy => "You are busy (crafting, talking or loading)".Loc(),
        MechaPressReason.AttemptsUsed => "Pressed ?? times without joining".Loc(MechaJoinDecision.MaxPressAttempts),
        MechaPressReason.JobNotEligible => "Your current job is not a crafter or gatherer - switch to one, then press \"Join\"".Loc(),
        MechaPressReason.RefusedJob => "The game refused: current job is not a crafter or gatherer - switch job, then press \"Join\"".Loc(),
        MechaPressReason.RefusedQuest => "The game refused: a required quest is not complete - auto-press stopped for this event".Loc(),
        _ => r.ToString(),
    };

    private static void OnEventOver()
    {
        IceLogging.Info($"本場結束：evRow={target.Row}；階段 {Phase}；{(Phase == MechaJoinPhase.Joined ? "有加入" : "沒加入")}", Prefix);
        if (ExtraCaused(MechaJoinReason.EventOver))
        {
            LastSkip = MechaJoinReason.EventOver;
            skipCounts[MechaJoinReason.EventOver] = skipCounts.GetValueOrDefault(MechaJoinReason.EventOver) + 1;
            IceLogging.Info(
                $"略過本場：EventOver；因多解任務（本場 {extraThisEvent} 個、估 {extraEstLast:F0} 秒）事件先結束；相對開始 {serverNow - target.Start} 秒"
                + $"；ICE {(SchedulerMain.State != IceState.Idle ? "還在解任務、照常繼續" : "停著，等一下照設定接回")}",
                Prefix);
            NoteExtraSkip(ReasonText(MechaJoinReason.EventOver));
        }
        doneEvents.Add(Key(target.Start, target.Row));
        MechaJoinIcePause.Withdraw("本場結束", forgetPause: false);
        StopOwnNav("本場結束");
        Phase = MechaJoinPhase.Leaving;
        leavingSince = Environment.TickCount64;
    }

    /// <summary>
    /// 事件結束後等技能離開熱鍵列（不在參與狀態），視設定先宇宙返回回基地，回到（或放棄）才決定要不要接回 ICE。
    /// 回基地期間 ICE 一定還停著；整串任何停止路徑都經 <see cref="Stop"/>→<see cref="ResetEventState"/> 清掉施放迴圈。
    /// </summary>
    private static void TickLeaving()
    {
        if (leaveReturner != null)
        {
            TickReturn();
            return;
        }
        var left = MechaOpsMonitor.GetParticipation(out var why) == MechaParticipation.NotParticipating;
        if (!left)
        {
            if (Environment.TickCount64 - leavingSince < LeavingTimeoutMs)
                return;
            IceLogging.Info($"本場結束後 {LeavingTimeoutMs / 1000} 秒仍判不出已離開事件（{why}），照常往下", Prefix);
        }
        if (TryBeginReturn(left))
            return;
        FinishLeaving();
    }

    private static void FinishLeaving()
    {
        leaveReturner = null;
        ResumeIceIfOurs();
        ResetEventState();
        target = default;
        Phase = MechaJoinPhase.WaitNext;
    }

    private static MechaReturnInput ReturnInput(bool leftEvent)
    {
        var flags = MechaOpsMonitor.EventFlagsValid ? MechaOpsMonitor.EventFlags : 0;
        var hubKnown = Task_Repair.TryGetHubCenter(out var center);
        return new MechaReturnInput
        {
            Running = Running,
            Enabled = C.MechaJoinReturnToBase,
            LeftEvent = leftEvent,
            Teleported = teleportedByChain,
            Role = MechaOpsMonitor.Role,
            PilotAccepted = (flags & WKSEventModuleFlag.PilotApplicationAccepted) != 0,
            HubKnown = hubKnown,
            AtBase = hubKnown && Player.DistanceTo(new Vector2(center.X, center.Z)) < Task_Repair.HubRadius,
            NowServer = serverNow,
            NextStart = NextEventStart(),
            IceRunning = SchedulerMain.State != IceState.Idle,
            OtherPluginBusy = OtherPluginBusy(out _),
            AutoCastRunning = MechaAutoCast.Running,
        };
    }

    /// <summary>排程裡比這一場晚、還沒處理過的最早一場的開始時刻；沒有＝0。</summary>
    private static int NextEventStart()
    {
        var next = 0;
        foreach (var e in MechaOpsMonitor.Schedule)
        {
            if (e.EventStart <= target.Start || doneEvents.Contains(Key(e.EventStart, e.DataRowId)))
                continue;
            if (next == 0 || e.EventStart < next)
                next = e.EventStart;
        }
        return next;
    }

    private static bool TryBeginReturn(bool leftEvent)
    {
        var input = ReturnInput(leftEvent);
        var r = MechaJoinDecision.DecideReturn(input);
        var nextText = input.NextStart > 0 && serverNow > 0 ? $"{input.NextStart - serverNow} 秒" : "?";
        if (r.Step == MechaReturnStep.None)
        {
            IceLogging.Info($"事件後不回基地：{ReturnReasonLog(r.Reason)}；evRow={target.Row}；下一場離開始 {nextText}", Prefix);
            return false;
        }
        leaveReturner = new DutyReturnCaster();
        leaveReturner.Start();
        returnWaitLogged = MechaReturnReason.None;
        IceLogging.Info($"事件後回基地：用宇宙返回；evRow={target.Row}；相對開始 {serverNow - target.Start} 秒；下一場離開始 {nextText}", Prefix);
        TickReturn();
        return true;
    }

    private static void TickReturn()
    {
        var caster = leaveReturner!;
        var r = MechaJoinDecision.ReturnTick(ReturnInput(true));
        if (r.Step == MechaReturnStep.None)
        {
            IceLogging.Info($"事件後回基地中止：{ReturnReasonLog(r.Reason)}；已過 {caster.ElapsedSec:F1} 秒、施放 {caster.Casts} 次", Prefix);
            FinishLeaving();
            return;
        }
        if (r.Step == MechaReturnStep.Wait)
        {
            if (returnWaitLogged != r.Reason)
            {
                returnWaitLogged = r.Reason;
                IceLogging.Info($"事件後回基地：先等（{ReturnReasonLog(r.Reason)}）", Prefix);
            }
            if (caster.ElapsedSec * 1000 > DutyReturnCaster.GiveUpMs)
                GiveUpReturn(ReturnReasonLog(r.Reason),
                    r.Reason == MechaReturnReason.OtherPluginBusy ? ReasonText(MechaJoinReason.OtherPluginBusy) : "Ground support auto-cast did not stop".Loc());
            return;
        }
        switch (caster.Step(out var giveUp))
        {
            case DutyReturnCaster.Outcome.Arrived:
                IceLogging.Info(
                    $"事件後回基地完成：{caster.ElapsedSec:F1} 秒、施放 {caster.Casts} 次{(caster.Casts == 0 ? "（沒有施放：已被你自己或遊戲傳回基地）" : "")}",
                    Prefix);
                FinishLeaving();
                break;
            case DutyReturnCaster.Outcome.GaveUp:
                GiveUpReturn(giveUp, giveUp);
                break;
        }
    }

    private static void GiveUpReturn(string logWhy, string chatWhy)
    {
        var caster = leaveReturner;
        IceLogging.Info($"事件後回基地放棄：{logWhy}；已過 {caster?.ElapsedSec ?? 0:F1} 秒、施放 {caster?.Casts ?? 0} 次；留在原地", Prefix);
        Chat("Could not return to the base after the event (??) - staying where you are.".Loc(chatWhy));
        FinishLeaving();
    }

    private static string ReturnReasonLog(MechaReturnReason r) => r switch
    {
        MechaReturnReason.Stopped => "整串已停",
        MechaReturnReason.Pilot => "駕駛員",
        MechaReturnReason.SettingOff => "打完宇宙返回沒開",
        MechaReturnReason.NotTeleported => "這一場不是整串傳送過去的",
        MechaReturnReason.StillInEvent => "判不出已離開事件",
        MechaReturnReason.HubUnknown => $"目前區域 {Player.Territory} 沒有登記基地座標",
        MechaReturnReason.AtBase => "已經在基地",
        MechaReturnReason.NextEventSoon => $"下一場 {MechaJoinDecision.ReturnHandOverSec} 秒內開始，交給前往 NPC 那一步回基地",
        MechaReturnReason.IceStarted => "ICE 被啟動",
        MechaReturnReason.OtherPluginBusy => OtherPluginBusy(out var who) ? $"{who} 在移動你" : "別的插件在移動你",
        MechaReturnReason.AutoCastRunning => "協助員自動施放還沒停",
        _ => r.ToString(),
    };

    private static void ResumeIceIfOurs()
    {
        var startDeferred = MechaJoinIcePause.StartDeferred;
        if (!MechaJoinIcePause.ConsumePaused())
            return;
        if ((!C.MechaJoinResumeIce && !startDeferred) || SchedulerMain.State != IceState.Idle)
        {
            IceLogging.Info("ICE 是整串停的，但打完接回沒開（或 ICE 已經在跑），不接回", Prefix);
            return;
        }
        IceLogging.Info("接回 ICE 任務", Prefix);
        SchedulerMain.EnablePlugin();
        ChatOnce("resume", "Resumed ICE missions.".Loc());
    }

    private static void SkipEvent(MechaJoinReason reason, string detail)
    {
        LastSkip = reason;
        skipCounts[reason] = skipCounts.GetValueOrDefault(reason) + 1;
        var extraCaused = ExtraCaused(reason);
        IceLogging.Info(
            $"略過本場：{reason}{(detail.Length > 0 ? "（" + detail + "）" : "")}；evRow={target.Row}；相對開始 {serverNow - target.Start} 秒；階段 {Phase}"
            + (extraCaused ? $"；因多解任務（本場 {extraThisEvent} 個、估 {extraEstLast:F0} 秒）" : ""),
            Prefix);
        if (extraCaused)
            NoteExtraSkip(ReasonText(reason));
        else
            ChatOnce(reason.ToString(), "Skipping this mecha event: ??".Loc(ReasonText(reason)) + (detail.Length > 0 ? $"（{detail}）" : "")
                + (reason == MechaJoinReason.EndsBeforeArrival && SchedulerMain.State != IceState.Idle ? " " + "ICE keeps doing missions.".Loc() : ""));

        doneEvents.Add(Key(target.Start, target.Row));
        MechaJoinIcePause.Withdraw("略過本場", forgetPause: false);
        StopOwnNav("略過本場");
        Phase = MechaJoinPhase.Leaving;
        leavingSince = Environment.TickCount64;
    }

    private static void ResetEventState()
    {
        returner = null;
        travelStartTick = returnDoneTick = npcSearchSince = 0;
        npcId = 0;
        interacts = 0;
        lastInteractTick = choseTick = yesTick = 0;
        sawWarpClosed = sawBetween = loggedMenu = talkTargetMismatchLogged = false;
        landedServer = 0;
        joinNoticeSent = castStartedByChain = castNotified = false;
        joinedTick = participatingSince = 0;
        pressAttempts = 0;
        lastPressTick = 0;
        joinableLogged = false;
        pressFallbackLogged = MechaPressReason.None;
        pressRefusedRow = 0;
        cond101Logged = false;
        teleportedByChain = false;
        leaveReturner = null;
        returnWaitLogged = MechaReturnReason.None;
        extraThisEvent = 0;
        extraEstLast = 0;
        extraEstDetail = "";
        failuresAtTarget = CraftProgressGuard.SynthesisFailureCount;
        pauseLeadSec = MechaJoinDecision.PauseLeadSec;
        pauseLeadAt = 0;
        pauseLeadLogged = 0;
        extraAwaitingMission = false;
        progressLoggedTick = 0;
    }

    private static bool OtherPluginBusy(out string who)
    {
        // 設定頁手動跑一輪（轉盤、購物、換證書）排程停在 Idle，但會走路、對話：當成別人在動，不同時出發。
        if (ManualRun.Active)
        {
            who = "ICE 手動跑一輪";
            return true;
        }
        if (Utils.HasPlugin(LifestreamIPC.Name) && P.Lifestream.IsBusy?.Invoke() == true)
        {
            who = "Lifestream";
            return true;
        }
        // 帶擁有者送的路走完後 IssuedPathfind 不會自己放下，所以先問 vnavmesh「在走的是不是 ICE 的路」；舊版退回只看 IssuedPathfind。
        if (P.Navmesh.Installed && P.Navmesh.IsRunning() && !(P.Navmesh.OwnRouteActive() ?? P.Navmesh.IssuedPathfind))
        {
            who = "vnavmesh";
            return true;
        }
        who = "";
        return false;
    }

    /// <summary>只停整串自己送的導航；ICE 排程在跑時那條路是 ICE 的，不碰。</summary>
    private static void StopOwnNav(string why)
    {
        if (!P.Navmesh.Installed || SchedulerMain.State != IceState.Idle)
            return;
        var r = P.Navmesh.StopOwn();
        if (r.HadIssued)
            IceLogging.Info($"停下自己的導航（{why}）：{r.Why}（{r.Kind}）", Prefix);
    }

    private static int LateLimit() => MechaJoinDecision.ClampLateLimit(C.MechaJoinLateLimitSec);

    private static int ExtraLate() => MechaJoinDecision.ClampExtraLate(C.MechaJoinExtraLateSec);

    private static long Key(int start, uint row) => ((long)start << 32) | row;

    private static void Chat(string text) => Svc.Chat.Print("[I.C.E.] " + text);

    /// <summary>同一原因整串只講一次（停止前不重複）。</summary>
    private static void ChatOnce(string key, string text)
    {
        if (spoken.Add(key))
            Chat(text);
    }

    public static string ReasonText(MechaJoinReason r) => r switch
    {
        MechaJoinReason.TooLate => "Too late (past the late-join limit)".Loc(),
        MechaJoinReason.IceBusy => "ICE is running (set to join only while idle)".Loc(),
        MechaJoinReason.IceNotIdleInTime => "ICE's current mission did not finish in time".Loc(),
        MechaJoinReason.MissionInProgress => "You have a mission in progress".Loc(),
        MechaJoinReason.JobNotEligible => "Current job is not a crafter or gatherer".Loc(),
        MechaJoinReason.WindowNotOpen => "Teleport window not open".Loc(),
        MechaJoinReason.TextMismatch => "NPC text did not match - nothing pressed".Loc(),
        MechaJoinReason.TeleportFailed => "Teleport did not happen".Loc(),
        MechaJoinReason.NpcNotFound => "Mecha ops NPC not found nearby".Loc(),
        MechaJoinReason.OtherPluginBusy => "Another plugin is moving or teleporting you".Loc(),
        MechaJoinReason.LockUnavailable => "Could not pause the auto-click plugin - no automatic talking this time".Loc(),
        MechaJoinReason.IceStartedByUser => "ICE was started".Loc(),
        MechaJoinReason.ReturnFailed => "Could not return to the base".Loc(),
        MechaJoinReason.NoNavmesh => "vnavmesh is needed to walk to the NPC".Loc(),
        MechaJoinReason.NpcNoResponse => "The NPC did not respond".Loc(),
        MechaJoinReason.EventOver => "Event ended".Loc(),
        MechaJoinReason.EndsBeforeArrival => "It will likely end before you get there (judged from the event's progress)".Loc(),
        MechaJoinReason.PilotSelected => "You were picked as a pilot - pilots are never automated".Loc(),
        MechaJoinReason.SettingOff => "Turned off in settings".Loc(),
        MechaJoinReason.LeftZone => "Left the zone".Loc(),
        MechaJoinReason.PlayerUnavailable => "Logged out or loading".Loc(),
        MechaJoinReason.SelfCheck => "Auto-cast self-check triggered".Loc(),
        _ => "",
    };

    /// <summary>目前狀態的短句（UI 用，已在地化）。</summary>
    public static string PhaseText() => Phase switch
    {
        MechaJoinPhase.WaitNext when MechaJoinIcePause.Requested && extraThisEvent > 0 => "ICE is doing one more mission before the event".Loc(),
        MechaJoinPhase.WaitNext when MechaJoinIcePause.Requested => "Waiting for ICE to finish the current mission".Loc(),
        MechaJoinPhase.WaitNext when MechaJoinIcePause.PausedByChain => "ICE paused - waiting for the event".Loc(),
        MechaJoinPhase.WaitNext => "Waiting for the next event".Loc(),
        MechaJoinPhase.Travel => "Heading to the mecha ops NPC".Loc(),
        MechaJoinPhase.Ready => "At the NPC - waiting for the teleport window".Loc(),
        MechaJoinPhase.Dialog => "Talking to the NPC".Loc(),
        MechaJoinPhase.Teleport => "Teleporting".Loc(),
        MechaJoinPhase.AtSite => "At the site - waiting to join".Loc(),
        MechaJoinPhase.Joined => MechaAutoCast.Running ? "Joined - auto-casting".Loc() : "Joined".Loc(),
        MechaJoinPhase.Leaving when leaveReturner != null => "Event over - returning to the base".Loc(),
        MechaJoinPhase.Leaving => "Event over".Loc(),
        _ => "Stopped".Loc(),
    };
}
