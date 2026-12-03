namespace Factory.Shared.Domain;

/// <summary>Sleigh timetable: a departure slot every <c>interval</c>, staggered per region so the board is lively.</summary>
public sealed class Timetable(TimeSpan interval, int capacity)
{
    public TimeSpan Interval { get; } = interval;
    public int Capacity { get; } = capacity;

    /// <summary>Region offset inside the interval: EU-North at :00, EU-West at +1/3, Americas at +2/3.</summary>
    public TimeSpan Offset(string region) => region switch
    {
        Regions.EuNorth => TimeSpan.Zero,
        Regions.EuWest => Interval / 3,
        _ => Interval * 2 / 3,
    };

    /// <summary>Next scheduled departure for a region strictly after <paramref name="now"/> − tolerance (aligned to interval + offset).</summary>
    public DateTimeOffset NextDeparture(string region, DateTimeOffset now)
    {
        var ticks = Interval.Ticks;
        var offset = Offset(region).Ticks;
        var t = now.UtcTicks - offset;
        var slot = (t / ticks + 1) * ticks + offset;
        return new DateTimeOffset(slot, TimeSpan.Zero);
    }

    /// <summary>Decide whether a loading sleigh departs now.</summary>
    public DepartureDecision ShouldDepart(DateTimeOffset scheduledAt, int loaded, DateTimeOffset now, bool grounded)
    {
        if (grounded) return DepartureDecision.Grounded;
        if (loaded >= Capacity) return DepartureDecision.Full;
        if (now >= scheduledAt) return loaded > 0 ? DepartureDecision.OnSchedule : DepartureDecision.EmptySkip;
        return DepartureDecision.Wait;
    }
}

public enum DepartureDecision
{
    Wait,
    OnSchedule,
    Full,
    EmptySkip,
    Grounded,
}
