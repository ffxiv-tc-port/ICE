using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 本檔契約：純函式，不碰 Svc、設定、遊戲結構與 Dalamud 型別；離線探針（tools/dotnet/ice_mecha_join_probe）反射呼叫，改這裡要一起改探針。
//  - 時間一律是伺服器秒數；0＝取不到，取不到就只等不動。
//  - 不變式：中選駕駛員（旗標或身分）永遠先於其他判斷 ⇒ 整串停；駕駛結果未出不傳送；ICE 在跑永遠不前往 NPC。
//  - 傳送窗：TeleportStart 有值且旗標亮且現在已過＝開；事件開始後到結束前都能傳送，去不去只看使用者的遲到上限。
//  - 手上有任務：整串剛讓 ICE 停下（放棄任務那幾幀任務還沒歸 0）只等；否則是使用者自己在做＝略過。
//  - 多解任務（DecideExtraMission）只能讓 ICE 比原本晚停；預估落地超過容許晚到就照原本在這個安全點停。
//    例外：開了多解時提前量（PauseLeadFor）依估時往前推，「再接一個就會遲到」的安全點會比改前早停。
//  - 依事件進度估結束（EstimateEndRel，0＝不知道）：不知道時行為與不估完全相同；只會讓多解更早收手、或略過到場前就會結束的那一場。

/// <summary>整串在「前往 NPC 之前」這一輪該做什麼。</summary>
internal enum MechaJoinStep
{
    Wait = 0,
    RequestIcePause = 1,
    GoToNpc = 2,
    TalkNow = 3,
    AlreadyThere = 4,
    Skip = 10,
    StopChain = 20,
}

/// <summary>略過這一場或整串停下的原因。Stop 類的值都 ≥ 100。</summary>
internal enum MechaJoinReason
{
    None = 0,
    TooLate = 1,
    IceBusy = 2,
    IceNotIdleInTime = 3,
    MissionInProgress = 4,
    JobNotEligible = 5,
    WindowNotOpen = 6,
    TextMismatch = 7,
    TeleportFailed = 8,
    NpcNotFound = 9,
    OtherPluginBusy = 10,
    LockUnavailable = 11,
    IceStartedByUser = 12,
    ReturnFailed = 13,
    NoNavmesh = 14,
    NpcNoResponse = 15,
    EventOver = 16,
    EndsBeforeArrival = 17,

    PilotSelected = 100,
    SettingOff = 101,
    LeftZone = 102,
    PlayerUnavailable = 103,
    SelfCheck = 104,
}

/// <summary>一輪判斷的全部輸入（純值）。未設定的欄位維持預設＝最保守的一邊。</summary>
internal sealed class MechaJoinInput
{
    public long NowServer { get; init; }
    public int EvStart { get; init; }
    public int RegistrationEnd { get; init; }
    public bool TeleportFlag { get; init; }
    public int TeleportStart { get; init; }
    public int LateLimitSec { get; init; } = MechaJoinDecision.DefaultLateLimitSec;
    public bool PauseIceMode { get; init; } = true;
    public bool IceRunning { get; init; }
    public bool HasMission { get; init; }
    public bool PausedByChain { get; init; }
    public bool PilotSubmitted { get; init; }
    public bool PilotAccepted { get; init; }
    public MechaRole Role { get; init; }
    public bool JobEligible { get; init; }
    public bool NearNpc { get; init; }
    public bool AlreadyThere { get; init; }
    public bool OtherPluginBusy { get; init; }
    /// <summary>這一場的 ICE 暫停提前量（<see cref="MechaJoinDecision.PauseLeadFor"/>）；未設定＝固定值。</summary>
    public int PauseLeadSec { get; init; } = MechaJoinDecision.PauseLeadSec;
}

internal readonly record struct MechaJoinResult(MechaJoinStep Step, MechaJoinReason Reason);

/// <summary>整串不能開始的原因；None＝可以開始。</summary>
internal enum MechaStartBlock
{
    None = 0,
    SettingOff = 1,
    NotInZone = 2,
    NoNpcData = 3,
    PilotFlagsUnverified = 4,
}

/// <summary>到場後「自動按加入行動」這一輪該做什麼。</summary>
internal enum MechaPressStep
{
    /// <summary>不歸自動按管（已加入、駕駛員、子設定關、不在現場）：照舊提示。</summary>
    None = 0,
    /// <summary>自動按還在等時機：先不提示使用者。</summary>
    Wait = 1,
    Press = 2,
    /// <summary>自動按這一刻做不到：提示使用者手動按（之後時機到了仍可能 Press）。</summary>
    Fallback = 3,
}

internal enum MechaPressReason
{
    None = 0,
    SettingOff = 1,
    Unavailable = 2,
    NotStarted = 3,
    NotJoinable = 4,
    Busy = 5,
    UserPressed = 6,
    AttemptsUsed = 7,
    Pilot = 8,
    Joined = 9,
    NotAtSite = 10,
    JobNotEligible = 11,
    RefusedJob = 12,
    RefusedQuest = 13,
}

/// <summary>「自動按加入行動」一輪判斷的輸入（純值）；-1 毫秒＝從沒發生過。</summary>
internal sealed class MechaPressInput
{
    public bool Enabled { get; init; }
    public bool Available { get; init; }
    public bool AtSite { get; init; }
    public bool Joined { get; init; }
    public MechaRole Role { get; init; }
    public bool PilotAccepted { get; init; }
    public long NowServer { get; init; }
    public int EvStart { get; init; }
    public long LandedServer { get; init; }
    public bool EventActive { get; init; }
    public bool Joinable { get; init; }
    public bool Busy { get; init; }
    public int Attempts { get; init; }
    public long MsSinceLastAttempt { get; init; } = -1;
    public long MsSinceUserPress { get; init; } = -1;
    /// <summary>目前職業是能工巧匠或大地使者（未設定＝不是，不按）。</summary>
    public bool JobEligible { get; init; }
    /// <summary>本場自動按之後遊戲回的拒絕訊息列號（LogMessage 10846 職業、10847 任務）；0＝沒有。</summary>
    public uint RefusedRow { get; init; }
}

internal readonly record struct MechaPressResult(MechaPressStep Step, MechaPressReason Reason);

/// <summary>加入是怎麼來的：使用者手按、自動按，或附近都沒有按鍵。</summary>
internal enum MechaJoinMethod
{
    NoPress = 0,
    Manual = 1,
    AutoPress = 2,
}

/// <summary>事件結束後「宇宙返回回基地」這一輪該做什麼。</summary>
internal enum MechaReturnStep
{
    /// <summary>不回（或不再回）：直接往下接回 ICE。</summary>
    None = 0,
    /// <summary>開始或繼續施放宇宙返回。</summary>
    Return = 1,
    /// <summary>先不施放，下一輪再看（別的插件或自動施放還在動）。</summary>
    Wait = 2,
}

internal enum MechaReturnReason
{
    None = 0,
    Stopped = 1,
    Pilot = 2,
    SettingOff = 3,
    NotTeleported = 4,
    HubUnknown = 5,
    AtBase = 6,
    NextEventSoon = 7,
    IceStarted = 8,
    OtherPluginBusy = 9,
    AutoCastRunning = 10,
    StillInEvent = 11,
}

/// <summary>事件結束後回基地的判斷輸入（純值）。未設定的欄位維持預設＝不回的一邊。</summary>
internal sealed class MechaReturnInput
{
    public bool Running { get; init; }
    public bool Enabled { get; init; }
    /// <summary>已判到不在參與狀態（判不出來＝false）。</summary>
    public bool LeftEvent { get; init; }
    /// <summary>這一場是整串按「是」傳送過去並落地的（已經在現場直接等加入的不算）。</summary>
    public bool Teleported { get; init; }
    public MechaRole Role { get; init; }
    public bool PilotAccepted { get; init; }
    public bool HubKnown { get; init; }
    public bool AtBase { get; init; }
    public long NowServer { get; init; }
    /// <summary>下一場的開始時刻；0＝排程裡沒有或取不到。</summary>
    public int NextStart { get; init; }
    public bool IceRunning { get; init; }
    public bool OtherPluginBusy { get; init; }
    public bool AutoCastRunning { get; init; }
}

internal readonly record struct MechaReturnResult(MechaReturnStep Step, MechaReturnReason Reason);

/// <summary>ICE 走到安全點時「再多解一個任務」的判斷原因；Continue 以外都是照原本在這裡停。</summary>
internal enum MechaExtraReason
{
    Continue = 0,
    SettingOff = 1,
    NoTime = 2,
    NoEstimate = 3,
    WouldBeLate = 4,
    PastLateLimit = 5,
    EventEndsSoon = 6,
    CraftFailed = 7,
}

/// <summary>多解任務的判斷結果；LandRel＝照預估多解一個後落地相對開始的秒數（NoTime／NoEstimate 時是 0）。</summary>
internal readonly record struct MechaExtraResult(bool Continue, MechaExtraReason Reason, int LandRel);

internal static class MechaJoinDecision
{
    public const int DefaultLateLimitSec = 60;

    /// <summary>遲到上限與容許晚到的上限＝事件時限（開始到結束時刻 600 秒）。</summary>
    public const int MaxLateLimitSec = 600;

    /// <summary>駕駛申請窗開始（約開始前 195 秒）才請 ICE 在安全點暫停。</summary>
    public const int PauseLeadSec = 195;

    /// <summary>出發回據點的時刻：傳送窗約開始前 74 秒開，宇宙返回＋走到 NPC 實測要 30～40 秒，再留餘裕。</summary>
    public const int TravelLeadSec = 120;

    /// <summary>傳送窗大約在開始前這麼多秒打開（TeleportStart 在窗開之前是 0，只能估）。</summary>
    public const int TeleportWindowLeadSec = 75;

    /// <summary>駕駛申請結果在申請截止後這幾秒內一定出來（實測同一秒）。</summary>
    public const int PilotResultGraceSec = 3;

    /// <summary>還來得及：從暫停到真的傳送至少要這麼多秒（宇宙返回＋走路＋對話）。</summary>
    public const int TravelBudgetSec = 40;

    public const int JoinNoticeDelaySec = 5;
    public const long TeleportTimeoutMs = 10_000;
    public const long UnavailableToleranceMs = 30_000;

    /// <summary>AutoRetainer 只在「傳送窗前 60 秒到事件結束」壓住。</summary>
    public const int AutoRetainerLeadSec = TeleportWindowLeadSec + 60;

    public static int ClampLateLimit(int sec) => Math.Clamp(sec, 0, MaxLateLimitSec);

    /// <summary>遊戲加入函式讀的 Flags 位移與 CS 版面一致；位移為 0 或負＝讀不到，不算一致。</summary>
    public static bool FlagsOffsetMatches(int codeFlags, int csFlags) => codeFlags > 0 && codeFlags == csFlags;

    /// <summary>
    /// 整串能不能開始。不變式：駕駛申請／中選旗標的位移沒驗過＝不開始（fail-closed）——讀錯會讓
    /// 「申請結果出來前不傳送」「中選就停」兩道判斷失效。
    /// </summary>
    public static MechaStartBlock StartBlock(bool settingOn, bool inCosmicZone, bool npcDataLoaded, bool pilotFlagsVerified)
    {
        if (!settingOn)
            return MechaStartBlock.SettingOff;
        if (!inCosmicZone)
            return MechaStartBlock.NotInZone;
        if (!npcDataLoaded)
            return MechaStartBlock.NoNpcData;
        if (!pilotFlagsVerified)
            return MechaStartBlock.PilotFlagsUnverified;
        return MechaStartBlock.None;
    }

    public static MechaJoinResult Decide(MechaJoinInput i)
    {
        if (i.PilotAccepted || i.Role == MechaRole.Pilot)
            return new(MechaJoinStep.StopChain, MechaJoinReason.PilotSelected);

        if (i.NowServer <= 0 || i.EvStart <= 0)
            return new(MechaJoinStep.Wait, MechaJoinReason.None);

        var rel = i.NowServer - i.EvStart;
        if (i.AlreadyThere && rel >= -TeleportWindowLeadSec)
            return new(MechaJoinStep.AlreadyThere, MechaJoinReason.None);

        if (rel > ClampLateLimit(i.LateLimitSec))
            return new(MechaJoinStep.Skip, i.IceRunning ? MechaJoinReason.IceNotIdleInTime
                : i.OtherPluginBusy ? MechaJoinReason.OtherPluginBusy : MechaJoinReason.TooLate);

        if (rel < -Math.Max(i.PauseLeadSec, PauseLeadSec))
            return new(MechaJoinStep.Wait, MechaJoinReason.None);

        var regEnd = i.RegistrationEnd > 0 ? i.RegistrationEnd : i.EvStart - TeleportWindowLeadSec;
        if (i.PilotSubmitted && i.NowServer < regEnd + PilotResultGraceSec)
            return new(MechaJoinStep.Wait, MechaJoinReason.None);

        if (i.IceRunning)
        {
            if (i.PauseIceMode)
                return new(MechaJoinStep.RequestIcePause, MechaJoinReason.None);
            return rel >= -TravelLeadSec
                ? new(MechaJoinStep.Skip, MechaJoinReason.IceBusy)
                : new(MechaJoinStep.Wait, MechaJoinReason.None);
        }

        if (rel < -TravelLeadSec)
            return new(MechaJoinStep.Wait, MechaJoinReason.None);
        if (!i.JobEligible)
            return new(MechaJoinStep.Skip, MechaJoinReason.JobNotEligible);
        if (i.HasMission)
            return i.PausedByChain
                ? new(MechaJoinStep.Wait, MechaJoinReason.None)
                : new(MechaJoinStep.Skip, MechaJoinReason.MissionInProgress);
        if (i.OtherPluginBusy)
            return new(MechaJoinStep.Wait, MechaJoinReason.OtherPluginBusy);
        if (!i.NearNpc)
            return new(MechaJoinStep.GoToNpc, MechaJoinReason.None);

        return IsTeleportOpen(i.NowServer, i.EvStart, i.TeleportFlag, i.TeleportStart)
            ? new(MechaJoinStep.TalkNow, MechaJoinReason.None)
            : new(MechaJoinStep.Wait, MechaJoinReason.None);
    }

    /// <summary>傳送窗開著＝旗標亮且已過 TeleportStart，或事件已開始（遲到上限由呼叫端另判）。</summary>
    public static bool IsTeleportOpen(long now, int evStart, bool flag, int teleportStart)
    {
        if (now <= 0 || evStart <= 0)
            return false;
        if (now >= evStart)
            return true;
        return flag && teleportStart > 0 && now > teleportStart;
    }

    /// <summary>ICE 現在才走到安全點時還值得暫停：距遲到上限至少留 <see cref="TravelBudgetSec"/>。</summary>
    public static bool WorthPausing(long now, int evStart, int lateLimitSec)
        => now > 0 && evStart > 0 && now - evStart <= ClampLateLimit(lateLimitSec) - TravelBudgetSec;

    /// <summary>多解任務的容許晚到（秒）預設：最短一場約開始後 104 秒就結束，落地 +30 仍留約 70 秒打到金牌。</summary>
    public const int DefaultExtraLateSec = 30;

    /// <summary>多解任務估算用：安全點到落地（宇宙返回＋走路＋對話＋傳送，實測 7.5～22 秒）。</summary>
    public const int ExtraTravelSec = 25;

    /// <summary>傳送窗開後最早的落地時刻（相對開始，實測 -67 秒）。</summary>
    public const int EarliestLandRel = -67;

    /// <summary>任務計時以外的開銷：接任務＋交件（實測中位 2.6 秒）。</summary>
    public const int MissionOverheadSec = 5;

    public const int ExtraHistoryCount = 10;
    public const int ExtraMinHistory = 3;

    public static int ClampExtraLate(int sec) => Math.Clamp(sec, 0, MaxLateLimitSec);

    /// <summary>
    /// 下一個任務要多久：最近 <see cref="ExtraHistoryCount"/> 筆任務計時（不分任務、舊→新）的第 75 百分位＋開銷。
    /// 有效筆數少於 <see cref="ExtraMinHistory"/>＝0（不知道＝不多解）。
    /// </summary>
    public static double EstimateMissionSec(IReadOnlyList<double> recentOldestFirst)
    {
        var xs = new List<double>(ExtraHistoryCount);
        for (var k = recentOldestFirst.Count - 1; k >= 0 && xs.Count < ExtraHistoryCount; k--)
        {
            var v = recentOldestFirst[k];
            if (v > 0 && double.IsFinite(v))
                xs.Add(v);
        }
        if (xs.Count < ExtraMinHistory)
            return 0;
        xs.Sort();
        return xs[(int)(0.75 * (xs.Count - 1) + 0.5)] + MissionOverheadSec;
    }

    /// <summary>
    /// 單一任務的估時：該任務最近 <see cref="ExtraHistoryCount"/> 筆計時（舊→新）的第 90 百分位＋開銷；
    /// 有效筆數少於 <see cref="ExtraMinHistory"/>＝0（不知道）。
    /// </summary>
    public static double EstimateMissionP90Sec(IReadOnlyList<double> sameMissionRecentOldestFirst)
    {
        var xs = new List<double>(ExtraHistoryCount);
        for (var k = sameMissionRecentOldestFirst.Count - 1; k >= 0 && xs.Count < ExtraHistoryCount; k--)
        {
            var v = sameMissionRecentOldestFirst[k];
            if (v > 0 && double.IsFinite(v))
                xs.Add(v);
        }
        if (xs.Count < ExtraMinHistory)
            return 0;
        xs.Sort();
        return xs[(int)(0.9 * (xs.Count - 1) + 0.5)] + MissionOverheadSec;
    }

    /// <summary>多解與提前量用的估時：該任務的 P90 與全部任務的 p75 取大（只會比改前更保守）；兩者都 0＝0。</summary>
    public static double CombineEstimate(double missionP90Sec, double anyMissionSec)
    {
        var a = missionP90Sec > 0 && double.IsFinite(missionP90Sec) ? missionP90Sec : 0;
        var b = anyMissionSec > 0 && double.IsFinite(anyMissionSec) ? anyMissionSec : 0;
        return Math.Max(a, b);
    }

    /// <summary>提前量上限：事件時限 600 秒＋傳送窗前 300 秒，避免估時異常時一大早就停 ICE。</summary>
    public const int MaxPauseLeadSec = 900;

    /// <summary>
    /// ICE 暫停提前量：至少 <see cref="PauseLeadSec"/>；開了多解、這一輪沒有製作失敗、估得出時，再往前推到
    /// 「估時＋路程−容許晚到」，讓「開始前再接一個任務就會遲到」的那個安全點也經過多解判斷。
    /// </summary>
    public static int PauseLeadFor(bool extraEnabled, bool craftFailedThisRound, int extraLateSec, int lateLimitSec, double estSec)
    {
        if (!extraEnabled || craftFailedThisRound || !(estSec > 0) || !double.IsFinite(estSec))
            return PauseLeadSec;
        var allow = Math.Min(ClampExtraLate(extraLateSec), ClampLateLimit(lateLimitSec));
        var lead = Math.Ceiling(estSec + ExtraTravelSec - allow);
        return (int)Math.Clamp(lead, PauseLeadSec, MaxPauseLeadSec);
    }

    /// <summary>這一輪（整串盯上這一場以來）已經有製作失敗：不再多解（失敗會讓任務遠超過估時）。只會把 Continue 改成停。</summary>
    public static MechaExtraResult ApplyCraftFailure(MechaExtraResult r, bool craftFailedThisRound)
        => r.Continue && craftFailedThisRound ? new(false, MechaExtraReason.CraftFailed, r.LandRel) : r;

    /// <summary>
    /// ICE 已走到安全點、整串也還值得停（<see cref="WorthPausing"/>）時，要不要讓它再解一個任務。
    /// Continue＝預估落地 ≤ 開始＋容許晚到（不超過遲到上限），且解完那一刻仍過得了 <see cref="WorthPausing"/>。
    /// </summary>
    public static MechaExtraResult DecideExtraMission(long now, int evStart, int lateLimitSec, bool enabled, int extraLateSec, double estSec)
    {
        if (!enabled)
            return new(false, MechaExtraReason.SettingOff, 0);
        if (now <= 0 || evStart <= 0)
            return new(false, MechaExtraReason.NoTime, 0);
        if (!(estSec > 0) || !double.IsFinite(estSec))
            return new(false, MechaExtraReason.NoEstimate, 0);

        var late = ClampLateLimit(lateLimitSec);
        var allow = Math.Min(ClampExtraLate(extraLateSec), late);
        var finish = now - evStart + estSec;
        var land = (int)Math.Ceiling(Math.Max(finish + ExtraTravelSec, EarliestLandRel));
        if (land > allow)
            return new(false, MechaExtraReason.WouldBeLate, land);
        if (finish > late - TravelBudgetSec)
            return new(false, MechaExtraReason.PastLateLimit, land);
        return new(true, MechaExtraReason.Continue, land);
    }

    /// <summary>落地到拿到金牌（加入＋自動施放打 13 個並繳交，貢獻 ≥260）：自動施放 4 場實測 63～90 秒，取最大。</summary>
    public const int GoldNeedSec = 90;

    /// <summary>略過判斷用的出發到落地秒數：取最短實測（7.5 秒），寧可多去也不誤略過。</summary>
    public const int SkipTravelSec = 8;

    /// <summary>略過判斷的餘裕：線性外推在 26 條實測曲線、約 4800 個逐秒取樣裡最多早估 11 秒。</summary>
    public const int EndMarginSec = 10;

    /// <summary>
    /// 依全場進度線性外推的結束時刻（相對開始秒）＝經過秒數 × 進度上限 ÷ 進度，不晚於時限。
    /// 開始前、伺服器時間取不到、進度上限或進度是 0＝0（不知道）。進度已滿＝現在。
    /// </summary>
    public static int EstimateEndRel(long now, int evStart, int evEnd, int progress, int progressMax)
    {
        if (now <= 0 || evStart <= 0 || progressMax <= 0 || progress <= 0)
            return 0;
        var rel = now - evStart;
        if (rel <= 0)
            return 0;
        var limit = evEnd > evStart ? evEnd - evStart : 600;
        if (progress >= progressMax)
            return (int)Math.Min(rel, limit);
        var est = Math.Ceiling(rel * (double)progressMax / progress);
        return (int)Math.Min(est, limit);
    }

    /// <summary>
    /// 在 <see cref="DecideExtraMission"/> 的結果上加進度判斷：多解後的預估落地離估計結束不到 <see cref="GoldNeedSec"/>
    /// ＝照原本在這個安全點停。只會把 Continue 改成停；<paramref name="estEndRel"/> 0＝原樣回傳。
    /// </summary>
    public static MechaExtraResult ApplyEndEstimate(MechaExtraResult r, int estEndRel)
        => r.Continue && estEndRel > 0 && r.LandRel > estEndRel - GoldNeedSec
            ? new(false, MechaExtraReason.EventEndsSoon, r.LandRel)
            : r;

    /// <summary>出發前：估計結束早於「現在＋最短路程＋餘裕」＝到場前就結束，略過。<paramref name="estEndRel"/> 0＝不略過。</summary>
    public static bool EndsBeforeArrival(long now, int evStart, int estEndRel)
        => estEndRel > 0 && now > 0 && evStart > 0 && estEndRel < now - evStart + SkipTravelSec + EndMarginSec;

    /// <summary>
    /// 這一場結束了沒：排程裡已沒有這一場、到了結束時刻，或開始 5 秒後 IsEventActive 不亮（駕駛員提前打完）。
    /// </summary>
    public static bool IsEventOver(long now, int evStart, int evEnd, bool stillScheduled, bool activeFlag)
    {
        if (!stillScheduled)
            return true;
        if (now <= 0)
            return false;
        if (evEnd > 0 && now >= evEnd)
            return true;
        return evStart > 0 && now >= evStart + JoinNoticeDelaySec && !activeFlag;
    }

    /// <summary>「請按加入行動」提示的時刻：開始後 5 秒；遲到（落地晚於開始）改落地後 5 秒。</summary>
    public static bool JoinNoticeDue(long now, int evStart, long landedServer, bool joined)
    {
        if (joined || now <= 0 || evStart <= 0)
            return false;
        var basis = Math.Max(evStart, landedServer);
        return now >= basis + JoinNoticeDelaySec;
    }

    /// <summary>自動按：開始（或落地）後至少等這麼多秒才按，讓遊戲先把加入鈕擺上任務清單。</summary>
    public const int PressDelaySec = 1;

    /// <summary>自動按每場最多幾次、兩次之間至少隔多久（加入回應實測 0.2～0.3 秒）。</summary>
    public const int MaxPressAttempts = 3;
    public const long PressRetryMs = 3_000;

    /// <summary>使用者這麼多毫秒內自己按過加入鈕：先不自動按，加入也算手動。</summary>
    public const long ManualPressWindowMs = 2_000;

    /// <summary>遊戲拒絕加入的 LogMessage：目前職業不是能工巧匠或大地使者／未完成特定任務（台服 7.30 列號）。</summary>
    public const uint RefusedJobRow = 10846;
    public const uint RefusedQuestRow = 10847;

    /// <summary>拒絕訊息在自動按之後這麼多毫秒內出現，才算這一下按造成的（加入回應實測 0.1～0.3 秒）。</summary>
    public static bool RefusalFromOurPress(long msFromPressToRefusal) => msFromPressToRefusal >= 0 && msFromPressToRefusal <= PressRetryMs;

    /// <summary>
    /// 到場後要不要自動按「加入行動」。不變式：已加入或駕駛員永遠 None（絕不替駕駛員按）；
    /// 子設定關＝None（照舊提示）；開始＋<see cref="JoinNoticeDelaySec"/> 秒之後按不了的原因一律回 Fallback。
    /// 職業不是能工巧匠／大地使者＝Fallback（換回來就照常）；本場自動按後遊戲回過拒絕訊息＝本場不再按。
    /// </summary>
    public static MechaPressResult DecidePress(MechaPressInput i)
    {
        if (i.Joined)
            return new(MechaPressStep.None, MechaPressReason.Joined);
        if (i.PilotAccepted || i.Role == MechaRole.Pilot)
            return new(MechaPressStep.None, MechaPressReason.Pilot);
        if (!i.Enabled)
            return new(MechaPressStep.None, MechaPressReason.SettingOff);
        if (!i.AtSite)
            return new(MechaPressStep.None, MechaPressReason.NotAtSite);
        if (!i.Available)
            return new(MechaPressStep.Fallback, MechaPressReason.Unavailable);
        if (i.RefusedRow == RefusedJobRow)
            return new(MechaPressStep.Fallback, MechaPressReason.RefusedJob);
        if (i.RefusedRow == RefusedQuestRow)
            return new(MechaPressStep.Fallback, MechaPressReason.RefusedQuest);
        if (!i.JobEligible)
            return new(MechaPressStep.Fallback, MechaPressReason.JobNotEligible);
        if (i.NowServer <= 0 || i.EvStart <= 0)
            return new(MechaPressStep.Wait, MechaPressReason.NotStarted);

        var noticeDue = i.NowServer >= Math.Max(i.EvStart, i.LandedServer) + JoinNoticeDelaySec;
        MechaPressResult Blocked(MechaPressReason r) => new(noticeDue ? MechaPressStep.Fallback : MechaPressStep.Wait, r);

        if (i.Attempts >= MaxPressAttempts)
            return i.MsSinceLastAttempt >= 0 && i.MsSinceLastAttempt < PressRetryMs
                ? new(MechaPressStep.Wait, MechaPressReason.AttemptsUsed)
                : new(MechaPressStep.Fallback, MechaPressReason.AttemptsUsed);
        if (i.NowServer < i.EvStart || !i.EventActive)
            return Blocked(MechaPressReason.NotStarted);
        if (i.MsSinceUserPress >= 0 && i.MsSinceUserPress < ManualPressWindowMs)
            return new(MechaPressStep.Wait, MechaPressReason.UserPressed);
        if (!i.Joinable)
            return Blocked(MechaPressReason.NotJoinable);
        if (i.Busy)
            return Blocked(MechaPressReason.Busy);
        if (i.NowServer < Math.Max(i.EvStart, i.LandedServer) + PressDelaySec)
            return new(MechaPressStep.Wait, MechaPressReason.None);
        if (i.MsSinceLastAttempt >= 0 && i.MsSinceLastAttempt < PressRetryMs)
            return new(MechaPressStep.Wait, MechaPressReason.None);
        return new(MechaPressStep.Press, MechaPressReason.None);
    }

    /// <summary>
    /// 加入的方式：<see cref="ManualPressWindowMs"/> 內有使用者按鍵且比自動按晚（或沒有自動按）＝手動；
    /// <see cref="PressRetryMs"/> 內有自動按＝自動按；都沒有＝沒有按鍵。-1＝從沒按過。
    /// </summary>
    public static MechaJoinMethod ClassifyJoin(long msSinceUserPress, long msSinceAutoPress)
    {
        var user = msSinceUserPress >= 0 && msSinceUserPress <= ManualPressWindowMs;
        var auto = msSinceAutoPress >= 0 && msSinceAutoPress <= PressRetryMs;
        if (user && (!auto || msSinceUserPress <= msSinceAutoPress))
            return MechaJoinMethod.Manual;
        return auto ? MechaJoinMethod.AutoPress : MechaJoinMethod.NoPress;
    }

    /// <summary>
    /// 下一場離開始不到這麼多秒就不自己回：那一場的前往 NPC（開始前 <see cref="TravelLeadSec"/> 秒起）本來就會先宇宙返回，
    /// 自己回最多花 30 秒（放棄上限），會把它往後推。
    /// </summary>
    public const int ReturnHandOverSec = TravelLeadSec + 30;

    /// <summary>
    /// 事件結束、已判到不在參與狀態後，要不要開始回基地。不變式：整串已停或駕駛員永遠 None（絕不施放）；
    /// 只回整串傳送過去的那幾場；判不出已離開事件、已在基地或判不出基地也 None。
    /// </summary>
    public static MechaReturnResult DecideReturn(MechaReturnInput i)
    {
        if (!i.Running)
            return new(MechaReturnStep.None, MechaReturnReason.Stopped);
        if (i.PilotAccepted || i.Role == MechaRole.Pilot)
            return new(MechaReturnStep.None, MechaReturnReason.Pilot);
        if (!i.Enabled)
            return new(MechaReturnStep.None, MechaReturnReason.SettingOff);
        if (!i.Teleported)
            return new(MechaReturnStep.None, MechaReturnReason.NotTeleported);
        if (!i.LeftEvent)
            return new(MechaReturnStep.None, MechaReturnReason.StillInEvent);
        if (!i.HubKnown)
            return new(MechaReturnStep.None, MechaReturnReason.HubUnknown);
        if (i.AtBase)
            return new(MechaReturnStep.None, MechaReturnReason.AtBase);
        if (i.NextStart > 0 && i.NowServer > 0 && i.NextStart - i.NowServer <= ReturnHandOverSec)
            return new(MechaReturnStep.None, MechaReturnReason.NextEventSoon);
        return ReturnTick(i);
    }

    /// <summary>
    /// 回基地途中每一輪：整串停了／駕駛員／設定被關／ICE 被啟動＝None（不再施放）；
    /// 自動施放或別的插件還在動＝Wait；否則 Return（施放迴圈自己等讀條、移動、冷卻）。
    /// </summary>
    public static MechaReturnResult ReturnTick(MechaReturnInput i)
    {
        if (!i.Running)
            return new(MechaReturnStep.None, MechaReturnReason.Stopped);
        if (i.PilotAccepted || i.Role == MechaRole.Pilot)
            return new(MechaReturnStep.None, MechaReturnReason.Pilot);
        if (!i.Enabled)
            return new(MechaReturnStep.None, MechaReturnReason.SettingOff);
        if (i.IceRunning)
            return new(MechaReturnStep.None, MechaReturnReason.IceStarted);
        if (i.AutoCastRunning)
            return new(MechaReturnStep.Wait, MechaReturnReason.AutoCastRunning);
        if (i.OtherPluginBusy)
            return new(MechaReturnStep.Wait, MechaReturnReason.OtherPluginBusy);
        return new(MechaReturnStep.Return, MechaReturnReason.None);
    }

    public static bool TeleportTimedOut(long msSincePress, bool sawBetweenAreas)
        => !sawBetweenAreas && msSincePress > TeleportTimeoutMs;

    public static bool UnavailableTooLong(long msUnavailable) => msUnavailable > UnavailableToleranceMs;

    /// <summary>AutoRetainer 壓制：整串讓 ICE 停著時一直壓，否則只在傳送窗前 60 秒到事件結束。</summary>
    public static bool HoldAutoRetainer(long now, int evStart, int evEnd, bool pausedByChain)
    {
        if (pausedByChain)
            return true;
        if (now <= 0 || evStart <= 0)
            return false;
        var end = evEnd > 0 ? evEnd : evStart + 600;
        return now >= evStart - AutoRetainerLeadSec && now < end;
    }

    /// <summary>確認框／選單／對話文字的比對：兩邊都去掉換行，其餘逐字比；任一邊空＝不相符。</summary>
    public static bool TextEquals(string? onScreen, string? expected)
    {
        if (string.IsNullOrEmpty(onScreen) || string.IsNullOrEmpty(expected))
            return false;
        return string.Equals(onScreen.ReplaceLineEndings(""), expected.ReplaceLineEndings(""), StringComparison.Ordinal);
    }

    /// <summary>選單裡文字等於 <paramref name="expected"/> 的那一項；沒有或不只一項回 -1（不猜）。</summary>
    public static int FindEntry(IReadOnlyList<string> entries, string? expected)
    {
        var found = -1;
        for (var k = 0; k < entries.Count; k++)
        {
            if (!TextEquals(entries[k], expected))
                continue;
            if (found >= 0)
                return -1;
            found = k;
        }
        return found;
    }
}
