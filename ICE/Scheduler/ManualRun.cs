using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Scheduler;

/// <summary>設定頁的「立即執行一次」類按鈕（轉盤、點數購物、票據換證書）共用：排程停在 Idle 跑一輪，期間比照排程在跑時暫停 YesAlready／TextAdvance。</summary>
internal static class ManualRun
{
    private static ManualRunFlag? flag;

    private static ManualRunFlag Flag => flag ??= new ManualRunFlag(() => P.TaskManager.IsBusy);

    /// <summary>手動這一輪還在跑（佇列被停止／急停清掉就算結束）。</summary>
    internal static bool Active => flag != null && Flag.Active;

    /// <summary>點數購物與票據換證書共同的前提（排程閒置且佇列空、角色可用、目前區域有兌換 NPC）；不成立回已在地化的原因。</summary>
    internal static string? CommonBlockedReason()
    {
        if (SchedulerMain.State != IceState.Idle || P.TaskManager.NumQueuedTasks > 0)
            return "ICE is already running something; stop it before buying.".Loc();
        if (Utilities.MechaOps.MechaJoinChain.Running)
            return ChainRunningText();
        if (!Player.Available)
            return "Your character is not available right now.".Loc();
        if (!NpcData.TryGetMoonNpc(Player.Territory, NpcData.NpcType.Credit, out _))
            return "Go to a cosmic exploration zone first.".Loc();
        return null;
    }

    /// <summary>協助員自動參加（整串）在跑時不給手動跑一輪：兩邊都會走路、對話，互相看不到對方。</summary>
    internal static string ChainRunningText() => "Ground support auto-join is running; stop it first.".Loc();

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
