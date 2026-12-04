using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Dapper;
using Factory.Shared;
using Factory.Shared.Api;
using Factory.Shared.Contracts;
using Factory.Shared.Domain;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using LettersApi.Services;
using Npgsql;

namespace LettersApi.Endpoints;

public static class LetterEndpoints
{
    public static void MapLetterEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/letters", CreateAsync).AddEndpointFilter(CountSubmission);
        app.MapGet("/api/letters/{id}", GetAsync);
    }

    // SLI counter for letter intake: one increment per submission, labelled by outcome and speed (see FactoryMetrics).
    private static readonly double SloSeconds = Math.Max(1, Env.Int("LETTER_LATENCY_SLO_MS", 500)) / 1000.0;

    private static async ValueTask<object?> CountSubmission(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var metrics = ctx.HttpContext.RequestServices.GetRequiredService<FactoryMetrics>();
        var started = Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            var result = await next(ctx);
            var status = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
            outcome = status >= 500 ? "error" : status >= 400 ? "rejected" : "accepted";
            return result;
        }
        finally
        {
            var speed = Stopwatch.GetElapsedTime(started).TotalSeconds <= SloSeconds ? "fast" : "slow";
            metrics.LettersSubmitted.Add(1, new("outcome", outcome), new("speed", speed));
        }
    }

    private static async Task<IResult> CreateAsync(
        CreateLetterRequest req, HttpContext ctx, NpgsqlDataSource db, ServiceBusSender sender, Turnstile turnstile,
        ContentGuard guard, ApiOptions options, FactoryMetrics metrics, ILogger<LetterEndpointsLog> logger, CancellationToken ct)
    {
        var elfWriter = ClientIp.IsElfWriter(ctx, options);
        var synthetic = req.Synthetic && elfWriter;
        var v = LetterValidation.Validate(req);
        if (!v.Ok) return Results.ValidationProblem(v.Errors.ToDictionary(e => e.Key, e => new[] { e.Value }));

        if (!elfWriter && !await turnstile.VerifyAsync(req.TurnstileToken, ClientIp.Of(ctx), ct))
            return Results.Problem(title: "The elves could not check you are a human. Please try again.", statusCode: StatusCodes.Status403Forbidden);

        var id = Ids.NewLetterId();
        var region = Regions.ForCountry(v.Country);
        Activity.Current.Tag(id, region, synthetic);

        if (!synthetic && !await guard.IsAllowedAsync(v.Text, id, ct))
            return Results.Problem(title: "The elves can't take this letter. Could you write it a bit differently?", statusCode: StatusCodes.Status422UnprocessableEntity);

        var now = DateTime.UtcNow;
        var deadline = now.AddMinutes(options.DeadlineMinutes);
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                insert into factory.letters (id, child_name, country, region, letter_text, status, synthetic, real_image, received_at, deadline_at, nice)
                values (@id, @name, @country, @region, @text, 'received', @synthetic, @realImage, @now, @deadline, @nice);
                insert into factory.letter_events (letter_id, stage, detail, at) values (@id, 'received', @detail, @now);
                """,
                new { id, name = v.Name, country = v.Country, region, text = v.Text, synthetic, realImage = !synthetic || req.RealImage, now, deadline, nice = (bool?)null,
                      detail = $"deadline {deadline:HH:mm} UTC" }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }

        await sender.SendMessageAsync(FactoryBus.ToMessage(new LetterReceived(id, v.Country, region, synthetic, now), id, synthetic, region), ct);
        metrics.LettersReceived.Add(1, new("country", v.Country), new("synthetic", synthetic ? "true" : "false"));
        logger.LogInformation("Letter {LetterId} received at {Stage} for {Region}", id, "received", region);

        return Results.Accepted($"/api/letters/{id}", new CreateLetterResponse(id, LetterStatus.Received, deadline));
    }

    private static async Task<IResult> GetAsync(string id, NpgsqlDataSource db, ApiOptions options, CancellationToken ct)
    {
        if (id.Length is < 10 or > 40) return Results.NotFound();
        await using var conn = await db.OpenConnectionAsync(ct);
        var l = await conn.QueryFirstOrDefaultAsync<LetterRow>(new CommandDefinition("""
            select l.id, l.child_name, l.country, l.region, l.status, l.nice, l.gift_title, l.image_url, l.synthetic,
                   l.received_at, l.deadline_at, l.read_at, l.painted_at, l.packed_at, l.shipped_at, l.delivered_at,
                   l.sleigh_run_id, l.on_time, s.eta_at
            from factory.letters l left join factory.sleigh_runs s on s.id = l.sleigh_run_id
            where l.id = @id
            """, new { id = id.ToUpperInvariant() }, cancellationToken: ct));
        if (l is null) return Results.NotFound();
        var events = (await conn.QueryAsync<EventRow>(new CommandDefinition(
            "select stage, detail, at from factory.letter_events where letter_id = @id order by at, id", new { id = l.Id }, cancellationToken: ct)))
            .Select(e => new LetterEventDto(e.Stage, e.Detail, Time.Utc(e.At))).ToList();
        Activity.Current.Tag(l.Id, l.Region, l.Synthetic);
        // Queue position: letters in the same workshop lane (real vs synthetic) that were read before this one and are still waiting.
        int? queueAhead = null;
        if (l.Status == LetterStatus.Read && l.Nice == true && l.ReadAt is { } readAt)
        {
            queueAhead = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                select count(*) from factory.letters
                where status = 'read' and nice and synthetic = @synthetic and read_at < @readAt
                """, new { synthetic = l.Synthetic, readAt }, cancellationToken: ct));
        }
        // On the shelf: which sleigh is loading for the region and when it is due to leave (the dispatcher keeps one open run per region).
        NextDepartureDto? next = null;
        if (l.Status == LetterStatus.Packed)
        {
            var run = await conn.QueryFirstOrDefaultAsync<NextRunRow>(new CommandDefinition("""
                select id, scheduled_at, status, gifts, capacity from factory.sleigh_runs
                where region = @region and status in ('loading','boarding','grounded') order by scheduled_at limit 1
                """, new { region = l.Region }, cancellationToken: ct));
            if (run is not null) next = new NextDepartureDto(run.Id, Time.Utc(run.ScheduledAt), run.Status, run.Gifts, run.Capacity);
        }
        return Results.Ok(new LetterDto(l.Id, l.ChildName, l.Country, l.Region, l.Status, l.Nice, l.GiftTitle, l.ImageUrl, l.Synthetic,
            Time.Utc(l.ReceivedAt), Time.Utc(l.DeadlineAt), Time.Utc(l.ReadAt), Time.Utc(l.PaintedAt), Time.Utc(l.PackedAt), Time.Utc(l.ShippedAt),
            Time.Utc(l.DeliveredAt), Time.Utc(l.EtaAt), l.SleighRunId, l.OnTime, events, queueAhead, next));
    }

    private sealed record LetterRow(string Id, string? ChildName, string Country, string Region, string Status, bool? Nice, string? GiftTitle, string? ImageUrl,
        bool Synthetic, DateTime ReceivedAt, DateTime DeadlineAt, DateTime? ReadAt, DateTime? PaintedAt, DateTime? PackedAt, DateTime? ShippedAt,
        DateTime? DeliveredAt, string? SleighRunId, bool? OnTime, DateTime? EtaAt);

    private sealed record EventRow(string Stage, string? Detail, DateTime At);

    private sealed record NextRunRow(string Id, DateTime ScheduledAt, string Status, int Gifts, int Capacity);
}

/// <summary>Logger category for letter endpoints.</summary>
public sealed class LetterEndpointsLog;
