using Dapper;
using Npgsql;

namespace Factory.Shared.Domain;

/// <summary>Daily image cap (HANDOFF §3 workshop). Reservation is a single atomic upsert, so concurrent elves can never exceed the cap.</summary>
public sealed class ImageBudget(NpgsqlDataSource db)
{
    // @limit is how far this caller may fill the day (cap for real letters, cap minus the children's reserve for
    // synthetic draws); @cap is only recorded for the workshop floor display.
    public const string TryReserveSql = """
        insert into factory.daily_budget(day, images, cap) values (@day, 1, @cap)
        on conflict (day) do update set images = daily_budget.images + 1, cap = @cap
          where daily_budget.images < @limit
        returning images
        """;

    /// <summary>Reserve one image for today. Returns false when the cap (or the caller's lower <paramref name="limit"/>) is reached.</summary>
    public async Task<bool> TryReserveAsync(int cap, DateOnly day, CancellationToken ct, int? limit = null)
    {
        var effective = Math.Min(cap, limit ?? cap);
        if (effective <= 0) return false;
        await using var conn = await db.OpenConnectionAsync(ct);
        var used = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(TryReserveSql, new { day, cap, limit = effective }, cancellationToken: ct));
        return used is not null;
    }

    /// <summary>Give an image back (model call failed before producing a picture).</summary>
    public async Task ReleaseAsync(DateOnly day, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("update factory.daily_budget set images = greatest(images - 1, 0) where day = @day", new { day }, cancellationToken: ct));
    }

    public async Task<(int Used, int Cap)> GetAsync(DateOnly day, int defaultCap, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QueryFirstOrDefaultAsync<(int Images, int Cap)?>(new CommandDefinition("select images, cap from factory.daily_budget where day = @day", new { day }, cancellationToken: ct));
        return row is { } r ? (r.Images, r.Cap) : (0, defaultCap);
    }

    /// <summary>Pure rule used by tests and by the reservation SQL: may one more image be painted?</summary>
    public static bool HasRoom(int used, int cap) => cap > 0 && used < cap;
}
