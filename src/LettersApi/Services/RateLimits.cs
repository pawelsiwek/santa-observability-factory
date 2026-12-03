using System.Threading.RateLimiting;

namespace LettersApi.Services;

/// <summary>Per-IP 5 letters/min and 50/day on POST /api/letters (HANDOFF §9). elf-writer (with its key) is exempt.</summary>
public static class RateLimits
{
    public static IServiceCollection AddLetterRateLimits(this IServiceCollection services, ApiOptions options)
    {
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                Window(options, options.RatePerMinute, TimeSpan.FromMinutes(1)),
                Window(options, options.RatePerDay, TimeSpan.FromDays(1)));
        });
        return services;
    }

    private static PartitionedRateLimiter<HttpContext> Window(ApiOptions options, int limit, TimeSpan window) =>
        PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        {
            var limited = HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.Equals("/api/letters", StringComparison.OrdinalIgnoreCase)
                          && !ClientIp.IsElfWriter(ctx, options);
            return limited
                ? RateLimitPartition.GetFixedWindowLimiter(ClientIp.Of(ctx), _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = window, QueueLimit = 0 })
                : RateLimitPartition.GetNoLimiter("unlimited");
        });
}
