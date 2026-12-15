using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Utilities;

/// <summary>
/// 「用距離判到達、vnav 停了會自己重送」的移動步驟共用的卡住處理（判斷在 <see cref="NavWaitWatch"/>）：
/// 路在跑卻超過門檻沒進展＝只停 ICE 自己的路（呼叫端下一幀照舊重送）；額度用完或整趟超過期限＝停下 ICE 並在聊天欄提示。
/// 只在框架執行緒呼叫；每個呼叫點各自一個實例。
/// </summary>
internal sealed class NavStallGuard(string what)
{
    private const string Handle = "[導航卡住]";
    private readonly NavWaitWatch watch = new();

    /// <summary>移動步驟每幀呼叫。回 true＝這一幀已經處理（停掉重算或已停下 ICE），呼叫端這一幀回 false、不做別的。</summary>
    internal bool Tick(Vector3 target)
    {
        var running = P.Navmesh.IsRunning();
        var noProgressMs = running ? P.Navmesh.OwnNoProgressMs() : 0;
        var action = watch.Step(target, running, noProgressMs, Environment.TickCount64);
        if (action == NavWaitAction.None)
            return false;

        var cur = Player.Position;
        switch (action)
        {
            case NavWaitAction.Recompute:
                IceLogging.Info($"vnavmesh 回報{what}往（{target.X:F1}, {target.Y:F1}, {target.Z:F1}）的路已 {noProgressMs / 1000.0:F1} 秒沒有進展（門檻 {NavStallBudget.GroundThresholdMs / 1000} 秒），目前位置（{cur.X:F1}, {cur.Y:F1}, {cur.Z:F1}），距目的地 {Vector3.Distance(cur, target):F1} 米。", Handle);
                var r = P.Navmesh.StopOwn();
                IceLogging.Info($"{what}停掉重算第 {watch.Used}/{NavStallBudget.MaxRecomputes} 次：{r.Why}（{r.Kind}），下一幀重新送路。", Handle);
                return true;
            case NavWaitAction.GiveUp:
                IceLogging.Info($"vnavmesh 回報{what}往（{target.X:F1}, {target.Y:F1}, {target.Z:F1}）的路已 {noProgressMs / 1000.0:F1} 秒沒有進展（門檻 {NavStallBudget.GroundThresholdMs / 1000} 秒），重算額度已用完。", Handle);
                Task_NavmeshMove.StopIceForStall(what, target, cur);
                return true;
            default:
                IceLogging.Info($"{what}往（{target.X:F1}, {target.Y:F1}, {target.Z:F1}）已超過 {NavWaitWatch.DeadlineMs / 60000} 分鐘還沒走到，目前位置（{cur.X:F1}, {cur.Y:F1}, {cur.Z:F1}），停止 ICE。", Handle);
                IceLogging.ChatError($"{what}超過 {NavWaitWatch.DeadlineMs / 60000} 分鐘還沒走到（目前在（{cur.X:F0}, {cur.Y:F0}, {cur.Z:F0}）），已停止 ICE，沒有在這個位置繼續往下做。", "[ICE]");
                SchedulerMain.DisablePlugin(StopReasons.Error);
                return true;
        }
    }

    /// <summary>走到了（或這一趟結束）時呼叫：下一趟從頭計額度與期限。</summary>
    internal void Reset() => watch.Reset();
}
