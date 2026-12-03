using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// 緊急警報結束後回基地一次（設定 <c>C.ReturnToBaseAfterCritical</c>）。
    /// 契約：<see cref="NoteActiveMission"/> 記下「ICE 正在處理的任務是不是緊急任務」；所有結束路徑（交件、放棄、逾時）最後都回到
    /// <c>Task_CheckState</c> 的「沒有任務」分支，由 <see cref="NoteEnded"/> 轉成「這場警報待回基地」。
    /// 真正回基地在下一輪找任務開頭的緊急分頁檢查：ICE 已經接不到下一個緊急任務時才由 <see cref="TakePending"/> 取用，
    /// 還接得到就先接，所以同一輪不會又回基地又接任務。走到停止條件的路徑不會到那個分支，也就不回基地。
    /// 嘗試有上限：<see cref="DutyReturnCaster.GiveUpMs"/> 內沒回到據點範圍就放棄，照常接下一個任務。全部只在框架執行緒呼叫。
    /// </summary>
    internal static class Task_CriticalReturn
    {
        private static readonly DutyReturnCaster caster = new();

        private static readonly CriticalAlertPlan.ReturnState state = new();

        private static uint runningMissionId;

        internal static void Reset() => state.Reset();

        internal static bool HasPending => state.Pending != 0 && C.ReturnToBaseAfterCritical;

        /// <summary>ICE 開始（或接手）處理一個進行中的任務時呼叫；非緊急任務（含查不到的 ID）會清掉先前的標記。</summary>
        internal static void NoteActiveMission(uint missionId)
            => state.NoteActive(missionId, CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info)
                                           && info.Attributes.HasFlag(MissionAttributes.Critical));

        /// <summary>任務結束後回到「沒有任務」時呼叫：剛結束的是緊急任務就記成待回基地（設定關著不記）。</summary>
        internal static void NoteEnded() => state.NoteEnded(C.ReturnToBaseAfterCritical);

        /// <returns>true＝有待回基地的而且設定開著；不論結果都清掉。</returns>
        internal static bool TakePending(out uint missionId) => state.TakePending(C.ReturnToBaseAfterCritical, out missionId);

        /// <param name="alsoDoing">同一趟要在基地做的其他事（給 log 用）；空字串＝只為了回基地。</param>
        internal static bool? Begin(uint missionId, string alsoDoing)
        {
            runningMissionId = missionId;
            caster.Start();
            var merged = alsoDoing.Length == 0 ? "" : $"同一趟還要：{alsoDoing}；";
            IceLogging.Info($"緊急警報已經接不到緊急任務（最後做的是 {missionId}），嘗試返回基地（{merged}最多 {DutyReturnCaster.GiveUpMs / 1000} 秒）。", "[Critical Return]");
            return true;
        }

        internal static bool? Step()
        {
            var outcome = caster.Step(out var reason);
            var elapsedSec = caster.ElapsedSec;
            switch (outcome)
            {
                case DutyReturnCaster.Outcome.Arrived:
                    IceLogging.Info($"緊急任務 {runningMissionId} 結束後已回到基地（{elapsedSec:F1} 秒，施放 {caster.Casts} 次）。", "[Critical Return]");
                    return true;
                case DutyReturnCaster.Outcome.GaveUp:
                    return GiveUp(reason, elapsedSec);
                default:
                    return false;
            }
        }

        private static bool? GiveUp(string reason, double elapsedSec)
        {
            IceLogging.Info($"緊急任務 {runningMissionId} 結束後返回基地放棄（{elapsedSec:F1} 秒，施放 {caster.Casts} 次）：{reason}。照常接下一個任務。", "[Critical Return]");
            return true;
        }
    }
}
