using static ICE.Utilities.Cosmic_Helper.FinalQualityTargetRules;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

// 每件成品的評價（品質% 取整）。
foreach (var (q, s) in new[] { (0, 0), (59, 0), (60, 100), (69, 100), (70, 300), (89, 300), (90, 700), (93, 790), (94, 820), (97, 910), (98, 940), (99, 970), (100, 1000) })
    Check(ItemScore(q) == s, $"ItemScore({q}) = {ItemScore(q)}, expected {s}");

// 研究文件 §1 的表：金星 1080、第一個中間素材 +80。q1 = 第一件成品品質%，-1 = 第一件沒做完（評價只有中間素材的 80）。
const long Gold = 1080;
static int Expected(int q1) => q1 switch
{
    100 => 0,           // 一輪就金
    >= 98 => 0,         // 不需要第二件（只要第二個中間素材成功）
    >= 94 => 60,
    >= 90 => 70,
    >= 70 => 90,
    >= 60 => 94,
    _ => 98,            // <60 或沒做完
};

for (var q1 = -1; q1 <= 100; ++q1)
{
    var afterFinal1 = IntermediateScore + (q1 < 0 ? 0 : ItemScore(q1));
    // 第一件做完、第二個中間素材還沒做：照它成功算。
    Check(MinQualityPercent(afterFinal1, Gold, intermediatePending: true) == Expected(q1),
          $"q1={q1} pending: got {MinQualityPercent(afterFinal1, Gold, true)}, expected {Expected(q1)}");
    // 第二個中間素材已經成功（評價已含 +80）：答案相同。
    Check(MinQualityPercent(afterFinal1 + IntermediateScore, Gold, intermediatePending: false) == Expected(q1),
          $"q1={q1} done: got {MinQualityPercent(afterFinal1 + IntermediateScore, Gold, false)}, expected {Expected(q1)}");
}

// 剛好達標的邊界：需要 700 → 90；需要 701 → 91。
Check(MinQualityPercent(Gold - 700, Gold, false) == 90, "need 700 -> 90");
Check(MinQualityPercent(Gold - 701, Gold, false) == 91, "need 701 -> 91");
Check(MinQualityPercent(Gold - 1000, Gold, false) == 100, "need 1000 -> 100");
Check(MinQualityPercent(Gold - 1001, Gold, false) == -1, "need 1001 -> unreachable");
Check(MinQualityPercent(Gold, Gold, false) == 0, "already gold -> not needed");

// 要送給 Artisan 的值：只送 1～99。
Check(TargetToSend(0) == 0, "not needed -> nothing");
Check(TargetToSend(-1) == 0, "unreachable -> nothing");
Check(TargetToSend(100) == 0, "100 -> same as full quality, nothing");
foreach (var q in new[] { 60, 70, 90, 94, 98 })
    Check(TargetToSend(q) == q, $"send {q}");

Console.WriteLine($"FinalQualityTargetRules: {checks} checks passed");
