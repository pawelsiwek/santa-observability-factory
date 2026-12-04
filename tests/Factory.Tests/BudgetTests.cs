using Factory.Shared.Domain;

namespace Factory.Tests;

public class BudgetTests
{
    [Theory]
    [InlineData(0, 150, true)]
    [InlineData(149, 150, true)]
    [InlineData(150, 150, false)]
    [InlineData(151, 150, false)]
    [InlineData(0, 0, false)]
    [InlineData(3, 10, true)]
    public void HasRoom_respects_cap(int used, int cap, bool expected) => Assert.Equal(expected, ImageBudget.HasRoom(used, cap));

    [Fact]
    public void Reservation_sql_is_a_guarded_upsert()
    {
        // The cap must be enforced inside the single statement so concurrent elves cannot overshoot.
        Assert.Contains("on conflict (day) do update", ImageBudget.TryReserveSql);
        Assert.Contains("where daily_budget.images < @limit", ImageBudget.TryReserveSql);
        Assert.Contains("returning images", ImageBudget.TryReserveSql);
    }
}
