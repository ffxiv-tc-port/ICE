using System.Numerics;
using System.Text.Json;
using ICE.Utilities.Cosmic_Helper;
using static ICE.Utilities.Cosmic_Helper.HubShortcutRules;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}
bool Near(float a, float b) => Math.Abs(a - b) < 1e-3f;

// 和遊戲端 Task_Repair.TryGetHubCenter／Task_HubShortcut.LandingPoint 同一組座標。
var hubs = new Dictionary<int, (Vector3 Center, Vector3 Landing)>
{
    [1237] = (new(2.84f, 1.55f, -0.06f), new(-7.9f, 1.25f, -0.2f)),
    [1291] = (new(339.90f, 52.60f, -412.10f), new(323.5f, 52.7f, -403.0f)),
};
const float Radius = 45f;

Inputs Base(Vector3 player, Vector3 dest, float speed = DefaultSpeed)
    => new(player, dest, true, hubs[1291].Center, hubs[1291].Landing, Radius,
           NotInMecha: true, HeadingToBase: false, Mounted: false, Moving: false, speed);

// 公式：直飛＝a＋距離／v；回基地＝C＋a＋落點→目的地／v。
Check(Near(PredictDirectSec(160f, 16f), 13.5f), "direct prediction");
Check(Near(PredictViaHubSec(160f, 16f), 19.5f), "via-hub prediction");

// 遠離基地、目的地就在基地旁：選回基地。
var far = new Vector3(-300f, 0f, 600f);
var nearHub = new Vector3(330f, 52f, -380f);
var d = Decide(Base(far, nearHub));
Check(d.Route == Route.ViaHub && d.Skip == Skip.None, "far + destination near hub -> via hub");
Check(d.DirectSec > Margin * d.ViaHubSec, "via hub implies rule holds");

// 剛好在 1.2 倍邊界下：直飛。
var dest = new Vector3(323.5f, 52.7f, -403.0f + 160f);
var via = PredictViaHubSec(160f, 16f);
var directDist = (Margin * via - FixedOverheadSec) * 16f - 1f;
var player = dest + new Vector3(directDist, 0f, 0f);
Check(Decide(Base(player, dest)).Route == Route.Direct, "just under 1.2x -> direct");
player = dest + new Vector3(directDist + 2f, 0f, 0f);
Check(Decide(Base(player, dest)).Route == Route.ViaHub, "just over 1.2x -> via hub");

// 跳過條件逐條：規則本來會選回基地的情況下，每一條都要改成直飛並回報對的原因。
Check(Decide(Base(far, nearHub) with { HubKnown = false }) is { Route: Route.Direct, Skip: Skip.UnknownZone } u
      && float.IsNaN(u.ViaHubSec), "unknown zone -> direct, via-hub not estimated");
Check(Decide(Base(far, nearHub) with { NotInMecha = false }) is { Route: Route.Direct, Skip: Skip.Mecha }, "mecha or unknown -> direct");
Check(Decide(Base(far, nearHub) with { HeadingToBase = true }) is { Route: Route.Direct, Skip: Skip.HeadingToBase }, "heading to base -> direct");
Check(Decide(Base(far, nearHub) with { Mounted = true }) is { Route: Route.Direct, Skip: Skip.Mounted }, "mounted -> direct");
Check(Decide(Base(far, nearHub) with { Moving = true }) is { Route: Route.Direct, Skip: Skip.Moving }, "moving -> direct");
// 在據點範圍內（水平距離；高度差不算）。
var inHub = hubs[1291].Center + new Vector3(30f, 80f, 0f);
Check(Decide(Base(inHub, new Vector3(-300f, 0f, 600f))) is { Route: Route.Direct, Skip: Skip.InHub }, "in hub (horizontal) -> direct");
var edge = hubs[1291].Center + new Vector3(46f, 0f, 0f);
Check(Decide(Base(edge, nearHub)).Skip == Skip.None, "just outside radius is not skipped");

// 速度：沒有或不合法的速度用預設值。
Check(Near(Decide(Base(far, nearHub, 0f)).Speed, DefaultSpeed), "zero speed -> default");
Check(Near(Decide(Base(far, nearHub, float.NaN)).Speed, DefaultSpeed), "NaN speed -> default");

// 樣本：扣掉固定開銷；短程、過快、過慢都不收。
Check(TryMakeSample(700f, 3.5f + 35f, out var s) && Near(s, 20f), "sample removes overhead");
Check(!TryMakeSample(99f, 20f, out _), "short trip not sampled");
Check(!TryMakeSample(500f, 4f, out _), "time under overhead not sampled");
Check(!TryMakeSample(500f, 3.5f + 200f, out _), "too slow not sampled");
Check(!TryMakeSample(5000f, 3.5f + 10f, out _), "too fast not sampled");
Check(!TryMakeSample(float.NaN, 30f, out _), "NaN distance not sampled");

// 中位數與視窗。
Check(Near(CurrentSpeed(Array.Empty<float>()), DefaultSpeed), "no samples -> default");
Check(Near(CurrentSpeed(new[] { 10f, 30f, 20f }), 20f), "odd median");
Check(Near(CurrentSpeed(new[] { 10f, 20f, 30f, 40f }), 25f), "even median");
var q = new Queue<float>();
for (var i = 1; i <= 15; i++) PushSample(q, i);
Check(q.Count == SpeedWindow && Near(q.Peek(), 6f), "window keeps the latest 10");

// 實測旅行資料：照時間順序跑，速度用最近 10 趟樣本（和遊戲端同一套）。
var path = Path.Combine(AppContext.BaseDirectory, "travel_rows.json");
using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
var speeds = new Queue<float>();
var chosen = new Dictionary<int, int> { [1237] = 0, [1291] = 0 };
var eligible = new Dictionary<int, int> { [1237] = 0, [1291] = 0 };
var rows = 0;
Vector3 V(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
foreach (var r in doc.RootElement.EnumerateArray())
{
    rows++;
    var zone = r.GetProperty("zone").GetInt32();
    if (hubs.TryGetValue(zone, out var hub))
    {
        var dec = Decide(new Inputs(V(r.GetProperty("s")), V(r.GetProperty("de")), true, hub.Center, hub.Landing, Radius,
                                    true, false, false, false, CurrentSpeed(speeds)));
        if (dec.Skip != Skip.InHub)
        {
            eligible[zone]++;
            if (dec.Route == Route.ViaHub) chosen[zone]++;
        }
    }
    if (TryMakeSample(r.GetProperty("D").GetSingle(), r.GetProperty("T").GetSingle(), out var sp))
        PushSample(speeds, sp);
}
Check(rows == 294, $"expected 294 rows, got {rows}");
foreach (var z in hubs.Keys)
    Console.WriteLine($"zone {z}: via hub {chosen[z]}/{eligible[z]} = {100.0 * chosen[z] / eligible[z]:F1}%");
var sinus = (double)chosen[1237] / eligible[1237];
var phaenna = (double)chosen[1291] / eligible[1291];
Check(sinus is >= 0.27 and <= 0.41, $"Sinus Ardorum ratio {sinus:P1} outside 27-41%");
Check(phaenna is >= 0.20 and <= 0.32, $"Phaenna ratio {phaenna:P1} outside 20-32%");

Console.WriteLine($"TravelViaHub: {checks} checks passed");
