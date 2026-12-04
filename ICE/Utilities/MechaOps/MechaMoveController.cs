using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Common.Configuration;
using ICE.IPC;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using CSFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace ICE.Utilities.MechaOps;

// 本檔契約（紅線例外：只限協助員、只打不會跟其他玩家搶的目標）：
//  - 只在 MechaAutoCast 執行中、而且按開始那一刻設定「自動移動」開著時才動；本身沒有開始鈕，每場跟著自動施放手動開始。
//  - 移動只走 vnavmesh IPC（擁有者 ICE.Mecha）：不新增 hook、不寫記憶體或遊戲設定、不上下坐騎、不選目標。
//  - 轉向只呼叫遊戲 AutoFaceTargetPosition，前置檢查全在 GameFaceUsable／TryGameFace（每次呼叫前同一幀重查）；
//    遊戲設定「發動技能時轉身面向目標」只讀，本來就是 1 才呼叫。
//  - 不跨幀保存原生指標：每輪從 MechaAutoInput 與既有快照抄純值；狀態機在 MechaMoveMachine（純邏輯）。
//  - 只在框架執行緒呼叫；每次停止（含卸載、急停）都 StopIfOwner(ICE.Mecha) 並歸還讓位租約，IPC 全在 VnavMechaLink 裡自包。
internal static unsafe class MechaMoveController
{
    private const string Prefix = "[MechaMove]";

    private const byte ZoneMarkerType = 3;
    private const uint ZoneMarkerIcon = 60492;
    private const byte ProbeMarkerType = 5;
    private const uint ProbeMarkerIcon = 63884;

    private static readonly MechaMoveMachine machine = new(Log);
    private static readonly HandsOnProbe hands = new();
    private static readonly HashSet<MechaMoveFallback> chatted = [];
    private static readonly HashSet<string> faceWhyLogged = [];
    private static bool faceChatted;
    private static bool detourChatted;
    private static bool armed;
    private static bool sessionArmed;
    private static bool markersLogged;
    private static bool censusLogged;

    /// <summary>這一場有自動移動（含已退回）。標記取樣靠它強制開著。</summary>
    public static bool WantsMarkers => armed;

    /// <summary>正在接手移動（不含關閉與已退回）。</summary>
    public static bool Active => armed && machine.Phase is not (MechaMovePhase.Off or MechaMovePhase.Fallback);

    public static bool SessionArmed => sessionArmed;
    public static MechaMovePhase Phase => machine.Phase;
    public static MechaMoveFallback FallbackReason => machine.FallbackReason;
    public static bool PatrollingZone => machine.PatrollingZone;
    public static int Deliveries => machine.Deliveries;
    public static int Delivered => machine.Delivered;
    public static int Yields => machine.Yields;
    public static bool Detouring => machine.Detouring;

    /// <summary>到站停妥時面向怎麼來的（給施放與 5 秒驗證的 log 對照）；沒接手移動時是空字串。</summary>
    public static string FaceModeForCast => machine.Phase == MechaMovePhase.AtStand && armed ? machine.LastFaceMode : "";

    private static void Log(string message) => IceLogging.Info(message, Prefix);

    /// <summary>MechaAutoCast.Start 成功之後呼叫；設定關著就什麼都不做。</summary>
    public static void Begin(MechaAutoShape narrow, int pers, int persMax, long now)
    {
        armed = sessionArmed = markersLogged = faceChatted = censusLogged = detourChatted = false;
        chatted.Clear();
        faceWhyLogged.Clear();
        if (!C.MechaHelperAutoMove)
            return;

        armed = sessionArmed = true;
        machine.Begin(now);
        var (zones, probes) = ReadMarkers();
        var face = GameFaceUsable(out var faceWhy);
        Log($"開始：模式=巡區域＋湊到門檻才放＋自動繳交；門檻={MinTargets()}；巡邏最近 {PatrolZones()} 區；換區門檻={(ZoneMinTargets() > 0 ? ZoneMinTargets().ToString() : $"跟門檻（{MinTargets()}）")}；換區差距={(ZoneLead() > 0 ? ZoneLead().ToString() : "關")}"
            + $"；轉向={(face ? "遊戲函式（遊戲設定開著）" : $"走路帶出（最後 {MechaMovePlanner.ApproachBack:F1}m 直走；{faceWhy}）")}"
            + $"；形狀={(narrow.IsCone ? $"扇形 {narrow.Radius:F1}m/{narrow.FullAngleDeg:F0}°" : narrow.IsRect ? $"矩形 長 {narrow.Radius:F1}m×半寬 {narrow.HalfWidth:F1}m" : $"圓 {narrow.Radius:F1}m")}"
            + $"；繳交門檻=快滿 {MechaMovePlanner.ScaledPers(MechaMovePlanner.FullPers, persMax)}；換區途中順路交="
            + (DetourMeters() > 0 ? $"繞路 ≤{DetourMeters()}m 且 pers ≥{MechaMovePlanner.ScaledPers(MechaMovePlanner.DetourMinPers, persMax)}" : "關")
            + $"（個人上限 {persMax}）"
            + $"；區域={zones.Count}；探測器={probes.Count}（標記從這一刻起才強制取樣，0 會在 1 秒內補上）；pers={pers}/{persMax}");
    }

    /// <summary>移動模式下的施放閘門（只會擋、不會放）。沒接手移動時一律放行。</summary>
    public static bool AllowCast(int narrowPersonal) => !armed || machine.AllowCast(narrowPersonal);

    public static void NoteCast(long now)
    {
        if (armed)
            machine.NoteCast(now);
    }

    /// <summary>MechaAutoCast 每輪（100ms）決策與施放之後呼叫。</summary>
    public static void Tick(MechaAutoInput input, MechaEventDetail? d, long lastOwnCastTick, float speed, long now)
    {
        if (!armed)
            return;
        if (!C.MechaHelperAutoMove)
        {
            Disarm("設定已關閉，改為只自動施放");
            return;
        }
        if (machine.Phase is MechaMovePhase.Off or MechaMovePhase.Fallback)
            return;

        var nav = P.Navmesh?.Mecha;
        nav?.Heartbeat(now);
        var navState = nav?.Query() ?? new MechaNavState(false, false, false, false, false, false, false, "vnavmesh 連線未建立");
        var (zones, probes) = ReadMarkers();
        if (!markersLogged && zones.Count > 0 && probes.Count > 0)
        {
            markersLogged = true;
            Log($"讀到地圖標記：區域 {zones.Count} 個（半徑 {string.Join("/", zones.Select(z => z.Radius.ToString("F0")))}m）、探測器 {probes.Count} 個；{MarkerCensus()}");
            censusLogged = true;
        }

        var obs = new MechaMoveObs
        {
            Now = now,
            Position = input.Origin,
            Rotation = input.Rotation,
            Busy = input.BusyCondition != null || input.IsCasting || !input.PlayerAvailable,
            Mounted = Svc.Condition[ConditionFlag.Mounted],
            ManualInput = hands.ReadInput(now, Log),
            Speed = speed,
            LastOwnCastTick = lastOwnCastTick,
            Pers = input.PersonalProgress,
            PersMax = input.PersonalProgressMax,
            Progress = d is { ProgressMax: > 0 } ? (float)d.Progress / d.ProgressMax : float.NaN,
            CooldownRemaining = CooldownRemaining(input.ActionId, now),
            Shape = input.Narrow,
            Targets = Targets(input),
            Zones = zones,
            Probes = probes,
            MinTargets = MinTargets(),
            PatrolZones = PatrolZones(),
            ZoneMinTargets = ZoneMinTargets(),
            ZoneLead = ZoneLead(),
            DetourMeters = DetourMeters(),
            Nav = navState,
            FaceAvailable = FaceAvailableLogged(),
        };

        Execute(machine.Step(obs), nav, lastOwnCastTick, now, 0);
        if (machine.TakeDetourNotice() is var dn && dn != MechaDetourFail.None && !detourChatted)
        {
            detourChatted = true;
            Svc.Chat.Print("[I.C.E.] " + "Ground support auto-move: handing in at a field probe on the way to the next area did not work (??) - went on to that area as planned and skips that probe for 60 seconds. Further misses this event are only logged.".Loc(DetourFailText(dn)));
        }
        if (machine.FaceBroken && !faceChatted)
        {
            faceChatted = true;
            Svc.Chat.Print("[I.C.E.] " + "Ground support auto-move: the game's auto-face did not turn you - walking the last step to face targets from now on.".Loc());
        }
    }

    /// <summary>停止並印總結；沒在這一場接手過移動就什麼都不做。卸載、急停、自動施放停止都會走這裡。</summary>
    public static void Stop(string reasonText, int casts, int gained, int persLeft)
    {
        if (!sessionArmed)
            return;
        sessionArmed = false;
        armed = false;

        Log($"停止總結：原因={reasonText}；施放={casts}；打掉={gained}；每發={(casts > 0 ? (gained / (float)casts).ToString("F2") : "-")}"
            + $"；繳交={machine.Delivered}（{machine.Deliveries} 次；其中換區途中順路 {machine.DetourDelivered} 個 {machine.DetourDeliveries} 次、放棄 {machine.DetourFailures} 次）"
            + $"；結束未交={(persLeft >= 0 ? persLeft.ToString() : "?")}"
            + $"；步行={machine.WalkMeters:F0}m；換區={machine.ZoneSwitches}（差距 {machine.LeadSwitches}）；到站={machine.Arrivals}；讓位={machine.Yields}；卡住={machine.StuckTotal}；退回={machine.Fallbacks}"
            + $"{(machine.FallbackReason != MechaMoveFallback.None ? $"（{machine.FallbackReason}）" : "")}"
            + $"；遊戲轉向={machine.Aligns} 次{(machine.FaceBroken ? "（本場判定無效）" : "")}");
        machine.End();
        ReleaseNav(P?.Navmesh?.Mecha, reasonText);
    }

    private static void Disarm(string why)
    {
        armed = false;
        Log($"退回：主路徑=自動移動；改用=只自動施放；原因={why}");
        machine.End();
        ReleaseNav(P.Navmesh?.Mecha, why);
    }

    private static void ReleaseNav(VnavMechaLink? nav, string why)
    {
        if (nav == null)
            return;
        if (!nav.StopOwn(out var err) && err.Length > 0)
            Log($"停止自己的路線時 vnavmesh 回例外（{err}）；那條路線若還在，按 vnavmesh 的停止即可。");
        nav.ReleaseLease(why);
    }

    private static void Execute(MechaMoveCommand cmd, VnavMechaLink? nav, long lastOwnCastTick, long now, int depth)
    {
        switch (cmd.Kind)
        {
            case MechaMoveCmdKind.None:
                return;
            case MechaMoveCmdKind.Stop:
                nav?.StopOwn(out _);
                return;
            case MechaMoveCmdKind.PathTo:
            case MechaMoveCmdKind.WalkTo:
            {
                var err = "vnavmesh 連線未建立";
                if (nav != null && (cmd.Kind == MechaMoveCmdKind.PathTo
                        ? nav.PathTo(cmd.Dest, cmd.Range, now, out err)
                        : nav.WalkTo(cmd.HasVia ? [cmd.Via, cmd.Dest] : [cmd.Dest], now, out err)))
                    return;
                if (depth == 0)
                    Execute(machine.NoteSendResult(false, err, now), nav, lastOwnCastTick, now, 1);
                return;
            }
            case MechaMoveCmdKind.Face:
                if (!TryGameFace(cmd.Dest, lastOwnCastTick, now, out var why))
                    machine.NoteFaceRejected(why);
                return;
            case MechaMoveCmdKind.Fallback:
                if (machine.FallbackReason == MechaMoveFallback.NoMarkers && !censusLogged)
                {
                    censusLogged = true;
                    Log($"讀不到區域或探測器標記；{MarkerCensus()}（認得的：區域 type {ZoneMarkerType}/icon {ZoneMarkerIcon}、探測器 type {ProbeMarkerType}/icon {ProbeMarkerIcon}）");
                }
                ReleaseNav(nav, "退回只自動施放");
                if (chatted.Add(machine.FallbackReason))
                    Svc.Chat.Print("[I.C.E.] " + FallbackChat(machine.FallbackReason));
                return;
        }
    }

    /// <summary>退回的說明（已在地化）；聊天欄與 UI tooltip 共用。</summary>
    public static string FallbackChat(MechaMoveFallback f) => f switch
    {
        MechaMoveFallback.NavUnavailable => "Ground support auto-move: vnavmesh is not loaded or its navmesh is not ready - auto-cast only from now on.".Loc(),
        MechaMoveFallback.TakenOver => "Ground support auto-move: another plugin is controlling movement - auto-cast only from now on.".Loc(),
        MechaMoveFallback.Stuck => "Ground support auto-move: got stuck 3 times in a row - auto-cast only from now on.".Loc(),
        MechaMoveFallback.DeliverFailed => "Ground support auto-move: stood by the field probe for 3 seconds but nothing was handed in - auto-move stopped, auto-cast only from now on.".Loc(),
        MechaMoveFallback.NoMarkers => "Ground support auto-move: could not read the spawn areas or field probes from the map - auto-cast only from now on.".Loc(),
        _ => "Ground support auto-move stopped - auto-cast only from now on.".Loc(),
    };

    /// <summary>順路繳交放棄原因（已在地化，聊天欄用）。</summary>
    private static string DetourFailText(MechaDetourFail f) => f switch
    {
        MechaDetourFail.NoHandIn => "stood by the probe for 3 seconds but nothing was handed in".Loc(),
        MechaDetourFail.Timeout => "took longer than 15 seconds".Loc(),
        _ => "could not reach the probe".Loc(),
    };

    /// <summary>這一輪能不能規劃遊戲轉向；不能的原因每場每種只記一次 Information（不在聊天欄提示）。</summary>
    private static bool FaceAvailableLogged()
    {
        if (machine.FaceBroken)
            return false;
        if (GameFaceUsable(out var why))
            return true;
        if (faceWhyLogged.Add(why))
            Log($"轉向：方式=走路帶出；原因={why}");
        return false;
    }

    /// <summary>
    /// 遊戲轉向的前置檢查（設定、函式位址、遊戲設定值）。只讀：GetConfigOption 回的指標只在這一幀這一行用完即丟。
    /// 遊戲設定不是 1 就不用，也不替使用者切換（切換＝寫遊戲記憶體）。
    /// </summary>
    private static bool GameFaceUsable(out string why)
    {
        var settingOn = C.MechaHelperGameFace;
        var faceFn = ActionManager.MemberFunctionPointers.AutoFaceTargetPosition is not null;
        var configFn = ConfigBase.MemberFunctionPointers.GetConfigOption is not null;
        var fwk = settingOn && faceFn && configFn ? CSFramework.Instance() : null;
        uint? value = null;
        if (fwk != null)
        {
            var opt = fwk->SystemConfig.GetConfigOption((uint)ConfigOption.AutoFaceTargetOnAction);
            if (opt != null)
                value = opt->Value.UInt;
        }
        why = MechaMovePlanner.FaceGate(settingOn, faceFn, configFn, fwk != null, value);
        return why.Length == 0;
    }

    /// <summary>
    /// 呼叫遊戲轉向。同一幀重查 GameFaceUsable、框架執行緒、不在放完定身期（面向鎖住）；任一不成立就不呼叫、回 false。
    /// <paramref name="point"/> 是純值，函式用的是區域複本的位址。
    /// </summary>
    private static bool TryGameFace(Vector3 point, long lastOwnCastTick, long now, out string why)
    {
        why = MechaMovePlanner.FaceCallGate(Svc.Framework.IsInFrameworkUpdateThread, lastOwnCastTick, now, MechaMoveMachine.RootMs);
        if (why.Length > 0 || !GameFaceUsable(out why))
            return false;
        var am = ActionManager.Instance();
        if (am == null)
        {
            why = "ActionManager 為 null";
            return false;
        }
        var p = point;
        am->AutoFaceTargetPosition(&p);
        return true;
    }

    private static int MinTargets()
        => Math.Clamp(C.MechaHelperMovingMinTargets, MechaAutoDecision.MinMovingMinTargets, MechaAutoDecision.MaxMovingMinTargets);

    private static int PatrolZones()
        => Math.Clamp(C.MechaHelperPatrolZones, MechaMovePlanner.MinPatrolZones, MechaMovePlanner.MaxPatrolZones);

    private static int ZoneMinTargets()
        => Math.Clamp(C.MechaHelperZoneMinTargets, MechaMovePlanner.MinZoneTargets, MechaMovePlanner.MaxZoneTargets);

    private static int ZoneLead()
        => Math.Clamp(C.MechaHelperZoneLead, MechaMovePlanner.MinZoneLead, MechaMovePlanner.MaxZoneLead);

    private static int DetourMeters()
        => Math.Clamp(C.MechaHelperDetourHandIn, MechaMovePlanner.MinDetourMeters, MechaMovePlanner.MaxDetourMeters);

    private static List<MechaMoveTarget> Targets(MechaAutoInput input)
    {
        var list = new List<MechaMoveTarget>();
        foreach (var o in input.Objects)
        {
            if (!o.Ignorable && MechaAutoDecision.IsVerifiedPersonal(o, input.AxisPersonalIds)
                && !MechaAutoDecision.IsHitPending(o, input.HitPending))
                list.Add(new MechaMoveTarget(o.Position, o.Hitbox));
        }
        return list;
    }

    /// <summary>技能冷卻剩餘（秒），外推到現在；取不到回 NaN。</summary>
    private static float CooldownRemaining(uint actionId, long now)
    {
        foreach (var c in MechaOpsMonitor.ActiveCandidates)
        {
            if (c.ActionId != actionId)
                continue;
            if (c.RecastTotal <= 0f)
                return 0f;
            var elapsed = (now - MechaOpsMonitor.SnapshotTick) / 1000f;
            return MathF.Max(0f, c.RecastRemaining - MathF.Max(0f, elapsed));
        }
        return float.NaN;
    }

    /// <summary>這一場看到的地圖標記 type／icon 清單（含隱藏的；校準區域與探測器的辨認用）。</summary>
    private static string MarkerCensus()
    {
        var groups = MechaObjectiveTracker.Markers
            .GroupBy(m => (m.MarkerType, m.MarkerIcon, m.Hidden))
            .OrderBy(g => g.Key.MarkerType).ThenBy(g => g.Key.MarkerIcon)
            .Select(g => $"{g.Key.MarkerType}/{g.Key.MarkerIcon}{(g.Key.Hidden ? "(隱藏)" : "")}×{g.Count()}"
                + $"（半徑 {string.Join("/", g.Select(m => m.Radius.ToString("F0")).Distinct())}）");
        var list = string.Join("、", groups);
        return $"標記 type/icon：{(list.Length == 0 ? "無" : list)}";
    }

    /// <summary>地圖標記裡的生成區域（type 3）與野外探測器（type 5）；遊戲拆事件時設的隱藏旗標一律略過。</summary>
    private static (List<MechaMoveZone> Zones, List<Vector3> Probes) ReadMarkers()
    {
        var zones = new List<MechaMoveZone>();
        var probes = new List<Vector3>();
        foreach (var m in MechaObjectiveTracker.Markers)
        {
            if (m.Hidden)
                continue;
            if (m.MarkerType == ZoneMarkerType && m.MarkerIcon == ZoneMarkerIcon && m.Radius > 0f)
                zones.Add(new MechaMoveZone(m.Position, m.Radius));
            else if (m.MarkerType == ProbeMarkerType && m.MarkerIcon == ProbeMarkerIcon)
                probes.Add(m.Position);
        }
        return (zones, probes);
    }
}
