using ICE.Utilities.Cosmic_Helper;
using static ICE.Utilities.Cosmic_Helper.RelicXpRate;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}
bool Near(float a, float b) => Math.Abs(a - b) < 1e-3f;

// 呼叫端的急迫度公式：1 − 目前／需要量；需要量 0 時為 0。
Dictionary<int, float> UrgenciesOf(Dictionary<int, (int Current, int Needed)> bars)
    => bars.ToDictionary(b => b.Key, b => b.Value.Needed > 0 ? 1f - (float)b.Value.Current / b.Value.Needed : 0f);

// 改動前的分數：Σ 急迫度 × 原獎勵量，只加正的貢獻。
float OldScore(Dictionary<int, float> rewards, Dictionary<int, float> urgencies)
{
    float s = 0f;
    foreach (var (type, reward) in rewards)
        if (urgencies.TryGetValue(type, out var u) && u * reward > 0)
            s += u * reward;
    return s;
}

// 夾量：只缺 100、給 800 ⇒ 算 100。
Check(CappedReward(800, 900, 1000) == 100, "needs 100, gives 800 -> 100");
Check(CappedReward(50, 900, 1000) == 50, "reward below remaining is unchanged");
Check(CappedReward(100, 900, 1000) == 100, "reward equal to remaining is unchanged");

// 全滿／超過／需要量 0 ⇒ 不夾，照原值。
Check(CappedReward(800, 1000, 1000) == 800, "full -> no cap");
Check(CappedReward(800, 1200, 1000) == 800, "over -> no cap");
Check(CappedReward(800, 0, 0) == 800, "needed 0 -> no cap");
Check(CappedReward(800, int.MinValue, int.MaxValue) == 800, "no overflow on extreme bars");

// 夾量讓「快滿那類給很多」不再勝過「真正缺的那類給剛好」。
var bars = new Dictionary<int, (int Current, int Needed)> { [1] = (400, 500), [2] = (300, 500) };
var urg = UrgenciesOf(bars);
var overshoot = new Dictionary<int, float> { [1] = 800 };
var topsOff = new Dictionary<int, float> { [2] = 200 };
var a = Score(overshoot, urg, bars, out var aRaw);
var b = Score(topsOff, urg, bars, out var bRaw);
Check(Near(aRaw, 160) && Near(a, 20), $"overshoot: raw {aRaw}, capped {a}");
Check(Near(bRaw, 80) && Near(b, 80), $"tops off: raw {bRaw}, capped {b}");
Check(aRaw > bRaw && b > a, "ranking flips to the mission that fills the needed type");

// 多類加總：每類各自夾，沒有急迫度的類別不計。
var multi = new Dictionary<int, float> { [1] = 800, [2] = 150, [3] = 999 };
var m = Score(multi, urg, bars, out var mRaw);
Check(Near(m, 0.2f * 100 + 0.4f * 150), $"multi capped sum: {m}");
Check(Near(mRaw, 0.2f * 800 + 0.4f * 150), $"multi raw sum: {mRaw}");

// bars 缺某類 ⇒ 那類不夾（舊行為）。
var noBar = Score(overshoot, urg, new Dictionary<int, (int Current, int Needed)>(), out var noBarRaw);
Check(Near(noBar, 160) && Near(noBarRaw, 160), "missing bar -> uncapped");

// 全滿：急迫度 0，分數與改動前一樣是 0，不夾也不出現負數。
var fullBars = new Dictionary<int, (int Current, int Needed)> { [1] = (500, 500), [2] = (500, 500) };
var fullUrg = UrgenciesOf(fullBars);
var full = Score(multi, fullUrg, fullBars, out var fullRaw);
Check(full == 0 && fullRaw == 0 && OldScore(multi, fullUrg) == 0, "all full -> same 0 as before");

// 超過需要量（急迫度為負）：負貢獻照舊不加。
var overBars = new Dictionary<int, (int Current, int Needed)> { [1] = (600, 500), [2] = (250, 500) };
var overUrg = UrgenciesOf(overBars);
var over = Score(multi, overUrg, overBars, out _);
Check(Near(over, 0.5f * 150) && Near(over, OldScore(multi, overUrg)), $"negative urgency skipped: {over}");

// 不觸發夾量時與改動前逐位元相同 ⇒ 排名與同分時的先後不變；觸發時分數只會變小。
var rng = new Random(1203);
var bigBars = new Dictionary<int, (int Current, int Needed)>();
for (int t = 1; t <= 5; t++)
{
    var needed = rng.Next(1, 20000);
    bigBars[t] = (rng.Next(0, needed), needed);
}
var bigUrg = UrgenciesOf(bigBars);
var unbound = new List<(int Id, float Old, float New)>();
for (int id = 0; id < 500; id++)
{
    var rewards = new Dictionary<int, float>();
    foreach (var t in Enumerable.Range(1, 5).OrderBy(_ => rng.Next()).Take(rng.Next(1, 4)))
        rewards[t] = rng.Next(0, 2) == 0 ? rng.Next(1, 40000) : rng.Next(1, bigBars[t].Needed - bigBars[t].Current + 1);
    var newScore = Score(rewards, bigUrg, bigBars, out var raw);
    var old = OldScore(rewards, bigUrg);
    Check(raw == old, $"uncapped equals old formula for mission {id}");
    Check(newScore <= raw, $"capping never raises the score for mission {id}");
    var binds = rewards.Any(r => r.Value > bigBars[r.Key].Needed - bigBars[r.Key].Current);
    if (!binds)
    {
        Check(newScore == old, $"no cap binds -> bitwise same score for mission {id}");
        unbound.Add((id, old, newScore));
    }
}
Check(unbound.Count > 20, $"enough unbound samples: {unbound.Count}");
// 呼叫端用嚴格 > 挑最高，同分留先出現的；分數逐位元相同 ⇒ 依舊、依新挑到同一個，整體排序也一樣。
int PickFirst(IEnumerable<(int Id, float Score)> xs)
{
    int best = -1; float bestScore = float.NegativeInfinity;
    foreach (var (id, s) in xs) if (s > bestScore) { bestScore = s; best = id; }
    return best;
}
Check(PickFirst(unbound.Select(u => (u.Id, u.Old))) == PickFirst(unbound.Select(u => (u.Id, u.New))), "same pick when nothing binds");
Check(unbound.OrderByDescending(u => u.Old).Select(u => u.Id).SequenceEqual(unbound.OrderByDescending(u => u.New).Select(u => u.Id)),
      "same full ranking when nothing binds");
var tie = new[] { (Id: 7, Score: Score(topsOff, urg, bars, out _)), (Id: 3, Score: Score(topsOff, urg, bars, out _)) };
Check(PickFirst(tie) == 7, "equal scores keep the first listed");

Console.WriteLine($"RelicXpScore: {checks} checks passed");
