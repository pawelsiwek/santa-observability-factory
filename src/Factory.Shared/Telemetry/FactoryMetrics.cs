using System.Diagnostics.Metrics;

namespace Factory.Shared.Telemetry;

/// <summary>Business metrics from HANDOFF §5 on meter <c>Factory</c>. Gauges read from callbacks set by the owning service.</summary>
public sealed class FactoryMetrics
{
    public static readonly Meter Meter = new(FactoryTelemetry.MeterName);

    public Counter<long> LettersReceived { get; } = Meter.CreateCounter<long>("letters_received_total");
    public Counter<long> LettersNaughty { get; } = Meter.CreateCounter<long>("letters_naughty_total");
    /// <summary>Every letter submission (POST /api/letters), whatever happened: outcome = accepted | rejected | error,
    /// speed = fast | slow (under / over LETTER_LATENCY_SLO_MS). The SLI-friendly twin of http.server.request.duration:
    /// a plain counter with classic names, so good/total is one filter away.</summary>
    public Counter<long> LettersSubmitted { get; } = Meter.CreateCounter<long>("letters_submitted_total");
    public Counter<long> GiftsPainted { get; } = Meter.CreateCounter<long>("gifts_painted_total");
    public Counter<long> ProductionThroughput { get; } = Meter.CreateCounter<long>("production_throughput");
    public Histogram<int> DefectRate { get; } = Meter.CreateHistogram<int>("defect_rate");
    public Counter<long> SleighDispatches { get; } = Meter.CreateCounter<long>("sleigh_dispatches_total");
    public Histogram<double> SleighLoadFactor { get; } = Meter.CreateHistogram<double>("sleigh_load_factor");
    public Histogram<double> SleighDepartureDelay { get; } = Meter.CreateHistogram<double>("sleigh_departure_delay_seconds", "s");
    public Counter<long> GiftsDelivered { get; } = Meter.CreateCounter<long>("gifts_delivered_total");
    public Histogram<double> TimeToDelivery { get; } = Meter.CreateHistogram<double>("time_to_delivery_seconds", "s");
    public Counter<long> OpenAiRequests { get; } = Meter.CreateCounter<long>("openai_requests_total");

    private Func<int> _budgetUsed = () => 0;
    private Func<int> _budgetCap = () => 0;
    private Func<int> _elvesBusy = () => 0;
    private int _gaugesRegistered;

    private Func<long> _giftSpecsActive = () => 0;
    private int _queueGaugeRegistered;

    /// <summary>queue_active_messages{queue=gift-specs}: backlog per replica in the health model (Workshop entity).</summary>
    public void RegisterQueueGauge(Func<long> giftSpecsActive)
    {
        _giftSpecsActive = giftSpecsActive;
        if (Interlocked.Exchange(ref _queueGaugeRegistered, 1) == 1) return;
        Meter.CreateObservableGauge("queue_active_messages",
            () => new Measurement<long>(_giftSpecsActive(), new KeyValuePair<string, object?>("queue", Contracts.Entities.GiftSpecsQueue)));
    }

    /// <summary>Registers image_budget_used / image_budget_cap / elves_busy. Called once by workshop.</summary>
    public void RegisterWorkshopGauges(Func<int> budgetUsed, Func<int> budgetCap, Func<int> elvesBusy)
    {
        _budgetUsed = budgetUsed;
        _budgetCap = budgetCap;
        _elvesBusy = elvesBusy;
        if (Interlocked.Exchange(ref _gaugesRegistered, 1) == 1) return;
        Meter.CreateObservableGauge("image_budget_used", () => _budgetUsed());
        Meter.CreateObservableGauge("image_budget_cap", () => _budgetCap());
        Meter.CreateObservableGauge("elves_busy", () => _elvesBusy());
    }
}
