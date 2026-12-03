using Factory.Shared;
using Factory.Shared.Domain;

namespace Logistics;

public sealed class LogisticsOptions
{
    public bool Grounded { get; init; } = Env.Bool("SLEIGH_GROUNDED");
    public double IntervalMinutes { get; init; } = Math.Max(0.5, Env.Double("SLEIGH_INTERVAL_MIN", 10));
    public int Capacity { get; init; } = Math.Max(1, Env.Int("SLEIGH_CAPACITY", 40));
    public string FlightMinutes { get; init; } = Env.Str("FLIGHT_MINUTES", "5/8/15");
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(Env.Int("LOGISTICS_TICK_SECONDS", 5));
    public TimeSpan BoardingWindow { get; init; } = TimeSpan.FromMinutes(2);

    public Timetable Timetable => new(TimeSpan.FromMinutes(IntervalMinutes), Capacity);
    public TimeSpan FlightTime(string region) => Regions.FlightTime(region, FlightMinutes);
}
