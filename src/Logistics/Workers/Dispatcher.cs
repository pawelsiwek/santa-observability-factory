using Dapper;
using Factory.Shared.Domain;
using Factory.Shared.Telemetry;
using Npgsql;

namespace Logistics.Workers;

/// <summary>
/// The timetable: every tick, under a transaction-scoped advisory lock (safe with several replicas), per region
/// ensure a loading sleigh exists, board / depart it on schedule or when full, and land sleighs whose ETA passed.
/// </summary>
public sealed class Dispatcher(NpgsqlDataSource db, LogisticsOptions options, FactoryMetrics metrics, ILogger<Dispatcher> logger) : BackgroundService
{
    private const long LockKey = 0x51E16;
    private DateTime _lastPurge = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Tick);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Dispatcher tick failed at {Stage}", "shipped");
            }
        }
    }

    public async Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition($"select pg_try_advisory_xact_lock({LockKey})", transaction: tx, cancellationToken: ct)))
            return;

        var timetable = options.Timetable;
        await LandAsync(conn, tx, now, ct);
        foreach (var region in Regions.All)
            await DispatchRegionAsync(conn, tx, timetable, region, now, ct);
        await tx.CommitAsync(ct);

        if (now.UtcDateTime - _lastPurge > TimeSpan.FromHours(1))
        {
            _lastPurge = now.UtcDateTime;
            var purged = await conn.ExecuteScalarAsync<int>(new CommandDefinition("select factory.purge_old_letters()", cancellationToken: ct));
            if (purged > 0) logger.LogInformation("Purged {Count} letters older than 30 days", purged);
        }
    }

    private async Task DispatchRegionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Timetable timetable, string region, DateTimeOffset now, CancellationToken ct)
    {
        var run = await conn.QueryFirstOrDefaultAsync<RunRow>(new CommandDefinition(
            "select id, scheduled_at, status from factory.sleigh_runs where region = @region and status in ('loading','boarding','grounded') order by scheduled_at limit 1",
            new { region }, tx, cancellationToken: ct));
        if (run is null)
        {
            var id = await NextRunIdAsync(conn, tx, ct);
            var scheduled = timetable.NextDeparture(region, now);
            await conn.ExecuteAsync(new CommandDefinition(
                "insert into factory.sleigh_runs(id, region, scheduled_at, capacity, status) values (@id, @region, @scheduled, @capacity, 'loading')",
                new { id, region, scheduled = scheduled.UtcDateTime, capacity = timetable.Capacity }, tx, cancellationToken: ct));
            return;
        }

        var loaded = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(*)::int from factory.letters where region = @region and status = 'packed'", new { region }, tx, cancellationToken: ct));
        var scheduledAt = Factory.Shared.Time.Utc(run.ScheduledAt);
        var decision = timetable.ShouldDepart(scheduledAt, loaded, now, options.Grounded);

        switch (decision)
        {
            case DepartureDecision.Grounded:
                if (run.Status != "grounded")
                {
                    await SetStatus(conn, tx, run.Id, "grounded", Math.Min(loaded, timetable.Capacity), ct);
                    logger.LogWarning("Sleigh {SleighRun} for {Region} grounded at {Stage}", run.Id, region, "shipped");
                }
                break;
            case DepartureDecision.Wait:
                var status = scheduledAt - now <= options.BoardingWindow && loaded > 0 ? "boarding" : "loading";
                await SetStatus(conn, tx, run.Id, status, Math.Min(loaded, timetable.Capacity), ct);
                break;
            case DepartureDecision.EmptySkip:
                // Nobody to fly to: the slot moves to the next departure (same run number).
                await conn.ExecuteAsync(new CommandDefinition("update factory.sleigh_runs set scheduled_at = @next, status = 'loading', gifts = 0 where id = @id",
                    new { id = run.Id, next = timetable.NextDeparture(region, now).UtcDateTime }, tx, cancellationToken: ct));
                break;
            case DepartureDecision.OnSchedule:
            case DepartureDecision.Full:
                await DepartAsync(conn, tx, run, region, timetable, now, ct);
                break;
        }
    }

    private async Task DepartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, RunRow run, string region, Timetable timetable, DateTimeOffset now, CancellationToken ct)
    {
        var eta = now + options.FlightTime(region);
        var gifts = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            with boarded as (
              update factory.letters l set status = 'shipped', shipped_at = @now, sleigh_run_id = @id
              where l.id in (select id from factory.letters where region = @region and status = 'packed' order by packed_at, id limit @capacity for update skip locked)
              returning l.id
            ), ev as (
              insert into factory.letter_events(letter_id, stage, detail, at)
              select id, 'shipped', @detail, @now from boarded
            )
            select count(*)::int from boarded
            """, new { id = run.Id, region, now = now.UtcDateTime, capacity = timetable.Capacity, detail = $"Loaded on sleigh {run.Id} heading for {region}." }, tx, cancellationToken: ct));

        await conn.ExecuteAsync(new CommandDefinition(
            "update factory.sleigh_runs set status = 'in_flight', departed_at = @now, gifts = @gifts, eta_at = @eta where id = @id",
            new { id = run.Id, now = now.UtcDateTime, gifts, eta = eta.UtcDateTime }, tx, cancellationToken: ct));

        var delay = Math.Max(0, (now - Factory.Shared.Time.Utc(run.ScheduledAt)).TotalSeconds);
        var tags = new KeyValuePair<string, object?>("region", region);
        metrics.SleighDispatches.Add(1, tags);
        metrics.SleighLoadFactor.Record((double)gifts / timetable.Capacity, tags);
        metrics.SleighDepartureDelay.Record(delay, tags);
        logger.LogInformation("Sleigh {SleighRun} departed for {Region} with {Gifts} gifts at {Stage}, {Delay:F0} s late", run.Id, region, gifts, "shipped", delay);
    }

    private async Task LandAsync(NpgsqlConnection conn, NpgsqlTransaction tx, DateTimeOffset now, CancellationToken ct)
    {
        var landed = (await conn.QueryAsync<(string Id, string Region)>(new CommandDefinition(
            "update factory.sleigh_runs set status = 'landed', landed_at = @now where status = 'in_flight' and eta_at <= @now returning id, region",
            new { now = now.UtcDateTime }, tx, cancellationToken: ct))).ToList();
        foreach (var (id, region) in landed)
        {
            var delivered = (await conn.QueryAsync<(DateTime ReceivedAt, bool OnTime)>(new CommandDefinition("""
                with d as (
                  update factory.letters set status = 'delivered', delivered_at = @now, on_time = (@now <= deadline_at)
                  where sleigh_run_id = @id and status = 'shipped'
                  returning id, received_at, on_time
                ), ev as (
                  insert into factory.letter_events(letter_id, stage, detail, at)
                  select id, 'delivered', case when on_time then 'Delivered on time. Your gift joins the gallery.' else 'Delivered — a little late, but delivered.' end, @now from d
                )
                select received_at, on_time from d
                """, new { id, now = now.UtcDateTime }, tx, cancellationToken: ct))).ToList();
            foreach (var g in delivered)
            {
                metrics.GiftsDelivered.Add(1, new("region", region), new("on_time", g.OnTime ? "true" : "false"));
                metrics.TimeToDelivery.Record((now - Factory.Shared.Time.Utc(g.ReceivedAt)).TotalSeconds, new KeyValuePair<string, object?>("region", region));
            }
            logger.LogInformation("Sleigh {SleighRun} landed in {Region} with {Gifts} gifts at {Stage}", id, region, delivered.Count, "delivered");
        }
    }

    private static Task SetStatus(NpgsqlConnection conn, NpgsqlTransaction tx, string id, string status, int gifts, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("update factory.sleigh_runs set status = @status, gifts = @gifts where id = @id", new { id, status, gifts }, tx, cancellationToken: ct));

    public static async Task<string> NextRunIdAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        $"SL-{await conn.ExecuteScalarAsync<long>(new CommandDefinition("select nextval('factory.sleigh_run_seq')", transaction: tx, cancellationToken: ct)):0000}";

    private sealed record RunRow(string Id, DateTime ScheduledAt, string Status);
}
