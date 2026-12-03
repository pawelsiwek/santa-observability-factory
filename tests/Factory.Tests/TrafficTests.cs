using ElfWriter;
using ElfWriter.Traffic;
using Factory.Shared.Domain;

namespace Factory.Tests;

public class TrafficTests
{
    [Fact]
    public void Daily_profile_peaks_at_19_and_dips_at_7()
    {
        Assert.Equal(1.6, TrafficProfile.Daily(19), 3);
        Assert.Equal(0.4, TrafficProfile.Daily(7), 3);
        for (var h = 0.0; h < 24; h += 0.5)
            Assert.InRange(TrafficProfile.Daily(h), 0.4 - 1e-9, 1.6 + 1e-9);
    }

    [Fact]
    public void Bursts_last_a_few_minutes()
    {
        Assert.Equal(10, TrafficProfile.Burst("christmas-eve", TimeSpan.FromMinutes(4)));
        Assert.Equal(1, TrafficProfile.Burst("christmas-eve", TimeSpan.FromMinutes(6)));
        Assert.Equal(5, TrafficProfile.Burst("school-is-out", TimeSpan.FromMinutes(2)));
        Assert.Equal(1, TrafficProfile.Burst("off", TimeSpan.Zero));
    }

    [Fact]
    public void History_is_consistent()
    {
        var o = new WriterOptions { RatePerMinute = 5, SeedHours = 3, TimeZone = "UTC" };
        var n = 0;
        var end = new DateTime(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
        var h = HistoryBuilder.Build(o, new LetterPool(), end, new Random(1), () => $"SL-{++n:0000}", t => $"https://x/gifts/pool/{PoolCatalog.Pick(t, 200)}.png");

        Assert.InRange(h.Letters.Count, 500, 1200);
        Assert.Equal(h.Letters.Count * 6, h.Events.Count);
        Assert.All(h.Runs, r => Assert.InRange(r.Gifts, 1, r.Capacity));
        Assert.Equal(h.Letters.Count, h.Runs.Sum(r => r.Gifts));
        Assert.All(h.Letters, l =>
        {
            Assert.True(l.ReceivedAt < l.ReadAt && l.ReadAt <= l.PaintedAt && l.PaintedAt < l.PackedAt && l.PackedAt <= l.ShippedAt && l.ShippedAt < l.DeliveredAt);
            Assert.True(l.DeliveredAt <= end);
            Assert.Equal(l.Nice, l.ImageUrl is not null);
        });
        Assert.True(h.Letters.Count(l => l.OnTime) > h.Letters.Count * 0.9);
    }

    [Fact]
    public void Pool_matches_gift_titles()
    {
        Assert.Equal(200, PoolCatalog.Gifts.Count);
        Assert.Equal(0, PoolCatalog.Pick("Red bicycle with a bell", 40));
        Assert.Equal("Red bicycle with a bell", PoolCatalog.Gifts[PoolCatalog.Pick("A shiny red bicycle", 200)].GiftTitle);
        Assert.InRange(PoolCatalog.Pick("Something nobody has ever wished for", 200), 0, 199);
        Assert.Equal(PoolCatalog.Pick("A teddy bear", 200), PoolCatalog.Pick("A teddy bear", 200));
    }
}
