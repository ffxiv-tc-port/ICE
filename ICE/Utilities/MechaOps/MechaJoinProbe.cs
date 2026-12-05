using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.Utilities.Cosmic_Helper;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Utilities.MechaOps;

// 本檔契約（P0 被動探針）：整串在跑或錄製器開著時才掛監聽，停止／卸載時拆掉。
//  - 只記純值、全部 Information、[MechaJoin] 前綴、不印角色名與畫面文字（只印比對結果與長度）。
//  - _ToDoList 的 PreReceiveEvent 只讀 eventType／param，不碰 AtkEvent／Data 指標；聊天只比對 LogMessage 10841～10850、只記列號。
//  - 回答三個問題：加入是不是自動（加入前有沒有 _ToDoList 點擊）、遲到上限（WARP_TALK1／2 與傳送時的相對秒數）、
//    帶任務傳送的後果（傳送前後 CurrentLunarMission）。

/// <summary>機甲行動「自動參加」的被動探針。只在框架執行緒呼叫。</summary>
internal static class MechaJoinProbe
{
    private const string Prefix = "[MechaJoin]";
    private const string ToDoAddon = "_ToDoList";
    private const uint FirstLogRow = 10841;
    private const uint LastLogRow = 10850;
    private const uint ArrivedRow = 10841;
    private const uint JoinedRow = 10845;
    private const float NpcProbeRange = 10f;

    /// <summary>台服 7.30 LogMessage 10841～10850 的 LogKind（exd-tc 7.30）；改版後列號位移時這裡最先對不上。</summary>
    private static readonly int[] ExpectedLogKinds = [57, 57, 57, 60, 57, 60, 60, 60, 57, 57];

    /// <summary>滑鼠移過／捲動／焦點這類不是「按下」的事件型別，不記。</summary>
    private static readonly HashSet<byte> NoiseEventTypes = [5, 6, 7, 8, 12, 13, 15, 16, 18, 19, 21, 24, 33, 34, 55, 56, 59, 60];

    private static bool registered;
    private static IAddonLifecycle.AddonEventDelegate? todoHandler;
    private static (uint Id, int Kind, List<string> Literals)[]? patterns;
    private static bool loggedError;

    private static long lastToDoTick;
    private static long lastProbeTick;
    private static (byte Type, int Param) lastToDo;
    private static long lastToDoLogTick;

    private static bool wasBetween;
    private static uint missionBeforeTeleport;
    private static long teleportStartTick;
    private static long landedServer;
    private static bool wasJoined;
    private static int lastTalkClass = -1;
    private static long lastTalkKey;
    private static long lastQuestionKey;

    /// <summary>最近一次看到 10841（到達任務地點）時那一場的開始時刻；整串拿來判「已經在現場」。</summary>
    public static int ArrivedEventStart { get; private set; }

    /// <summary>最近一次看到 10845（參加了機甲行動）時那一場的開始時刻。</summary>
    public static int JoinedMessageEventStart { get; private set; }

    /// <summary>最近一次遊戲拒絕加入的訊息（10846 職業、10847 任務）列號與時刻（TickCount64）；0＝沒看過。</summary>
    public static uint LastRefusalRow { get; private set; }
    public static long LastRefusalTick { get; private set; }

    public static long LastToDoTick => lastToDoTick;
    public static long LandedServer => landedServer;

    /// <summary>
    /// 最近一次按任務清單上大型內容的動作鈕（ButtonClick、參數低 16 位＝8；台服 7.30 機甲「加入行動」就是這一種）。
    /// </summary>
    public static long LastJoinButtonTick { get; private set; }

    private const byte ButtonClickType = 25;
    private const int ContentButtonParam = 8;

    public static void Tick()
    {
        var active = MechaJoinChain.Running || MechaEventRecorder.Enabled;
        Sync(active);
        if (!active)
            return;
        var tick = Environment.TickCount64;
        if (tick - lastProbeTick < 100)
            return;
        lastProbeTick = tick;
        try
        {
            TickInner();
        }
        catch (Exception ex)
        {
            if (!loggedError)
            {
                loggedError = true;
                IceLogging.Warning($"探針這一輪失敗（之後不再重複記錄）：{ex}", Prefix);
            }
        }
    }

    public static void Disable() => Sync(false);

    private static void Sync(bool active)
    {
        if (active == registered)
            return;
        registered = active;
        if (active)
        {
            todoHandler ??= OnToDo;
            Svc.AddonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, ToDoAddon, todoHandler);
            Svc.Chat.ChatMessage += OnChat;
            IceLogging.Info("探針：開始記錄（_ToDoList 事件型別、機甲行動系統訊息列號、傳送前後任務、加入時刻）", Prefix);
        }
        else
        {
            if (todoHandler != null)
                Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreReceiveEvent, ToDoAddon, todoHandler);
            Svc.Chat.ChatMessage -= OnChat;
            wasBetween = false;
            wasJoined = false;
            IceLogging.Info("探針：停止記錄", Prefix);
        }
    }

    private static void TickInner()
    {
        if (!PlayerHelper.IsInCosmicZone())
            return;

        var between = Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];
        if (between && !wasBetween)
        {
            missionBeforeTeleport = CosmicHelper.CurrentLunarMission;
            teleportStartTick = Environment.TickCount64;
            IceLogging.Info($"探針：傳送開始；任務={missionBeforeTeleport}；{RelText()}", Prefix);
        }
        else if (!between && wasBetween && Player.Available)
        {
            landedServer = NowServer();
            IceLogging.Info(
                $"探針：落地；傳送 {(Environment.TickCount64 - teleportStartTick) / 1000.0:F1} 秒；任務 傳送前={missionBeforeTeleport} 落地後={CosmicHelper.CurrentLunarMission}"
                + $"；{RelText()}；到事件標記最近 {MarkerDistanceText()}",
                Prefix);
        }
        wasBetween = between;

        var joined = (MechaOpsMonitor.EventFlags & WKSEventModuleFlag.IsJoined) != 0
                     || MechaOpsMonitor.GetParticipation(out _) == MechaParticipation.Participating;
        if (joined && !wasJoined)
        {
            var now = NowServer();
            var sinceToDo = lastToDoTick == 0 ? "從未" : $"{Environment.TickCount64 - lastToDoTick} ms 前";
            IceLogging.Info(
                $"探針：加入事件；{RelText()}；落地後 {(landedServer > 0 && now > 0 ? (now - landedServer) + " 秒" : "?")}"
                + $"；最近一次 _ToDoList 按下 {sinceToDo}（type={lastToDo.Type} param={lastToDo.Param}）"
                + $"；10845 參加訊息={(JoinedMessageEventStart > 0 && JoinedMessageEventStart == CurrentEvStart() ? "有" : "沒有")}",
                Prefix);
        }
        wasJoined = joined;

        ProbeNpcWindows();
    }

    /// <summary>在傳送 NPC 旁邊時，記 Talk／確認框文字比對結果（每場每種只記一次）。</summary>
    private static void ProbeNpcWindows()
    {
        if (!MechaJoinNpc.EnsureLoaded() || !MechaJoinNpc.TryFind(out _, out _, out var dist) || dist > NpcProbeRange)
            return;

        var evKey = CurrentEvStart();
        if (GenericHelpers.TryGetAddonMaster<Talk>("Talk", out var talk) && talk.IsAddonReady
            && !AddonPressGuard.IsHeld("Talk", talk, "Click"))
        {
            var cls = MechaJoinNpc.ClassifyTalk(MechaJoinNpc.ReadTalk(talk));
            if (cls != lastTalkClass || evKey != lastTalkKey)
            {
                lastTalkClass = cls;
                lastTalkKey = evKey;
                var what = cls switch { 1 => "WARP_TALK1（窗開）", 2 => "WARP_TALK2（窗未開）", _ => "其他對話" };
                IceLogging.Info($"探針：NPC 對話比對＝{what}；{RelText()}", Prefix);
            }
        }

        if (evKey != lastQuestionKey
            && GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var yesno) && yesno.IsAddonReady
            && !YesnoPressGuard.IsHeld(yesno))
        {
            var text = yesno.Text;
            if (!AddonPressGuard.IsTextCorrupt("SelectYesno", text))
            {
                lastQuestionKey = evKey;
                IceLogging.Info($"探針：確認框比對 QUESTION＝{(MechaJoinDecision.TextEquals(text, MechaJoinNpc.Question) ? "相符" : $"不符（{text.Length} 字）")}；{RelText()}", Prefix);
            }
        }
    }

    private static void OnToDo(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (args is not AddonReceiveEventArgs e || NoiseEventTypes.Contains(e.AtkEventType))
                return;
            var now = Environment.TickCount64;
            lastToDoTick = now;
            if (e.AtkEventType == ButtonClickType && (e.EventParam & 0xFFFF) == ContentButtonParam)
                LastJoinButtonTick = now;
            var key = (e.AtkEventType, e.EventParam);
            if (key == lastToDo && now - lastToDoLogTick < 1000)
                return;
            lastToDo = key;
            lastToDoLogTick = now;
            IceLogging.Info($"探針：_ToDoList 事件 type={e.AtkEventType} param={e.EventParam}；{RelText()}", Prefix);
        }
        catch (Exception ex)
        {
            if (!loggedError)
            {
                loggedError = true;
                IceLogging.Warning($"探針讀 _ToDoList 事件失敗（之後不再重複記錄）：{ex.Message}", Prefix);
            }
        }
    }

    private static void OnChat(XivChatType type, int timestamp, ref SeString sender, ref SeString message, ref bool isHandled)
    {
        try
        {
            var kind = (int)type & 0x7F;
            patterns ??= LoadPatterns();
            if (!patterns.Any(p => p.Kind == kind))
                return;
            var text = LogMessagePattern.ChatText(message);
            foreach (var (id, k, literals) in patterns)
            {
                if (k != kind || !CraftFailureText.Matches(literals, text))
                    continue;
                var ev = CurrentEvStart();
                if (id == ArrivedRow)
                    ArrivedEventStart = ev;
                else if (id == JoinedRow)
                    JoinedMessageEventStart = ev;
                else if (id is MechaJoinDecision.RefusedJobRow or MechaJoinDecision.RefusedQuestRow)
                {
                    LastRefusalRow = id;
                    LastRefusalTick = Environment.TickCount64;
                }
                IceLogging.Info($"探針：系統訊息 LogMessage {id}；{RelText()}", Prefix);
                return;
            }
        }
        catch (Exception ex)
        {
            if (!loggedError)
            {
                loggedError = true;
                IceLogging.Warning($"探針比對系統訊息失敗（之後不再重複記錄）：{ex.Message}", Prefix);
            }
        }
    }

    private static (uint, int, List<string>)[] LoadPatterns()
    {
        var sheet = Svc.Data.GetExcelSheet<LogMessage>();
        var list = new List<(uint, int, List<string>)>();
        var drift = new List<string>();
        for (var id = FirstLogRow; id <= LastLogRow; id++)
        {
            if (!sheet.TryGetRow(id, out var row))
            {
                drift.Add($"{id}=查不到");
                continue;
            }
            var kind = (int)row.LogKind.RowId;
            if (kind != ExpectedLogKinds[id - FirstLogRow])
                drift.Add($"{id}=LogKind {kind}（預期 {ExpectedLogKinds[id - FirstLogRow]}）");
            list.Add((id, kind, LogMessagePattern.Literals(row.Text)));
        }
        IceLogging.Info($"探針：系統訊息比對樣本 {list.Count}/{LastLogRow - FirstLogRow + 1} 則", Prefix);
        if (drift.Count > 0)
            IceLogging.Info($"探針：機甲行動系統訊息的列號可能在改版後位移（到達／加入／拒絕判斷會失準）：{string.Join("、", drift)}", Prefix);
        return list.ToArray();
    }


    private static long NowServer()
    {
        var s = MechaOpsMonitor.Schedule;
        return s.Count > 0 ? s[0].ServerTimeNow : MechaOpsMonitor.EventDetail?.ServerTimeNow ?? 0;
    }

    /// <summary>離現在最近的一場（開始前 20 分鐘到開始後 10 分鐘內）的開始時刻；沒有回 0。</summary>
    private static int CurrentEvStart()
    {
        var now = NowServer();
        if (now <= 0)
            return 0;
        var best = 0;
        var bestAbs = long.MaxValue;
        foreach (var e in MechaOpsMonitor.Schedule)
        {
            var rel = now - e.EventStart;
            if (rel < -1200 || rel > 600)
                continue;
            if (Math.Abs(rel) < bestAbs)
            {
                bestAbs = Math.Abs(rel);
                best = e.EventStart;
            }
        }
        return best;
    }

    private static string RelText()
    {
        var now = NowServer();
        var ev = CurrentEvStart();
        if (now <= 0 || ev <= 0)
            return "相對開始 ?";
        var row = MechaOpsMonitor.Schedule.FirstOrDefault(e => e.EventStart == ev)?.DataRowId ?? 0;
        return $"相對開始 {now - ev:+0;-0;0} 秒（evRow {row}）";
    }

    private static string MarkerDistanceText()
    {
        var self = Player.Object;
        var markers = MechaObjectiveTracker.Markers;
        if (self == null || markers.Count == 0)
            return "?（沒有標記）";
        var best = float.MaxValue;
        foreach (var m in markers)
        {
            var dx = m.Position.X - self.Position.X;
            var dz = m.Position.Z - self.Position.Z;
            best = Math.Min(best, MathF.Sqrt(dx * dx + dz * dz));
        }
        return $"{best:F0} m（{markers.Count} 個標記）";
    }
}
