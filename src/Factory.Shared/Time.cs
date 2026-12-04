namespace Factory.Shared;

public static class Time
{
    public static DateTimeOffset Utc(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Utc));
    public static DateTimeOffset? Utc(DateTime? d) => d is null ? null : Utc(d.Value);
}
