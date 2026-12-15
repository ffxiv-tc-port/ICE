using System.Collections.Generic;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Scheduler.Tasks
{
    internal static partial class Task_FindMission
    {
        /// <summary>遊戲拒絕領取的任務：同一任務被拒絕 5 次就 15 分鐘內不再挑它（含重骰）。只在框架執行緒使用。</summary>
        internal static readonly MissionRefusals Refusals = new();

        private const string RefusalHandle = "[FindMission: 拒絕領取]";

        internal static void ResetRefusals() => Refusals.Clear();

        internal static bool IsRefusalSkipped(uint missionId) => Refusals.IsSkipped(missionId, DateTime.UtcNow);

        /// <summary><see cref="MissionEndWatcher"/> 認出拒絕訊息時呼叫。</summary>
        internal static void OnStartRefused()
        {
            var (skipped, over) = Refusals.NoteRefusal(DateTime.UtcNow);
            if (skipped == 0)
                return;

            IceLogging.Info($"遊戲連續 {MissionRefusals.RefusalsBeforeSkip} 次拒絕領取任務 {DescribeMission(skipped)}"
                            + $"（{over:0.0} 秒內），{MissionRefusals.SkipFor.TotalMinutes:0} 分鐘內不再挑它，改找別的任務。", RefusalHandle);
            IceLogging.ChatInfo("The game refused to start mission [??] ?? times in a row; ICE will skip it for ?? minutes."
                .Loc(skipped, MissionRefusals.RefusalsBeforeSkip, (int)MissionRefusals.SkipFor.TotalMinutes), "[ICE]");
        }

        /// <summary>
        /// 重骰要丟的階級在任務板上只剩被拒絕的任務：重骰本身就是「接下再放棄」，接不下來就換不掉，停手。
        /// 走與其他「找不到任務」相同的停止出口（<see cref="StopReasons.NoMission"/>），不自己傳送。
        /// </summary>
        private static void StopAllRefused(IReadOnlyCollection<uint> refused)
        {
            IceLogging.Info($"任務板上能重骰的任務都被遊戲拒絕領取（{string.Join("、", refused.Select(DescribeMission))}），"
                            + "重骰換不掉它們，停止。常見原因：等級、裝備或前置任務未達領取條件。", RefusalHandle);
            IceLogging.ChatInfo("The game refuses to start every mission ICE could take or reroll here, so ICE is stopping. Check the mission requirements.".Loc(), "[ICE]");
            SchedulerMain.StopWithNotice("遊戲拒絕領取任務板上的探索任務", StopReasons.NoMission, needsHelp: true);
            SchedulerMain.DisablePlugin(StopReasons.NoMission);
        }

        private static string DescribeMission(uint missionId)
            => CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info)
                ? $"[{missionId}]{GameTextUtil.StripGameIcons(info.Name)}"
                : $"[{missionId}]";
    }
}
