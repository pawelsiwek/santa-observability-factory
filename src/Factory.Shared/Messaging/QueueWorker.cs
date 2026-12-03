using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Factory.Shared.Telemetry;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Factory.Shared.Messaging;

public enum Handled
{
    /// <summary>Base completes the message.</summary>
    Complete,
    /// <summary>The handler already settled the message (completed after rescheduling a copy).</summary>
    Settled,
}

/// <summary>
/// Service Bus processor host shared by elf-reader, workshop and logistics. AutoComplete off; exceptions abandon the
/// message (counts toward max delivery 5 → DLQ, a deliberate measurable symptom, HANDOFF §3).
/// </summary>
public abstract class QueueWorker<TMessage>(ServiceBusClient client, ILogger logger) : BackgroundService
{
    private const int MaxDeliveryCount = 5;
    private ServiceBusProcessor? _processor;

    protected abstract string Stage { get; }
    protected abstract string EntityPath { get; }
    protected virtual string? SubscriptionName => null;
    protected virtual int Concurrency => 4;
    protected ILogger Logger { get; } = logger;

    protected abstract (string LetterId, string? Region, bool Synthetic) Describe(TMessage message);
    protected abstract Task<Handled> HandleAsync(TMessage message, ProcessMessageEventArgs args, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = FactoryBus.ProcessorOptions(Concurrency);
        _processor = SubscriptionName is null
            ? client.CreateProcessor(EntityPath, options)
            : client.CreateProcessor(EntityPath, SubscriptionName, options);
        _processor.ProcessMessageAsync += OnMessageAsync;
        _processor.ProcessErrorAsync += args =>
        {
            Logger.LogWarning(args.Exception, "Service Bus error on {Entity} ({Source}) at {Stage}", args.EntityPath, args.ErrorSource, Stage);
            return Task.CompletedTask;
        };

        // Retry start while the emulator / namespace is still coming up.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _processor.StartProcessingAsync(stoppingToken);
                break;
            }
            catch (Exception ex) when (attempt < 30 && ex is ServiceBusException or UnauthorizedAccessException or InvalidOperationException)
            {
                Logger.LogWarning("Processor for {Entity} not started yet (attempt {Attempt}): {Error}", EntityPath, attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
        Logger.LogInformation("{Stage} listening on {Entity} with {Concurrency} concurrent calls", Stage, EntityPath, Concurrency);
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task OnMessageAsync(ProcessMessageEventArgs args)
    {
        TMessage message;
        try
        {
            message = FactoryBus.Read<TMessage>(args.Message);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Poison message {MessageId} on {Entity} at {Stage}; dead-lettering", args.Message.MessageId, EntityPath, Stage);
            await args.DeadLetterMessageAsync(args.Message, "poison", ex.GetType().Name, args.CancellationToken);
            return;
        }

        var (letterId, region, synthetic) = Describe(message);
        using var activity = FactoryTelemetry.StartConsumerActivity($"{Stage} process", FactoryBus.DiagnosticId(args.Message), letterId, region, synthetic);
        using var scope = Logger.BeginScope(new Dictionary<string, object?> { ["LetterId"] = letterId, ["Stage"] = Stage, ["Region"] = region });
        try
        {
            var handled = await HandleAsync(message, args, args.CancellationToken);
            if (handled == Handled.Complete) await args.CompleteMessageAsync(args.Message, args.CancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !args.CancellationToken.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            activity?.AddException(ex);
            if (args.Message.DeliveryCount >= MaxDeliveryCount)
                Logger.LogError(ex, "Letter {LetterId} failed {Count} times at {Stage} in {Region}; going to the dead-letter queue", letterId, args.Message.DeliveryCount, Stage, region);
            else
                Logger.LogWarning("Letter {LetterId} failed at {Stage} in {Region} (delivery {Count}), will retry: {Error}", letterId, Stage, region, args.Message.DeliveryCount, ex.Message);
            await args.AbandonMessageAsync(args.Message, cancellationToken: CancellationToken.None);
        }
    }

    /// <summary>Send a copy that becomes visible after <paramref name="delay"/>, then complete the original (backoff without burning delivery count).</summary>
    protected static async Task RescheduleAsync(ServiceBusSender sender, ProcessMessageEventArgs args, TimeSpan delay, CancellationToken ct)
    {
        var copy = new ServiceBusMessage(args.Message) { ScheduledEnqueueTime = DateTimeOffset.UtcNow + delay };
        await sender.SendMessageAsync(copy, ct);
        await args.CompleteMessageAsync(args.Message, ct);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_processor is not null)
        {
            await _processor.StopProcessingAsync(cancellationToken);
            await _processor.DisposeAsync();
        }
        await base.StopAsync(cancellationToken);
    }
}
