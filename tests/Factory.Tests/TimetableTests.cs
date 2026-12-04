using Factory.Shared.Domain;

namespace Factory.Tests;

public class TimetableTests
{
    private static readonly Timetable Tt = new(TimeSpan.FromMinutes(10), 40);
    private static DateTimeOffset At(int h, int m, int s = 0) => new(2026, 12, 24, h, m, s, TimeSpan.Zero);

    [Fact]
    public void Eu_north_departs_on_the_ten_minutes() => Assert.Equal(At(18, 0), Tt.NextDeparture(Regions.EuNorth, At(17, 52)));

    [Fact]
    public void Next_departure_is_strictly_after_now() => Assert.Equal(At(18, 10), Tt.NextDeparture(Regions.EuNorth, At(18, 0)));

    [Fact]
    public void Regions_are_staggered()
    {
        var now = At(17, 50, 30);
        Assert.Equal(At(18, 0), Tt.NextDeparture(Regions.EuNorth, now));
        Assert.Equal(At(17, 53, 20), Tt.NextDeparture(Regions.EuWest, now));
        Assert.Equal(At(17, 56, 40), Tt.NextDeparture(Regions.Americas, now));
    }

    [Theory]
    [InlineData(10, false, 0, DepartureDecision.Wait)]       // before schedule
    [InlineData(40, false, 0, DepartureDecision.Full)]       // full leaves early
    [InlineData(55, false, 0, DepartureDecision.Full)]
    [InlineData(10, false, 1, DepartureDecision.OnSchedule)] // on time
    [InlineData(0, false, 1, DepartureDecision.EmptySkip)]   // nobody aboard
    [InlineData(40, true, 1, DepartureDecision.Grounded)]    // SLEIGH_GROUNDED wins
    public void Departure_rules(int loaded, bool grounded, int minutesAfterSchedule, DepartureDecision expected)
    {
        var scheduled = At(18, 0);
        var now = minutesAfterSchedule > 0 ? scheduled.AddMinutes(minutesAfterSchedule) : scheduled.AddMinutes(-5);
        Assert.Equal(expected, Tt.ShouldDepart(scheduled, loaded, now, grounded));
    }

    [Theory]
    [InlineData("EU-North", null, 5)]
    [InlineData("EU-West", null, 8)]
    [InlineData("Americas", null, 15)]
    [InlineData("Americas", "3/4/6", 6)]
    [InlineData("EU-West", "12", 12)]
    public void Flight_times(string region, string? env, int minutes) => Assert.Equal(TimeSpan.FromMinutes(minutes), Regions.FlightTime(region, env));

    [Theory]
    [InlineData("PL", "EU-North")]
    [InlineData("no", "EU-North")]
    [InlineData("UK", "EU-West")]
    [InlineData("IT", "EU-West")]
    [InlineData("BR", "Americas")]
    public void Country_to_region(string country, string region) => Assert.Equal(region, Regions.ForCountry(country));
}
