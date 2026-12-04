using Factory.Shared.Api;
using Factory.Shared.Domain;
using LettersWeb.Api;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LettersWeb.Pages;

public sealed class TrackModel(LettersApiClient api, LettersWebOptions options) : PageModel
{
    public enum RowState { Done, Current, Pending, Note }

    public sealed record Row(RowState State, IHtmlContent When, string Title, string Text);

    /// <summary>Route value only (the lookup form's ?id= is handled separately and redirected).</summary>
    public string? Id { get; private set; }

    public LetterDto? Letter { get; private set; }
    public bool IsMissing { get; private set; }
    public bool ApiDown { get; private set; }
    public bool JustSent { get; private set; }
    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;

    public bool IsCoal => Letter is { Nice: false } || Letter?.Status == LetterStatus.Coal;
    public string ShortNo => Letter is null ? "" : LetterIds.Short(Letter.Id);

    /// <summary>Base URL of the sleigh-cam clips (Blob on Azure, /video locally).</summary>
    public string MediaBase => options.MediaBaseUrl;

    /// <summary>Default sleigh-cam clip for the letter's region (&lt;MediaBase&gt;/&lt;name&gt;.mp4); sleigh-cam.js keeps the variant list.</summary>
    public string CamClip => Letter?.Region switch
    {
        Regions.EuWest => "sleigh-cam-eu-west",
        Regions.Americas => "sleigh-cam-americas",
        _ => "sleigh-cam-eu-north",
    };

    public async Task<IActionResult> OnGetAsync([FromQuery(Name = "id")] string? lookup, [FromQuery] int? sent, CancellationToken ct)
    {
        Id = RouteData.Values["id"] as string;
        // /track?id=… (lookup form) → canonical /track/{id}
        if (string.IsNullOrEmpty(Id) && !string.IsNullOrWhiteSpace(lookup))
        {
            return LetterIds.IsPlausible(lookup) ? Redirect($"/track/{LetterIds.Normalize(lookup)}") : Redirect("/track?bad=1");
        }
        if (string.IsNullOrEmpty(Id)) return Page();

        JustSent = sent == 1;
        if (!LetterIds.IsPlausible(Id))
        {
            IsMissing = true;
            Response.StatusCode = StatusCodes.Status404NotFound;
            return Page();
        }

        Id = LetterIds.Normalize(Id);
        try
        {
            Letter = await api.GetLetterAsync(Id, ct);
            if (Letter is null)
            {
                IsMissing = true;
                Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
        catch (LettersApiUnavailableException)
        {
            ApiDown = true;
        }
        return Page();
    }

    public string Headline => Letter?.Status switch
    {
        LetterStatus.Received => $"Letter No. {ShortNo} is in the mailroom",
        LetterStatus.Read => $"Letter No. {ShortNo} is with the elves",
        LetterStatus.Painted => $"Letter No. {ShortNo} is on the shelf",
        LetterStatus.Coal => $"Letter No. {ShortNo} is on the shelf",
        LetterStatus.Packed => $"Letter No. {ShortNo} is on a sleigh",
        LetterStatus.Shipped => $"Letter No. {ShortNo} is in flight",
        LetterStatus.Delivered => $"Letter No. {ShortNo} is delivered!",
        _ => $"Letter No. {ShortNo}",
    };

    /// <summary>Badge next to the heading: (text, css modifier).</summary>
    public (string Text, string Css) Badge
    {
        get
        {
            var l = Letter!;
            if (l.Status == LetterStatus.Delivered)
            {
                if (l.OnTime == false && l.DeliveredAt is { } d)
                    return ($"Delivered · {Math.Max(1, (int)Math.Round((d - l.DeadlineAt).TotalMinutes))} min late", "late");
                return ("Delivered on time", "");
            }
            if (l.Status == LetterStatus.Shipped && l.ExpectedLandingAt is { } eta)
            {
                var mins = Format.MinutesUntil(eta, Now);
                var when = mins <= 0 ? "landing now" : $"lands in {mins} min";
                return eta <= l.DeadlineAt ? ($"On time · {when}", "") : ($"Running late · {when}", "late");
            }
            if (l.Status == LetterStatus.Read && l.QueueAhead is { } ahead)
                return ahead == 0 ? ("In the workshop · your turn now", "") : ($"In the workshop · {ahead} ahead of you", "");
            if (l.Status == LetterStatus.Packed && l.NextDeparture is { } dep)
            {
                if (dep.Status == "grounded") return ("Sleighs grounded · waiting", "late");
                var mins = Format.MinutesUntil(dep.ScheduledAt, Now);
                var when = mins <= 0 ? "take-off any moment" : $"take-off in {mins} min";
                return dep.ScheduledAt <= l.DeadlineAt ? ($"On time · {when}", "") : ($"Running late · {when}", "late");
            }
            return Now <= l.DeadlineAt
                ? ($"On time · deadline {Format.MinutesUntil(l.DeadlineAt, Now)} min away", "")
                : ("Past the deadline · still coming", "late");
        }
    }

    /// <summary>Live line for the workshop step while the letter waits: its place in the elves' queue.</summary>
    private string QueueLine => Letter?.QueueAhead switch
    {
        null => "Elf agents are painting your gift right now.",
        0 => "An elf agent has just picked up your letter — painting now.",
        1 => "One letter ahead of yours; an elf agent will pick it up any moment.",
        var n => $"{n} letters ahead of yours in the elves' queue — they paint several at once.",
    };

    /// <summary>Live line for the sleigh step while the gift sits on the shelf: which sleigh, when it leaves (HTML: embeds &lt;time&gt;).</summary>
    private string DepartureLine(string region)
    {
        static string H(string v) => System.Net.WebUtility.HtmlEncode(v);
        if (Letter?.NextDeparture is not { } dep) return $"On the shelf, waiting for the next sleigh to {H(region)}.";
        var run = H(dep.SleighRunId);
        if (dep.Status == "grounded") return $"Sleigh {run} is grounded right now — your gift waits on the shelf until the sleighs fly again.";
        var at = Format.Time(dep.ScheduledAt, "hm").ToHtmlString();
        var mins = Format.MinutesUntil(dep.ScheduledAt, Now);
        var when = mins <= 0 ? "any moment now" : mins == 1 ? "in a minute" : $"in {mins} min";
        var load = dep.Loaded > 1 ? $" with {dep.Loaded - 1} other gifts" : "";
        return dep.Status == "boarding"
            ? $"Boarding sleigh {run}{load} — take-off at {at} ({when}), then the flight to {H(region)}."
            : $"On the shelf for sleigh {run}{load}. Scheduled take-off {at} ({when}) — sleighs leave on the dot, or earlier when full.";
    }

    /// <summary>One-sentence summary under the heading, built only from what has happened (HTML: the sleigh id is highlighted).</summary>
    public IHtmlContent Summary
    {
        get
        {
            var l = Letter!;
            static string H(string v) => System.Net.WebUtility.HtmlEncode(v);
            var parts = new List<string>();
            if (l.ReadAt is { } read) parts.Add($"read by an elf {Format.Duration(read - l.ReceivedAt)} later");
            if (IsCoal && l.ReadAt is not null) parts.Add("put on the coal list (just this once)");
            else if (l.PaintedAt is { } painted && l.ReadAt is { } r2) parts.Add($"painted in the workshop in {Format.Duration(painted - r2)}");
            if (l.SleighRunId is { } run && l.PackedAt is not null) parts.Add($"loaded on sleigh <span class=\"run\">{H(run)}</span> heading for {H(l.Region)}");
            if (parts.Count == 0) return HtmlString.Empty;
            var text = string.Join(", ", parts);
            return new HtmlString(char.ToUpperInvariant(text[0]) + text[1..] + ".");
        }
    }

    public IReadOnlyList<Row> Rows => BuildRows();

    private List<Row> BuildRows()
    {
        var l = Letter!;
        var status = l.Status;
        bool Reached(string s) => LetterStatus.AtOrBeyond(status, s) || (s == LetterStatus.Painted && status == LetterStatus.Coal);
        // Row texts are HTML (they embed <time>); every data value is encoded here.
        static string H(string v) => System.Net.WebUtility.HtmlEncode(v);
        var deadline = Format.Time(l.DeadlineAt).ToHtmlString();
        var region = H(l.Region);
        var runId = l.SleighRunId ?? l.NextDeparture?.SleighRunId;
        var run = H(runId ?? "the next sleigh");
        var gift = H(string.IsNullOrWhiteSpace(l.GiftTitle) ? "something lovely" : l.GiftTitle);
        var coalAt = l.Events.FirstOrDefault(e => e.Stage == LetterStatus.Coal)?.At ?? l.ReadAt;

        // (status that completes the step, time, title, done text, in-progress text, pending text)
        var steps = new List<(string Stage, DateTimeOffset? At, string Title, string DoneText, string NowText, string TodoText)>
        {
            (LetterStatus.Received, l.ReceivedAt, "Letter received",
                $"Mailroom gave it a number and a deadline: {deadline}.", "", ""),
            (LetterStatus.Read, l.ReadAt, "Read by an elf",
                IsCoal ? $"Understood as “{gift}”. Nice list: not quite this year — but nobody leaves empty-handed."
                       : $"Understood as “{gift}”. Nice list: confirmed.",
                "An elf is reading your letter right now.",
                "An elf will read it and work out the gift you mean."),
            IsCoal
                ? (LetterStatus.Painted, coalAt, "A lump of coal, polished",
                    "The coal elves picked the shiniest lump and put it on the shelf. Be extra nice next year!",
                    "The coal elves are polishing a lump of coal.", "")
                : (LetterStatus.Painted, l.PaintedAt, "Painted in the workshop",
                    l.PaintedAt is { } p && l.ReadAt is { } r ? $"An elf agent painted it in {Format.Duration(p - r)} and put it on the shelf." : "An elf agent painted it and put it on the shelf.",
                    QueueLine,
                    "Elf agents will paint your gift."),
            (LetterStatus.Packed, l.PackedAt, runId is null ? "Loaded on a sleigh" : $"Loaded on sleigh {runId}",
                l.Status == LetterStatus.Packed ? $"Packed and put on the {region} shelf." : $"Packed and waiting for take-off to {region}.",
                $"On the shelf, waiting for the next sleigh to {region}.",
                "Sleighs leave every 10 minutes, or sooner when full."),
            (LetterStatus.Shipped, l.ShippedAt, l.Status == LetterStatus.Packed ? "Take-off" : "In flight",
                $"Sleigh {run} took off for {region}.",
                DepartureLine(l.Region),
                $"The sleigh flies to {region}."),
            (LetterStatus.Delivered, l.DeliveredAt, "Delivered",
                l.OnTime == false ? "Santa landed a little after the deadline — but it got there!" : "Your gift joined the gallery with your name.",
                "", "Your gift joins the gallery with your name."),
        };

        var rows = new List<Row>();
        var currentAssigned = false;
        foreach (var step in steps)
        {
            if (step.Stage == LetterStatus.Shipped && status == LetterStatus.Shipped)
            {
                // The flight itself is the live step: pulse until Santa lands.
                var eta = l.ExpectedLandingAt;
                var text = eta is { } e
                    ? $"Sleigh {run} is flying to {region}. Landing expected {Format.Time(e).ToHtmlString()}, {(e <= l.DeadlineAt ? "well before" : "a little after")} the {deadline} deadline."
                    : $"Sleigh {run} is flying to {region}.";
                rows.Add(new Row(RowState.Current, new HtmlString("now"), "In flight", text));
                currentAssigned = true;
                continue;
            }
            if (Reached(step.Stage))
            {
                rows.Add(new Row(RowState.Done, Format.Time(step.At, "hms"), step.Title, step.DoneText));
            }
            else if (!currentAssigned)
            {
                rows.Add(new Row(RowState.Current, new HtmlString("now"), step.Title, step.NowText));
                currentAssigned = true;
            }
            else
            {
                rows.Add(new Row(RowState.Pending, new HtmlString("—"), step.Title, step.TodoText));
            }
        }

        // Side events (not states): a busy paint shop or a re-painted gift. Shown in time order between the steps.
        var at = Math.Min(2, rows.Count);
        foreach (var ev in l.Events.Where(e => e.Stage is LetterStatus.WaitingBudget or LetterStatus.Defect).OrderBy(e => e.At).TakeLast(3))
        {
            var note = ev.Stage == LetterStatus.Defect
                ? new Row(RowState.Note, Format.Time(ev.At, "hms"), "A wobbly brush stroke", "Quality-control elf sent it back for a fresh coat of paint.")
                : new Row(RowState.Note, Format.Time(ev.At, "hms"), "The paint shop is busy", "Today's paint budget is stretched — the elves are waiting for fresh paint.");
            // after the "read" row, before painting
            rows.Insert(at++, note);
        }
        return rows;
    }
}
