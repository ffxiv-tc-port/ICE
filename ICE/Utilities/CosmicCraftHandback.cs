using Dalamud.Game.ClientState.Conditions;
using ICE.IPC;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Utilities;

// 本檔契約：ICE 停下時收回「ICE 自己送 CraftItem 讓 Artisan 進的耐力模式」。只在框架執行緒呼叫。
//  - 所有權：送出 CraftItem 起算，到 ICE 看到 Artisan 不忙為止；之後使用者自己開的耐力模式不碰。
//  - 正在作業中不關（Artisan 關了就不再按技能、這件素材白費），回到製作待機畫面才關。
//  - Artisan 沒載入或端點失敗＝SafeWrapper 回 default ⇒ 什麼都不做。

/// <summary>ICE 停止時把它交給 Artisan 的宇宙製作收回來。</summary>
internal static class CosmicCraftHandback
{
    private const string Prefix = "[Craft Handback]";
    private const long CheckIntervalMs = 250;
    // Artisan 收到 CraftItem 後要先選配方才開耐力模式；這段期間的「不忙」不算做完。
    private const long SendGraceMs = 3_000;
    // ICE 停了、Artisan 還忙但耐力模式一直沒開：Artisan 選配方的上限是 15 秒，這裡給到兩分鐘就放手。
    private const long NotStartedGiveUpMs = 120_000;

    private static bool owned;
    private static long sentAt;
    private static long idleSince;
    private static long nextCheck;
    private static bool waitNoticeSent;

    /// <summary>排程送製作指令的唯一出口：記下所有權再呼叫 Artisan。</summary>
    internal static void SendCraft(ushort recipeId, int amount)
    {
        owned = true;
        sentAt = Environment.TickCount64;
        idleSince = 0;
        waitNoticeSent = false;
        P.Artisan.CraftItem(recipeId, amount);
    }

    internal static void Tick()
    {
        if (!owned)
            return;
        var now = Environment.TickCount64;
        if (now < nextCheck)
            return;
        nextCheck = now + CheckIntervalMs;

        if (SchedulerMain.State != IceState.Idle)
        {
            idleSince = 0;
            waitNoticeSent = false;
            if (now - sentAt >= SendGraceMs && !P.Artisan.IsBusy())
                owned = false;
            return;
        }

        if (idleSince == 0)
            idleSince = now;

        if (now - sentAt >= SendGraceMs && !P.Artisan.IsBusy())
        {
            owned = false;
            return;
        }

        if (!P.Artisan.GetEnduranceStatus())
        {
            if (now - idleSince >= NotStartedGiveUpMs)
            {
                owned = false;
                IceLogging.Info($"ICE 已停止 {NotStartedGiveUpMs / 1000} 秒，Artisan 仍忙但耐力模式一直沒開：不再等，不動 Artisan。", Prefix);
            }
            return;
        }

        if (InSynthesis())
        {
            if (!waitNoticeSent)
            {
                waitNoticeSent = true;
                IceLogging.Info("ICE 已停止；Artisan 正在製作 ICE 交給它的宇宙製作，等這一件做完再關耐力模式。", Prefix);
                IceLogging.ChatInfo("ICE stopped: Artisan finishes the current craft, then the cosmic craft ICE handed it (Endurance mode) is turned off.".Loc(), "[I.C.E.]");
            }
            return;
        }

        owned = false;
        P.Artisan.SetEnduranceStatus(false);
        IceLogging.Info($"ICE 已停止：關掉 ICE 交給 Artisan 的耐力模式（停止後 {(now - idleSince) / 1000.0:F1} 秒；{(waitNoticeSent ? "等過一件製作" : "沒有製作中")}）。", Prefix);
        if (!waitNoticeSent)
            IceLogging.ChatInfo("ICE stopped, so the cosmic craft it handed to Artisan (Endurance mode) was turned off.".Loc(), "[I.C.E.]");
    }

    /// <summary>作業中（不是製作待機畫面）：PreparingToCraft＝待機畫面；ExecutingCraftingAction 涵蓋剛按下開始製作那一刻。</summary>
    private static bool InSynthesis()
        => Svc.Condition[ConditionFlag.ExecutingCraftingAction]
           || (Svc.Condition[ConditionFlag.Crafting] && !Svc.Condition[ConditionFlag.PreparingToCraft]);
}
