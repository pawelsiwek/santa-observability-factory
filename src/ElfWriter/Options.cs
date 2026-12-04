using Factory.Shared;

namespace ElfWriter;

public sealed class WriterOptions
{
    public double RatePerMinute { get; init; } = Env.Double("RATE_PER_MIN", 20);
    public bool DailyProfile { get; init; } = Env.Str("DAILY_PROFILE", "on") is not ("off" or "false" or "0");
    public string Burst { get; init; } = Env.Str("BURST", "off").ToLowerInvariant();
    public double NaughtyRatio { get; init; } = Env.Double("NAUGHTY_RATIO", 0.05);
    public double ClientErrors { get; init; } = Env.Double("CLIENT_ERRORS", 0.02);
    public double RealImageRatio { get; init; } = Env.Double("REAL_IMAGE_RATIO", 0.01);
    public string TimeZone { get; init; } = Env.Str("TIMEZONE", "Europe/Warsaw");
    public string LettersApiUrl { get; init; } = Env.Str(FactoryEnv.LettersApiUrl, "http://localhost:5080").TrimEnd('/');
    public string? ElfWriterKey { get; init; } = Env.Str(FactoryEnv.ElfWriterKey);
    public int SeedHours { get; init; } = Env.Int("SEED_HOURS", 24);
    public string? LocalPoolDir { get; init; } = Env.Str("LOCAL_POOL_DIR");
    public int PoolSize { get; init; } = Math.Max(1, Env.Int(FactoryEnv.PoolSize, 200));
    public string? GiftsPublicBaseUrl { get; init; } = Env.Str(FactoryEnv.GiftsPublicBaseUrl)?.TrimEnd('/');
    public int DeadlineMinutes { get; init; } = Env.Int(FactoryEnv.DeadlineMinutes, 45);
    public double SleighIntervalMinutes { get; init; } = Env.Double("SLEIGH_INTERVAL_MIN", 10);
    public int SleighCapacity { get; init; } = Env.Int("SLEIGH_CAPACITY", 40);
    public string FlightMinutes { get; init; } = Env.Str("FLIGHT_MINUTES", "5/8/15");
}
