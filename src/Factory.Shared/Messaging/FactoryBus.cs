using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Factory.Shared.Messaging;

public static class FactoryBus
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ServiceBusClient CreateClient()
    {
        var conn = Environment.GetEnvironmentVariable(FactoryEnv.ServiceBusConnection);
        var options = new ServiceBusClientOptions
        {
            RetryOptions = new ServiceBusRetryOptions { Mode = ServiceBusRetryMode.Exponential, MaxRetries = 5 },
        };
        if (!string.IsNullOrEmpty(conn)) return new ServiceBusClient(conn, options);
        var fqdn = Environment.GetEnvironmentVariable(FactoryEnv.ServiceBusFqdn)
            ?? throw new InvalidOperationException($"Set {FactoryEnv.ServiceBusConnection} or {FactoryEnv.ServiceBusFqdn}.");
        return new ServiceBusClient(fqdn, Db.FactoryCredential.Create(), options);
    }

    public static IServiceCollection AddFactoryBus(this IServiceCollection services)
    {
        services.AddSingleton(_ => CreateClient());
        services.AddHealthChecks().AddCheck<BusHealthCheck>("servicebus", tags: [HealthEndpoints.ReadyTag]);
        return services;
    }

    public static ServiceBusMessage ToMessage<T>(T body, string letterId, bool synthetic, string? region = null)
    {
        var msg = new ServiceBusMessage(BinaryData.FromObjectAsJson(body, Json))
        {
            ContentType = "application/json",
            Subject = typeof(T).Name,
            MessageId = $"{letterId}:{typeof(T).Name}",
            CorrelationId = letterId,
        };
        msg.ApplicationProperties["letterId"] = letterId;
        msg.ApplicationProperties["synthetic"] = synthetic;
        if (region is not null) msg.ApplicationProperties["region"] = region;
        return msg;
    }

    public static T Read<T>(ServiceBusReceivedMessage msg) =>
        msg.Body.ToObjectFromJson<T>(Json) ?? throw new InvalidDataException($"Empty {typeof(T).Name} message {msg.MessageId}");

    public static string? DiagnosticId(ServiceBusReceivedMessage msg) =>
        msg.ApplicationProperties.TryGetValue("Diagnostic-Id", out var v) ? v?.ToString() : null;

    public static ServiceBusProcessorOptions ProcessorOptions(int concurrency) => new()
    {
        MaxConcurrentCalls = concurrency,
        AutoCompleteMessages = false,
        MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(10),
        PrefetchCount = 0,
    };
}

/// <summary>Readiness: can we open a sender link to our entity? Cheap and works on the emulator too.</summary>
internal sealed class BusHealthCheck(ServiceBusClient client) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var receiver = client.CreateReceiver(Contracts.Entities.FinishedGoodsQueue);
            await receiver.PeekMessageAsync(long.MaxValue - 1, cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("service bus unreachable", ex);
        }
    }
}

/// <summary>Queue depth reader used by letters-api /api/ops/summary (optional; falls back to DB counts).</summary>
public sealed class QueueDepths(ServiceBusAdministrationClient? admin)
{
    public async Task<long?> ActiveAsync(string queue, CancellationToken ct)
    {
        if (admin is null) return null;
        try
        {
            var p = await admin.GetQueueRuntimePropertiesAsync(queue, ct);
            return p.Value.ActiveMessageCount;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
