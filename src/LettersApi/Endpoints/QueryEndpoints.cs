using Dapper;
using Factory.Shared;
using Factory.Shared.Api;
using Factory.Shared.Domain;
using Npgsql;

namespace LettersApi.Endpoints;

/// <summary>Read side for the website: gallery, ops summary, stats. All from Postgres (not App Insights).</summary>
public static class QueryEndpoints
{
    public const int PageSize = 50;

    public static void MapQueryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/gifts", GiftsAsync);
        app.MapGet("/api/ops/summary", OpsAsync);
        app.MapGet("/api/stats", StatsAsync);
        app.MapGet("/api/catalog", () => Results.Ok(Regions.Countries.Select(c => new { code = c.Key, name = c.Value, region = Regions.ForCountry(c.Key) })));
    }

    // TODO(decision): "today" is the UTC day; the audience is mostly CET, so the boundary is 01:00 local.
    private static (DateTime? From, DateTime? To) DayRange(string? day)
    {
        var today = DateTime.UtcNow.Date;
        return day?.ToLowerInvariant() switch
        {
            "today" => (today, null),
            "yesterday" => (today.AddDays(-1), today),
            _ => (null, null),
        };
    }

    private static async Task<IResult> GiftsAsync(string? region, string? day, string? q, string? who, int? page, NpgsqlDataSource db, CancellationToken ct)
    {
        var p = Math.Max(1, page ?? 1);
        var (from, to) = DayRange(day);
        region = Regions.All.FirstOrDefault(r => string.Equals(r, region, StringComparison.OrdinalIgnoreCase));
        var search = string.IsNullOrWhiteSpace(q) ? null : "%" + q.Trim().Replace("%", "").Replace("_", "") + "%";
        // who: children (real letters), elves (elf-writer), anything else = everyone
        bool? synthetic = who?.ToLowerInvariant() switch { "children" => false, "elves" => true, _ => null };
        const string where = """
            where l.status = 'delivered'
              and (@region::text is null or l.region = @region)
              and (@synthetic::boolean is null or l.synthetic = @synthetic)
              and (@from::timestamptz is null or l.delivered_at >= @from)
              and (@to::timestamptz is null or l.delivered_at < @to)
              and (@search::text is null or l.gift_title ilike @search or l.child_name ilike @search)
            """;
        var args = new { region, from, to, search, synthetic, limit = PageSize, offset = (p - 1) * PageSize };
        await using var conn = await db.OpenConnectionAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"select count(*) from factory.letters l {where}", args, cancellationToken: ct));
        var rows = (await conn.QueryAsync<GiftRow>(new CommandDefinition($"""
            select l.id as letter_id, case when l.nice = false then 'A lump of coal' else coalesce(l.gift_title, 'A wrapped present') end as gift_title, l.child_name, l.country, l.region, l.image_url, l.synthetic,
                   l.delivered_at, l.on_time, coalesce(l.nice = false, false) as coal, l.sleigh_run_id, s.landed_at, s.gifts as run_gifts, s.scheduled_at, s.departed_at, s.eta_at
            from factory.letters l left join factory.sleigh_runs s on s.id = l.sleigh_run_id
            {where}
            order by l.delivered_at desc, l.id desc
            limit @limit offset @offset
            """, args, cancellationToken: ct))).ToList();

        var groups = rows.GroupBy(r => r.SleighRunId ?? "—").Select(g =>
        {
            var f = g.First();
            var late = f.LandedAt is { } landed && f.EtaAt is { } eta && f.ScheduledAt is { } sch && f.DepartedAt is { } dep
                ? (int)Math.Max(0, Math.Round((dep - sch).TotalMinutes)) : 0;
            return new SleighGroupDto(g.Key, f.Region, Time.Utc(f.LandedAt), f.RunGifts ?? g.Count(), late,
                g.Select(r => new GiftDto(r.LetterId, r.GiftTitle, r.ChildName, Regions.CountryName(r.Country), r.Region, r.ImageUrl, r.Synthetic,
                    Time.Utc(r.DeliveredAt), r.OnTime, r.Coal)).ToList());
        }).ToList();
        return Results.Ok(new GiftPageDto(p, PageSize, total, groups));
    }

    private static async Task<IResult> StatsAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var s = await conn.QuerySingleAsync<StatsRow>(new CommandDefinition("""
            select
              (select count(*) from factory.letters where received_at >= date_trunc('day', now() at time zone 'utc') at time zone 'utc')::int as letters_today,
              (select count(*) from factory.letters where status = 'read')::int as in_workshop,
              (select count(*) from factory.sleigh_runs where departed_at >= date_trunc('day', now() at time zone 'utc') at time zone 'utc')::int as sleighs_departed_today,
              (select count(*) from factory.sleigh_runs where status = 'in_flight')::int as sleighs_in_air,
              (select count(*) from factory.letters where status = 'delivered')::int as gifts_delivered,
              (select count(distinct country) from factory.letters where status = 'delivered')::int as countries,
              (select count(*) from factory.sleigh_runs where departed_at is not null)::int as sleigh_runs,
              coalesce((select avg(case when on_time then 1.0 else 0.0 end) from factory.letters where delivered_at > now() - interval '24 hours'), 1.0)::float8 as on_time_ratio,
              (select scheduled_at from factory.sleigh_runs where status in ('loading','boarding') order by scheduled_at limit 1) as next_departure_at,
              (select region from factory.sleigh_runs where status in ('loading','boarding') order by scheduled_at limit 1) as next_departure_region
            """, cancellationToken: ct));
        return Results.Ok(new StatsDto(s.LettersToday, s.InWorkshop, s.SleighsDepartedToday, s.SleighsInAir, s.GiftsDelivered, s.Countries, s.SleighRuns,
            s.OnTimeRatio, Time.Utc(s.NextDepartureAt), s.NextDepartureRegion));
    }

    private static async Task<IResult> OpsAsync(NpgsqlDataSource db, ApiOptions options, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var c = await conn.QuerySingleAsync<OpsRow>(new CommandDefinition("""
            select
              (select count(*) from factory.letters where received_at >= date_trunc('day', now() at time zone 'utc') at time zone 'utc')::int as letters_today,
              coalesce((select avg(case when on_time then 1.0 else 0.0 end) from factory.letters where delivered_at > now() - interval '24 hours'), 1.0)::float8 as on_time_ratio,
              (select count(*) from factory.letters where status = 'received')::int as received,
              (select count(*) from factory.letters where status = 'read')::int as in_workshop,
              (select count(*) from factory.letters where status in ('painted','coal','packed'))::int as on_shelf,
              (select count(*) from factory.letters where status = 'shipped')::int as in_flight,
              (select count(*) from factory.letters where status = 'delivered' and delivered_at >= date_trunc('day', now() at time zone 'utc') at time zone 'utc')::int as delivered_today,
              (select count(*) from factory.letter_events where stage = 'coal' and at >= date_trunc('day', now() at time zone 'utc') at time zone 'utc')::int as coal_today,
              coalesce((select extract(epoch from avg(painted_at - read_at)) from factory.letters where painted_at > now() - interval '1 hour' and read_at is not null), 0)::float8 as paint_avg,
              coalesce((select extract(epoch from percentile_cont(0.95) within group (order by painted_at - read_at)) from factory.letters where painted_at > now() - interval '1 hour' and read_at is not null), 0)::float8 as paint_p95,
              (select count(*) from factory.letter_events where stage = 'defect' and at > now() - interval '1 hour')::int as retries_last_hour,
              (select count(*) from factory.letter_events where stage = 'waiting_budget' and at > now() - interval '1 hour')::int as waiting_budget_last_hour,
              coalesce((select images from factory.daily_budget where day = (now() at time zone 'utc')::date), 0)::int as budget_used,
              (select cap from factory.daily_budget where day = (now() at time zone 'utc')::date) as budget_cap,
              coalesce((select extract(epoch from now() - min(received_at)) from factory.letters where status = 'received'), 0)::float8 as oldest_unread_seconds
            """, cancellationToken: ct));

        // Workshop heartbeats (one row per replica, fresh within 30 s): {"busy":3,"count":4}
        var beats = (await conn.QueryAsync<string>(new CommandDefinition(
            "select value from factory.factory_meta where key like 'workshop:%' and at > now() - interval '30 seconds'", cancellationToken: ct))).ToList();
        int busy = 0, elves = 0;
        foreach (var b in beats)
        {
            var hb = System.Text.Json.JsonSerializer.Deserialize<Heartbeat>(b, Factory.Shared.Messaging.FactoryBus.Json);
            busy += hb?.Busy ?? 0;
            elves += hb?.Count ?? 0;
        }
        if (elves == 0) elves = options.ElfCount;

        var runs = (await conn.QueryAsync<RunRow>(new CommandDefinition("""
            (select * from factory.sleigh_runs where status in ('loading','boarding','grounded') order by scheduled_at limit 2)
            union all
            (select * from factory.sleigh_runs where status in ('in_flight','landed') order by scheduled_at desc limit 6)
            """, cancellationToken: ct)))
            .OrderByDescending(r => r.ScheduledAt)
            .Select(r => new SleighRunDto(r.Id, r.Region, Time.Utc(r.ScheduledAt), Time.Utc(r.DepartedAt), Time.Utc(r.LandedAt), r.Capacity, r.Gifts, r.Status, Time.Utc(r.EtaAt)))
            .ToList();

        var shelf = (await conn.QueryAsync<(string Region, int N)>(new CommandDefinition(
            "select region, count(*)::int from factory.letters where status in ('painted','coal','packed') group by region", cancellationToken: ct)))
            .ToDictionary(x => x.Region, x => x.N);
        foreach (var r in Regions.All) shelf.TryAdd(r, 0);

        var health = c.OnTimeRatio < 0.9 || c.OldestUnreadSeconds > 600 || c.WaitingBudgetLastHour > 0 || runs.Any(r => r.Status == "grounded") ? "degraded"
            : c.Received + c.InWorkshop > 200 ? "busy" : "healthy";

        return Results.Ok(new OpsSummaryDto(DateTimeOffset.UtcNow, health, c.LettersToday, c.OnTimeRatio,
            new StageCountsDto(c.Received, c.Received, c.InWorkshop, c.OnShelf, c.InFlight, c.DeliveredToday, c.CoalToday),
            runs,
            new WorkshopFloorDto(busy, elves, c.PaintAvg, c.PaintP95, c.BudgetUsed, c.BudgetCap ?? options.ImageDailyCap, c.RetriesLastHour, c.WaitingBudgetLastHour),
            shelf));
    }

    private sealed record GiftRow(string LetterId, string GiftTitle, string? ChildName, string Country, string Region, string? ImageUrl, bool Synthetic,
        DateTime DeliveredAt, bool? OnTime, bool Coal, string? SleighRunId, DateTime? LandedAt, int? RunGifts, DateTime? ScheduledAt, DateTime? DepartedAt, DateTime? EtaAt);

    private sealed record StatsRow(int LettersToday, int InWorkshop, int SleighsDepartedToday, int SleighsInAir, int GiftsDelivered, int Countries, int SleighRuns,
        double OnTimeRatio, DateTime? NextDepartureAt, string? NextDepartureRegion);

    private sealed record OpsRow(int LettersToday, double OnTimeRatio, int Received, int InWorkshop, int OnShelf, int InFlight, int DeliveredToday, int CoalToday,
        double PaintAvg, double PaintP95, int RetriesLastHour, int WaitingBudgetLastHour, int BudgetUsed, int? BudgetCap, double OldestUnreadSeconds);

    private sealed record RunRow(string Id, string Region, DateTime ScheduledAt, DateTime? DepartedAt, DateTime? LandedAt, int Capacity, int Gifts, string Status, DateTime? EtaAt);

    private sealed record Heartbeat(int Busy, int Count);
}
