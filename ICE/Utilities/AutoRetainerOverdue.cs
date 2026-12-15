using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.MechaOps;
using System.Collections.Generic;

namespace ICE.Utilities;

// 本檔契約（使用者裁定：只提示＋手動按鈕；只在框架執行緒呼叫）：
//  - ICE 跑的時候探險逾期超過門檻＝聊天欄提示一次（冷卻 ArOverdueRules.CooldownMin），附「跑一輪就回來」連結。
//  - 刻意不做：看到逾期就自動切過去 AutoRetainer（ICE↔AR 自動輪替沒裁）；只有使用者按連結或按鈕才動。
//  - 按下時 ICE 在跑＝打開「完成目前任務後停止」，ICE 正常停下才呼叫 RoundTrip.Start；取消勾選、停止、急停、
//    離區、出錯＝取消。協助員自動化在跑時不接受（換角會打斷它）。

/// <summary>AutoRetainer 探險逾期提醒與「跑一輪就回來」。</summary>
internal static class AutoRetainerOverdue
{
    private const string Tag = "[AR 逾期提醒]";
    private const uint ChatLinkId = 0x1CEA0001;
    private const long PollMs = 60_000;
    private const long ApiCacheMs = 3_000;
    private const ushort LinkColor = 500;

    private static DalamudLinkPayload? link;
    private static long nextPoll, lastRemind;
    private static bool timersFailLogged;
    private static long apiCheckedAt;
    private static int apiVersion;

    /// <summary>按了「跑一輪就回來」、在等 ICE 在安全點停下。</summary>
    public static bool Pending { get; private set; }
    private static bool weSetStopAfter;

    /// <summary>最近一次讀到的逾期狀況；null＝還沒讀過或讀不到。</summary>
    public static ArOverdueRules.Summary? Last { get; private set; }

    /// <summary>提醒過、還沒按也還沒被別的路徑處理（給浮動視窗顯示按鈕）。</summary>
    public static bool Reminded { get; private set; }

    public static void Enable()
    {
        // 同編號重複註冊會擲，先移除一次。
        Svc.Chat.RemoveChatLinkHandler(ChatLinkId);
        link = Svc.Chat.AddChatLinkHandler(ChatLinkId, (_, _) => GenericHelpers.Safe(() => Request("聊天欄連結")));
    }

    public static void Disable()
    {
        Svc.Chat.RemoveChatLinkHandler(ChatLinkId);
        link = null;
        Pending = false;
    }

    /// <summary>按鈕能不能按；不能時 <paramref name="why"/> 是給使用者看的原因（已在地化）。</summary>
    public static bool CanRequest(out string why)
    {
        if (!P.AutoRetainerRoundTrip.Loaded)
            why = "AutoRetainer is not loaded".Loc();
        else if (ApiVersion() < 1)
            why = "This AutoRetainer has no \"run once and return\" for other plugins (update AutoRetainer)".Loc();
        else if (MechaJoinChain.Running || MechaAutoCast.Running)
            why = "Ground support automation is running; stop it first (changing characters would break it)".Loc();
        else if (Pending)
            why = "Already waiting for ICE to finish the current mission".Loc();
        else
            why = "";
        return why.Length == 0;
    }

    private static int ApiVersion()
    {
        var now = Environment.TickCount64;
        if (apiCheckedAt == 0 || now - apiCheckedAt >= ApiCacheMs)
        {
            apiCheckedAt = now;
            apiVersion = P.AutoRetainerRoundTrip.RoundTripApiVersion?.Invoke() ?? 0;
        }
        return apiVersion;
    }

    /// <summary>使用者按下「跑一輪就回來」（設定頁按鈕、浮動視窗按鈕、聊天欄連結）。</summary>
    public static void Request(string source)
    {
        apiCheckedAt = 0;
        if (!CanRequest(out var why))
        {
            IceLogging.Info($"跑一輪就回來沒有送出（{source}）：{why}", Tag);
            Chat("AutoRetainer run once and return was not started: ??".Loc(why));
            return;
        }
        Reminded = false;
        if (SchedulerMain.State == IceState.Idle)
        {
            StartTrip(source);
            return;
        }
        Pending = true;
        weSetStopAfter = !Mission_Settings.StopAfterCurrent;
        Mission_Settings.StopAfterCurrent = true;
        IceLogging.Info($"跑一輪就回來（{source}）：ICE 在跑，打開「跑完這輪就停」，停下後再請 AutoRetainer 開始", Tag);
        Chat("ICE will finish the current mission, then AutoRetainer runs once and returns. Untick \"Stop after current mission\" to cancel.".Loc());
    }

    private static bool tickFailLogged;

    /// <summary>每幀呼叫；沒開提醒、也沒有等待中的請求時只做幾個布林判斷。</summary>
    /// <remarks>整段自包 try/catch：呼叫端 ICE.Tick 後面還有租約續租，這裡擲出會讓那一幀全跳過。</remarks>
    public static void Tick()
    {
        try
        {
            TickInner();
        }
        catch (Exception ex)
        {
            if (!tickFailLogged)
            {
                tickFailLogged = true;
                IceLogging.Error($"AutoRetainer 逾期提醒這一輪失敗（之後同樣的錯不再記）：{ex}", Tag);
            }
        }
    }

    private static void TickInner()
    {
        if (Pending)
            TickPending();

        if (!C.ArOverdueReminder || SchedulerMain.State == IceState.Idle)
            return;
        var now = Environment.TickCount64;
        if (nextPoll != 0 && now < nextPoll)
            return;
        nextPoll = now + PollMs;
        if (!P.AutoRetainerRoundTrip.Loaded)
            return;

        var raw = P.AutoRetainerRoundTrip.GetCharacterTimersV1?.Invoke();
        if (raw == null)
        {
            Last = null;
            if (!timersFailLogged)
            {
                timersFailLogged = true;
                IceLogging.Info("讀不到 AutoRetainer 的探險時間（AutoRetainer.GetCharacterTimersV1 沒回答或不存在），這段期間不提醒。", Tag);
            }
            return;
        }
        timersFailLogged = false;

        var s = ArOverdueRules.Summarize(Retainers(raw), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Last = s;
        if (s.Overdue == 0)
            Reminded = false;
        var busy = Pending || (P.AutoRetainerRoundTrip.GetMultiModeEnabled?.Invoke() ?? false)
                   || (P.AutoRetainerRoundTrip.RoundTripActiveId?.Invoke() ?? 0) != 0;
        if (!ArOverdueRules.ShouldRemind(s, C.ArOverdueReminderMinutes, now, lastRemind, busy))
            return;

        lastRemind = now;
        Reminded = true;
        IceLogging.Info($"AutoRetainer 探險逾期：{s.Overdue} 位（有探險 {s.Ventures} 位、逾期超過一天不算 {s.Stale} 位），最久 {s.OldestMin} 分；門檻 {ArOverdueRules.ClampThreshold(C.ArOverdueReminderMinutes)} 分，已在聊天欄提醒", Tag);
        var msg = new SeStringBuilder().AddText("[I.C.E.] " + "AutoRetainer: ?? retainer venture(s) are done, the oldest ?? min ago.".Loc(s.Overdue, s.OldestMin) + " ");
        if (link != null)
            msg.Add(link).AddUiForeground(LinkColor).AddText("[" + "Run once and return".Loc() + "]").AddUiForegroundOff().Add(RawPayload.LinkTerminator);
        Svc.Chat.Print(msg.Build());
    }

    private static IEnumerable<(bool, long)> Retainers(List<(ulong, string, string, string, (string, ulong, bool, uint, long)[], (string, uint)[], (string, uint)[])> raw)
    {
        foreach (var c in raw)
        {
            if (c.Item5 == null)
                continue;
            foreach (var r in c.Item5)
                yield return (r.Item3, r.Item5);
        }
    }

    private static void TickPending()
    {
        if (SchedulerMain.State != IceState.Idle)
        {
            if (!Mission_Settings.StopAfterCurrent)
                Cancel("you unticked \"Stop after current mission\"".Loc(), "使用者取消勾選「跑完這輪就停」");
            else if (MechaJoinChain.Running || MechaAutoCast.Running)
                Cancel("ground support automation started".Loc(), "協助員自動化開始了");
            return;
        }
        if (!Player.Available)
            return;

        Pending = false;
        if (weSetStopAfter)
            Mission_Settings.StopAfterCurrent = false;
        weSetStopAfter = false;
        var reason = SchedulerMain.LastStopReason;
        // 使用者停止、急停、離區、出錯＝不是正常收工，不換角。
        if (StopReasons.StopsMechaChain(reason))
        {
            Cancel(StopReasons.ChainStopText(reason), $"ICE 不是正常停下（{reason}）");
            return;
        }
        if (MechaJoinChain.Running || MechaAutoCast.Running)
        {
            Cancel("ground support automation started".Loc(), "協助員自動化開始了");
            return;
        }
        StartTrip($"ICE 停下後（{reason}）");
    }

    private static void Cancel(string chatWhy, string logWhy)
    {
        Pending = false;
        if (weSetStopAfter && SchedulerMain.State != IceState.Idle && Mission_Settings.StopAfterCurrent)
            Mission_Settings.StopAfterCurrent = false;
        weSetStopAfter = false;
        IceLogging.Info($"跑一輪就回來已取消：{logWhy}", Tag);
        Chat("AutoRetainer run once and return was cancelled: ??".Loc(chatWhy));
    }

    private static void StartTrip(string source)
    {
        var id = P.AutoRetainerRoundTrip.RoundTripStart?.Invoke() ?? 0;
        lastRemind = Environment.TickCount64;
        IceLogging.Info($"呼叫 AutoRetainer.RoundTrip.Start（{source}）→ {id}", Tag);
        Chat(id switch
        {
            > 0 => "Asked AutoRetainer to run once and return. Start ICE again when you are back.".Loc(),
            -1 => "AutoRetainer is already running a \"run once and return\".".Loc(),
            -2 => "AutoRetainer multi mode is already on.".Loc(),
            -3 => "AutoRetainer did not start: not logged in, or this character is not in its character list.".Loc(),
            _ => "AutoRetainer did not answer; check its window to see whether it started.".Loc(),
        });
    }

    private static void Chat(string text) => Svc.Chat.Print("[I.C.E.] " + text);
}
