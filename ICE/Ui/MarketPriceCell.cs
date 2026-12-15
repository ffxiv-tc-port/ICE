using Dalamud.Interface.Colors;
using ICE.IPC;
using TcUiKit;

namespace ICE.Ui;

/// <summary>
/// 設定頁表格裡「市價」那一格：列上只放淨單價與資料多舊（或看得到的「沒資料／查詢中／不能交易／?」），細節放 tooltip。
/// </summary>
internal static class MarketPriceCell
{
    /// <param name="perCredit">點數購物用：每點信用點換到的淨市價（列上附在單價後面）；轉盤傳 null。</param>
    public static void Draw(uint itemId, double? perCredit = null)
    {
        if (!TCToolboxMarketIPC.Available)
        {
            Grey("?", TCToolboxMarketIPC.UnavailableReason.Length > 0
                ? TCToolboxMarketIPC.UnavailableReason
                : "Market prices have not been asked for yet.".Loc());
            return;
        }

        var p = TCToolboxMarketIPC.Raw(itemId);
        if (p == null)
        {
            Grey("?", "Market prices have not been asked for yet.".Loc());
            return;
        }

        switch (p.State)
        {
            case MarketValueMath.StatePending:
                Grey("Querying...".Loc(), "TCToolbox is looking this item up on Universalis; it will show up in a moment.".Loc());
                return;
            case MarketValueMath.StateNoData:
                Grey("No data".Loc(), "Universalis has no market data for this item on your home world, so your manual setting is used.".Loc());
                return;
            case MarketValueMath.StateFailed:
                ImGui.TextColored(ImGuiColors.DalamudOrange, "Lookup failed".Loc());
                Tooltip("The last price lookup failed; TCToolbox will retry in a few minutes. Your manual setting is used meanwhile.".Loc());
                return;
            case MarketValueMath.StateNotMarketable:
                Grey("Not tradable".Loc(), "This item cannot be sold on the market board, so your manual setting is used.".Loc());
                return;
            case MarketValueMath.StateOk:
                break;
            default:
                Grey("?", "TCToolbox cannot look up prices right now (for example, no character is logged in).".Loc());
                return;
        }

        var window = TCToolboxMarketIPC.CurrentSaleWindow;
        var now = window.NowUnixMs;
        if (MarketValueMath.NoRecentSale(p.ToQuote(), false, window))
        {
            ImGui.TextColored(ImGuiColors.DalamudGrey, "No sale in ?? days, price not counted".Loc(window.MaxDays));
            if (TcUi.Hovered())
                TcUi.Tooltip("No sale on your home world in the last ?? days, so this price is not counted and your manual setting is used.".Loc(window.MaxDays)
                             + "\n\n" + Details(p, now));
            return;
        }

        var unit = MarketValueMath.NetUnitPrice(p.ToQuote(), false, window);
        if (unit == null)
        {
            ImGui.TextColored(ImGuiColors.DalamudGrey, "No price".Loc());
            if (TcUi.Hovered())
                TcUi.Tooltip(Details(p, now));
            return;
        }

        var age = AgeText(p.UploadedAtUnixMs, now);
        var text = $"{unit.Value:N0} Gil";
        if (perCredit is { } v)
            text += " (??/pt)".Loc(v.ToString("0.##"));
        if (age != null)
            text += $" · {age}";
        ImGui.TextUnformatted(text);
        // 細節表每列要組七行字，只在滑鼠指著時才組。
        if (TcUi.Hovered())
            TcUi.Tooltip(Details(p, now));
    }

    /// <summary>「幾天內有成交才算市價」設定：轉盤與點數購物共用同一個值，兩個分頁都畫。</summary>
    public static void DrawRecentSaleDays(string id)
    {
        var days = C.MarketRecentSaleDays;
        ImGui.SetNextItemWidth(UiScale.Px(120f));
        if (ImGui.SliderInt("Only count prices with a sale within (days)".Loc() + $"###{id}", ref days, 0, 30))
        {
            C.MarketRecentSaleDays = Math.Clamp(days, 0, 30);
            C.SaveDebounced();
        }
        ImGuiEx.HelpMarker(("Items with no sale on your home world within this many days count as having no market price: the Cosmowheel uses your manual weight for them, and credit shopping keeps them at their manual position.\n" +
                            "0 = no limit. This setting is shared by the Cosmowheel and credit shopping.").Loc());
    }

    private static string Details(TCToolboxMarketPrice p, long now)
    {
        static string Price(double? v) => v is { } d ? $"{d:N0}" : "-";
        var lines = new System.Text.StringBuilder();
        lines.AppendLine("Lowest listing (NQ/HQ): ?? / ??".Loc(Price(p.MinListingNq), Price(p.MinListingHq)));
        lines.AppendLine("Average sale (NQ/HQ): ?? / ??".Loc(Price(p.AverageSaleNq), Price(p.AverageSaleHq)));
        lines.AppendLine("Sales per day: ??".Loc(p.DailySaleVelocityNq is { } vel ? vel.ToString("0.#") : "-"));
        lines.AppendLine("Last sale: ??".Loc(AgeText(p.LastSaleAtUnixMs, now) ?? "-"));
        lines.AppendLine("Last uploaded to Universalis: ??".Loc(AgeText(p.UploadedAtUnixMs, now) ?? "Never".Loc()));
        lines.AppendLine("Fetched by TCToolbox: ??".Loc(AgeText(p.FetchedAtUnixMs, now) ?? "-"));
        lines.Append("The price shown is the lower of the average sale and the lowest listing, minus 5% tax.".Loc());
        return lines.ToString();
    }

    private static string? AgeText(long atUnixMs, long now) =>
        MarketValueMath.Age(atUnixMs, now) switch
        {
            null => null,
            ({ } n, 0) => "?? min ago".Loc(n),
            ({ } n, 1) => "?? h ago".Loc(n),
            ({ } n, _) => "?? d ago".Loc(n),
        };

    private static void Grey(string text, string tooltip)
    {
        ImGui.TextColored(ImGuiColors.DalamudGrey, text);
        Tooltip(tooltip);
    }

    private static void Tooltip(string text)
    {
        if (TcUi.Hovered())
            TcUi.Tooltip(text);
    }
}
