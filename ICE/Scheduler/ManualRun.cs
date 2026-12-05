using ICE.Utilities.Cosmic_Helper;

namespace ICE.Scheduler;

/// <summary>設定頁的「立即執行一次」類按鈕（轉盤、點數購物）共用：排程停在 Idle 跑一輪，期間比照排程在跑時暫停 YesAlready／TextAdvance。</summary>
internal static class ManualRun
{
    private static ManualRunFlag? flag;

    private static ManualRunFlag Flag => flag ??= new ManualRunFlag(() => P.TaskManager.IsBusy);

    /// <summary>手動這一輪還在跑（佇列被停止／急停清掉就算結束）。</summary>
    internal static bool Active => flag != null && Flag.Active;

    /// <param name="what">log 用的名稱。</param>
    /// <param name="enqueueRun">排這一輪的任務（既有流程的 Enqueue）。</param>
    internal static void Start(string what, Action enqueueRun)
    {
        IceLogging.Info($"手動觸發：{what}", "[ManualRun]");
        Flag.Start(enqueueRun,
            finish => P.TaskManager.Enqueue(() =>
            {
                IceLogging.Info($"手動這一輪結束：{what}", "[ManualRun]");
                return finish();
            }, "Finishing the manual run"),
            () =>
            {
                Handlers.YesAlreadyManager.Tick();
                Handlers.TextAdvancedManager.Tick();
            });
    }
}
