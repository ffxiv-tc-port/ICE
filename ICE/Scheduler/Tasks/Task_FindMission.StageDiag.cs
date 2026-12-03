using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Scheduler.Tasks
{
    // 建設階段推論（MissionStage）與任務板的對照，以及「票據優先」找不到東西時的說明。只在框架執行緒呼叫。
    internal static partial class Task_FindMission
    {
        private const string StageTag = "[ICE: 建設階段]";
        private static readonly HashSet<uint> listedDespiteLockedNoted = new();
        private static string lastVoucherAbsenceSignature = string.Empty;

        /// <summary>
        /// 推論說建設階段還沒到、而且任務板上沒列出＝排除。任務板有列出就以任務板為準（不排除），
        /// 並對每個任務記一次推論與實際不一致的診斷。
        /// </summary>
        private static bool IsStageLockedOffBoard(uint missionId, HashSet<uint>? listedNow)
        {
            var check = MissionStage.Check(missionId);
            var inferredLocked = check.State == MissionStage.State.Locked;
            var listed = listedNow?.Contains(missionId) == true;
            if (ProvisionalGoldPlan.ExcludeForStage(inferredLocked, listed))
                return true;
            if (inferredLocked && listedDespiteLockedNoted.Add(missionId))
                IceLogging.Info($"建設階段推論與任務板不一致：{MissionChain.DescribeMission(missionId)} 推論要 {MissionStage.DescribeRow(check.RequiredRow)}，"
                                + $"讀到的目前階段是 {MissionStage.DescribeRow(check.CurrentRow)}，但任務板上有列出它＝以任務板為準照常挑。"
                                + $"WKSMissionUnit.WKSFunction 欄＝{MissionStage.UnitFunctionColumn(missionId)}。", StageTag);
            return false;
        }

        /// <summary>
        /// 限定任務模式這一輪的候選裡一個給票據的都沒有、而這個星球有給票據的任務時，說明它們在哪裡（狀態有變才記；聊天欄同一份說明只說一次）。
        /// </summary>
        private static void ReportVoucherAbsence(IReadOnlyCollection<uint> pool, HashSet<uint>? listedNow, bool onlyUngolded)
        {
            if (!C.PrioritizeVoucherMissions)
                return;
            var territory = Player.Territory;
            var ids = CosmicHelper.SheetMissionDict.Where(kv => kv.Value.TerritoryId == territory && MissionVouchers(kv.Key) > 0)
                                                   .Select(kv => kv.Key).ToList();
            var inPool = pool as ISet<uint> ?? pool.ToHashSet();
            if (ids.Count == 0 || ids.Any(inPool.Contains))
            {
                lastVoucherAbsenceSignature = string.Empty;
                return;
            }

            var gold = ReadGoldState(ids);
            var counts = new int[5];
            int uncheckedGolded = 0;
            uint needRow = 0, nowRow = 0;
            var maxLocked = 0u;
            foreach (var id in ids)
            {
                var check = MissionStage.Check(id);
                var locked = check.State == MissionStage.State.Locked && listedNow?.Contains(id) != true;
                var isChecked = C.MissionConfig.TryGetValue(id, out var cfg) && cfg.Enabled;
                var golded = gold?.GetValueOrDefault(id) == true;
                var kind = VoucherPriority.Classify(false, locked, isChecked, golded, onlyUngolded);
                counts[(int)kind]++;
                if (kind == VoucherPriority.Absence.Unchecked && golded)
                    uncheckedGolded++;
                if (kind == VoucherPriority.Absence.StageLocked)
                {
                    if (needRow == 0 || check.RequiredRow < needRow)
                        needRow = check.RequiredRow;
                    nowRow = check.CurrentRow;
                    maxLocked = Math.Max(maxLocked, MissionVouchers(id));
                }
            }

            int locked_ = counts[(int)VoucherPriority.Absence.StageLocked], uncheckedN = counts[(int)VoucherPriority.Absence.Unchecked],
                goldedN = counts[(int)VoucherPriority.Absence.Golded], other = counts[(int)VoucherPriority.Absence.Other];
            var signature = $"{territory}:{locked_}/{uncheckedN}/{uncheckedGolded}/{goldedN}/{other}/{needRow}/{nowRow}";
            if (signature == lastVoucherAbsenceSignature)
                return;
            lastVoucherAbsenceSignature = signature;

            IceLogging.Info($"票據優先：這個星球給法恩娜探索計畫票據的任務 {ids.Count} 個，這一輪一個都不在候選裡——"
                            + $"建設階段還沒到 {locked_} 個（最多 {maxLocked} 張；最早要 {MissionStage.DescribeRow(needRow)}，目前 {MissionStage.DescribeRow(nowRow)}）、"
                            + $"沒勾選 {uncheckedN} 個（其中已金星 {uncheckedGolded}）、"
                            + $"已金星（只刷未金星不接）{goldedN} 個、其他（ICE 跑不動等）{other} 個。", VoucherTag);
            IceLogging.ChatInfo($"票據優先：給票據的任務這一輪都不在候選裡（建設階段還沒到 {locked_}、沒勾選 {uncheckedN}、"
                                + $"已金星 {goldedN}、其他 {other}），細節在 log。", VoucherTag);
        }
    }
}
