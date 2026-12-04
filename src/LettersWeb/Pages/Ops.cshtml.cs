using Factory.Shared.Api;
using LettersWeb.Api;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LettersWeb.Pages;

/// <summary>
/// North Pole Ops. Server renders the first frame; js/ops.js polls /data/ops every 10 s and re-renders with the same rules
/// (keep the two in step: board status text, bar scales, scene placement).
/// </summary>
public sealed class OpsModel(LettersApiClient api) : PageModel
{
    public OpsSummaryDto? Ops { get; private set; }
    public bool ApiDown { get; private set; }

    // TODO(decision): bar scales are fixed demo references (no targets in the API): letters/day 1 000, elf queue 50,
    // workshop 80, shelf = one sleigh's capacity, on-time 100 %.
    public const int LettersPerDayRef = 1000, ElfQueueRef = 50, WorkshopRef = 80, DefaultCapacity = 40;

    public async Task OnGetAsync(CancellationToken ct)
    {
        try
        {
            Ops = await api.GetOpsSummaryAsync(ct);
        }
        catch (LettersApiUnavailableException)
        {
            ApiDown = true;
        }
    }

    public static int Pct(double value, double reference) => reference <= 0 ? 0 : (int)Math.Round(Math.Clamp(value / reference, 0, 1) * 100);

    public static string HealthText(string? health) => health switch
    {
        "healthy" => "Factory healthy",
        "busy" => "Factory busy",
        "degraded" => "Factory degraded",
        null => "Factory unreachable",
        _ => "Factory " + health,
    };

    public SleighRunDto? Boarding => Ops?.Departures
        .Where(d => d.Status is "boarding" or "loading" or "scheduled")
        .OrderBy(d => d.Status == "boarding" ? 0 : d.Gifts > 0 ? 1 : 2).ThenBy(d => d.ScheduledAt)
        .FirstOrDefault();

    public int ShelfCapacity => Boarding?.Capacity is > 0 and var c ? c : DefaultCapacity;

    public IEnumerable<SleighRunDto> InFlight => Ops?.Departures.Where(d => d.Status == "in_flight").Take(3) ?? [];

    public SleighRunDto? Returning => Ops?.Departures
        .Where(d => d.Status == "landed" && d.LandedAt is { } t && Ops.Now - t < TimeSpan.FromMinutes(30))
        .OrderByDescending(d => d.LandedAt).FirstOrDefault();

    /// <summary>Share of the route flown, 3–97 %.</summary>
    public double Progress(SleighRunDto run)
    {
        if (Ops is null || run.DepartedAt is not { } dep || run.ExpectedLandingAt is not { } eta || eta <= dep) return 50;
        var p = (Ops.Now - dep) / (eta - dep);
        return Math.Round(Math.Clamp(p, 0.03, 0.97) * 100, 1);
    }

    public static (string Text, string Css) BoardStatus(SleighRunDto r)
    {
        switch (r.Status)
        {
            case "boarding": return ("boarding", "now");
            case "loading" or "scheduled": return ("loading", "");
            case "grounded": return ("grounded", "now");
            case "in_flight":
                return (r.ExpectedLandingAt is { } eta ? "in flight · lands " + TimeText(eta) : "in flight", "ok");
            case "landed":
                var delay = r.DepartedAt is { } d ? (int)Math.Round((d - r.ScheduledAt).TotalMinutes) : 0;
                if (delay >= 1) return ($"landed · {delay} min late", "late");
                if (delay <= -1 && r.Gifts >= r.Capacity) return ("landed · full, left early", "ok");
                return ("landed · on time", "ok");
            default: return (r.Status.Replace('_', ' '), "");
        }
    }

    public static string GiftsCell(SleighRunDto r) => r.Status switch
    {
        "loading" or "boarding" or "scheduled" => r.Gifts > 0 ? $"{r.Gifts}/{r.Capacity}" : "—",
        _ => r.Gifts.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    // Board times go through <time> so the browser shows local time; status text inside a cell keeps the UTC fallback.
    private static string TimeText(DateTimeOffset t) => t.ToUniversalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static IHtmlContent BoardStatusHtml(SleighRunDto r)
    {
        var (text, _) = BoardStatus(r);
        if (r.Status == "in_flight" && r.ExpectedLandingAt is { } eta)
            return new HtmlString("in flight · lands " + Format.Time(eta).ToHtmlString());
        return new HtmlString(System.Net.WebUtility.HtmlEncode(text));
    }
}
