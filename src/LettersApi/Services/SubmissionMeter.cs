using System.Diagnostics;
using Factory.Shared;
using Factory.Shared.Telemetry;

namespace LettersApi.Services;

/// <summary>
/// letters_submitted_total{outcome, speed} for every POST /api/letters — the counter behind the intake SLIs.
/// Runs before ChaosMiddleware on purpose: injected latency and injected 500s must count against the SLI,
/// otherwise the SLO stays green while the demo breaks the API.
/// outcome = accepted (2xx/3xx) | rejected (4xx: validation, Turnstile, content safety, rate limit) | error (5xx or exception);
/// speed = fast | slow against LETTER_LATENCY_SLO_MS (default 500).
/// </summary>
public sealed class SubmissionMeter(RequestDelegate next, FactoryMetrics metrics)
{
    private static readonly double SloSeconds = Math.Max(1, Env.Int("LETTER_LATENCY_SLO_MS", 500)) / 1000.0;

    public async Task InvokeAsync(HttpContext ctx)
    {
        if (!HttpMethods.IsPost(ctx.Request.Method) || !ctx.Request.Path.Equals("/api/letters", StringComparison.OrdinalIgnoreCase))
        {
            await next(ctx);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            await next(ctx);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            var status = ctx.Response.StatusCode;
            var outcome = failed || status >= 500 ? "error" : status >= 400 ? "rejected" : "accepted";
            var speed = Stopwatch.GetElapsedTime(started).TotalSeconds <= SloSeconds ? "fast" : "slow";
            metrics.LettersSubmitted.Add(1, new("outcome", outcome), new("speed", speed));
        }
    }
}
