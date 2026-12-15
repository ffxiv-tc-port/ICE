using System;
using System.Numerics;

namespace ICE.Utilities;

// 本檔契約：純邏輯，不碰 Dalamud 與遊戲；只在框架執行緒呼叫（狀態不加鎖）。tests/NavStall 直接編譯這一份。
// 「多久沒有進展」一律來自 vnavmesh 的 Path.NoProgressMs／Path.NoProgressMsOwned；讀不到＝0＝不動作（同改前行為）。

internal enum NavStallAction
{
    None,
    Recompute,
    GiveUp,
}

/// <summary>同一段導航（同一個目的地）的「停掉重算」額度與門檻判斷。</summary>
internal sealed class NavStallBudget
{
    /// <summary>同一段導航最多停掉重算幾次；用完之後再卡住就放棄。</summary>
    internal const int MaxRecomputes = 3;

    /// <summary>
    /// vnavmesh 自己 10 秒才記卡住；ICE 這幾段一律是地面路徑（fly=false），多留 5 秒給它不排除的短停頓
    /// （對話類 Occupied、連跳）。低於 10 秒的值會被拉回 10 秒。
    /// </summary>
    internal const int GroundThresholdMs = 15_000;

    internal const int MinThresholdMs = 10_000;

    private int used;
    private bool gaveUp;
    private bool acted;
    private long lastActionMs;

    internal int Used => used;
    internal bool Exhausted => used >= MaxRecomputes;
    internal bool GaveUp => gaveUp;

    internal void Reset()
    {
        used = 0;
        gaveUp = false;
        acted = false;
        lastActionMs = 0;
    }

    /// <summary>ICE 自己的卡住判斷（跳躍後仍沒動）要停掉重算時呼叫：還有額度就扣一次回 true。</summary>
    internal bool TryUse(long nowMs)
    {
        if (gaveUp || used >= MaxRecomputes)
            return false;
        used++;
        acted = true;
        lastActionMs = nowMs;
        return true;
    }

    /// <summary>
    /// 每次讀到 vnavmesh 的「沒有進展毫秒數」時呼叫。未達門檻、距上次動作不到一個門檻、已放棄＝None；
    /// 還有額度＝Recompute（扣一次）；額度用完＝GiveUp（同一段導航只回一次，直到 <see cref="Reset"/>）。
    /// </summary>
    internal NavStallAction Evaluate(int noProgressMs, int thresholdMs, long nowMs)
    {
        var threshold = Math.Max(thresholdMs, MinThresholdMs);
        if (gaveUp || noProgressMs < threshold)
            return NavStallAction.None;
        // 剛停掉重算時新路徑會從 0 起算；這道冷卻只防「停了沒生效」時每幀連扣額度。
        if (acted && nowMs - lastActionMs < threshold)
            return NavStallAction.None;
        acted = true;
        lastActionMs = nowMs;
        if (used >= MaxRecomputes)
        {
            gaveUp = true;
            return NavStallAction.GiveUp;
        }
        used++;
        return NavStallAction.Recompute;
    }
}

internal enum NavWaitAction
{
    None,
    Recompute,
    GiveUp,
    DeadlineExceeded,
}

/// <summary>
/// 「用距離判到達、vnav 停了會自己重送」的等待共用判斷：同一趟（同一個目的地）共用 <see cref="NavStallBudget"/>，
/// 另加整趟期限，到了回 <see cref="NavWaitAction.DeadlineExceeded"/>（呼叫端停 ICE，不往下做）。
/// 換目的地超過 <see cref="SameTargetDistance"/> 米，或隔 <see cref="NewTripGapMs"/> 以上才又進來＝新的一趟，全部歸零。
/// 停下（GiveUp／DeadlineExceeded）之後同一趟只回 None。
/// </summary>
internal sealed class NavWaitWatch
{
    internal const long DeadlineMs = 30 * 60 * 1000;
    internal const long NewTripGapMs = 60_000;
    internal const float SameTargetDistance = 1.0f;

    private readonly NavStallBudget budget = new();
    private Vector3 target;
    private long tripStartMs;
    private long lastCallMs;
    private bool started;
    private bool stopped;

    internal int Used => budget.Used;

    internal void Reset()
    {
        started = false;
        stopped = false;
        budget.Reset();
    }

    /// <param name="running">vnav 路徑在跑（沒在跑時只看期限，不讀沒有進展的值）。</param>
    internal NavWaitAction Step(Vector3 dest, bool running, int noProgressMs, long nowMs)
    {
        if (!started || nowMs - lastCallMs > NewTripGapMs || Vector3.Distance(dest, target) > SameTargetDistance)
        {
            Reset();
            started = true;
            target = dest;
            tripStartMs = nowMs;
        }
        lastCallMs = nowMs;

        if (stopped)
            return NavWaitAction.None;
        if (nowMs - tripStartMs >= DeadlineMs)
        {
            stopped = true;
            return NavWaitAction.DeadlineExceeded;
        }
        if (!running)
            return NavWaitAction.None;

        switch (budget.Evaluate(noProgressMs, NavStallBudget.GroundThresholdMs, nowMs))
        {
            case NavStallAction.Recompute:
                return NavWaitAction.Recompute;
            case NavStallAction.GiveUp:
                stopped = true;
                return NavWaitAction.GiveUp;
            default:
                return NavWaitAction.None;
        }
    }
}

/// <summary>讀 vnavmesh「ICE 自己的路多久沒有進展」；端點不存在或擲例外一律當 0，並在 <see cref="RetryAfterMs"/> 內不再呼叫。</summary>
internal sealed class NoProgressReader
{
    internal const long RetryAfterMs = 30_000;

    private readonly Func<int> unowned;
    private readonly Func<string, int> owned;
    private readonly Func<long> nowMs;
    private readonly Action<string> logInfo;

    private bool unavailable;
    private long retryAtMs;
    private bool logged;

    internal NoProgressReader(Func<int> unowned, Func<string, int> owned, Func<long> nowMs, Action<string> logInfo)
    {
        this.unowned = unowned;
        this.owned = owned;
        this.nowMs = nowMs;
        this.logInfo = logInfo;
    }

    /// <param name="issued">ICE 送過、還沒結案的路；false＝在走的不是 ICE 的路，回 0 且不做 IPC。</param>
    /// <param name="ownedSend">那條路是用帶擁有者端點送的（問 Owned 版，非擁有者由 vnavmesh 回 0）。</param>
    internal int Read(bool issued, bool ownedSend, string owner)
    {
        if (!issued)
            return 0;
        if (unavailable && nowMs() < retryAtMs)
            return 0;
        unavailable = false;
        try
        {
            var ms = ownedSend ? owned(owner) : unowned();
            return ms > 0 ? ms : 0;
        }
        catch (Exception ex)
        {
            // 刻意接住全部：舊版 vnavmesh 擲 IpcNotReadyError、委派沒綁上擲 NRE，都只能退回改前行為。
            unavailable = true;
            retryAtMs = nowMs() + RetryAfterMs;
            if (!logged)
            {
                logged = true;
                logInfo($"這版 vnavmesh 沒有「路徑多久沒有進展」端點（{ex.GetType().Name}），ICE 等 vnavmesh 走完時不會因為卡住停下重算，行為同更新前；更新 vnavmesh 後自動啟用。（每次載入只記這一行）");
            }
            return 0;
        }
    }
}
