using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.Scheduler.Tasks
{
    // 「優先挑法恩娜探索計畫票據最多的任務」（C.PrioritizeVoucherMissions）在各挑選路徑共用的部分。只在框架執行緒呼叫。
    // 🔑 每條路徑都只重排「任務板上現在列出的」候選：連續任務後段在前段做完前不會上任務板，所以票據再多也挑不到還沒開放的。
    internal static partial class Task_FindMission
    {
        private const string VoucherTag = "[FindMission: 票據優先]";

        /// <summary>任務給的法恩娜探索計畫票據數；查不到任務或報酬不是票據＝0。</summary>
        internal static uint MissionVouchers(uint missionId)
            => CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info)
                ? VoucherPriority.Vouchers(info.RewardItem, info.RewardItemAmount)
                : 0;

        /// <summary>排序用的票據值：連續任務取整串平均（建設階段還沒到的後段不算），單一任務＝自己的張數。</summary>
        internal static VoucherPriority.ChainValue MissionVoucherChain(uint missionId)
            => VoucherPriority.ChainAverage(missionId, MissionVouchers, MissionChain.FirstFollowUp,
                id => MissionStage.Check(id).State != MissionStage.State.Locked);

        internal static double MissionVoucherValue(uint missionId) => MissionVoucherChain(missionId).Average;

        /// <summary>log 用：「36 張」或「36 張，整串平均 66.7（200／3 段）」。</summary>
        internal static string VoucherText(uint missionId)
        {
            var own = MissionVouchers(missionId);
            var chain = MissionVoucherChain(missionId);
            return chain.Segments > 1 ? $"{own} 張，整串平均 {chain.Average:0.#}（{chain.Sum}／{chain.Segments} 段）" : $"{own} 張";
        }

        /// <summary>設定開著才重排；關著原樣回傳（同一個清單）。</summary>
        private static List<T> VoucherOrder<T>(List<T> candidates, System.Func<T, uint> idOf, System.Func<T, int>? tier = null)
            => C.PrioritizeVoucherMissions && candidates.Count > 1
                ? VoucherPriority.Order(candidates, x => MissionVoucherValue(idOf(x)), tier)
                : candidates;

        /// <summary>票據讓挑到的任務變了才記一行（要使用者回報的診斷）。</summary>
        private static void NoteVoucherPick(string where, uint before, uint after)
        {
            if (!VoucherPriority.ChangedPick(before, after, MissionVoucherValue))
                return;
            IceLogging.Info($"{where}：原本會先挑 {MissionChain.DescribeMission(before)}（票據 {VoucherText(before)}），"
                            + $"改挑任務板上票據較多的 {MissionChain.DescribeMission(after)}（票據 {VoucherText(after)}）。", VoucherTag);
        }
    }
}
