using Factory.Shared.Api;
using Factory.Shared.Domain;
using LettersWeb.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LettersWeb.Pages;

public sealed class GiftsModel(LettersApiClient api) : PageModel
{
    public static readonly (string Value, string Label)[] Days = [("today", "Today"), ("yesterday", "Yesterday"), ("all", "All December")];
    /// <summary>Real letters vs the elf-writer's: with thousands of synthetic gifts a day, "from children" is how you find the real ones.</summary>
    public static readonly (string Value, string Label)[] Whos = [("everyone", "Everyone"), ("children", "From children"), ("elves", "Elf-written")];

    [BindProperty(SupportsGet = true)] public string? Region { get; set; }
    [BindProperty(SupportsGet = true)] public string? Day { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Who { get; set; }
    [BindProperty(SupportsGet = true, Name = "page")] public int PageNo { get; set; } = 1;

    public GiftPageDto? Gifts { get; private set; }
    public StatsDto? Stats { get; private set; }
    public bool ApiDown { get; private set; }
    public int Pages => Gifts is null || Gifts.PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Gifts.Total / (double)Gifts.PageSize));

    public async Task OnGetAsync(CancellationToken ct)
    {
        Region = Regions.All.FirstOrDefault(r => string.Equals(r, Region, StringComparison.OrdinalIgnoreCase));
        // TODO(decision): the gallery opens on "Today" as in the design; the empty state links to "All December".
        Day = Days.Any(d => d.Value == Day) ? Day : "today";
        Q = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim()[..Math.Min(Q.Trim().Length, 60)];
        Who = Whos.Any(w => w.Value == Who) ? Who : "everyone";
        PageNo = Math.Clamp(PageNo, 1, 10_000);

        try
        {
            var gifts = api.GetGiftsAsync(Region, Day, Q, Who == "everyone" ? null : Who, PageNo, ct);
            var stats = api.GetStatsAsync(ct);
            await Task.WhenAll(gifts, stats);
            Gifts = gifts.Result;
            Stats = stats.Result;
        }
        catch (LettersApiUnavailableException)
        {
            ApiDown = true;
        }
    }

    /// <summary>Gallery URL with the current filters, overriding some of them.</summary>
    public string Link(string? region = "", string? day = "", string? q = "", string? who = "", int page = 1)
    {
        var r = region == "" ? Region : region;
        var d = day == "" ? Day : day;
        var s = q == "" ? Q : q;
        var w = who == "" ? Who : who;
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(r)) parts.Add("region=" + Uri.EscapeDataString(r));
        if (!string.IsNullOrEmpty(d) && d != "today") parts.Add("day=" + Uri.EscapeDataString(d));
        if (!string.IsNullOrEmpty(w) && w != "everyone") parts.Add("who=" + Uri.EscapeDataString(w));
        if (!string.IsNullOrEmpty(s)) parts.Add("q=" + Uri.EscapeDataString(s));
        if (page > 1) parts.Add("page=" + page);
        return "/gifts" + (parts.Count > 0 ? "?" + string.Join("&", parts) : "");
    }
}
