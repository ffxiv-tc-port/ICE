using System.Collections.Generic;
using System.Linq;

namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// 遊戲拒絕領取探索任務（系統訊息「尚未滿足探索任務的領取條件。」）的計數與暫時跳過。
    /// </summary>
    /// <remarks>
    /// 契約：純邏輯，不引用 Dalamud／Lumina（離線探針直接連結本檔）；只在框架執行緒呼叫，不加鎖。
    /// 拒絕訊息不帶任務 ID：只算在最近一次送出「開始任務」、而且還在 <see cref="AttributionWindow"/> 內的那個任務上；
    /// 換送別的任務就從 0 重數。
    /// </remarks>
    internal sealed class MissionRefusals
    {
        internal const uint RefusedMessage = 10763;   // 尚未滿足探索任務的領取條件。
        internal const int RefusalsBeforeSkip = 5;
        internal static readonly TimeSpan SkipFor = TimeSpan.FromMinutes(15);
        internal static readonly TimeSpan AttributionWindow = TimeSpan.FromSeconds(5);

        private readonly Dictionary<uint, DateTime> skipUntil = new();
        private uint attempting;
        private DateTime lastAttempt = DateTime.MinValue;
        private DateTime firstRefusal = DateTime.MinValue;
        private int refusals;

        /// <summary>目前送出開始的任務已被拒絕幾次（不是它就回 0）。</summary>
        internal int Refusals(uint missionId) => missionId != 0 && missionId == attempting ? refusals : 0;

        /// <summary>剛對 <paramref name="missionId"/> 送出「開始任務」。</summary>
        internal void NoteAttempt(uint missionId, DateTime now)
        {
            if (missionId != attempting)
            {
                attempting = missionId;
                refusals = 0;
            }
            lastAttempt = now;
        }

        /// <summary>收到一則拒絕訊息。</summary>
        /// <returns>這一則讓任務進入跳過名單時回該任務 ID 與從第一次拒絕算起的秒數；否則回 0（含沒有對應送出的拒絕）。</returns>
        internal (uint SkippedMission, double OverSeconds) NoteRefusal(DateTime now)
        {
            if (attempting == 0 || now - lastAttempt > AttributionWindow)
                return (0, 0);

            if (refusals == 0)
                firstRefusal = now;
            if (++refusals < RefusalsBeforeSkip)
                return (0, 0);

            var id = attempting;
            skipUntil[id] = now + SkipFor;
            var over = (now - firstRefusal).TotalSeconds;
            attempting = 0;
            refusals = 0;
            return (id, over);
        }

        /// <summary>任務真的開始了：不再跳過它，計數歸零。</summary>
        internal void NoteStarted(uint missionId)
        {
            if (missionId == 0)
                return;
            skipUntil.Remove(missionId);
            if (attempting == missionId)
            {
                attempting = 0;
                refusals = 0;
            }
        }

        internal bool IsSkipped(uint missionId, DateTime now)
            => skipUntil.TryGetValue(missionId, out var until) && now < until;

        /// <summary>
        /// 重骰挑不到要丟的任務時：任務板上被跳過、而且屬於有勾選任務的階級的那些（非空＝重骰被拒絕卡死，該停手）。
        /// 階級分組與重骰挑選相同：5／4＝A、3＝B、2＝C、其餘＝D。
        /// </summary>
        internal static List<uint> BlockingRerolls(IEnumerable<(uint Id, uint Rank)> skippedOnBoard,
                                                   bool wantA, bool wantB, bool wantC, bool wantD)
            => skippedOnBoard.Where(r => r.Rank switch
            {
                5 or 4 => wantA,
                3 => wantB,
                2 => wantC,
                _ => wantD,
            }).Select(r => r.Id).ToList();

        /// <summary>重新開始自動化時呼叫：上一輪的拒絕不帶進這一輪。</summary>
        internal void Clear()
        {
            skipUntil.Clear();
            attempting = 0;
            refusals = 0;
        }
    }
}
