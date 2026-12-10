using ICE.Utilities.Cosmic_Helper;

namespace ICE.Utilities.MechaOps;

// 本檔契約：整串（MechaJoinChain）請 ICE「做完目前任務就停」的內部旗標，只在框架執行緒讀寫。
//  - 只在排程原本讀 StopAfterCurrent 的安全點讀（交件後、金星檢查後、放棄任務後、手動模式等到任務歸 0），
//    另加限定任務等開放（手上沒有任務）；同步上游時 grep 本類別名。
//  - 不碰使用者自己的 Mission_Settings.StopAfterCurrent；兩者同時成立時使用者的優先（停下＝不算整串造成，不自動接回）。
//  - 停止原因沿用 StopReasons.StopAfterCurrent（對外代碼不新增）；「是不是整串造成」只看 PausedByChain。

/// <summary>整串讓 ICE 在安全點暫停的旗標與「是我停的」紀錄。</summary>
internal static class MechaJoinIcePause
{
    private const string Prefix = "[MechaJoin]";

    /// <summary>整串要求 ICE 做完目前任務就停（還沒停到）。</summary>
    public static bool Requested { get; private set; }

    /// <summary>ICE 是在安全點被整串停下的；只有這種情況事件結束後才自動接回。</summary>
    public static bool PausedByChain { get; private set; }

    /// <summary>使用者在整串已出發時按了 ICE 開始而被延後；打完這場一定接回（不看「打完接回」設定）。</summary>
    public static bool StartDeferred { get; private set; }

    /// <summary>整串已為這一場出發時 ICE 被啟動：不啟動，改記成整串暫停，打完這場接回。</summary>
    public static void DeferStart(string why)
    {
        Requested = false;
        PausedByChain = true;
        if (StartDeferred)
            return;
        StartDeferred = true;
        IceLogging.Info($"協調：ICE 被啟動，但整串已為這一場出發（{why}）：先不啟動，打完這場接回", Prefix);
    }

    public static void Request(string why)
    {
        if (Requested)
            return;
        Requested = true;
        IceLogging.Info($"協調：請 ICE 做完目前任務就暫停（{why}）", Prefix);
    }

    /// <summary>收回要求；<paramref name="forgetPause"/>＝連「是我停的」一起忘掉（之後不會自動接回）。</summary>
    public static void Withdraw(string why, bool forgetPause)
    {
        if (Requested)
            IceLogging.Info($"協調：收回暫停要求（{why}）", Prefix);
        Requested = false;
        if (forgetPause && PausedByChain)
        {
            PausedByChain = false;
            StartDeferred = false;
            IceLogging.Info($"協調：不再接回 ICE（{why}）", Prefix);
        }
    }

    /// <summary>
    /// 排程安全點呼叫。回 true＝ICE 已因整串停在這裡（呼叫端不要再把狀態設回 Start）；false＝照原本流程走。
    /// 排程本來就閒置（偵錯按鈕直接排的任務）而且不是整串停的，回 false。
    /// </summary>
    public static bool TryPauseHere(string where)
    {
        if (SchedulerMain.State != IceState.Idle)
        {
            if (!Requested)
                return false;
            if (!MechaJoinChain.PauseStillWorthIt(out var why))
            {
                Withdraw($"{where}：{why}", forgetPause: false);
                MechaJoinChain.NotePauseTooLate(why);
                return false;
            }
            // 要求保留：下一個安全點再判一次。
            if (MechaJoinChain.TryExtraMission(where))
                return false;

            SchedulerMain.EnterIdle(StopReasons.StopAfterCurrent);
            PausedByChain = true;
            Requested = false;
            IceLogging.Info($"協調：ICE 已在安全點暫停（{where}），等機甲行動結束後接回", Prefix);
            return true;
        }

        return PausedByChain;
    }

    /// <summary>接回 ICE 前呼叫：清掉紀錄，回傳剛才是不是整串停的。</summary>
    public static bool ConsumePaused()
    {
        var was = PausedByChain;
        PausedByChain = false;
        StartDeferred = false;
        Requested = false;
        return was;
    }
}
