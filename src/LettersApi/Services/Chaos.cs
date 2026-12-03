namespace LettersApi.Services;

/// <summary>CHAOS_LATENCY_MS / CHAOS_ERROR_RATE on /api/* only. No effect unless set.</summary>
public sealed class ChaosMiddleware(RequestDelegate next, ApiOptions options)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            if (options.ChaosLatencyMs > 0) await Task.Delay(options.ChaosLatencyMs, ctx.RequestAborted);
            if (options.ChaosErrorRate > 0 && Random.Shared.NextDouble() < options.ChaosErrorRate)
            {
                ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await ctx.Response.WriteAsync("chaos: injected failure", ctx.RequestAborted);
                return;
            }
        }
        await next(ctx);
    }
}
