using System.Numerics;
using ICE.Utilities;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

const int T = NavStallBudget.GroundThresholdMs;
const int Max = NavStallBudget.MaxRecomputes;

// 門檻至少 10 秒：vnavmesh 自己 10 秒才記卡住。
Check(T >= 10_000, "threshold >= 10 s");

// ── 讀端點 ──────────────────────────────────────────────
long now = 1_000_000;
var logs = new List<string>();
int unownedCalls = 0, ownedCalls = 0;
Func<int> unownedValue = () => 0;
string currentOwner = "ICE";
int ownedValue = 0;

NoProgressReader NewReader() => new(
    unowned: () => { unownedCalls++; return unownedValue(); },
    owned: o => { ownedCalls++; return o == currentOwner ? ownedValue : 0; },
    nowMs: () => now,
    logInfo: logs.Add);

// 端點回 0＝讀到 0。
var reader = NewReader();
ownedValue = 0;
Check(reader.Read(issued: true, ownedSend: true, owner: "ICE") == 0, "endpoint returns 0 -> 0");

// 在走的不是 ICE 的路（沒送過）：回 0、不做 IPC。
ownedCalls = unownedCalls = 0;
Check(reader.Read(issued: false, ownedSend: true, owner: "ICE") == 0 && ownedCalls == 0 && unownedCalls == 0, "not issued -> 0 without IPC");

// 帶擁有者送的路問 Owned 版；非擁有者由 vnavmesh 回 0。
ownedValue = 20_000;
currentOwner = "ICE";
Check(reader.Read(true, true, "ICE") == 20_000, "owner matches -> value");
currentOwner = "AutoDuty";
Check(reader.Read(true, true, "ICE") == 0, "non-owner -> 0");
currentOwner = "ICE";

// 舊端點送的路問不帶擁有者版。
unownedValue = () => 12_345;
unownedCalls = 0;
Check(reader.Read(true, false, "ICE") == 12_345 && unownedCalls == 1, "legacy send -> unowned endpoint");

// 負值夾成 0。
unownedValue = () => -5;
Check(reader.Read(true, false, "ICE") == 0, "negative -> 0");

// 缺端點（擲 IpcNotReadyError）＝0、只記一行、退避期間不再呼叫、到期再試。
reader = NewReader();
logs.Clear();
unownedValue = () => throw new IpcNotReadyError("vnavmesh.Path.NoProgressMs");
unownedCalls = 0;
Check(reader.Read(true, false, "ICE") == 0, "missing endpoint -> 0");
Check(logs.Count == 1 && logs[0].Contains(nameof(IpcNotReadyError)), "missing endpoint logs once with type name");
Check(reader.Read(true, false, "ICE") == 0 && unownedCalls == 1, "within retry window -> no IPC");
now += NoProgressReader.RetryAfterMs;
Check(reader.Read(true, false, "ICE") == 0 && unownedCalls == 2, "after retry window -> tries again");
Check(logs.Count == 1, "second failure does not log again");
unownedValue = () => 16_000;
now += NoProgressReader.RetryAfterMs;
Check(reader.Read(true, false, "ICE") == 16_000, "endpoint appears later (vnav updated) -> recovers");
// 委派沒綁上（NRE）也接住。
var nullReader = new NoProgressReader(() => throw new NullReferenceException(), _ => throw new NullReferenceException(), () => now, logs.Add);
Check(nullReader.Read(true, true, "ICE") == 0, "unbound delegate -> 0");

// ── 門檻與額度 ──────────────────────────────────────────
// 端點回 0／缺端點＝永遠不動作（同改前：一直等）。
var b = new NavStallBudget();
for (var i = 0; i < 10_000; i++)
    Check(b.Evaluate(0, T, now + i * 1000L) == NavStallAction.None, "0 -> never acts");
Check(b.Used == 0 && !b.GaveUp, "0 -> budget untouched");

// 門檻前不動作，跨過門檻才重算。
b = new NavStallBudget();
now = 5_000_000;
Check(b.Evaluate(T - 1, T, now) == NavStallAction.None, "just below threshold -> none");
Check(b.Evaluate(T, T, now) == NavStallAction.Recompute && b.Used == 1, "at threshold -> recompute #1");

// 剛重算完：同一個高值在一個門檻內不再扣額度。
Check(b.Evaluate(T + 5_000, T, now + 1_000) == NavStallAction.None, "cooldown after recompute");

// 新路徑從 0 起算，再卡滿門檻才算下一次；重試用完才停。
for (var n = 2; n <= Max; n++)
{
    now += T;
    Check(b.Evaluate(T / 2, T, now) == NavStallAction.None, $"new path below threshold #{n}");
    now += T;
    Check(b.Evaluate(T, T, now) == NavStallAction.Recompute && b.Used == n, $"recompute #{n}");
}
Check(b.Exhausted && !b.GaveUp, "exhausted but not yet given up");
now += T;
Check(b.Evaluate(T, T, now) == NavStallAction.GiveUp && b.GaveUp, "stall after budget used -> give up");
now += T;
Check(b.Evaluate(int.MaxValue, T, now) == NavStallAction.None, "give up reported only once");

// Reset（抵達／換目的地／新的一趟）恢復額度。
b.Reset();
Check(b.Used == 0 && !b.GaveUp && b.Evaluate(T, T, now + 10 * (long)T) == NavStallAction.Recompute, "reset restores budget");

// 門檻低於 10 秒會被拉回 10 秒。
b = new NavStallBudget();
Check(b.Evaluate(9_999, 3_000, now) == NavStallAction.None, "threshold clamped to 10 s");
Check(b.Evaluate(10_000, 3_000, now) == NavStallAction.Recompute, "clamped threshold reached");

// 跳躍那道（JumpIfStuck）與 vnavmesh 那道共用同一份額度。
b = new NavStallBudget();
for (var i = 0; i < Max; i++)
    Check(b.TryUse(now + i), $"local recovery #{i + 1}");
Check(!b.TryUse(now + Max), "local recovery beyond budget refused");
Check(b.Evaluate(T, T, now) == NavStallAction.None, "cooldown also applies after local recovery");
Check(b.Evaluate(T, T, now + Max + T) == NavStallAction.GiveUp, "shared budget: vnav stall after local recoveries -> give up");

// ── 距離判到達的等待（NpcApproach 修理／靈器、走回製作位置、緊急任務繳交點）共用 NavWaitWatch ──
var npc = new Vector3(100, 0, 100);
const long D = NavWaitWatch.DeadlineMs;

// 端點回 0／缺端點（讀到 0）＝期限內永遠不動作；vnav 沒在跑時不看沒有進展的值（停了由呼叫端照舊重送）。
var w = new NavWaitWatch();
now = 10_000_000;
var t0 = now;
for (long t = 0; t < D; t += 1000)
    Check(w.Step(npc, running: true, noProgressMs: 0, nowMs: t0 + t) == NavWaitAction.None, "wait: 0 -> never acts within deadline");
w = new NavWaitWatch();
Check(w.Step(npc, running: false, noProgressMs: int.MaxValue, nowMs: now) == NavWaitAction.None, "wait: not running -> value ignored");

// 門檻前不動作、跨過才重算；重試用完才停；停了之後同一趟不再回報。
w = new NavWaitWatch();
now = 20_000_000;
Check(w.Step(npc, true, T - 1, now) == NavWaitAction.None, "wait: below threshold");
Check(w.Step(npc, true, T, now) == NavWaitAction.Recompute && w.Used == 1, "wait: recompute #1");
for (var n = 2; n <= Max; n++)
{
    now += T;
    Check(w.Step(npc, false, 0, now) == NavWaitAction.None, $"wait: stopped, caller re-sends #{n}");
    now += T;
    Check(w.Step(npc, true, T, now) == NavWaitAction.Recompute && w.Used == n, $"wait: recompute #{n}");
}
now += T;
Check(w.Step(npc, true, T, now) == NavWaitAction.GiveUp, "wait: budget used -> give up");
now += T;
Check(w.Step(npc, true, int.MaxValue, now) == NavWaitAction.None, "wait: give up only once");

// 同一個 NPC 位置（實際送路點每次隨機）共用額度；換目的地超過 1 米＝新的一趟。
w = new NavWaitWatch();
now = 30_000_000;
Check(w.Step(npc, true, T, now) == NavWaitAction.Recompute && w.Used == 1, "wait: first stall");
now += T;
Check(w.Step(npc + new Vector3(0.5f, 0, 0), true, T, now) == NavWaitAction.Recompute && w.Used == 2, "wait: same target within 1 m keeps budget");
now += T;
Check(w.Step(npc + new Vector3(5, 0, 0), true, T, now) == NavWaitAction.Recompute && w.Used == 1, "wait: new target resets budget");

// 隔 60 秒以上才又進來＝新的一趟（額度與期限都歸零）。
w = new NavWaitWatch();
now = 40_000_000;
Check(w.Step(npc, true, T, now) == NavWaitAction.Recompute && w.Used == 1, "wait: trip A stall");
now += NavWaitWatch.NewTripGapMs + 1;
Check(w.Step(npc, true, T, now) == NavWaitAction.Recompute && w.Used == 1, "wait: after long gap budget restarts");

// 走到了（Reset）＝下一趟從頭。
w.Reset();
Check(w.Step(npc, true, T, now + 1) == NavWaitAction.Recompute && w.Used == 1, "wait: reset on arrival");

// 整趟期限：時間到不往下做，回 DeadlineExceeded（呼叫端停 ICE），只回一次；沒進展值是 0（舊版 vnav）也一樣。
w = new NavWaitWatch();
now = 50_000_000;
t0 = now;
for (long t = 0; t < D; t += 30_000)
    Check(w.Step(npc, (t / 30_000) % 2 == 0, 0, t0 + t) == NavWaitAction.None, "wait: before deadline");
Check(w.Step(npc, true, 0, t0 + D) == NavWaitAction.DeadlineExceeded, "wait: deadline -> stop, not proceed");
Check(w.Step(npc, true, T, t0 + D + 1000) == NavWaitAction.None, "wait: deadline reported once");
// 任務管理器的保險時限晚於期限。
Check(D + 60_000 <= int.MaxValue, "task limit fits int");

Console.WriteLine($"NavStall: all {checks} checks passed");

/// <summary>Dalamud IpcNotReadyError 的替身（探針不參考 Dalamud；NoProgressReader 接的是 Exception）。</summary>
sealed class IpcNotReadyError(string name) : Exception($"IPC method {name} was not registered yet");
