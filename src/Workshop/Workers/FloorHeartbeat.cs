using System.Text.Json;
using Dapper;
using Factory.Shared.Domain;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using Azure.Messaging.ServiceBus.Administration;
using Factory.Shared;
using Npgsql;

namespace Workshop.Workers;

/// <summary>Every 10 s: publish busy/count to factory_meta for /ops and refresh the budget gauges.</summary>
public sealed class FloorHeartbeat(NpgsqlDataSource db, ElfFloor floor, ImageBudget budget, WorkshopOptions options, FactoryMetrics metrics, ILogger<FloorHeartbeat> logger) : BackgroundService
{
    private volatile int _used;
    private volatile int _cap;
    private long _giftSpecs;
    private readonly QueueDepths _depths = new(CreateAdmin());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _cap = options.ImageDailyCap;
        metrics.RegisterWorkshopGauges(() => _used, () => _cap, () => floor.Busy);
        metrics.RegisterQueueGauge(() => Interlocked.Read(ref _giftSpecs));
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
                // F5: a changed IMAGE_DAILY_CAP is today's cap (also when it drops below what is already used).
                await conn.ExecuteAsync(new CommandDefinition("""
                    insert into factory.daily_budget(day, images, cap) values ((now() at time zone 'utc')::date, 0, @cap)
                    on conflict (day) do update set cap = excluded.cap where daily_budget.cap <> excluded.cap
                    """, new { cap = options.ImageDailyCap }, cancellationToken: stoppingToken));
                if (await _depths.ActiveAsync(Factory.Shared.Contracts.Entities.GiftSpecsQueue, stoppingToken) is { } active)
                    Interlocked.Exchange(ref _giftSpecs, active);
                var (used, cap) = await budget.GetAsync(DateOnly.FromDateTime(DateTime.UtcNow), options.ImageDailyCap, stoppingToken);
                _used = used;
                _cap = cap;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Workshop heartbeat failed: {Error}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Runtime properties need the management endpoint: namespace FQDN + managed identity on Azure, the emulator otherwise.</summary>
    private static ServiceBusAdministrationClient? CreateAdmin()
    {
        var fqdn = Env.Str(FactoryEnv.ServiceBusFqdn);
        if (fqdn is not null) return new ServiceBusAdministrationClient(fqdn, Factory.Shared.Db.FactoryCredential.Create());
        var conn = Env.Str(FactoryEnv.ServiceBusConnection);
        // TODO(decision): the emulator's management API listens on 5300; locally the gauge stays 0 if it is unreachable.
        return conn is null ? null : new ServiceBusAdministrationClient(conn);
    }
}
