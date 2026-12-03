using System.Text.Json;
using Dapper;
using Factory.Shared.Domain;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using Npgsql;

namespace Workshop.Workers;

/// <summary>Every 10 s: publish busy/count to factory_meta for /ops and refresh the budget gauges.</summary>
public sealed class FloorHeartbeat(NpgsqlDataSource db, ElfFloor floor, ImageBudget budget, WorkshopOptions options, FactoryMetrics metrics, ILogger<FloorHeartbeat> logger) : BackgroundService
{
    private volatile int _used;
    private volatile int _cap;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _cap = options.ImageDailyCap;
        metrics.RegisterWorkshopGauges(() => _used, () => _cap, () => floor.Busy);
        var key = $"workshop:{Environment.MachineName}";
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                var value = JsonSerializer.Serialize(new { busy = floor.Busy, count = floor.Count }, FactoryBus.Json);
                await using var conn = await db.OpenConnectionAsync(stoppingToken);
                await conn.ExecuteAsync(new CommandDefinition("""
                    insert into factory.factory_meta(key, value, at) values (@key, @value, now())
                    on conflict (key) do update set value = excluded.value, at = excluded.at
                    """, new { key, value }, cancellationToken: stoppingToken));
                var (used, cap) = await budget.GetAsync(DateOnly.FromDateTime(DateTime.UtcNow), options.ImageDailyCap, stoppingToken);
                _used = used;
                _cap = options.ImageDailyCap;
                _ = cap; // the live cap is the env value; daily_budget.cap only remembers the last one used
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Workshop heartbeat failed: {Error}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
