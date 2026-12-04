using Factory.Shared.Domain;

namespace ElfWriter.Traffic;

public sealed record SeedLetter(string Id, string? ChildName, string Country, string Region, string Text, string Language, bool Nice, string GiftTitle,
    string? ImageUrl, DateTime ReceivedAt, DateTime DeadlineAt, DateTime ReadAt, DateTime PaintedAt, DateTime PackedAt,
    DateTime ShippedAt, DateTime DeliveredAt, string SleighRunId, bool OnTime);

public sealed record SeedEvent(string LetterId, string Stage, string Detail, DateTime At);

public sealed record SeedRun(string Id, string Region, DateTime ScheduledAt, DateTime DepartedAt, DateTime LandedAt, int Capacity, int Gifts);

public sealed record SeedHistory(IReadOnlyList<SeedLetter> Letters, IReadOnlyList<SeedEvent> Events, IReadOnlyList<SeedRun> Runs);

/// <summary>
/// Simulates <c>hours</c> of a healthy factory in memory (same profile, timetable and flight times as the live services),
/// so /gifts and /ops are not empty on day one. Pure: the caller allocates sleigh ids and writes the rows.
/// </summary>
public static class HistoryBuilder
{
    public static SeedHistory Build(WriterOptions o, LetterPool pool, DateTime endUtc, Random rng, Func<string> nextRunId, Func<string, string> poolUrl)
    {
        var tz = TrafficProfile.Zone(o.TimeZone);
        var start = endUtc.AddHours(-o.SeedHours);
        var lastLetter = endUtc.AddMinutes(-20);
        var timetable = new Timetable(TimeSpan.FromMinutes(o.SleighIntervalMinutes), o.SleighCapacity);

        // 1. Letters through the mailroom and the workshop.
        var made = new List<(SeedLetter L, PoolLetter P)>();
        for (var t = start; t < lastLetter;)
        {
            var rate = o.RatePerMinute * (o.DailyProfile ? TrafficProfile.Daily(TimeZoneInfo.ConvertTimeFromUtc(t, tz).TimeOfDay.TotalHours) : 1);
            t += TrafficProfile.NextGap(rate, rng);
            if (t >= lastLetter) break;
            var p = pool.Pick(rng, o.NaughtyRatio);
            var region = Regions.ForCountry(p.Country);
            var read = t.AddSeconds(15 + rng.Next(45));
            var painted = p.Naughty ? read : read.AddSeconds(60 + rng.Next(90));
            var packed = painted.AddSeconds(2 + rng.Next(8));
            var image = p.Naughty ? null : poolUrl(p.GiftTitle);
            var l = new SeedLetter(Factory.Shared.Ids.NewLetterId(new DateTimeOffset(t, TimeSpan.Zero)), p.ChildName, p.Country, region, p.Text, p.Language, !p.Naughty, p.GiftTitle,
                image, t, t.AddMinutes(o.DeadlineMinutes), read, painted, packed, default, default, "", false);
            made.Add((l, p));
        }

        // 2. Sleighs per region on the timetable.
        var letters = new List<SeedLetter>();
        var runs = new List<SeedRun>();
        foreach (var region in Regions.All)
        {
            var shelf = new Queue<SeedLetter>(made.Where(m => m.L.Region == region).Select(m => m.L).OrderBy(l => l.PackedAt));
            var slot = timetable.NextDeparture(region, new DateTimeOffset(start, TimeSpan.Zero)).UtcDateTime;
            var flight = Regions.FlightTime(region, o.FlightMinutes);
            for (; slot <= endUtc && shelf.Count > 0; slot += timetable.Interval)
            {
                var boarding = new List<SeedLetter>();
                while (shelf.Count > 0 && boarding.Count < timetable.Capacity && shelf.Peek().PackedAt <= slot) boarding.Add(shelf.Dequeue());
                if (boarding.Count == 0) continue;
                var delay = rng.NextDouble() < 0.1 ? TimeSpan.FromSeconds(30 + rng.Next(150)) : TimeSpan.Zero;
                var departed = slot + delay;
                var landed = departed + flight;
                if (landed > endUtc) break;
                var id = $"tmp-{runs.Count}";
                runs.Add(new SeedRun(id, region, slot, departed, landed, timetable.Capacity, boarding.Count));
                letters.AddRange(boarding.Select(l => l with { ShippedAt = departed, DeliveredAt = landed, SleighRunId = id, OnTime = landed <= l.DeadlineAt }));
            }
        }

        // Run numbers follow departure order across regions, like the live dispatcher's.
        var rename = runs.OrderBy(r => r.ScheduledAt).ThenBy(r => r.Region, StringComparer.Ordinal).ToDictionary(r => r.Id, _ => nextRunId());
        runs = runs.Select(r => r with { Id = rename[r.Id] }).OrderBy(r => r.ScheduledAt).ToList();
        letters = letters.Select(l => l with { SleighRunId = rename[l.SleighRunId] }).ToList();

        // 3. The timeline the tracking page shows.
        var events = new List<SeedEvent>(letters.Count * 6);
        foreach (var l in letters)
        {
            events.Add(new(l.Id, LetterStatus.Received, $"deadline {l.DeadlineAt:HH:mm} UTC", l.ReceivedAt));
            events.Add(new(l.Id, LetterStatus.Read, l.Nice ? $"Understood as “{l.GiftTitle}”. Nice list: confirmed." : $"Understood as “{l.GiftTitle}”.", l.ReadAt));
            events.Add(l.Nice
                ? new(l.Id, LetterStatus.Painted, $"Elf agent no. {1 + (int)(Factory.Shared.Domain.PoolCatalog.StableHash(l.Id) % 4)} painted it and put it on the shelf.", l.PaintedAt)
                : new(l.Id, LetterStatus.Coal, "A lump of coal this year — there is always next year.", l.PaintedAt));
            events.Add(new(l.Id, LetterStatus.Packed, $"Wrapped and on the {l.Region} shelf.", l.PackedAt));
            events.Add(new(l.Id, LetterStatus.Shipped, $"Loaded on sleigh {l.SleighRunId} heading for {l.Region}.", l.ShippedAt));
            events.Add(new(l.Id, LetterStatus.Delivered, l.OnTime ? "Delivered on time. Your gift joins the gallery." : "Delivered — a little late, but delivered.", l.DeliveredAt));
        }
        return new SeedHistory(letters, events, runs);
    }
}
