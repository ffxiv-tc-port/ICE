using Dalamud.Plugin.Ipc.Exceptions;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>
/// 高難+ 兩輪製作任務（中間素材→成品，做兩輪）：第一件成品做完後，依目前評價算出第二件成品拿金星需要的最低品質%
/// （<see cref="FinalQualityTargetRules"/>），經 Artisan IPC <c>Artisan.SetTemporaryQualityTarget</c> 送過去；任務結束用
/// <c>Artisan.ClearTemporaryRecipeSettings</c> 還原。
/// 契約：任何失敗（舊版 Artisan、讀不到評價、任務形狀不符）都是「第二件照舊追滿品質」，不擋製作。只在框架執行緒呼叫。
/// </summary>
internal static class FinalQualityTarget
{
    private const string Handle = "[Final Quality Target]";

    // 這一輪算過的結果（任務、配方、要送的值）；沒變就不再送、不再印。
    private static uint decidedMission;
    private static uint decidedRecipe;
    private static int decidedPercent = -1;

    // Artisan 收下非 0 目標的配方；0＝身上沒有要還原的東西。
    private static uint activeMission;
    private static uint activeRecipe;

    private static bool notifiedUnsupported;

    /// <summary>每次檢查製作評價時呼叫（Task_CheckScore.Crafts）；冪等，只有結果改變才送 IPC。</summary>
    internal static void Update(uint missionId, CosmicHelper.CosmicInfo mission, uint? currentScore, string handle)
    {
        if (!Applies(mission) || currentScore is not { } score || !PlayerHelper.InventoryReadable())
            return;

        var main = mission.Crafts_Main.First();
        var pre = mission.Crafts_Pre.First();
        // 只處理「第一件成品已經做完、第二件還沒做」。
        if (!PlayerHelper.GetItemCount(main.Value.ItemId, out var mainHeld) || mainHeld != 1)
            return;
        PlayerHelper.GetItemCount(pre.Value.ItemId, out var preHeld);
        var prePerMain = main.Value.RequiredItems.TryGetValue(pre.Value.ItemId, out var per) && per > 0 ? per : 1;
        var intermediatePending = preHeld < prePerMain;
        // 沒有材料做第二輪（例：只有一輪的任務）就沒有第二件成品。
        if (intermediatePending && !HasMaterialsFor(pre.Value))
            return;

        var recipeId = (uint)main.Key;
        var need = FinalQualityTargetRules.MinQualityPercent(score, mission.GoldScore, intermediatePending);
        var send = FinalQualityTargetRules.TargetToSend(need);
        if (decidedMission == missionId && decidedRecipe == recipeId && decidedPercent == send)
            return;
        decidedMission = missionId;
        decidedRecipe = recipeId;
        decidedPercent = send;

        var why = $"任務 {missionId} 目前評價 {score}（金星 {mission.GoldScore}），第二個中間素材{(intermediatePending ? "還沒做（照成功 +" + FinalQualityTargetRules.IntermediateScore + " 算）" : "已完成")}，"
                + (need switch
                {
                    0 => "不需要第二件成品",
                    -1 => "第二件成品做到 100% 也追不上金星",
                    _ => $"第二件成品需要品質 ≥{need}%",
                });

        var alreadySent = activeMission == missionId && activeRecipe == recipeId;
        if (send == 0 && !alreadySent)
        {
            IceLogging.Info($"{why}；不送目標，第二件照舊追滿品質。", handle);
            return;
        }

        if (!TrySend(recipeId, send))
        {
            IceLogging.Info($"{why}；Artisan 沒有接受目標（多半是舊版，沒有 Artisan.SetTemporaryQualityTarget），第二件照舊追滿品質。", handle);
            if (!notifiedUnsupported)
            {
                notifiedUnsupported = true;
                IceLogging.ChatInfo("Artisan 沒有接受第二件成品的品質目標（多半是舊版），第二件照舊追滿品質。", "[ICE]");
            }
            return;
        }

        if (send == 0)
        {
            activeMission = 0;
            activeRecipe = 0;
            IceLogging.Info($"{why}；已清除配方 {recipeId} 的品質目標，第二件照舊追滿品質。", handle);
        }
        else
        {
            activeMission = missionId;
            activeRecipe = recipeId;
            IceLogging.Info($"{why}；已送出配方 {recipeId} 的品質目標 ≥{send}%。", handle);
        }
    }

    /// <summary>每幀呼叫：任務結束／更換（含遊戲端取消、離開宇宙探索區）就還原。身上沒有目標時第一行就回去。</summary>
    internal static void SyncMission()
    {
        if (activeRecipe == 0)
            return;
        if (CosmicHelper.CurrentLunarMission == activeMission)
            return;
        ClearAll("任務已結束或已更換");
    }

    /// <summary>把 Artisan 那邊的目標還原。重複呼叫是安全的；Artisan 已卸載時它的目標本來就跟著消失。</summary>
    internal static void ClearAll(string reason)
    {
        decidedMission = 0;
        decidedRecipe = 0;
        decidedPercent = -1;
        if (activeRecipe == 0)
            return;
        var recipeId = activeRecipe;
        activeMission = 0;
        activeRecipe = 0;
        try
        {
            P?.Artisan?.ClearTemporaryRecipeSettings(recipeId);
        }
        catch (IpcNotReadyError)
        {
        }
        catch (Exception e)
        {
            IceLogging.Error($"還原配方 {recipeId} 的品質目標時發生例外：{e.Message}", Handle);
            return;
        }
        IceLogging.Info($"已還原配方 {recipeId} 的品質目標（{reason}）。", Handle);
    }

    // 只套在研究過的形狀：高難+、評價型、一道成品＋一道中間素材、交一件。
    private static bool Applies(CosmicHelper.CosmicInfo mission)
        => mission.Rank == CraftGoldCap.HardPlusRank && !mission.Attributes.HasFlag(MissionAttributes.Critical) && !mission.IsTimeGraded
           && mission.GoldScore > 0 && mission.Crafts_Main.Count == 1 && mission.Crafts_Pre.Count == 1
           && mission.Crafts_Main.First().Value.RequiredAmount == 1;

    private static bool HasMaterialsFor(CosmicHelper.CraftingInfo craft)
    {
        var any = false;
        foreach (var material in craft.RequiredItems)
        {
            if (material.Key == 0 || material.Value <= 0)
                continue;
            any = true;
            PlayerHelper.GetItemCount(material.Key, out var held);
            if (held < material.Value)
                return false;
        }
        return any;
    }

    // SafeWrapper.AnyException：舊版 Artisan 沒有這個端點時回 default（false）；委派本身為 null 時會擲，一併當成 false。
    private static bool TrySend(uint recipeId, int percent)
    {
        try
        {
            return P?.Artisan?.SetTemporaryQualityTarget(recipeId, percent) == true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
