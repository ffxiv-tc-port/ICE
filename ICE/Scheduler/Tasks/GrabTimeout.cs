namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// 領取探索任務的逾時計數：只計「這一次」領取停在任務板上的時間。
    /// </summary>
    /// <remarks>
    /// 契約：純邏輯，不引用 Dalamud（離線探針直接連結本檔）；只在框架執行緒呼叫。
    /// 每次把領取任務排進佇列都要先 <see cref="Reset"/>，否則上一輪剩下的計數會讓這一輪一到任務板就判逾時。
    /// </remarks>
    internal sealed class GrabTimeout
    {
        private readonly int limit;

        internal GrabTimeout(int limit) => this.limit = limit;

        /// <summary>這一次領取已累積的節流刻數。</summary>
        internal int Ticks { get; private set; }

        internal void Reset() => Ticks = 0;

        /// <summary>
        /// 任務板開著、還沒領到時每幀呼叫；<paramref name="ticked"/>＝這一幀計時節流放行。
        /// 到門檻回 true 並從零重數。
        /// </summary>
        internal bool Tick(bool ticked)
        {
            if (ticked)
                Ticks++;
            if (Ticks < limit)
                return false;
            Ticks = 0;
            return true;
        }
    }
}
