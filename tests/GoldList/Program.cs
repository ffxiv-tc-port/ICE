using ICE.Enums;
using ICE.Utilities.Cosmic_Helper;
using static ICE.Utilities.Cosmic_Helper.GoldListRules;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

// 這一輪用哪個池：開關關＝平常；開著＝清單，除非上一輪要求退回（只退一輪）。
Check(SourceForRound(false, false) == PoolSource.Normal, "off -> normal");
Check(SourceForRound(false, true) == PoolSource.Normal, "off + pending fallback -> normal");
Check(SourceForRound(true, false) == PoolSource.List, "on -> list");
Check(SourceForRound(true, true) == PoolSource.Normal, "on + pending fallback -> normal for this round");

// 清單輪只看在不在清單上：停用中的清單任務（例：被取得金星後停用的 158）要進池，勾選但不在清單的不進。
Check(PassesSelection(PoolSource.List, inList: true, enabled: false, relicMode: false, relicOnlyEnabled: false), "list: disabled but listed is taken");
Check(!PassesSelection(PoolSource.List, inList: false, enabled: true, relicMode: false, relicOnlyEnabled: false), "list: enabled but not listed is not taken");
Check(!PassesSelection(PoolSource.List, inList: false, enabled: true, relicMode: true, relicOnlyEnabled: false), "list: relic mode does not widen the pool");

// 平常輪逐字等於原本的判斷：標準模式要勾選；宇宙工具經驗模式只有「僅限已勾選」開著才要勾選。
foreach (var inList in new[] { false, true })
{
    Check(PassesSelection(PoolSource.Normal, inList, enabled: true, relicMode: false, relicOnlyEnabled: false), "normal standard: enabled");
    Check(!PassesSelection(PoolSource.Normal, inList, enabled: false, relicMode: false, relicOnlyEnabled: false), "normal standard: disabled skipped even if listed");
    Check(PassesSelection(PoolSource.Normal, inList, enabled: false, relicMode: true, relicOnlyEnabled: false), "normal relic: disabled allowed");
    Check(!PassesSelection(PoolSource.Normal, inList, enabled: false, relicMode: true, relicOnlyEnabled: true), "normal relic only-enabled: disabled skipped");
    Check(PassesSelection(PoolSource.Normal, inList, enabled: true, relicMode: true, relicOnlyEnabled: true), "normal relic only-enabled: enabled allowed");
}

// 接不到時的下一步。
Check(OnNothingTaken(GoldListNoneAction.Wait, 0, false) == NothingTaken.Stop, "wait + empty pool -> stop");
Check(OnNothingTaken(GoldListNoneAction.Wait, 3, true) == NothingTaken.Reroll, "wait + standard in pool -> reroll");
Check(OnNothingTaken(GoldListNoneAction.Wait, 2, false) == NothingTaken.Wait, "wait + only special in pool -> wait");
Check(OnNothingTaken(GoldListNoneAction.FallBackToNormal, 0, false) == NothingTaken.FallBack, "fallback + empty -> fallback");
Check(OnNothingTaken(GoldListNoneAction.FallBackToNormal, 3, true) == NothingTaken.FallBack, "fallback + standard -> fallback, no reroll");
Check(default(GoldListNoneAction) == GoldListNoneAction.Wait, "enum default must be Wait");

// 換職業：清單輪有清單任務就換（已金星也算）；平常輪照舊看未金星，讀不到金星才看可接數。
Check(JobWorthSwitching(PoolSource.List, viable: 2, ungolded: 0, goldKnown: true), "list: golded list missions still worth switching");
Check(!JobWorthSwitching(PoolSource.List, viable: 0, ungolded: 0, goldKnown: true), "list: nothing listed -> no");
Check(!JobWorthSwitching(PoolSource.Normal, viable: 2, ungolded: 0, goldKnown: true), "normal: all golded -> no");
Check(JobWorthSwitching(PoolSource.Normal, viable: 2, ungolded: 1, goldKnown: true), "normal: ungolded -> yes");
Check(JobWorthSwitching(PoolSource.Normal, viable: 2, ungolded: 0, goldKnown: false), "normal: gold unknown -> viable decides");

// 拿到金星移出清單：三個條件都要成立。
Check(ShouldRemoveOnGold(true, true, true), "remove when opted, listed, gold");
Check(!ShouldRemoveOnGold(false, true, true), "default off keeps it");
Check(!ShouldRemoveOnGold(true, false, true), "not listed -> nothing");
Check(!ShouldRemoveOnGold(true, true, false), "not gold -> keep");

// 帶入從沒金過：跑過、有金星門檻、遊戲說沒金、不重複，依編號排序。
var golded = new HashSet<uint> { 487, 493 };
var candidates = new[]
{
    new Candidate(180, 2, true),   // 跑過、沒金 -> 要
    new Candidate(158, 1, true),   // 只有失敗紀錄也算跑過 -> 要
    new Candidate(487, 17, true),  // 已金 -> 不要
    new Candidate(585, 0, true),   // 沒跑過 -> 不要
    new Candidate(391, 7, true),   // ICE 紀錄 0 金，但遊戲旗標說已金 -> 不要
    new Candidate(900, 3, false),  // 緊急任務沒有金星 -> 不要
    new Candidate(1001, 1, true),  // 已在清單 -> 不重複
};
golded.Add(391);
var suggested = SuggestNeverGolded(candidates, golded.Contains, new List<uint> { 1001 });
Check(suggested.SequenceEqual(new uint[] { 158, 180 }), $"suggest never golded: got {string.Join(",", suggested)}");
Check(SuggestNeverGolded([], _ => false, new List<uint>()).Count == 0, "no candidates -> empty");

// 提示只在情況改變時出現一次，重置後同一情況會再提示。
var ep = new Episode();
Check(ep.Enter(Episode.Kind.FellBack), "first fallback announces");
Check(!ep.Enter(Episode.Kind.FellBack), "repeat fallback is quiet");
Check(ep.Enter(Episode.Kind.Waiting), "switching to waiting announces");
ep.Reset();
Check(ep.Last == Episode.Kind.None, "reset clears");
Check(ep.Enter(Episode.Kind.Waiting), "after reset announces again");

Console.WriteLine($"GoldListRules: {checks} checks passed");
