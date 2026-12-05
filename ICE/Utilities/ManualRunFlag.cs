using System;

namespace ICE.Utilities;

/// <summary>設定頁「手動跑一輪」（排程停在 Idle）進行中的旗標（不碰遊戲與 Dalamud；離線探針直接編譯本檔）。</summary>
/// <remarks>
/// 契約：<see cref="Start"/> 回來時佇列已經排好這一輪與收尾，<see cref="Active"/> 為真；
/// 收尾那一步跑完、或佇列被停止／急停清空（不再忙）之後為假。
/// </remarks>
public sealed class ManualRunFlag
{
    private readonly Func<bool> queueBusy;
    private bool active;

    public ManualRunFlag(Func<bool> queueBusy) => this.queueBusy = queueBusy;

    public bool Active
    {
        get
        {
            if (active && !queueBusy())
                active = false;
            return active;
        }
    }

    /// <param name="enqueueRun">排這一輪的任務。</param>
    /// <param name="enqueueFinish">把收尾任務排在最後（收尾任務放下旗標）。</param>
    /// <param name="onRaised">旗標舉起後立刻要做的事（例：馬上暫停 YesAlready）。</param>
    /// <remarks>🔴 先排任務再舉旗：佇列還空的時候讀 <see cref="Active"/> 會把旗標當場清掉。</remarks>
    public void Start(Action enqueueRun, Action<Func<bool?>> enqueueFinish, Action onRaised)
    {
        enqueueRun();
        enqueueFinish(() =>
        {
            active = false;
            return true;
        });
        active = true;
        onRaised();
    }
}

public enum WheelAutoStart
{
    None,
    Start,
    HeldByManualRun,
}

/// <summary>手動跑一輪與排程之間的純判斷（同上，離線探針直接編譯本檔）。</summary>
public static class ManualRunRules
{
    /// <summary>「轉盤視窗一開就啟動 ICE」（GambaEnabled）：手動跑一輪期間不啟動，否則手動轉盤會把整套排程叫起來。</summary>
    public static WheelAutoStart WheelAutoStartDecision(bool wheelOpen, bool gambaEnabled, bool schedulerIdle, bool manualRunActive)
    {
        if (!wheelOpen || !gambaEnabled || !schedulerIdle)
            return WheelAutoStart.None;
        return manualRunActive ? WheelAutoStart.HeldByManualRun : WheelAutoStart.Start;
    }
}
