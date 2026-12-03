using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Scheduler.Tasks
{
    // 補金星清單（C.GoldListOnly）：清單輪走標準模式的挑法（緊急 → 限定 → 一般＋重骰），候選池換成清單。
    // 下面的狀態只在框架執行緒讀寫。
    internal static partial class Task_FindMission
    {
        private const string GoldListTag = "[補金星清單]";
        private const int GoldListWaitMs = 10000;

        private static GoldListRules.PoolSource roundSource = GoldListRules.PoolSource.Normal;
        private static bool goldListFallbackNext;
        private static bool goldListPickedThisRound;
        private static readonly GoldListRules.Episode goldListEpisode = new();

        private static bool IsGoldListRound => roundSource == GoldListRules.PoolSource.List;

        /// <summary>這一輪清單上因為建設階段還沒到而沒進候選池的任務（只在框架執行緒讀寫）。</summary>
        private static readonly List<uint> goldListStageLocked = new();
        private static string lastGoldListLockedSignature = string.Empty;

        private static string GoldListLockedNote()
            => goldListStageLocked.Count == 0 ? string.Empty
               : $"（清單上 {goldListStageLocked.Count} 個任務建設階段還沒到，不列入：{string.Join("、", goldListStageLocked.Select(id => $"[{id}]"))}）";

        /// <summary>按下開始時呼叫：上一次的退回與提示狀態不帶進這一次。</summary>
        internal static void ResetGoldList()
        {
            goldListFallbackNext = false;
            goldListPickedThisRound = false;
            goldListEpisode.Reset();
        }

        private static void BeginRoundSource()
        {
            roundSource = GoldListRules.SourceForRound(C.GoldListOnly, goldListFallbackNext);
            goldListFallbackNext = false;
            if (C.GoldListOnly && !IsGoldListRound)
                IceLogging.Debug("上一輪清單上的任務接不到，這一輪照平常的方式挑任務", GoldListTag);
        }

        private static HashSet<uint>? GoldListSetForRound()
            => IsGoldListRound ? (C.GoldListMissions ?? []).ToHashSet() : null;

        private static void NoteGoldListPick(uint missionId)
        {
            if (!IsGoldListRound)
                return;
            goldListPickedThisRound = true;
            if (goldListEpisode.Last != GoldListRules.Episode.Kind.None)
                IceLogging.Info($"清單上的任務 {MissionLabel(missionId)} 接得到了，回到只接清單。", GoldListTag);
            goldListEpisode.Reset();
        }

        /// <summary>清單輪的候選池是空的（目前職業在這顆星球，清單上沒有跑得動的任務）。</summary>
        private static void HandleGoldListPoolEmpty()
        {
            var signature = string.Join(",", goldListStageLocked);
            if (signature != lastGoldListLockedSignature)
            {
                lastGoldListLockedSignature = signature;
                if (goldListStageLocked.Count > 0)
                    IceLogging.Info($"補金星清單：{GoldListLockedNote()}。", GoldListTag);
            }

            if (TrySwitchToJobWithMissions())
                return;

            var outcome = GoldListRules.OnNothingTaken(C.GoldListWhenNone, 0, false);
            if (outcome == GoldListRules.NothingTaken.FallBack)
            {
                FallBackFromGoldList($"清單上沒有{JobAndPlanet()}能接的任務");
                return;
            }

            IceLogging.ChatInfo($"補金星清單上沒有{JobAndPlanet()}能接的任務{GoldListLockedNote()}，停止。換成清單上任務的職業、到那顆星球再開始，"
                                + "或把「清單上的任務都接不到時」改成退回平常的選任務方式。", "[ICE]");
            SchedulerMain.StopWithNotice("補金星清單上沒有這個職業在這顆星球能接的任務", StopReasons.NoMission, needsHelp: true);
            SchedulerMain.DisablePlugin(StopReasons.NoMission);
        }

        /// <summary>清單輪的候選池只有限定／緊急任務、而且任務板上都沒有：排在這一輪最後判斷。</summary>
        private static bool? GoldListAfterSpecialTabs()
        {
            if (goldListPickedThisRound || CosmicHelper.CurrentLunarMission != 0)
                return true;

            var outcome = GoldListRules.OnNothingTaken(C.GoldListWhenNone, SpecialMissionCount + CriticalMissions.Count, false);
            if (outcome == GoldListRules.NothingTaken.FallBack)
            {
                FallBackFromGoldList("清單上的限定／緊急任務現在都不在任務板上");
                return true;
            }

            if (goldListEpisode.Enter(GoldListRules.Episode.Kind.Waiting))
                IceLogging.ChatInfo("補金星清單上的限定／緊急任務現在都不在任務板上，每 10 秒重查一次。", "[ICE]");
            P.TaskManager.EnqueueDelay(GoldListWaitMs);
            return true;
        }

        /// <summary>一般任務分頁也找不到清單上的任務。回 true＝已處理（退回），呼叫端不要重骰。</summary>
        private static bool GoldListStandardNotFound()
        {
            if (!IsGoldListRound)
                return false;
            var outcome = GoldListRules.OnNothingTaken(C.GoldListWhenNone, BasicMissionCount + SpecialMissionCount + CriticalMissions.Count, BasicMissionCount > 0);
            if (outcome != GoldListRules.NothingTaken.FallBack)
                return false;
            FallBackFromGoldList("清單上的任務現在都不在任務板上");
            return true;
        }

        private static void FallBackFromGoldList(string why)
        {
            goldListFallbackNext = true;
            if (goldListEpisode.Enter(GoldListRules.Episode.Kind.FellBack))
                IceLogging.ChatInfo($"補金星清單：{why}，改用平常的選任務方式接下一個任務；接完會再回到清單。", "[ICE]");
            else
                IceLogging.Debug($"{why}，這一輪退回平常的選任務方式", GoldListTag);
        }

        private static string JobAndPlanet() => $"目前職業（{ToolXpRelay.JobName(Player.JobId)}）在這個區域";
    }
}
