using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using ICE.Config;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace ICE.Utilities.GatheringHelper;

/// <summary>
/// 數量型任務（限量採集點／限時計分／採集指定數量）在高產II 加成為 +3 時，不放莫非王土II（與莫非王土），改以高產II 為主：
/// 莫非王土II 500 GP 換整點 +2，高產II 100 GP 換下一次 +3。
/// </summary>
/// <remarks>
/// 只在框架執行緒呼叫。設定關閉、緊急任務、算不出加成、或高產II 本身放不了（配置沒勾、次數用完、等級／解鎖不足）時一律回 false＝原本行為。
/// 判定在「莫非王土II 本來就要放」那一刻才做；log 每場每種結果一行。
/// </remarks>
internal static class BountifulYieldPriority
{
    private const string BountifulKey = "BountifulYieldII";
    private const uint GatheringBaseParam = 72;

    private static int[]? table;
    private static bool tableLoadFailed;
    private static Dictionary<uint, uint>? itemLevels;
    private static readonly HashSet<uint> multiLevelItems = new();
    private static readonly Dictionary<uint, uint> unlockLinks = new();
    private static readonly HashSet<int> loggedThisMission = new();

    /// <summary>接任務／換任務時由 <see cref="Mission_Settings.ResetSkillUse"/> 呼叫，下一場重新記一行。</summary>
    internal static void ResetMissionLog() => loggedThisMission.Clear();

    /// <returns>true＝這次不放 <paramref name="action"/>，讓後面的高產II 先放。</returns>
    internal static bool ShouldSkipYield(string action, int profileId, uint targetItemId)
    {
        if (!C.GatherPreferBountifulOnPlus3 || (action != "YieldII" && action != "YieldI"))
            return false;

        var missionId = CosmicHelper.CurrentLunarMission;
        if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var mission)
            || mission.Attributes.HasFlag(MissionAttributes.Critical))
            return false;
        var kind = GatherProfileKinds.Classify(mission.Attributes);
        if (kind is not (GatherProfileKind.Limited or GatherProfileKind.Timed or GatherProfileKind.GatherX))
            return false;
        if (!C.GatherProfiles.TryGetValue(profileId, out var profile))
            return false;

        var bonus = Evaluate(profile, targetItemId, out var eval);
        var skip = bonus == 3;
        if (loggedThisMission.Add(skip ? -1 : bonus))
        {
            var verdict = skip
                ? "本場不放莫非王土II／莫非王土，改以高產II 為主"
                : "維持原本的技能順序";
            var bonusText = bonus == BountifulBonusTable.Unknown ? "算不出" : $"+{bonus}";
            IceLogging.Info($"任務 {missionId}（{GatherProfileKinds.LogName(kind)}）高產II 加成 {bonusText}：{Describe(eval, targetItemId)}；{verdict}。",
                            "[高產II 優先]");
        }
        return skip;
    }

    private enum Basis
    {
        Computed,
        NotInProfile,
        MaxUseReached,
        CannotCast,
        UnlockUnknown,
        TableMissing,
        NoItemLevel,
        LevelNotInTable,
    }

    // 每幀都可能進來（滿耐久、莫非王土II 可放的那幾幀），字串只在要寫 log 時才組。
    private struct Evaluation
    {
        public Basis Basis;
        public uint Level;
        public int BaseGathering;
        public int Gathering;
        public int MaxUse;
        public int TableTop;
    }

    private static unsafe int Evaluate(GatherProfile profile, uint itemId, out Evaluation eval)
    {
        eval = default;
        if (!profile.GatherBuffs.Buffs.TryGetValue(BountifulKey, out var buff) || !buff.Enabled)
            return Fail(ref eval, Basis.NotInProfile);
        if (buff.MaxUse != -1 && Mission_Settings.SkillUseAmount[BountifulKey] >= buff.MaxUse)
        {
            eval.MaxUse = buff.MaxUse;
            return Fail(ref eval, Basis.MaxUseReached);
        }
        var actionInfo = GatheringUtil.GathActionDict[BountifulKey];
        if (Player.Level < actionInfo.RequiredLv || !actionInfo.ClassAction.TryGetValue(Player.JobId, out var classAction))
            return Fail(ref eval, Basis.CannotCast);
        if (IsUnlocked(classAction.ActionId) != true)
            return Fail(ref eval, Basis.UnlockUnknown);
        if (!TryGetTable(out var baseTable))
            return Fail(ref eval, Basis.TableMissing);
        if (itemId == 0 || !GetItemLevels().TryGetValue(itemId, out var level))
            return Fail(ref eval, Basis.NoItemLevel);

        eval.Level = level;
        eval.TableTop = baseTable.Length - 1;
        eval.BaseGathering = BountifulBonusTable.BaseGathering(baseTable, level);
        if (eval.BaseGathering <= 0)
            return Fail(ref eval, Basis.LevelNotInTable);

        eval.Basis = Basis.Computed;
        eval.Gathering = PlayerState.Instance()->Attributes[(int)GatheringBaseParam];
        return BountifulBonusTable.Bonus(eval.Gathering, eval.BaseGathering);
    }

    private static int Fail(ref Evaluation eval, Basis basis)
    {
        eval.Basis = basis;
        return BountifulBonusTable.Unknown;
    }

    private static string Describe(in Evaluation e, uint itemId)
    {
        var levelNote = multiLevelItems.Contains(itemId) ? "（此道具有多個採集等級，取最高）" : string.Empty;
        return e.Basis switch
        {
            Basis.NotInProfile => "採集配置沒勾高產II",
            Basis.MaxUseReached => $"高產II 已用滿本場上限 {e.MaxUse} 次",
            Basis.CannotCast => $"目前職業／等級放不了高產II（職業 {Player.JobId}、等級 {Player.Level}）",
            Basis.UnlockUnknown => "判斷不出高產II 是否已解鎖",
            Basis.TableMissing => "基準表載入失敗",
            Basis.NoItemLevel => $"道具 {itemId} 查不到採集等級",
            Basis.LevelNotInTable => $"道具 {itemId} 採集等級 {e.Level}{levelNote} 不在基準表內（表到 {e.TableTop}）",
            _ when e.Gathering <= 0 => $"獲得力讀不到（{e.Gathering}）",
            _ => $"獲得力 {e.Gathering}，道具 {itemId} 採集等級 {e.Level}{levelNote} 基準 {e.BaseGathering}"
                 + $"（+2 門檻 {e.BaseGathering * 9 / 10}、+3 門檻 {e.BaseGathering * 11 / 10}）",
        };
    }

    private static bool TryGetTable(out int[] result)
    {
        if (table == null && !tableLoadFailed)
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ICE.Resources.IlvConvertTable.csv");
                if (stream == null)
                {
                    tableLoadFailed = true;
                }
                else
                {
                    using var reader = new StreamReader(stream);
                    table = BountifulBonusTable.Parse(reader);
                }
            }
            catch (Exception ex)
            {
                tableLoadFailed = true;
                IceLogging.Info($"高產II 基準表載入失敗：{ex.Message}", "[高產II 優先]");
            }
        }
        result = table ?? [];
        return table != null && table.Length > 0;
    }

    // 同一道具有多列 GatheringItem（不同採集等級）時取最高等級：+3 判定只會偏保守。
    private static Dictionary<uint, uint> GetItemLevels()
    {
        if (itemLevels != null)
            return itemLevels;
        var map = new Dictionary<uint, uint>();
        foreach (var row in Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.GatheringItem>())
        {
            var item = row.Item.RowId;
            var level = row.GatheringItemLevel.RowId;
            if (item == 0 || level == 0)
                continue;
            if (map.TryGetValue(item, out var existing))
            {
                if (existing != level)
                    multiLevelItems.Add(item);
                if (existing >= level)
                    continue;
            }
            map[item] = level;
        }
        return itemLevels = map;
    }

    private static unsafe bool? IsUnlocked(uint actionId)
    {
        if (!unlockLinks.TryGetValue(actionId, out var link))
        {
            if (!Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(actionId, out var row))
                return null;
            link = row.UnlockLink.RowId;
            unlockLinks[actionId] = link;
        }
        if (link == 0)
            return true;
        if (GameFunctionGuard.Missing(UIState.MemberFunctionPointers.IsUnlockLinkUnlockedOrQuestCompleted is null,
                "UIState.IsUnlockLinkUnlockedOrQuestCompleted", "高產II 優先判斷不出解鎖，維持原本的技能順序。"))
            return null;
        return UIState.Instance()->IsUnlockLinkUnlockedOrQuestCompleted(link, 0);
    }
}
