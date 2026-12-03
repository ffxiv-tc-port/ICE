using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    // 限定任務模式：勾了連續任務後段時補做前段（ChainUnlockPlan），以及鏈首是一般任務時的接法。只在框架執行緒呼叫。
    // 一般任務鏈首：只在目前職業的一般分頁上有時才接（不換職業、不重骰）；它擋著的後段開放時間預測不了，不拿來排等待，
    // 也就不會讓整個等待退回每 5 秒重查、擋掉空檔填補。
    internal static partial class Task_FindMission
    {
        private const string UnlockTag = "[ICE: Provisional Grind]";
        private const int UnlockOnlyWaitMs = 30000;

        private static string lastUnlockSignature = string.Empty;
        private static readonly HashSet<uint> unlockChattedHeads = new();

        private static uint PreviousOf(uint missionId)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info))
                return 0;
            foreach (var p in info.PreviousMissions)
            {
                if (p != 0)
                    return p;
            }
            return 0;
        }

        private const MissionAttributes NonBasicFlags = MissionAttributes.Critical | MissionAttributes.ProvisionalSequential
                                                        | MissionAttributes.ProvisionalTimed | MissionAttributes.ProvisionalWeather;

        /// <summary>一般分頁的任務（不是緊急、也不是連續／時間限定／天氣限定）。</summary>
        private static bool IsBasicMission(uint missionId)
            => CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info) && (info.Attributes & NonBasicFlags) == 0;

        private static bool HasOpeningCondition(uint missionId)
            => CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info)
               && (info.Attributes.HasFlag(MissionAttributes.ProvisionalTimed) || info.Attributes.HasFlag(MissionAttributes.ProvisionalWeather));

        private static bool IsGatedByBasicHead(uint missionId)
            => ChainUnlockPlan.GatedByBasicHead(missionId, PreviousOf, HasOpeningCondition, IsBasicMission);

        /// <summary>沒勾的前段能不能由限定任務模式去接；不行時回原因。</summary>
        private static string? UnlockBlockReason(uint missionId, HashSet<uint>? listedNow)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info))
                return "不在任務表裡";
            if (info.TerritoryId != Player.Territory)
                return "在別的區域";
            if (info.Attributes.HasFlag(MissionAttributes.Critical))
                return "是緊急任務";
            if (MissionSupport.IsUnsupported(missionId))
                return "ICE 跑不動";
            if (C.MissionConfig.TryGetValue(missionId, out var config) && config.ManualMode)
                return "設成手動模式";
            if (IsStageLockedOffBoard(missionId, listedNow))
                return "建設階段還沒到";
            return null;
        }

        /// <param name="ordered">勾選的候選（已排除建設階段未到的）。</param>
        /// <param name="onlyUngolded">只刷未金星：已金星的後段不補前段。</param>
        private static ChainUnlockPlan.Result ExpandChainPrerequisites(List<uint> ordered, bool onlyUngolded, HashSet<uint>? listedNow)
        {
            var gold = onlyUngolded ? ReadGoldState(ordered) : null;
            var result = ChainUnlockPlan.Expand(ordered, PreviousOf,
                id => gold == null || !gold.GetValueOrDefault(id),
                id => UnlockBlockReason(id, listedNow) == null);
            ReportChainUnlocks(result, listedNow);
            return result;
        }

        /// <summary>補進來的前段與接不了的鏈有變動時各記一行 Information；聊天欄同一條鏈只說一次。</summary>
        private static void ReportChainUnlocks(ChainUnlockPlan.Result result, HashSet<uint>? listedNow)
        {
            var signature = string.Join(";", result.Unlocks.Select(u => $"{u.FollowUp}<{string.Join(",", u.Added)}"))
                            + "|" + string.Join(";", result.Blocks.Select(b => $"{b.FollowUp}<{b.Blocker}"));
            if (signature == lastUnlockSignature)
                return;
            lastUnlockSignature = signature;

            foreach (var u in result.Unlocks)
            {
                var basic = u.Added.Where(IsBasicMission).ToList();
                IceLogging.Info($"限定任務：為了解鎖 {MissionChain.DescribeMission(u.FollowUp)}（{MissionVouchers(u.FollowUp)} 張票據）先做 "
                                + string.Join("、", u.Added.Select(MissionChain.DescribeMission))
                                + "（前段沒勾選；已金星的也照做，後段要前段做完才會出現在任務板上）"
                                + (basic.Count > 0 ? $"；其中 {string.Join("、", basic.Select(id => $"[{id}]"))} 是一般任務，只在目前職業的一般分頁上有時才接" : string.Empty)
                                + "。", UnlockTag);
                if (unlockChattedHeads.Add(u.Added[0]))
                    IceLogging.ChatInfo($"限定任務：為了解鎖 [{u.FollowUp}]（{MissionVouchers(u.FollowUp)} 張票據），先做沒勾選的前段 "
                                        + string.Join("、", u.Added.Select(id => $"[{id}]")) + "。", UnlockTag);
            }

            foreach (var b in result.Blocks)
            {
                var why = UnlockBlockReason(b.Blocker, listedNow) ?? "?";
                IceLogging.Info($"限定任務：勾選的 {MissionChain.DescribeMission(b.FollowUp)} 要先做前段 {MissionChain.DescribeMission(b.Blocker)}，"
                                + $"但那個前段{why}，限定任務模式不會去接；{b.FollowUp} 不會出現在任務板上，不列入等待。", UnlockTag);
                var head = ChainUnlockPlan.Ancestors(b.FollowUp, PreviousOf).LastOrDefault(b.Blocker);
                if (unlockChattedHeads.Add(head))
                    IceLogging.ChatInfo($"限定任務：勾選的 [{b.FollowUp}] 要先做前段 [{b.Blocker}]（{why}），ICE 不會去接，所以 [{b.FollowUp}] 不會出現。", UnlockTag);
            }
        }

        /// <summary>
        /// 限定分頁上沒有可接的之後：目前職業有一般任務鏈首要做就先看一般分頁，有就接；沒有（或不是目前職業的）就照常決定等待，
        /// 等待只用 <paramref name="waitable"/>。
        /// </summary>
        private static void AfterNoProvisionalPick(List<uint> ordered, HashSet<uint> blockedFollowUps, int criticalPending, System.Func<uint, int>? tierOf)
        {
            var basicHeads = ordered.Where(IsBasicMission).ToList();
            var waitable = ordered.Where(id => !IsBasicMission(id) && !blockedFollowUps.Contains(id) && !IsGatedByBasicHead(id)).ToList();
            var notWaitable = ordered.Count - waitable.Count;

            var job = Player.JobId;
            var hereHeads = basicHeads.Where(id => CosmicHelper.SheetMissionDict[id].Jobs.Contains(job)).ToList();
            if (hereHeads.Count > 0)
            {
                P.TaskManager.InsertMulti(
                    new(() => OpenGapFillTab(BoardTab.Basic), "Opening the standard tab for a sequential chain head"),
                    new(() => FrameDelay(16), "Delaying 16 frames for the tab"),
                    new(() => CheckBasicUnlockHeads(hereHeads, waitable, notWaitable, criticalPending, tierOf), "Checking the standard tab for a sequential chain head"));
                return;
            }
            DecideProvisionalWait(waitable, notWaitable, criticalPending, tierOf);
        }

        private static bool? CheckBasicUnlockHeads(List<uint> heads, List<uint> waitable, int notWaitable, int criticalPending, System.Func<uint, int>? tierOf)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;

            var job = Player.JobId;
            var board = x.StellerMissions;
            foreach (var id in heads)
            {
                var row = board.FirstOrDefault(m => m.MissionId == id);
                if (row == null || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var info)
                    || !BoardTabFilter.Belongs(BoardTab.Basic, info.Attributes, info.Jobs, job))
                    continue;
                IceLogging.Info($"限定任務：一般分頁上有連續任務的鏈首 {MissionChain.DescribeMission(id)}，先接它來解鎖後段。", UnlockTag);
                ProvisionalMissionTaken();
                row.Select();
                InsertGrabMission(id);
                return true;
            }

            IceLogging.Debug($"限定任務：一般分頁上沒有要做的鏈首（{string.Join("、", heads.Select(id => $"[{id}]"))}），照常決定等待。", UnlockTag);
            // 切回限定分頁要等幾幀，之後的票據補位才讀得到限定分頁的列。
            x.ProvisionalMissions();
            P.TaskManager.InsertMulti(
                new(() => FrameDelay(16), "Delaying 16 frames for the provisional tab"),
                new(() => { DecideProvisionalWait(waitable, notWaitable, criticalPending, tierOf); return true; }, "Deciding the provisional wait"));
            return true;
        }

        /// <param name="notWaitable">候選裡等不到開放時間的（一般任務鏈首、它擋著的後段、前段接不了的後段）。</param>
        private static void DecideProvisionalWait(List<uint> waitable, int notWaitable, int criticalPending, System.Func<uint, int>? tierOf)
        {
            if (waitable.Count == 0 && criticalPending > 0)
            {
                if (TryVoucherFill(VoucherPriority.RoundOutcome.CriticalOnly))
                    return;
                WaitForCriticalAlertOnly(criticalPending);
                return;
            }
            if (waitable.Count == 0 && notWaitable > 0)
            {
                if (TryVoucherFill(VoucherPriority.RoundOutcome.UnlockOnly))
                    return;
                WaitForUnlockOnly(notWaitable);
                return;
            }
            // 同時開放的幾個裡先就位的那個＝開放後會先挑的那個，所以等待也照票據排過的順序。
            HandleNoProvisionalMission(VoucherOrder(waitable, id => id, tierOf));
        }

        /// <summary>剩下的都要等一般任務鏈首（或接不了的前段）：預測不了開放時間，每 30 秒重查一次，不退回每 5 秒。</summary>
        private static void WaitForUnlockOnly(int pending)
        {
            if (provisionalAnnouncedKind != "unlock")
            {
                provisionalAnnouncedKind = "unlock";
                IceLogging.Info($"限定任務：任務板上沒有可接的，剩下的 {pending} 個候選要等連續任務的前段先做（一般任務的鏈首要出現在目前職業的一般分頁，"
                                + "或前段是這個模式接不了的），開放時間預測不了；每 30 秒重查一次。", ProvisionalHandle);
                IceLogging.ChatInfo($"限定任務：剩下的 {pending} 個要等連續任務的前段，每 30 秒重查一次。", ProvisionalHandle);
            }
            P.TaskManager.EnqueueDelay(UnlockOnlyWaitMs);
        }
    }
}
