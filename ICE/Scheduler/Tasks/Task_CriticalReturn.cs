using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// 緊急任務結束後回基地一次（設定 <c>C.ReturnToBaseAfterCritical</c>）。
    /// 契約：<see cref="NoteActiveMission"/> 記下「ICE 正在處理的任務是不是緊急任務」；所有結束路徑最後都回到
    /// <c>Task_CheckState</c> 的「沒有任務」分支，由 <see cref="Take"/> 取用並清掉，所以只觸發一次、與結束方式無關。
    /// 走到停止條件的路徑不會到那個分支，也就不回基地。
    /// 嘗試有上限：<see cref="DutyReturnCaster.GiveUpMs"/> 內沒回到據點範圍就放棄，照常接下一個任務。全部只在框架執行緒呼叫。
    /// </summary>
    internal static class Task_CriticalReturn
    {
        private static readonly DutyReturnCaster caster = new();

        private static uint armedMissionId;

        private static uint runningMissionId;

        internal static void Reset() => armedMissionId = 0;

        /// <summary>ICE 開始（或接手）處理一個進行中的任務時呼叫；非緊急任務（含查不到的 ID）會清掉先前的標記。</summary>
        internal static void NoteActiveMission(uint missionId)
            => armedMissionId = CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info)
                                && info.Attributes.HasFlag(MissionAttributes.Critical) ? missionId : 0;

        /// <returns>true＝剛結束的是緊急任務而且設定開著，這一趟要回基地。不論結果都清掉標記。</returns>
        internal static bool Take(out uint missionId)
        {
            missionId = armedMissionId;
            armedMissionId = 0;
            return missionId != 0 && C.ReturnToBaseAfterCritical;
        }

        /// <param name="alsoDoing">同一趟要在基地做的其他事（給 log 用）；空字串＝只為了回基地。</param>
        internal static bool? Begin(uint missionId, string alsoDoing)
        {
            runningMissionId = missionId;
            caster.Start();
            var merged = alsoDoing.Length == 0 ? "" : $"同一趟還要：{alsoDoing}；";
            IceLogging.Info($"緊急任務 {missionId} 已結束，嘗試返回基地（{merged}最多 {DutyReturnCaster.GiveUpMs / 1000} 秒）。", "[Critical Return]");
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
