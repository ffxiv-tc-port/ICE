using System.Collections.Generic;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 緊急警報期間先做緊急任務（<c>C.CriticalFirstDuringAlert</c>）：挑哪一個、等待中要不要為警報提早結束。
/// </summary>
/// <remarks>
/// 本檔刻意不引用 Dalamud／遊戲／設定型別：離線探針直接連結這個檔編譯。
/// 不設時間門檻：緊急分頁上列得出來＝遊戲現在讓你接；做不完的逾時、交件、回基地照 ICE 既有的緊急任務流程。
/// </remarks>
internal static class CriticalAlertPlan
{
    /// <param name="JobId">要用哪個職業做（目前職業或要換過去的）。</param>
    /// <param name="Checked">在任務表勾選了（使用者指定要刷的）。</param>
    /// <param name="Golded">已金星；讀不到金星狀態時呼叫端一律給 false。</param>
    /// <param name="SwitchJob">目前職業做不了，要換到 <paramref name="JobId"/>。</param>
    /// <param name="JobRank">換過去的職業在職業優先度裡的位置；目前職業給 0。</param>
    /// <param name="BoardOrder">緊急分頁上的順序。</param>
    internal readonly record struct Candidate(uint MissionId, uint JobId, bool Checked, bool Golded, bool SwitchJob, int JobRank, int BoardOrder);

    /// <param name="Chosen">挑到的；null＝這輪沒有可接的，原因在 <paramref name="Skip"/>。</param>
    internal readonly record struct Pick(Candidate? Chosen, string? Skip);

    /// <summary>挑選順序：勾選的先 → 沒金星的先 → 不必換職業的先 → 職業優先度 → 緊急分頁順序。</summary>
    internal static List<Candidate> Order(IEnumerable<Candidate> pool)
    {
        var list = new List<Candidate>(pool);
        // List.Sort 不穩定：最後一鍵用分頁順序（各列唯一）當決勝。
        list.Sort((a, b) =>
        {
            var c = b.Checked.CompareTo(a.Checked);
            if (c == 0) c = a.Golded.CompareTo(b.Golded);
            if (c == 0) c = a.SwitchJob.CompareTo(b.SwitchJob);
            if (c == 0) c = a.JobRank.CompareTo(b.JobRank);
            if (c == 0) c = a.BoardOrder.CompareTo(b.BoardOrder);
            return c;
        });
        return list;
    }

    /// <summary>照 <see cref="Order"/> 挑第一個；這次警報換職業失敗過的職業（<paramref name="failedJobs"/>）不再換。</summary>
    internal static Pick Choose(IReadOnlyList<Candidate> pool, IReadOnlySet<uint> failedJobs)
    {
        if (pool.Count == 0)
            return new(null, "緊急分頁上沒有可接的緊急任務");
        var blocked = 0;
        foreach (var c in Order(pool))
        {
            if (c.SwitchJob && failedJobs.Contains(c.JobId))
            {
                blocked++;
                continue;
            }
            return new(c, null);
        }
        return new(null, $"{blocked} 個都要換到這次警報已經換不過去的職業");
    }

    /// <summary>
    /// 限定任務模式等待中（每 5 秒問一次）：開關開、讀得到天氣、目前天氣不是這一期排定的（緊急警報中），
    /// 而且這個警報天氣還沒被確認過「沒得接」，才提早結束等待去看緊急分頁。
    /// </summary>
    /// <param name="exhaustedWeather">上一輪看過緊急分頁、沒有可接的時的警報天氣；0＝沒有。</param>
    internal static bool ShouldEndWait(bool enabled, (uint Current, uint Scheduled)? weather, uint exhaustedWeather)
        => enabled && weather is { } w && w.Current != w.Scheduled && w.Current != exhaustedWeather;

    /// <summary>
    /// 「緊急警報結束後回基地」的狀態：正在做的是不是緊急任務（Armed）、這場警報做過還沒回基地的（Pending）。
    /// 契約：任務結束才把 Armed 轉成 Pending；Pending 只在 ICE 已經接不到下一個緊急任務時取用一次。只在框架執行緒用。
    /// </summary>
    internal sealed class ReturnState
    {
        public uint Armed { get; private set; }
        public uint Pending { get; private set; }

        public void Reset() => (Armed, Pending) = (0, 0);

        /// <summary>開始（或接手）處理一個任務；非緊急任務清掉 Armed，不動 Pending（警報中插做別的不取消回基地）。</summary>
        public void NoteActive(uint missionId, bool isCritical) => Armed = isCritical ? missionId : 0;

        /// <summary>任務結束回到「沒有任務」：剛結束的是緊急任務而且設定開著就記成待回基地。</summary>
        public void NoteEnded(bool enabled)
        {
            if (Armed != 0 && enabled)
                Pending = Armed;
            Armed = 0;
        }

        /// <returns>true＝有待回基地的而且設定開著；不論結果都清掉。</returns>
        public bool TakePending(bool enabled, out uint missionId)
        {
            missionId = Pending;
            Pending = 0;
            return missionId != 0 && enabled;
        }
    }

    /// <summary>這輪看完緊急分頁、沒有接任何一個時要記下的天氣：警報中＝目前天氣（同一場警報不再為它結束等待），否則 0。</summary>
    internal static uint ExhaustedWeather((uint Current, uint Scheduled)? weather)
        => weather is { } w && w.Current != w.Scheduled ? w.Current : 0;
}
