using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Dapper;
using ElfWriter.Traffic;
using Factory.Shared;
using Factory.Shared.Db;
using Factory.Shared.Domain;
using Npgsql;
using NpgsqlTypes;

namespace ElfWriter.Workers;

/// <summary>First start only: seeds 24 h of backdated history straight into the DB (factory_meta 'seeded' marks it done).</summary>
public sealed class HistorySeeder(NpgsqlDataSource db, LetterPool pool, WriterOptions options, ILogger<HistorySeeder> logger) : BackgroundService
{
    private const long LockKey = 0x5EED;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Done => _done.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                if (options.LocalPoolDir is not null) await UploadLocalPoolAsync(stoppingToken);
                await SeedAsync(stoppingToken);
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < 20)
            {
                logger.LogWarning("Seeding not done yet (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Seeding failed; writing live letters anyway");
                break;
            }
        }
        _done.TrySetResult();
    }

    private async Task SeedAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        // Wait for the schema (migrations run in every service).
        await conn.ExecuteAsync(new CommandDefinition("select 1 from factory.factory_meta limit 1", cancellationToken: ct));
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition($"select pg_advisory_xact_lock({LockKey})", transaction: tx, cancellationToken: ct));
        if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("select count(*)::int from factory.factory_meta where key = 'seeded'", transaction: tx, cancellationToken: ct)) > 0)
        {
            logger.LogInformation("History already seeded");
            return;
        }
        if (options.SeedHours <= 0)
        {
            await MarkAsync(conn, tx, "skipped", ct);
            await tx.CommitAsync(ct);
            return;
        }

        var baseUrl = options.GiftsPublicBaseUrl ?? Env.Str(FactoryEnv.StorageBlobEndpoint)?.TrimEnd('/') ?? "";
        var end = DateTime.UtcNow.AddMinutes(-10);
        var ids = new Queue<long>(await conn.QueryAsync<long>(new CommandDefinition(
            "select nextval('factory.sleigh_run_seq') from generate_series(1, @n)",
            new { n = (int)(options.SeedHours * 60 / Math.Max(options.SleighIntervalMinutes, 1) * 3 + 10) }, tx, cancellationToken: ct)));
        var history = HistoryBuilder.Build(options, pool, end, new Random(), () => $"SL-{ids.Dequeue():0000}",
            title => $"{baseUrl}/gifts/pool/{PoolCatalog.Pick(title, options.PoolSize)}.png");

        await using (var w = await conn.BeginBinaryImportAsync("copy factory.sleigh_runs (id, region, scheduled_at, departed_at, landed_at, eta_at, capacity, gifts, status) from stdin (format binary)", ct))
        {
            foreach (var r in history.Runs)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(r.Id, ct); await w.WriteAsync(r.Region, ct);
                await w.WriteAsync(r.ScheduledAt, NpgsqlDbType.TimestampTz, ct); await w.WriteAsync(r.DepartedAt, NpgsqlDbType.TimestampTz, ct);
                await w.WriteAsync(r.LandedAt, NpgsqlDbType.TimestampTz, ct); await w.WriteAsync(r.LandedAt, NpgsqlDbType.TimestampTz, ct);
                await w.WriteAsync(r.Capacity, ct); await w.WriteAsync(r.Gifts, ct); await w.WriteAsync("landed", ct);
            }
            await w.CompleteAsync(ct);
        }
        await using (var w = await conn.BeginBinaryImportAsync("""
            copy factory.letters (id, child_name, country, region, letter_text, language, nice, gift_title, gift_prompt, image_url, status, synthetic,
              received_at, deadline_at, read_at, painted_at, packed_at, shipped_at, delivered_at, sleigh_run_id, on_time) from stdin (format binary)
            """, ct))
        {
            foreach (var l in history.Letters)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(l.Id, ct);
                if (l.ChildName is null) await w.WriteNullAsync(ct); else await w.WriteAsync(l.ChildName, ct);
                await w.WriteAsync(l.Country, ct); await w.WriteAsync(l.Region, ct); await w.WriteAsync(l.Text, ct); await w.WriteAsync(l.Language, ct);
                await w.WriteAsync(l.Nice, ct); await w.WriteAsync(l.GiftTitle, ct); await w.WriteAsync(l.GiftTitle, ct);
                if (l.ImageUrl is null) await w.WriteNullAsync(ct); else await w.WriteAsync(l.ImageUrl, ct);
                await w.WriteAsync(LetterStatus.Delivered, ct); await w.WriteAsync(true, ct);
                foreach (var t in new[] { l.ReceivedAt, l.DeadlineAt, l.ReadAt, l.PaintedAt, l.PackedAt, l.ShippedAt, l.DeliveredAt })
                    await w.WriteAsync(t, NpgsqlDbType.TimestampTz, ct);
                await w.WriteAsync(l.SleighRunId, ct); await w.WriteAsync(l.OnTime, ct);
            }
            await w.CompleteAsync(ct);
        }
        await using (var w = await conn.BeginBinaryImportAsync("copy factory.letter_events (letter_id, stage, detail, at) from stdin (format binary)", ct))
        {
            foreach (var e in history.Events)
            {
                await w.StartRowAsync(ct);
                await w.WriteAsync(e.LetterId, ct); await w.WriteAsync(e.Stage, ct); await w.WriteAsync(e.Detail, ct);
                await w.WriteAsync(e.At, NpgsqlDbType.TimestampTz, ct);
            }
            await w.CompleteAsync(ct);
        }
        await MarkAsync(conn, tx, $"{history.Letters.Count} letters, {history.Runs.Count} sleigh runs", ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Seeded {Letters} letters and {Runs} sleigh runs of history", history.Letters.Count, history.Runs.Count);
    }

    private static Task MarkAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string value, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("insert into factory.factory_meta(key, value) values ('seeded', @value) on conflict (key) do nothing", new { value }, tx, cancellationToken: ct));

    /// <summary>Local compose only: put the bundled sample gifts into Azurite as gifts/pool/{i}.png for i &lt; POOL_SIZE.</summary>
    private async Task UploadLocalPoolAsync(CancellationToken ct)
    {
        var conn = Env.Str(FactoryEnv.StorageConnection);
        if (conn is null || !Directory.Exists(options.LocalPoolDir)) return;
        var service = new BlobServiceClient(conn);
        var gifts = service.GetBlobContainerClient("gifts");
        await gifts.CreateIfNotExistsAsync(PublicAccessType.Blob, cancellationToken: ct);
        await service.GetBlobContainerClient("letters-synthetic").CreateIfNotExistsAsync(cancellationToken: ct);
        var files = Directory.GetFiles(options.LocalPoolDir!, "*.png")
            .Select(f => (Index: int.TryParse(Path.GetFileNameWithoutExtension(f), out var i) ? i : -1, Path: f)).Where(f => f.Index >= 0).OrderBy(f => f.Index).ToList();
        if (files.Count == 0) return;
        for (var i = 0; i < Math.Min(options.PoolSize, PoolCatalog.Gifts.Count); i++)
        {
            var blob = gifts.GetBlobClient($"pool/{i}.png");
            if (await blob.ExistsAsync(ct)) continue;
            var own = files.FirstOrDefault(f => f.Index == i % 40);
            var path = own.Path ?? files[i % files.Count].Path;
            await blob.UploadAsync(path, new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "image/png" } }, ct);
        }
        logger.LogInformation("Local image pool ready in Azurite");
    }
}
