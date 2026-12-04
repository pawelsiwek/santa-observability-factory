using Azure.Messaging.ServiceBus;
using Dapper;
using Factory.Shared.Contracts;
using Factory.Shared.Messaging;
using Npgsql;

namespace LettersApi.Services;

/// <summary>
/// Safety net for the gap between DB insert and publish: letters still 'received' after 3 min with exactly one 'received' event
/// are re-published once. elf-reader is idempotent, so a duplicate is harmless.
/// </summary>
public sealed class StuckLetterSweeper(NpgsqlDataSource db, ServiceBusSender sender, ILogger<StuckLetterSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var conn = await db.OpenConnectionAsync(stoppingToken);
                var stuck = (await conn.QueryAsync<(string Id, string Country, string Region, bool Synthetic, DateTime ReceivedAt)>(new CommandDefinition("""
                    select id, country, region, synthetic, received_at from factory.letters l
                    where l.status = 'received' and l.received_at < now() - interval '3 minutes' and l.received_at > now() - interval '1 hour'
                      and not exists (select 1 from factory.letter_events e where e.letter_id = l.id and e.stage = 'received' and e.detail = 'republished')
                    order by received_at limit 200
                    """, cancellationToken: stoppingToken))).ToList();
                foreach (var s in stuck)
                {
                    await sender.SendMessageAsync(FactoryBus.ToMessage(new LetterReceived(s.Id, s.Country, s.Region, s.Synthetic, DateTimeOffset.UtcNow), s.Id, s.Synthetic, s.Region), stoppingToken);
                    await conn.ExecuteAsync(new CommandDefinition("insert into factory.letter_events(letter_id, stage, detail) values (@id, 'received', 'republished')", new { id = s.Id }, cancellationToken: stoppingToken));
                    logger.LogWarning("Letter {LetterId} re-published at {Stage} for {Region}", s.Id, "received", s.Region);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Stuck-letter sweep failed");
            }
        }
    }
}
