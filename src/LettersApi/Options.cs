using Factory.Shared;

namespace LettersApi;

/// <summary>letters-api options bound from env (HANDOFF §3). Chaos knobs default to healthy values.</summary>
public sealed class ApiOptions
{
    public int ChaosLatencyMs { get; init; } = Env.Int("CHAOS_LATENCY_MS", 0);
    public double ChaosErrorRate { get; init; } = Env.Double("CHAOS_ERROR_RATE", 0);
    public int DeadlineMinutes { get; init; } = Env.Int(FactoryEnv.DeadlineMinutes, 45);
    public string? TurnstileSecret { get; init; } = Env.Str(FactoryEnv.TurnstileSecret);
    public string? ContentSafetyEndpoint { get; init; } = Env.Str(FactoryEnv.ContentSafetyEndpoint);
    public string? ElfWriterKey { get; init; } = Env.Str(FactoryEnv.ElfWriterKey);
    public int RatePerMinute { get; init; } = Env.Int("RATE_LIMIT_PER_MIN", 5);
    public int RatePerDay { get; init; } = Env.Int("RATE_LIMIT_PER_DAY", 50);
    public int ElfCount { get; init; } = Env.Int("ELF_COUNT", 4);
    public int ImageDailyCap { get; init; } = Env.Int("IMAGE_DAILY_CAP", 150);
    public string FlightMinutes { get; init; } = Env.Str("FLIGHT_MINUTES", "5/8/15");
}
