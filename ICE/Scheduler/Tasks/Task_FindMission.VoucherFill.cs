using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    // 限定任務模式的票據補位（C.ProvisionalVoucherFill）：勾選、沒金星的都沒得做、又預測不到開放時間（或要停止）時，
    // 改接任務板上已開放的票據任務。預測得到開放時間的空檔不走這裡，由空檔填補在時限內挑（OrderSpecial 票據為第一鍵）。
    // 只在框架執行緒呼叫；呼叫當下限定分頁必須已經開著。
    internal static partial class Task_FindMission
    {
        private const string FillTag = "[ICE: 票據補位]";

        /// <summary>聊天欄已說過的補位狀態；接到一般勾選任務時清掉，下次補位再說一次。</summary>
        private static string lastFillChatKey = string.Empty;

        private static string FillReasonText(VoucherPriority.RoundOutcome reason) => reason switch
        {
            VoucherPriority.RoundOutcome.Unpredictable => "勾選、沒金星的任務都不在任務板上，也預測不到開放時間",
            VoucherPriority.RoundOutcome.CriticalOnly => "只剩勾選的緊急任務要等緊急警報",
            VoucherPriority.RoundOutcome.UnlockOnly => "只剩要等連續任務前段的任務",
            VoucherPriority.RoundOutcome.NothingChecked => "勾選的都已金星（或這個星球沒有勾選可跑的）",
            VoucherPriority.RoundOutcome.AllLocked => "勾選的未金星任務都還沒開放（建設階段）",
            _ => reason.ToString(),
        };

        /// <summary>限定分頁上的這一列，照原本限定任務模式的接法接下（含換職業）。</summary>
        private static void TakeProvisional(WKSMission.StellarMissions mission)
        {
            var id = mission.MissionId;
            mission.Select();
            // 這條路徑沒走 InsertGrabMission，所以要自己標記目標任務。
            TargetMissionId = id;
            grabTimeout.Reset();
            ProvisionalMissionTaken();
            CollectableUnlock.WarnIfMissing(id);
            P.TaskManager.InsertMulti
            (
                new(() => ChangeJob(id), "Changing job if necessary"),
                new(() => Navmesh_MoveToMission(id), "Checking if movement is necessary", Utils.TaskConfig),
                new(() => FrameDelay(8), "Waiting 8 frames before next action"),
                new(() => GrabMission(id), "Selecting mission for grabbing"),
                new(() => FrameDelay(16), "Giving time before you kick in the mission")
            );
        }

        /// <returns>true＝接了票據任務（呼叫端不要再等待或停止）。</returns>
        private static bool TryVoucherFill(VoucherPriority.RoundOutcome reason)
        {
            if (!VoucherPriority.FillNow(reason, C.PrioritizeVoucherMissions, C.ProvisionalVoucherFill) || CosmicHelper.CurrentLunarMission != 0)
                return false;
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;

            var job = Player.JobId;
            var territory = Player.Territory;
            var demoted = ProvisionalMissTracker.DemotionFilter();
            var usable = new Dictionary<uint, bool>();
            var board = x.StellerMissions;
            var rows = new List<VoucherPriority.FillRow>();
            var estimatedIds = new HashSet<uint>();
            for (var i = 0; i < board.Length; i++)
            {
                var id = board[i].MissionId;
                var vouchers = MissionVoucherValue(id);
                if (vouchers <= 0 || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var info)
                    || !BoardTabFilter.Belongs(BoardTab.Provisional, info.Attributes, info.Jobs, job)
                    || info.TerritoryId != territory || info.Jobs.Count == 0)
                    continue;
                var skipped = !C.MissionConfig.TryGetValue(id, out var config) || config.ManualMode
                              || MissionSupport.IsUnsupported(id) || IsRefusalSkipped(id);

                // 與 ChangeJob 一致：任務職業取第一個。
                var missionJob = info.Jobs.First();
                var sameJob = missionJob == job;
                if (!sameJob && !usable.ContainsKey(missionJob))
                    usable[missionJob] = GearsetHandler.HasUsableGearset((Job)missionJob);
                var rank = sameJob ? 0 : C.JobPrio.IndexOf(missionJob) is var r && r >= 0 ? r + 1 : int.MaxValue;
                var expectedSec = RelicExpectedMinutes(id, out var estimated) * 60;
                if (estimated)
                    estimatedIds.Add(id);
                rows.Add(new(id, vouchers, sameJob || usable[missionJob], sameJob, rank, demoted?.Invoke(id) == true, i, skipped, expectedSec));
            }

            if (VoucherPriority.ChooseFill(rows) is not { } pick)
            {
                if (rows.Count > 0 && EzThrottler.Throttle("ICE: voucher fill none usable", 300000))
                    IceLogging.Info($"票據補位：任務板上有 {rows.Count} 個票據任務，但都不能接（手動模式／ICE 跑不動／被拒絕 {rows.Count(r => r.Skipped)} 個，"
                                    + $"其餘要換到沒有可用套裝的職業），這次不補位。", FillTag);
                return false;
            }

            var mission = board.First(m => m.MissionId == pick.Id);
            var golded = ReadGoldState([pick.Id])?.GetValueOrDefault(pick.Id);
            var why = FillReasonText(reason);
            IceLogging.Info($"票據補位（{why}）：接任務板上票據最多（同分先挑預估耗時短）的 {MissionChain.DescribeMission(pick.Id)}（{VoucherText(pick.Id)}"
                            + (golded == true ? "，已金星" : golded == false ? "，沒金星" : string.Empty)
                            + (pick.SameJob ? string.Empty : $"，換到 {(Job)CosmicHelper.SheetMissionDict[pick.Id].Jobs.First()}")
                            + (pick.Demoted ? "，本場連續沒金星而降級，沒有其他票據任務可接" : string.Empty)
                            + $"）；任務板上可補位的票據任務 {rows.Count(r => r.JobUsable && !r.Skipped)} 個"
                            + $"（任務:票據/預估秒數，~＝沒紀錄用時限估：{string.Join(" ", rows.Where(r => r.JobUsable && !r.Skipped).Select(r => $"{r.Id}:{r.Vouchers:0.#}/{(estimatedIds.Contains(r.Id) ? "~" : "")}{r.ExpectedSec:F0}{(r.SameJob ? "" : "換")}"))}）。", FillTag);
            var chatKey = reason.ToString();
            if (chatKey != lastFillChatKey)
            {
                lastFillChatKey = chatKey;
                IceLogging.ChatInfo($"限定任務：{why}，改接已開放的票據任務（票據多的先）。", FillTag);
            }
            TakeProvisional(mission);
            return true;
        }
    }
}
