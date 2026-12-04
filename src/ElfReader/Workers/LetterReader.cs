using Azure.Messaging.ServiceBus;
using Dapper;
using ElfReader.Elves;
using Factory.Shared.Contracts;
using Factory.Shared.Domain;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using Npgsql;

namespace ElfReader.Workers;

/// <summary>sub elf-reader → GPT-4o-mini → queue gift-specs (nice) or finished-goods with coal=true (naughty).</summary>
public sealed class LetterReader(
    ServiceBusClient client, NpgsqlDataSource db, IElf elf, OfflineElf offlineElf, ReaderOptions options, FactoryMetrics metrics, ILogger<LetterReader> logger)
    : QueueWorker<LetterReceived>(client, logger)
{
    private readonly ServiceBusSender _specs = client.CreateSender(Entities.GiftSpecsQueue);
    private readonly ServiceBusSender _specsPriority = client.CreateSender(Entities.GiftSpecsPriorityQueue);
    private ServiceBusSender SpecsFor(bool synthetic) => synthetic ? _specs : _specsPriority;
    private readonly ServiceBusSender _goods = client.CreateSender(Entities.FinishedGoodsQueue);

    protected override string Stage => "read";
    protected override string EntityPath => Entities.LettersTopic;
    protected override string? SubscriptionName => Entities.ElfReaderSubscription;
    protected override int Concurrency => options.Concurrency;

    protected override (string, string?, bool) Describe(LetterReceived m) => (m.LetterId, m.Region, m.Synthetic);

    protected override async Task<Handled> HandleAsync(LetterReceived m, ProcessMessageEventArgs args, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var letter = await conn.QueryFirstOrDefaultAsync<LetterRow>(new CommandDefinition(
            "select status, letter_text, nice, gift_title, gift_prompt, real_image from factory.letters where id = @id", new { id = m.LetterId }, cancellationToken: ct));
        if (letter is null)
        {
            Logger.LogWarning("Letter {LetterId} not found at {Stage}; dropping message", m.LetterId, Stage);
            return Handled.Complete;
        }

        // Idempotency: already read → just make sure the next message exists (the previous attempt may have died before publishing).
        if (LetterStatus.AtOrBeyond(letter.Status, LetterStatus.Read))
        {
            if (letter.Status == LetterStatus.Read && letter.Nice == true && letter.GiftTitle is not null)
                await SpecsFor(m.Synthetic).SendMessageAsync(FactoryBus.ToMessage(new GiftSpecReady(m.LetterId, letter.GiftTitle, letter.GiftPrompt ?? letter.GiftTitle, true, m.Synthetic, DateTimeOffset.UtcNow, 0, letter.RealImage, m.Region), m.LetterId, m.Synthetic, m.Region), ct);
            return Handled.Complete;
        }

        // Chaos knobs (F4): no effect unless set.
        if (options.LatencyMs > 0) await Task.Delay(options.LatencyMs, ct);
        if (options.FailRate > 0 && Random.Shared.NextDouble() < options.FailRate)
            throw new ElfConfusedException("chaos: the elf dropped the letter (ER_FAIL_RATE)");

        // Cost knob: a share of synthetic letters can skip the model (ER_SYNTHETIC_MODEL_RATIO); real letters never do.
        var reader = m.Synthetic && options.SyntheticModelRatio < 1 && Random.Shared.NextDouble() >= options.SyntheticModelRatio ? offlineElf : elf;
        var order = await reader.ReadAsync(letter.LetterText, ct);
        var score = Math.Clamp(order.NiceScore, 0.2, 1.0);
        var nice = score >= options.NiceThreshold;
        var title = Trim(order.GiftTitle, 80);
        var prompt = Trim(order.ImagePrompt, 400);
        var now = DateTime.UtcNow;

        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var updated = await conn.ExecuteAsync(new CommandDefinition("""
                update factory.letters set status = 'read', read_at = @now, nice = @nice, gift_title = @title, gift_prompt = @prompt, language = @lang
                where id = @id and status = 'received'
                """, new { id = m.LetterId, now, nice, title, prompt, lang = Trim(order.Language, 16) }, tx, cancellationToken: ct));
            if (updated == 1)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "insert into factory.letter_events(letter_id, stage, detail, at) values (@id, 'read', @detail, @now)",
                    new { id = m.LetterId, now, detail = nice ? $"Understood as “{title}”. Nice list: confirmed." : $"Understood as “{title}”." }, tx, cancellationToken: ct));
                if (!nice)
                {
                    await conn.ExecuteAsync(new CommandDefinition("""
                        update factory.letters set status = 'coal', painted_at = @now where id = @id and status = 'read';
                        insert into factory.letter_events(letter_id, stage, detail, at) values (@id, 'coal', 'A lump of coal this year — there is always next year.', @now);
                        """, new { id = m.LetterId, now }, tx, cancellationToken: ct));
                }
            }
            await tx.CommitAsync(ct);
        }

        if (nice)
        {
            await SpecsFor(m.Synthetic).SendMessageAsync(FactoryBus.ToMessage(new GiftSpecReady(m.LetterId, title, prompt, true, m.Synthetic, DateTimeOffset.UtcNow, 0, letter.RealImage, m.Region), m.LetterId, m.Synthetic, m.Region), ct);
        }
        else
        {
            metrics.LettersNaughty.Add(1);
            await _goods.SendMessageAsync(FactoryBus.ToMessage(new GoodsFinished(m.LetterId, m.Region, null, true, m.Synthetic, DateTimeOffset.UtcNow), m.LetterId, m.Synthetic, m.Region), ct);
        }
        if (order.Safety == "redirect") Logger.LogInformation("Letter {LetterId} redirected to a safe gift at {Stage}", m.LetterId, Stage);
        Logger.LogInformation("Letter {LetterId} read at {Stage} for {Region}: nice={Nice}", m.LetterId, Stage, m.Region, nice);
        return Handled.Complete;
    }

    private static string Trim(string? s, int max) => string.IsNullOrWhiteSpace(s) ? "a wrapped present with a red bow" : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    private sealed record LetterRow(string Status, string LetterText, bool? Nice, string? GiftTitle, string? GiftPrompt, bool RealImage);
}

public sealed class ElfConfusedException(string message) : Exception(message);
