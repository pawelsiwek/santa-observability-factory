using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Dapper;
using Factory.Shared.Contracts;
using Factory.Shared.Domain;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using Npgsql;
using Workshop.Painting;

namespace Workshop.Workers;

/// <summary>queue gift-specs → (image model | cached pool) → Blob → queue finished-goods. ELF_COUNT concurrent elf agents.</summary>
public class GiftPainter(
    ServiceBusClient client, NpgsqlDataSource db, ImageBudget budget, GiftStore store, IServiceProvider services,
    WorkshopOptions options, ElfFloor floor, FactoryMetrics metrics, ILogger<GiftPainter> logger)
    : QueueWorker<GiftSpecReady>(client, logger)
{
    private readonly ServiceBusSender _specs = client.CreateSender(Entities.GiftSpecsQueue);
    private readonly ServiceBusSender _specsPriority = client.CreateSender(Entities.GiftSpecsPriorityQueue);
    private ServiceBusSender SpecsFor(bool synthetic) => synthetic ? _specs : _specsPriority;
    private readonly ServiceBusSender _goods = client.CreateSender(Entities.FinishedGoodsQueue);

    protected override string Stage => "painted";
    protected override string EntityPath => Entities.GiftSpecsQueue;
    protected override int Concurrency => options.ElfCount;
    protected WorkshopOptions Options => options;

    protected override (string, string?, bool) Describe(GiftSpecReady m) => (m.LetterId, m.Region, m.Synthetic);

    protected override async Task<Handled> HandleAsync(GiftSpecReady m, ProcessMessageEventArgs args, CancellationToken ct)
    {
        using var elf = floor.Enter();
        // F2: per-image working buffer. Touch every page so the memory is really committed (OOMKilled under a tight limit).
        byte[]? buffer = null;
        if (options.ImageBufferMb > 0)
        {
            buffer = new byte[options.ImageBufferMb * 1024 * 1024];
            for (var i = 0; i < buffer.Length; i += 4096) buffer[i] = 1;
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        var letter = await conn.QueryFirstOrDefaultAsync<(string Status, string Region)?>(new CommandDefinition(
            "select status, region from factory.letters where id = @id", new { id = m.LetterId }, cancellationToken: ct));
        if (letter is null) return Handled.Complete;
        var region = letter.Value.Region;
        if (LetterStatus.AtOrBeyond(letter.Value.Status, LetterStatus.Painted))
        {
            // Painted before but the finished-goods publish may have been lost: logistics is idempotent, so re-send.
            if (letter.Value.Status == LetterStatus.Painted)
                await _goods.SendMessageAsync(FactoryBus.ToMessage(new GoodsFinished(m.LetterId, region, null, false, m.Synthetic, DateTimeOffset.UtcNow), m.LetterId, m.Synthetic, region), ct);
            return Handled.Complete;
        }

        var sw = Stopwatch.StartNew();

        // Quality control: a small share of gifts come out wrong and go back on the queue.
        if (options.DefectRate > 0 && m.Attempt < options.MaxDefectRequeues && Random.Shared.NextDouble() < options.DefectRate)
        {
            metrics.DefectRate.Record(1);
            await Event(conn, m.LetterId, LetterStatus.Defect, "Wobbly wheel — back to the easel.", ct);
            Logger.LogWarning("Letter {LetterId} defect at {Stage} in {Region}; re-queued", m.LetterId, Stage, region);
            await SpecsFor(m.Synthetic).SendMessageAsync(FactoryBus.ToMessage(m with { Attempt = m.Attempt + 1, OccurredAt = DateTimeOffset.UtcNow }, m.LetterId, m.Synthetic, region), ct);
            return Handled.Complete;
        }

        string imageUrl;
        string source;
        var usePool = (m.Synthetic && !m.RealImage) || options.Offline;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!usePool && !await budget.TryReserveAsync(options.ImageDailyCap, today, ct,
                limit: m.Synthetic ? options.ImageDailyCap - options.ImageRealReserve : null))
        {
            if (m.Synthetic)
            {
                // A synthetic REAL_IMAGE draw only keeps the image model's metrics alive; it never waits and never
                // takes the children's reserve. Out of budget → paint from the pool like every other synthetic letter.
                // TODO(decision): F5 (IMAGE_DAILY_CAP=10) now stalls only real letters; synthetic ones keep flowing.
                usePool = true;
            }
            else
            {
                await Event(conn, m.LetterId, LetterStatus.WaitingBudget, $"Today's {options.ImageDailyCap} pictures are painted; waiting for more paint.", ct);
                Logger.LogWarning("Letter {LetterId} waiting for budget at {Stage} in {Region}", m.LetterId, Stage, region);
                // Back to the priority lane it came from, not behind the synthetic load.
                await RescheduleAsync(SpecsFor(m.Synthetic), args, options.BudgetBackoff, ct);
                return Handled.Settled;
            }
        }

        if (usePool)
        {
            // Synthetic letters simulate production time PRODUCTION_SECONDS ± 30 % and draw from the cached pool.
            var seconds = options.ProductionSeconds * (0.7 + Random.Shared.NextDouble() * 0.6);
            await Task.Delay(TimeSpan.FromSeconds(seconds), ct);
            imageUrl = store.PoolUrl(PoolCatalog.Pick(m.GiftTitle, options.PoolSize));
            source = "pool";
        }
        else
        {
            PaintResult result;
            try
            {
                var painter = services.GetRequiredService<ImagePainter>();
                result = await painter.PaintAsync(m.LetterId, m.ImagePrompt, ct);
            }
            catch
            {
                await budget.ReleaseAsync(today, CancellationToken.None);
                throw;
            }

            if (result.Outcome == PaintOutcome.ContentFilter)
            {
                await budget.ReleaseAsync(today, ct);
                metrics.DefectRate.Record(1);
                if (m.ImagePrompt != PromptTemplate.GenericGift)
                {
                    await Event(conn, m.LetterId, LetterStatus.Defect, "content_filter", ct);
                    await SpecsFor(m.Synthetic).SendMessageAsync(FactoryBus.ToMessage(m with { ImagePrompt = PromptTemplate.GenericGift, GiftTitle = "A wrapped present", Attempt = m.Attempt + 1 }, m.LetterId, m.Synthetic, region), ct);
                    return Handled.Complete;
                }
                await MarkCoalAsync(conn, m, region, ct);
                return Handled.Complete;
            }

            imageUrl = await store.UploadAsync(m.LetterId, result.Png!, ct);
            source = "model";
        }

        var now = DateTime.UtcNow;
        var updated = await conn.ExecuteAsync(new CommandDefinition("""
            update factory.letters set status = 'painted', painted_at = @now, image_url = @imageUrl where id = @id and status = 'read';
            """, new { id = m.LetterId, now, imageUrl }, cancellationToken: ct));
        if (updated == 1)
            await Event(conn, m.LetterId, LetterStatus.Painted, $"Elf agent no. {elf.Number} painted it in {Format(sw.Elapsed)} and put it on the shelf.", ct);

        metrics.DefectRate.Record(0);
        metrics.GiftsPainted.Add(1, new KeyValuePair<string, object?>("source", source));
        metrics.ProductionThroughput.Add(1);
        await _goods.SendMessageAsync(FactoryBus.ToMessage(new GoodsFinished(m.LetterId, region, imageUrl, false, m.Synthetic, DateTimeOffset.UtcNow), m.LetterId, m.Synthetic, region), ct);
        GC.KeepAlive(buffer);
        return Handled.Complete;
    }

    private async Task MarkCoalAsync(NpgsqlConnection conn, GiftSpecReady m, string region, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("""
            update factory.letters set status = 'coal', painted_at = now() where id = @id and status = 'read';
            insert into factory.letter_events(letter_id, stage, detail) values (@id, 'coal', 'The paint shop could not paint this one.');
            """, new { id = m.LetterId }, cancellationToken: ct));
        await _goods.SendMessageAsync(FactoryBus.ToMessage(new GoodsFinished(m.LetterId, region, null, true, m.Synthetic, DateTimeOffset.UtcNow), m.LetterId, m.Synthetic, region), ct);
    }

    private static Task Event(NpgsqlConnection conn, string id, string stage, string detail, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("insert into factory.letter_events(letter_id, stage, detail) values (@id, @stage, @detail)", new { id, stage, detail }, cancellationToken: ct));

    private static string Format(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(1, t.Seconds)} s";
}

/// <summary>Same painter on gift-specs-priority: real children's letters get their own elves and never queue behind synthetic load.</summary>
public sealed class PriorityGiftPainter(
    ServiceBusClient client, NpgsqlDataSource db, ImageBudget budget, GiftStore store, IServiceProvider services,
    WorkshopOptions options, ElfFloor floor, FactoryMetrics metrics, ILogger<GiftPainter> logger)
    : GiftPainter(client, db, budget, store, services, options, floor, metrics, logger)
{
    protected override string EntityPath => Entities.GiftSpecsPriorityQueue;
    protected override int Concurrency => Math.Max(1, Options.PriorityElfCount);
}
