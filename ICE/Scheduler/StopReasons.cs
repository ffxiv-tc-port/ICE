namespace ICE.Scheduler;

/// <summary>IPC <c>StopReason()</c> 回傳的停止原因代碼。</summary>
/// <remarks>🔴 對外契約（別的插件與巨集會比對字串）：既有代碼不改名、不改語意；新增停止路徑先歸進既有代碼。</remarks>
internal static class StopReasons
{
    /// <summary>宇宙工具這一階段的經驗都滿了，且開著「工具經驗滿了就停」（含已做到最終階段）。</summary>
    internal const string ToolXpFull = "tool_xp_full";
    /// <summary>「做完目前任務就停」生效（交件、放棄任務或手動模式之後）。</summary>
    internal const string StopAfterCurrent = "stop_after_current";
    /// <summary>使用者在 ICE 介面按停止或打 <c>/ice stop</c>。</summary>
    internal const string User = "user";
    /// <summary>別的插件或巨集經 IPC <c>Disable</c> 叫停。</summary>
    internal const string IpcDisable = "ipc_disable";
    /// <summary>達到使用者設的目標：等級、宇宙評分、月靈點、宇宙點上限，或標準任務全部金評。</summary>
    internal const string GoalReached = "goal_reached";
    /// <summary>這個職業在這個區域沒有可跑的任務（含連續重骰仍找不到）。</summary>
    internal const string NoMission = "no_mission";
    /// <summary>離開宇宙探索區（含被機甲行動傳送走）、換成 ICE 不支援的職業，或角色暫時不可用（登出、讀取中）。</summary>
    internal const string LeftZone = "left_zone";
    /// <summary>流程自己判定跑不下去：任務資料對不上、製作連續沒進展、未知的排程狀態。</summary>
    internal const string Error = "error";
    /// <summary>轉盤（WKSLottery）轉完。</summary>
    internal const string GambaDone = "gamba_done";

    /// <summary>
    /// 這個停止要不要連帶停協助員自動參加（整串）與自動施放：使用者停止、IPC Disable（含急停）、離區、出錯才停。
    /// ICE 自己停手（沒任務、工具經驗滿、達標、做完這個就停、轉盤轉完）不停；不認得的代碼一律停（寧可多停）。
    /// </summary>
    internal static bool StopsMechaChain(string stopReason)
        => stopReason is not (NoMission or ToolXpFull or GoalReached or StopAfterCurrent or GambaDone);

    /// <summary>ICE 停止連帶停協助員自動參加／自動施放時，聊天欄照實說明的原因（已在地化）；只有 IPC Disable 才是急停那條路。</summary>
    internal static string ChainStopText(string stopReason) => stopReason switch
    {
        User => "Stopped with ICE's stop button or /ice stop".Loc(),
        IpcDisable => "Stopped by another plugin or the emergency stop (ICE.Disable)".Loc(),
        NoMission => "ICE stopped by itself: no mission it can run here".Loc(),
        LeftZone => "ICE stopped by itself: left the zone, changed to an unsupported job, or the character was unavailable".Loc(),
        Error => "ICE stopped by itself: it could not continue (see the log)".Loc(),
        ToolXpFull => "ICE stopped by itself: tool XP is full".Loc(),
        GoalReached => "ICE stopped by itself: your goal was reached".Loc(),
        _ => "ICE stopped (??)".Loc(stopReason),
    };
}
