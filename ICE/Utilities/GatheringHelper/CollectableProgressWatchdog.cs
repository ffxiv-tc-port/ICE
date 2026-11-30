namespace ICE.Utilities.GatheringHelper;

// 只累計「可以出手卻沒有進展」的連續時間：動畫中、技能執行中、排程暫停的時間都不算。
internal sealed class CollectableProgressWatchdog
{
    internal const long IdleBudgetMs = 5000;
    private const long MaxObservationGapMs = 1000;

    internal readonly record struct Context(uint Mission, uint Node, uint Item);
    internal readonly record struct Progress(int Quality, uint Integrity, int Gp, int Step, bool HighStandard);

    private Context? context;
    private Progress progress;
    private long? idleSince;
    private long lastObserved;
    private bool recovering;

    /// <summary>回 true＝同一任務／採集點／道具已連續 <see cref="IdleBudgetMs"/> 可出手卻無進展；回 true 後維持到 <see cref="Reset"/> 或換情境。</summary>
    internal bool Observe(Context currentContext, Progress currentProgress, bool canAct, long now)
    {
        if (context != currentContext)
        {
            Reset();
            context = currentContext;
        }

        // 兩次觀察間隔過長（排程暫停、掉幀）不吃閒置預算；GP 自然回復不算採集動作成功。
        bool madeProgress = (currentProgress with { Gp = progress.Gp }) != progress || currentProgress.Gp < progress.Gp;
        if (!canAct || madeProgress || now - lastObserved > MaxObservationGapMs || now < lastObserved)
            idleSince = null;

        progress = currentProgress;
        lastObserved = now;
        if (canAct)
        {
            idleSince ??= now;
            recovering |= now - idleSince.Value >= IdleBudgetMs;
        }

        return recovering;
    }

    internal void Suspend() => idleSince = null;

    internal void Reset()
    {
        context = null;
        progress = default;
        idleSince = null;
        lastObserved = 0;
        recovering = false;
    }
}
