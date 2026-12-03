using System;
using System.Collections.Generic;
using System.Numerics;

namespace ICE.IPC;

// 本檔契約：機甲協助員自動移動專用的 vnavmesh 連線，擁有者固定 ICE.Mecha（與宇宙探索的 ICE 分開）。
//  - 端點全部以委派注入，本身不碰 Svc；只在框架執行緒呼叫（卸載時的 StopOwn／ReleaseLease 例外，照樣全包）。
//  - 每一支呼叫都自包 try/catch：對方擲任何例外（含 IpcError、型別對不上）都回失敗，不往上冒。
//  - 刻意沒有舊端點退路：舊端點沒有擁有者，停手會連別的插件的路線一起停 ⇒ 拿不到就由呼叫端退回只施放。
//  - 讓位租約只要求「手動移動時讓位」，不帶「別動」意見；拿不到不影響移動（ICE 自己也判按鍵與速度）。
/// <summary>vnavmesh 這一輪的狀態（ICE.Mecha 擁有者）。<see cref="Ok"/> 為 false＝問不到，其餘欄位不可信。</summary>
internal readonly record struct MechaNavState(
    bool Ok, bool Ready, bool OwnedRunning, bool OwnedComputing, bool AnyRunning, bool AnyComputing, bool Yielding, string Error);

internal sealed class VnavMechaLink
{
    internal const string Owner = "ICE.Mecha";
    internal const int LeaseMs = 300_000;
    internal const long LeaseRenewMs = 30_000;
    internal const long LeaseRetryMs = 10_000;
    internal const long LeaseUnsupportedRetryMs = 60_000;

    private readonly Func<bool> isReady;
    private readonly Func<string, bool> isRunningOwned;
    private readonly Func<string, bool> pathfindInProgressOwned;
    private readonly Func<bool> isRunning;
    private readonly Func<bool> pathfindInProgress;
    private readonly Func<bool> isYieldingToInput;
    private readonly Func<Vector3, bool, float, string, bool> pathfindAndMoveCloseToOwned;
    private readonly Action<List<Vector3>, bool, string> moveToOwned;
    private readonly Func<string, bool> stopIfOwner;
    private readonly Func<string, int, Guid> acquireLease;
    private readonly Func<Guid, bool> renewLease;
    private readonly Func<Guid, bool> releaseLease;
    private readonly Func<Guid, bool, bool> setLeasedYieldOnInput;
    private readonly Action<string> logInfo;

    private Guid lease;
    private long leaseRenewAt;
    private long leaseRetryAt;
    private bool leaseFailLogged;

    internal VnavMechaLink(
        Func<bool> isReady,
        Func<string, bool> isRunningOwned,
        Func<string, bool> pathfindInProgressOwned,
        Func<bool> isRunning,
        Func<bool> pathfindInProgress,
        Func<bool> isYieldingToInput,
        Func<Vector3, bool, float, string, bool> pathfindAndMoveCloseToOwned,
        Action<List<Vector3>, bool, string> moveToOwned,
        Func<string, bool> stopIfOwner,
        Func<string, int, Guid> acquireLease,
        Func<Guid, bool> renewLease,
        Func<Guid, bool> releaseLease,
        Func<Guid, bool, bool> setLeasedYieldOnInput,
        Action<string> logInfo)
    {
        this.isReady = isReady;
        this.isRunningOwned = isRunningOwned;
        this.pathfindInProgressOwned = pathfindInProgressOwned;
        this.isRunning = isRunning;
        this.pathfindInProgress = pathfindInProgress;
        this.isYieldingToInput = isYieldingToInput;
        this.pathfindAndMoveCloseToOwned = pathfindAndMoveCloseToOwned;
        this.moveToOwned = moveToOwned;
        this.stopIfOwner = stopIfOwner;
        this.acquireLease = acquireLease;
        this.renewLease = renewLease;
        this.releaseLease = releaseLease;
        this.setLeasedYieldOnInput = setLeasedYieldOnInput;
        this.logInfo = logInfo;
    }

    internal bool HasLease => lease != Guid.Empty;

    /// <summary>這一輪的導航狀態。任何一支擲例外＝<c>Ok=false</c>（其餘欄位不可信）。</summary>
    internal MechaNavState Query()
    {
        try
        {
            var ready = isReady();
            var owned = isRunningOwned(Owner);
            var computing = pathfindInProgressOwned(Owner);
            var any = isRunning();
            var anyComputing = pathfindInProgress();
            var yielding = isYieldingToInput();
            return new MechaNavState(true, ready, owned, computing, any, anyComputing, yielding, "");
        }
        catch (Exception e)
        {
            return new MechaNavState(false, false, false, false, false, false, false, $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>算路並走到 <paramref name="dest"/> 的 <paramref name="range"/> 公尺內（不飛）。</summary>
    internal bool PathTo(Vector3 dest, float range, long now, out string error)
    {
        RefreshYield(now);
        try
        {
            error = "";
            if (pathfindAndMoveCloseToOwned(dest, false, range, Owner))
                return true;
            error = "vnavmesh 回 false（沒有開始算路）";
            return false;
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
            return false;
        }
    }

    /// <summary>不算路，依序直線走過 <paramref name="points"/>（扇形站位的最後一小段，帶出面向）。</summary>
    internal bool WalkTo(List<Vector3> points, long now, out string error)
    {
        RefreshYield(now);
        try
        {
            moveToOwned(points, false, Owner);
            error = "";
            return true;
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
            return false;
        }
    }

    /// <summary>只停 ICE.Mecha 自己的路線（含排隊、算路中）。回 true＝真的停到了東西。</summary>
    internal bool StopOwn(out string error)
    {
        try
        {
            error = "";
            return stopIfOwner(Owner);
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
            return false;
        }
    }

    /// <summary>每輪呼叫：持有租約時到點續約；續約失敗就丟掉，下次送移動前重新取得。</summary>
    internal void Heartbeat(long now)
    {
        if (lease == Guid.Empty || now < leaseRenewAt)
            return;
        var id = lease;
        bool ok;
        try
        {
            ok = renewLease(id);
        }
        catch (Exception)
        {
            ok = false;
        }
        if (ok)
        {
            leaseRenewAt = now + LeaseRenewMs;
            return;
        }
        lease = Guid.Empty;
        leaseRetryAt = now;
        logInfo($"讓位租約 {id} 續約失敗（多半是 vnavmesh 重新載入），下次送移動前重新取得。");
    }

    /// <summary>歸還讓位租約（沒持有就什麼都不做）。卸載時也會呼叫。</summary>
    internal void ReleaseLease(string reason)
    {
        var id = lease;
        lease = Guid.Empty;
        leaseRetryAt = 0;
        if (id == Guid.Empty)
            return;
        try
        {
            releaseLease(id);
            logInfo($"已歸還讓位租約 {id}（{reason}）。");
        }
        catch (Exception e)
        {
            logInfo($"歸還讓位租約 {id} 時發生例外（{reason}）：{e.GetType().Name}: {e.Message}；租約會在 vnavmesh 那邊逾時後自動放開（上限 5 分鐘）。");
        }
    }

    /// <summary>
    /// 送移動前呼叫：沒有租約就取一把（失敗隔 <see cref="LeaseRetryMs"/> 再試），再設「手動移動時讓位」。
    /// vnavmesh 換區時會清掉讓位設定，所以每次都設（冪等）。
    /// </summary>
    private void RefreshYield(long now)
    {
        if (lease == Guid.Empty && now >= leaseRetryAt)
        {
            Guid got;
            string why;
            try
            {
                got = acquireLease(Owner, LeaseMs);
                why = "vnavmesh 回 Guid.Empty（租約已達上限）";
            }
            catch (Exception e)
            {
                got = Guid.Empty;
                why = $"{e.GetType().Name}: {e.Message}";
            }
            if (got == Guid.Empty)
            {
                leaseRetryAt = now + LeaseRetryMs;
                if (!leaseFailLogged)
                {
                    leaseFailLogged = true;
                    logInfo($"取不到 vnavmesh 讓位租約（{why}）：手動移動時改由 ICE 自己偵測後停下路線；{LeaseRetryMs / 1000} 秒後重試（這行只記一次）。");
                }
                return;
            }
            lease = got;
            leaseRenewAt = now + LeaseRenewMs;
        }
        if (lease == Guid.Empty)
            return;
        try
        {
            if (!setLeasedYieldOnInput(lease, true))
            {
                lease = Guid.Empty;
                leaseRetryAt = now;
            }
        }
        catch (Exception e)
        {
            // 先還再丟：不還的話每次重試都漏一把，會吃光 vnavmesh 全域 32 把的上限（別的插件也拿不到）。
            var id = lease;
            lease = Guid.Empty;
            leaseRetryAt = now + LeaseUnsupportedRetryMs;
            try
            {
                releaseLease(id);
            }
            catch (Exception)
            {
            }
            if (!leaseFailLogged)
            {
                leaseFailLogged = true;
                logInfo($"這版 vnavmesh 設不了「手動移動時讓位」（{e.GetType().Name}: {e.Message}）：手動移動時改由 ICE 自己偵測後停下路線（這行只記一次）。");
            }
        }
    }
}
