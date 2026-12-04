using Azure.Messaging.ServiceBus;
using Dapper;
using Factory.Shared.Contracts;
using Factory.Shared.Messaging;
using Npgsql;

namespace Logistics.Workers;

/// <summary>queue finished-goods → the region's shelf (status packed). Sleigh assignment happens at departure (Dispatcher).</summary>
public sealed class ShelfStocker(ServiceBusClient client, NpgsqlDataSource db, ILogger<ShelfStocker> logger)
    : QueueWorker<GoodsFinished>(client, logger)
{
    protected override string Stage => "packed";
    protected override string EntityPath => Entities.FinishedGoodsQueue;

    protected override (string, string?, bool) Describe(GoodsFinished m) => (m.LetterId, m.Region, m.Synthetic);

    protected override async Task<Handled> HandleAsync(GoodsFinished m, ProcessMessageEventArgs args, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var updated = await conn.ExecuteAsync(new CommandDefinition(
            "update factory.letters set status = 'packed', packed_at = now() where id = @id and status in ('painted','coal')",
            new { id = m.LetterId }, tx, cancellationToken: ct));
        if (updated == 1)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "insert into factory.letter_events(letter_id, stage, detail) values (@id, 'packed', @detail)",
                new { id = m.LetterId, detail = m.Coal ? $"Wrapped (coal) and on the {m.Region} shelf." : $"Wrapped and on the {m.Region} shelf." }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return Handled.Complete;
    }
}
