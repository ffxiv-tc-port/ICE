using System;
using System.Collections.Generic;
using System.Linq;
using ICE.Enums;

namespace ICE.Utilities.Cosmic_Helper;

/// <summary>補金星清單：選任務時的判斷。</summary>
/// <remarks>本檔刻意不引用 Dalamud／遊戲／設定型別：單元測試（tests/GoldList）直接連結這個檔編譯。</remarks>
internal static class GoldListRules
{
    internal enum PoolSource { Normal, List }

    /// <summary>這一輪找任務用哪一個候選池。上一輪清單接不到、設定是退回時，這一輪用平常的。</summary>
    internal static PoolSource SourceForRound(bool listOnly, bool fallbackPending)
        => listOnly && !fallbackPending ? PoolSource.List : PoolSource.Normal;

    /// <summary>
    /// 任務能不能進這一輪的候選池（職業、區域、ICE 跑不跑得動另外判）。
    /// 清單輪只看在不在清單上，不看一般設定的勾選：被「取得金星後停用」關掉的任務也要能重跑。
    /// </summary>
    internal static bool PassesSelection(PoolSource source, bool inList, bool enabled, bool relicMode, bool relicOnlyEnabled)
    {
        if (source == PoolSource.List)
            return inList;
        if (relicMode)
            return enabled || !relicOnlyEnabled;
        return enabled;
    }

    internal enum NothingTaken { Reroll, Wait, FallBack, Stop }

    /// <summary>清單輪沒接到任務時的下一步。</summary>
    /// <param name="poolCount">這一輪清單候選池（目前職業＋目前星球）的任務數。</param>
    /// <param name="poolHasStandard">候選池裡有沒有一般（A～D 級）任務：有才重骰得到。</param>
    internal static NothingTaken OnNothingTaken(GoldListNoneAction action, int poolCount, bool poolHasStandard)
    {
        if (action == GoldListNoneAction.FallBackToNormal)
            return NothingTaken.FallBack;
        if (poolCount == 0)
            return NothingTaken.Stop;
        return poolHasStandard ? NothingTaken.Reroll : NothingTaken.Wait;
    }

    /// <summary>
    /// 自動換職業時，這個職業值不值得換過去。清單輪只要有清單上的任務就算（清單本來就可以放已金星的任務），
    /// 平常輪照舊要有未金星的（讀不到金星狀態才退回「有任務」）。
    /// </summary>
    internal static bool JobWorthSwitching(PoolSource source, int viable, int ungolded, bool goldKnown)
        => source == PoolSource.List ? viable > 0 : (goldKnown ? ungolded : viable) > 0;

    internal static bool ShouldRemoveOnGold(bool removeOption, bool inList, bool isGold)
        => removeOption && inList && isGold;

    /// <param name="Attempts">交件＋失敗次數（ICE 自己的累計紀錄）。</param>
    /// <param name="HasGoldTier">false＝沒有銀／金門檻（緊急任務），拿不到金星。</param>
    internal readonly record struct Candidate(uint Id, int Attempts, bool HasGoldTier);

    /// <summary>
    /// 「帶入從沒金過的任務」：跑過至少一次、有金星門檻、遊戲說還沒金星、還不在清單上的，依編號排序。
    /// 金星狀態只信遊戲的旗標：ICE 的累計紀錄在舊版有誤記（時間型任務曾一律記銅星）。
    /// </summary>
    internal static List<uint> SuggestNeverGolded(IEnumerable<Candidate> candidates, Func<uint, bool> isGolded, IReadOnlyCollection<uint> existing)
    {
        var have = existing as ISet<uint> ?? existing.ToHashSet();
        return candidates
            .Where(c => c.Attempts > 0 && c.HasGoldTier && !have.Contains(c.Id) && !isGolded(c.Id))
            .Select(c => c.Id)
            .Distinct()
            .Order()
            .ToList();
    }

    /// <summary>「清單接不到」的提示狀態：同一種情況只提示一次，接到清單上的任務或重新開始才重置。</summary>
    internal sealed class Episode
    {
        internal enum Kind { None, Waiting, FellBack }

        internal Kind Last { get; private set; }

        /// <summary>回 true＝這是新的情況，要提示。</summary>
        internal bool Enter(Kind kind)
        {
            if (Last == kind)
                return false;
            Last = kind;
            return true;
        }

        internal void Reset() => Last = Kind.None;
    }
}
