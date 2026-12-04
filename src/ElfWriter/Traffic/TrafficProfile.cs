namespace ElfWriter.Traffic;

/// <summary>Arrival-rate shape: DAILY_PROFILE sinusoid 0.4–1.6 peaking at 19:00 local, and BURST windows from process start.</summary>
public static class TrafficProfile
{
    public const double PeakHour = 19.0;

    /// <summary>1 + 0.6·cos(2π(h − 19)/24): 1.6 at 19:00, 0.4 at 07:00.</summary>
    public static double Daily(double localHour) => 1.0 + 0.6 * Math.Cos(2 * Math.PI * (localHour - PeakHour) / 24.0);

    public static double Burst(string burst, TimeSpan sinceStart) => burst switch
    {
        "school-is-out" when sinceStart < TimeSpan.FromMinutes(3) => 5,
        "christmas-eve" when sinceStart < TimeSpan.FromMinutes(5) => 10,
        _ => 1,
    };

    public static double RatePerMinute(WriterOptions o, DateTimeOffset utcNow, TimeZoneInfo tz, TimeSpan sinceStart)
    {
        var local = TimeZoneInfo.ConvertTime(utcNow, tz);
        var daily = o.DailyProfile ? Daily(local.TimeOfDay.TotalHours) : 1.0;
        return Math.Max(0, o.RatePerMinute * daily * Burst(o.Burst, sinceStart));
    }

    /// <summary>Exponential inter-arrival time for a Poisson process with the given rate.</summary>
    public static TimeSpan NextGap(double ratePerMinute, Random rng)
    {
        if (ratePerMinute <= 0) return TimeSpan.FromSeconds(30);
        var u = 1.0 - rng.NextDouble();
        return TimeSpan.FromMinutes(-Math.Log(u) / ratePerMinute);
    }

    public static TimeZoneInfo Zone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
    }
}
