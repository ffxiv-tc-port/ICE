using ECommons.GameHelpers;
using ECommons.UIHelpers.AddonMasterImplementations;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using System.Text;

namespace ICE.Utilities.GatheringHelper;

/// <summary>
/// 收藏品採集視窗每開一次（一個採集點）記一行 Information：三段門檻、進點時的提煉／大膽／慎重威力、
/// 每一步送出的動作與送出前後的收藏價值／耐久、收下時的價值。之後要決定收藏品循環的目標段才有資料。
/// </summary>
/// <remarks>
/// 只在框架執行緒呼叫。<see cref="Observe"/> 每幀都會被叫：狀態沒變時只做整數比較、不配置字串。
/// 「每一步」以送出的動作為準，結果是下一次看到收藏價值或耐久變化時的值；看不到變化就記「無變化」。
/// AtkValue 讀錯時 ECommons 回 0，這裡照實記 0，不據此做任何決定。
/// </remarks>
internal static class CollectableGatherDiag
{
    private const int MaxSteps = 32;

    private static bool active;
    private static uint missionId;
    private static uint itemId;
    private static int startGp;
    private static int rotation;
    private static uint minQ, midQ, highQ, maxDur;
    private static int startScour, startBrazenMin, startBrazenMax, startMeticulous;
    private static int scour, brazenMin, brazenMax, meticulous;
    private static int lastQ;
    private static uint lastD;
    private static int droppedSteps;
    private static readonly List<string> steps = new();
    private static readonly List<int> collected = new();

    private static string? pendingName;
    private static int pendingQ;
    private static uint pendingD;

    internal static void Observe(AddonMaster.GatheringMasterpiece addon, uint missionId, int quality, uint durability)
    {
        if (!active || CollectableGatherDiag.missionId != missionId)
        {
            Flush();
            active = true;
            CollectableGatherDiag.missionId = missionId;
            itemId = addon.ItemID;
            startGp = PlayerHelper.GetGp();
            rotation = Mission_Settings.SelectedRotation;
            minQ = addon.MinCollectability;
            midQ = addon.MidCollectability;
            highQ = addon.HighCollectability;
            maxDur = addon.TotalIntegrity;
            ReadPowers(addon);
            startScour = scour;
            startBrazenMin = brazenMin;
            startBrazenMax = brazenMax;
            startMeticulous = meticulous;
            lastQ = quality;
            lastD = durability;
            droppedSteps = 0;
            steps.Clear();
            collected.Clear();
            pendingName = null;
            return;
        }

        ReadPowers(addon);
        // 剛開窗那幾幀 AtkValue 可能還沒填（讀到 0），補讀到有值為止。
        if (highQ == 0 || maxDur == 0 || itemId == 0)
        {
            itemId = addon.ItemID;
            minQ = addon.MinCollectability;
            midQ = addon.MidCollectability;
            highQ = addon.HighCollectability;
            maxDur = addon.TotalIntegrity;
        }
        if (startScour == 0 && startMeticulous == 0)
        {
            startScour = scour;
            startBrazenMin = brazenMin;
            startBrazenMax = brazenMax;
            startMeticulous = meticulous;
        }
        if (quality == lastQ && durability == lastD)
            return;

        if (pendingName != null)
            AddStep($"{pendingName}：{pendingQ}/{pendingD}→{quality}/{durability}");
        pendingName = null;
        lastQ = quality;
        lastD = durability;
    }

    /// <param name="key"><c>GathCollectableActions</c>／<c>GathCollectableBuffs</c> 的鍵，或 <c>"CollectorsHigh"</c>。</param>
    internal static void Record(string key, bool accepted)
    {
        if (!active || !accepted)
            return;
        var name = Describe(key);
        // 同一個動作在結果出來前重送（節流 100 ms）只算一次。
        if (pendingName == name)
            return;
        if (pendingName != null)
            AddStep($"{pendingName}：{pendingQ}/{pendingD}→無變化");
        pendingName = name;
        pendingQ = lastQ;
        pendingD = lastD;
        if (key == "Collect")
            collected.Add(lastQ);
    }

    internal static void Flush()
    {
        if (!active)
            return;
        active = false;
        if (pendingName != null)
            AddStep($"{pendingName}：{pendingQ}/{pendingD}→（視窗已關）");
        pendingName = null;

        var sb = new StringBuilder();
        sb.Append($"任務 {missionId} 道具 {itemId}：門檻 {minQ}/{midQ}/{highQ}、耐久上限 {maxDur}、進點 GP {startGp}、")
          .Append($"循環 {(rotation == 1 ? "有 GP" : "無 GP")}；進點威力 提煉 {startScour}、大膽提煉 {startBrazenMin}～{startBrazenMax}、慎重提煉 {startMeticulous}；")
          .Append("步驟（價值/耐久）：").Append(steps.Count == 0 ? "無" : string.Join("、", steps));
        if (droppedSteps > 0)
            sb.Append($"（另有 {droppedSteps} 步未列出）");
        sb.Append("；收下時價值：").Append(collected.Count == 0 ? "沒有收下" : string.Join("、", collected));
        IceLogging.Info(sb.ToString(), "[收藏品採集診斷]");
        steps.Clear();
        collected.Clear();
    }

    private static void ReadPowers(AddonMaster.GatheringMasterpiece addon)
    {
        scour = addon.ScourPower;
        brazenMin = addon.BrazenPowerMin;
        brazenMax = addon.BrazenPowerMax;
        meticulous = addon.MeticulousPower;
    }

    private static void AddStep(string step)
    {
        if (steps.Count >= MaxSteps)
        {
            droppedSteps++;
            return;
        }
        steps.Add(step);
    }

    // 提煉類動作附上送出當下畫面上的威力（集中檢查等增益會改它）。
    private static string Describe(string key) => key switch
    {
        "Scour" => $"提煉(威力 {scour})",
        "Brazen" => $"大膽提煉(威力 {brazenMin}～{brazenMax})",
        "Meticulous" => $"慎重提煉(威力 {meticulous})",
        "Collect" => "收下",
        "Scrutiny" => "集中檢查",
        "CollectorsHigh" => "極致強化洞察",
        "BonusIntegrityChance" => "理智同興",
        "BonusIntegrity" => Player.JobId == 17 ? "農夫之智" : "石工之理",
        _ => key,
    };
}

/// <summary>
/// 精選每完成一件記一行 Information：精選的收藏品、剩餘數變化、任務道具各增加多少、花了多久。
/// </summary>
/// <remarks>
/// 只在框架執行緒呼叫；一件一行。快照在按下精選前拍，結果在精選狀態（Occupied39）結束當下讀。
/// 產出若不是任務要求的道具就數不到，log 會照實寫「沒看到任務道具增加」。
/// </remarks>
internal static class ReductionDiag
{
    private static bool armed;
    private static uint missionId;
    private static uint collectableId;
    private static int collectableBefore;
    private static long armedAt;
    private static readonly Dictionary<uint, int> before = new();

    internal static void Arm(uint missionId, uint collectableId, IEnumerable<uint> outputIds)
    {
        ReductionDiag.missionId = missionId;
        ReductionDiag.collectableId = collectableId;
        PlayerHelper.GetItemCount(collectableId, out collectableBefore);
        before.Clear();
        foreach (var id in outputIds)
        {
            if (id != 0 && PlayerHelper.GetItemCount(id, out var count))
                before[id] = count;
        }
        armedAt = Environment.TickCount64;
        armed = true;
    }

    internal static void Complete()
    {
        if (!armed)
            return;
        armed = false;

        PlayerHelper.GetItemCount(collectableId, out var collectableAfter);
        int total = 0;
        var parts = new List<string>();
        foreach (var (id, count) in before)
        {
            if (!PlayerHelper.GetItemCount(id, out var now) || now == count)
                continue;
            total += now - count;
            parts.Add($"{id}×{now - count}");
        }
        var output = parts.Count == 0 ? "沒看到任務道具增加" : $"{total} 個（{string.Join("、", parts)}）";
        IceLogging.Info($"任務 {missionId} 精選收藏品 {collectableId}（持有 {collectableBefore}→{collectableAfter}）：產出 {output}；"
                        + $"從按下到結束 {Environment.TickCount64 - armedAt} ms", "[精選診斷]");
        before.Clear();
    }
}
