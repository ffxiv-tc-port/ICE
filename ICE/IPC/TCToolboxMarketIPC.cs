using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;

namespace ICE.IPC;

/// <summary>
/// TCToolbox <c>TCToolbox.Market.GetPrices</c> 每件道具的回傳值（<b>鏡像型別</b>）。
/// </summary>
/// <remarks>
/// 🔴🔴 成員名是跨插件契約，與 TCToolbox <c>Core/MarketPriceBook.cs</c> 的 <c>TcMarketPrice</c> 逐字相同；
/// 打錯＝那一欄靜默變 null／0。State 值見 <see cref="MarketValueMath"/> 的 <c>State*</c> 常數。
/// </remarks>
public sealed class TCToolboxMarketPrice
{
    public uint ItemId { get; set; }
    public int State { get; set; }
    public uint WorldId { get; set; }
    public double? MinListingNq { get; set; }
    public double? AverageSaleNq { get; set; }
    public double? DailySaleVelocityNq { get; set; }
    public double? MinListingHq { get; set; }
    public double? AverageSaleHq { get; set; }
    public long LastSaleAtUnixMs { get; set; }
    public long UploadedAtUnixMs { get; set; }
    public long FetchedAtUnixMs { get; set; }

    public MarketQuote ToQuote() =>
        new(State, MinListingNq, AverageSaleNq, MinListingHq, AverageSaleHq, UploadedAtUnixMs, LastSaleAtUnixMs);
}

/// <summary>
/// 向 TCToolbox 要市價（唯讀）。ICE 自己不連任何外部網站；查價、快取、限頻都在 TCToolbox。
/// </summary>
/// <remarks>
/// 🔴 只在主執行緒呼叫（設定頁繪製、轉盤與購物任務都是）。IPC 回傳值走 JSON 轉換，
/// 所以有節流：有道具還在查時每秒最多問一次，其餘每 30 秒；要的道具多了新的才立刻問。
/// </remarks>
internal static class TCToolboxMarketIPC
{
    public const string Name = "TCToolbox";
    public const string ApiVersionIpc = "TCToolbox.Market.ApiVersion";
    public const string GetPricesIpc = "TCToolbox.Market.GetPrices";
    private const int RequiredApiVersion = 1;
    private const long PendingPollMs = 1_000;
    private const long IdlePollMs = 30_000;
    private const long RelinkMs = 30_000;

    private static ICallGateSubscriber<int>? versionSubscriber;
    private static ICallGateSubscriber<uint[], TCToolboxMarketPrice[]>? pricesSubscriber;

    private static readonly HashSet<uint> wanted = [];
    private static readonly Dictionary<uint, TCToolboxMarketPrice> prices = [];
    private static readonly HashSet<string> fallbackNoticed = [];
    private static bool wantedChanged;
    private static bool linked;
    private static long lastCallTick;
    private static long lastLinkTryTick;
    private static bool anyPending;

    /// <summary>連得上、版本也夠。</summary>
    public static bool Available => linked;

    /// <summary>市價資料每次更新（問到一批、連上、斷線清空）就加一；畫面用它判斷要不要重排。</summary>
    public static int Revision { get; private set; }

    /// <summary>連不上時給使用者看的原因（已在地化）；連得上是空字串。</summary>
    public static string UnavailableReason { get; private set; } = string.Empty;

    /// <summary>登記要哪些道具（基底 ID），並在到期時問一次。</summary>
    public static void Request(IEnumerable<uint> baseItemIds)
    {
        foreach (var id in baseItemIds)
        {
            if (id != 0 && wanted.Add(id))
                wantedChanged = true;
        }

        Refresh();
    }

    public static MarketQuote? Quote(uint baseItemId) =>
        linked && prices.TryGetValue(baseItemId, out var p) ? p.ToQuote() : null;

    public static TCToolboxMarketPrice? Raw(uint baseItemId) =>
        linked && prices.TryGetValue(baseItemId, out var p) ? p : null;

    /// <summary>目前設定的「幾天內有成交才算市價」，所有用到市價的地方都從這裡拿。</summary>
    public static SaleWindow CurrentSaleWindow =>
        new(C.MarketRecentSaleDays, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    private static void Refresh()
    {
        var now = Environment.TickCount64;
        if (!linked)
        {
            if (lastLinkTryTick != 0 && now - lastLinkTryTick < RelinkMs)
                return;
            lastLinkTryTick = now;
            if (!TryLink())
                return;
        }

        var interval = anyPending ? PendingPollMs : IdlePollMs;
        if (!wantedChanged && lastCallTick != 0 && now - lastCallTick < interval)
            return;
        if (wanted.Count == 0)
            return;

        lastCallTick = now;
        wantedChanged = false;
        try
        {
            pricesSubscriber ??= Svc.PluginInterface.GetIpcSubscriber<uint[], TCToolboxMarketPrice[]>(GetPricesIpc);
            var result = pricesSubscriber.InvokeFunc([.. wanted]) ?? [];
            anyPending = false;
            foreach (var p in result)
            {
                if (p == null)
                    continue;
                prices[p.ItemId] = p;
                anyPending |= p.State == MarketValueMath.StatePending;
            }
            Revision++;
        }
        catch (Exception ex)
        {
            Unlink(ex is IpcNotReadyError
                ? "TCToolbox is not installed or not loaded".Loc()
                : "TCToolbox price lookup failed: ??".Loc(ex.GetType().Name));
        }
    }

    private static bool TryLink()
    {
        try
        {
            versionSubscriber ??= Svc.PluginInterface.GetIpcSubscriber<int>(ApiVersionIpc);
            var version = versionSubscriber.InvokeFunc();
            if (version < RequiredApiVersion)
            {
                Unlink("TCToolbox is too old (price API ??, need ??)".Loc(version, RequiredApiVersion));
                return false;
            }
        }
        catch (Exception ex)
        {
            Unlink(ex is IpcNotReadyError
                ? "TCToolbox is not installed or not loaded".Loc()
                : "TCToolbox price lookup failed: ??".Loc(ex.GetType().Name));
            return false;
        }

        linked = true;
        Revision++;
        UnavailableReason = string.Empty;
        lastCallTick = 0;
        fallbackNoticed.Clear();
        IceLogging.Info($"已連上 {Name} 的查價 IPC（{GetPricesIpc}）。", "[MarketPrice]");
        return true;
    }

    private static void Unlink(string reason)
    {
        if (linked || UnavailableReason != reason)
            IceLogging.Info($"讀不到 {Name} 的市價：{reason}", "[MarketPrice]");
        linked = false;
        Revision++;
        UnavailableReason = reason;
        prices.Clear();
        anyPending = false;
    }

    /// <summary>「依市價排」整個退回手動時呼叫：連不上期間每個功能只在聊天欄提示一次（重新連上後重置）。</summary>
    /// <param name="feature">功能名（已在地化）。</param>
    /// <param name="fallback">退回成什麼（已在地化）。</param>
    public static void NotifyFallbackOnce(string feature, string fallback)
    {
        if (linked || !fallbackNoticed.Add(feature))
            return;

        var text = "[ICE] ??: could not get market prices from TCToolbox (??), so ?? is used instead.".Loc(feature, UnavailableReason, fallback);
        Svc.Chat.Print(text);
        IceLogging.Info(text, "[MarketPrice]");
    }
}
